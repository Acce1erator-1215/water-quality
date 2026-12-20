//! Read stored player counters and pick the first usable SQLite snapshot.
use crate::{
    account_projection::MODES,
    calendar::water_snapshot_window_v1,
    counter_delta::{compare_indexed, Row},
    fleet_projection::Fields,
    online_recent::recent_reply,
};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};
use std::collections::{HashMap, HashSet};

#[derive(Clone, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Stats {
    mode: Option<String>,
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    xp: Option<i64>,
    planes: Option<i64>,
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    ship_id: Option<String>,
    stats: Stats,
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Totals {
    modes: Vec<Stats>,
    ships: Vec<Ship>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Persisted<'a> {
    id: &'a str,
    hidden: bool,
    modes: Vec<Stats>,
    ships: Vec<Ship>,
    clan: Option<()>,
    clan_color: Option<()>,
    karma: Option<()>,
    emblem: Option<()>,
}

fn encode(id: &str, hidden: bool, mut totals: Totals) -> Option<String> {
    let ordinal = |left: Option<&str>, right: Option<&str>| match left.zip(right) {
        Some((left, right)) => left.encode_utf16().cmp(right.encode_utf16()),
        None => left.is_some().cmp(&right.is_some()),
    };
    totals
        .modes
        .sort_by(|left, right| ordinal(left.mode.as_deref(), right.mode.as_deref()));
    totals.ships.sort_by(|left, right| {
        ordinal(left.ship_id.as_deref(), right.ship_id.as_deref())
            .then_with(|| ordinal(left.stats.mode.as_deref(), right.stats.mode.as_deref()))
    });
    let raw = serde_json::to_string(&Persisted {
        id,
        hidden,
        modes: totals.modes,
        ships: totals.ships,
        clan: None,
        clan_color: None,
        karma: None,
        emblem: None,
    })
    .ok()?;
    // Match Newtonsoft's string encoding so Capture can compare a new row against existing SQLite bytes.
    Some(
        raw.replace('\u{85}', "\\u0085")
            .replace('\u{2028}', "\\u2028")
            .replace('\u{2029}', "\\u2029"),
    )
}

fn field<'a>(row: &'a Map<String, Value>, key: &str) -> Option<&'a Value> {
    row.get(key).or_else(|| {
        row.iter()
            .find(|(name, _)| name.eq_ignore_ascii_case(key))
            .map(|(_, value)| value)
    })
}

fn stored_string(value: Option<&Value>) -> Option<Option<String>> {
    match value {
        None | Some(Value::Null) => Some(None),
        Some(Value::String(s)) => Some(Some(s.clone())),
        Some(Value::Number(n)) => Some(Some(n.to_string())),
        Some(Value::Bool(b)) => Some(Some(if *b { "True" } else { "False" }.to_owned())),
        _ => None,
    }
}

fn stored_integer(value: Option<&Value>) -> Option<Option<i64>> {
    match value {
        None | Some(Value::Null) => Some(None),
        Some(Value::Number(n)) => n.as_i64().map(Some),
        Some(Value::String(s)) if s.is_empty() => Some(None),
        Some(Value::String(s)) => s.trim().parse::<i64>().ok().map(Some),
        _ => None,
    }
}

fn stored_bool(value: Option<&Value>) -> Option<bool> {
    match value {
        None => Some(false),
        Some(Value::Bool(b)) => Some(*b),
        Some(Value::Number(n)) => n.as_f64().map(|n| n != 0.0),
        Some(Value::String(s)) if s.trim().eq_ignore_ascii_case("false") => Some(false),
        Some(Value::String(s)) if s.trim().eq_ignore_ascii_case("true") => Some(true),
        _ => None,
    }
}

fn read_stats(data: &Value) -> Option<Stats> {
    let row = data.as_object()?;
    let number = |key| stored_integer(field(row, key));
    let required = |key| {
        if field(row, key).is_none() {
            Some(0)
        } else {
            number(key)?
        }
    };
    Some(Stats {
        mode: stored_string(field(row, "Mode"))?,
        battles: required("Battles")?,
        wins: required("Wins")?,
        damage: number("Damage")?,
        frags: number("Frags")?,
        xp: number("Xp")?,
        planes: number("Planes")?,
    })
}

fn decode(payload: &str, account: &str) -> Option<Totals> {
    let data: Value = serde_json::from_str(payload).ok()?;
    let row = data.as_object()?;
    if stored_string(field(row, "Id"))?.as_deref() != Some(account)
        || stored_bool(field(row, "Hidden"))?
    {
        return None;
    }
    // These fields do not enter a delta, but still distinguish an invalid stored row.
    for name in ["Clan", "ClanColor", "Emblem"] {
        stored_string(field(row, name))?;
    }
    stored_integer(field(row, "Karma"))?;
    let modes: Vec<Stats> = field(row, "Modes")?
        .as_array()?
        .iter()
        .map(read_stats)
        .collect::<Option<_>>()?;
    let ships: Vec<Ship> = field(row, "Ships")?
        .as_array()?
        .iter()
        .map(|ship| {
            let ship = ship.as_object()?;
            Some(Ship {
                ship_id: stored_string(field(ship, "ShipId"))?,
                stats: read_stats(field(ship, "Stats")?)?,
            })
        })
        .collect::<Option<_>>()?;
    let mut seen = HashSet::new();
    if !modes.iter().all(|row| {
        row.mode
            .as_deref()
            .is_some_and(|mode| !mode.is_empty() && seen.insert(mode))
    }) {
        return None;
    }
    let mut seen = HashSet::new();
    if !ships
        .iter()
        .all(|row| seen.insert((&row.ship_id, &row.stats.mode)))
    {
        return None;
    }
    Some(Totals { modes, ships })
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct ShipDelta {
    index: usize,
    stats: Stats,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Delta {
    modes: Vec<Stats>,
    ships: Vec<ShipDelta>,
}

fn difference(current: &Totals, previous: &Totals) -> Option<Delta> {
    let mut modes: HashMap<Option<&str>, u32> = MODES
        .iter()
        .enumerate()
        .map(|(i, &mode)| (Some(mode), i as u32))
        .collect();
    let mut ships: HashMap<Option<&str>, u32> = HashMap::new();
    let mut now = pack(current, &mut modes, &mut ships);
    let mut then = pack(previous, &mut modes, &mut ships);
    let mut output = vec![Row::default(); now.len()];
    if !compare_indexed(&mut now, &mut then, &mut output, modes.len())? {
        return None;
    }
    let decode = |row: &Row, stats: &Stats| {
        let (battles, wins, [damage, frags, xp, planes]) = row.values()?;
        Some(Stats {
            mode: stats.mode.clone(),
            battles,
            wins,
            damage,
            frags,
            xp,
            planes,
        })
    };
    let (aggregate, fleet) = output.split_at(current.modes.len());
    let modes = aggregate
        .iter()
        .zip(&current.modes)
        .filter_map(|(row, stats)| decode(row, stats))
        .collect();
    let ships = fleet
        .iter()
        .zip(&current.ships)
        .enumerate()
        .filter_map(|(index, (row, ship))| {
            Some(ShipDelta {
                index,
                stats: decode(row, &ship.stats)?,
            })
        })
        .collect();
    Some(Delta { modes, ships })
}

fn pack<'a>(
    totals: &'a Totals,
    modes: &mut HashMap<Option<&'a str>, u32>,
    ships: &mut HashMap<Option<&'a str>, u32>,
) -> Vec<Row> {
    let mut pack_row = |ship, row: &'a Stats| {
        let next = modes.len() as u32;
        let mode = *modes.entry(row.mode.as_deref()).or_insert(next);
        Row::pack(
            ship,
            mode,
            row.battles,
            row.wins,
            [row.damage, row.frags, row.xp, row.planes],
        )
    };
    let mut rows: Vec<_> = totals
        .modes
        .iter()
        .map(|stats| pack_row(0, stats))
        .collect();
    for ship in &totals.ships {
        let next = 1 + ships.len() as u32;
        let id = *ships.entry(ship.ship_id.as_deref()).or_insert(next);
        rows.push(pack_row(id, &ship.stats));
    }
    rows
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Candidate {
    seconds: Option<i64>,
    has_time: bool,
    payload: String,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Baseline {
    index: usize,
    partial: bool,
    delta: Delta,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Listing {
    index: usize,
    battles: i64,
}

fn choose(
    candidates: Vec<Candidate>,
    account: &str,
    latest: i64,
    earliest: i64,
    current: &Totals,
) -> Option<Baseline> {
    candidates.into_iter().enumerate().find_map(|(index, row)| {
        let window =
            water_snapshot_window_v1(row.seconds?, latest, earliest, u32::from(row.has_time));
        if window == 0 {
            return None;
        }
        let baseline = decode(&row.payload, account)?;
        Some(Baseline {
            index,
            partial: window == 2,
            delta: difference(current, &baseline)?,
        })
    })
}

fn list(candidates: Vec<Candidate>, account: &str, latest: i64) -> Vec<Listing> {
    candidates
        .into_iter()
        .enumerate()
        .filter_map(|(index, row)| {
            if row.seconds? >= latest {
                return None;
            }
            let total = decode(&row.payload, account)?
                .modes
                .into_iter()
                .find(|row| row.mode.as_deref() == Some("pvp") && row.battles >= 0)?;
            Some(Listing {
                index,
                battles: total.battles,
            })
        })
        .collect()
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Imported {
    seconds: i64,
    totals: Totals,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Range {
    from: i32,
    legacy_from: i32,
    earliest: i64,
}

fn range(days: i32, today: i32, cutoff_day: i32, now: i64, date_only: bool) -> Option<Range> {
    if days <= 0 {
        return Some(Range {
            from: 0,
            legacy_from: 0,
            earliest: 0,
        });
    }
    if date_only {
        let from = today.checked_add(1)?.checked_sub(days)?;
        return Some(Range {
            from,
            legacy_from: from,
            earliest: 0,
        });
    }
    let earliest = now.checked_sub(i64::from(days) * 86_400)?;
    let legacy_from = if earliest == 0 {
        cutoff_day
    } else {
        cutoff_day.checked_add(1)?
    };
    Some(Range {
        from: cutoff_day,
        legacy_from,
        earliest,
    })
}

fn imported_floor(current: &[Stats], payload: &str, latest: i64) -> Option<Vec<Imported>> {
    let root: Fields<'_> = serde_json::from_str(payload).ok()?;
    let data: Fields<'_> = serde_json::from_str(root.field("data")?.get()).ok()?;
    if data.0.is_empty() || data.0.len() > 1000 {
        return None;
    }
    let mut modes = HashMap::new();
    for row in current {
        if modes.insert(row.mode.as_deref(), row.battles).is_some() {
            return None;
        }
    }
    let mut output = Vec::with_capacity(data.0.len());
    for (stamp, rows) in data.0 {
        let seconds = stamp
            .parse::<i64>()
            .ok()
            .filter(|n| (1_472_688_000..=latest).contains(n))?;
        if !stamp.bytes().all(|digit| digit.is_ascii_digit()) {
            return None;
        }
        let rows: Fields<'_> = serde_json::from_str(rows.get()).ok()?;
        let mut totals: Vec<_> = MODES
            .into_iter()
            .map(|mode| Stats {
                mode: Some(mode.to_owned()),
                battles: 0,
                wins: 0,
                damage: Some(0),
                frags: Some(0),
                xp: Some(0),
                planes: Some(0),
            })
            .collect();
        let mut ships = Vec::new();
        for (id, raw_ship) in rows.0 {
            if !id.bytes().all(|digit| digit.is_ascii_digit())
                || !id.parse::<u32>().is_ok_and(|id| id > 0)
            {
                continue;
            }
            let ship: Value = serde_json::from_str(raw_ship.get()).ok()?;
            for (index, mode) in MODES.into_iter().enumerate() {
                let row = &ship[mode];
                let count = |key: &str| row[key].as_i64().filter(|&n| n >= 0);
                let (Some(battles), Some(wins)) = (count("battles_count"), count("wins")) else {
                    continue;
                };
                if battles == 0 || wins > battles {
                    continue;
                }
                let stats = Stats {
                    mode: Some(mode.to_owned()),
                    battles,
                    wins,
                    damage: count("damage_dealt"),
                    frags: count("frags"),
                    xp: count("original_exp"),
                    planes: count("planes_killed"),
                };
                let sum = &mut totals[index];
                sum.battles = sum.battles.checked_add(battles)?;
                sum.wins = sum.wins.checked_add(wins)?;
                let add = |total: Option<i64>, value: Option<i64>| match total.zip(value) {
                    Some((total, value)) => Some(Some(total.checked_add(value)?)),
                    None => Some(None),
                };
                sum.damage = add(sum.damage, stats.damage)?;
                sum.frags = add(sum.frags, stats.frags)?;
                sum.xp = add(sum.xp, stats.xp)?;
                sum.planes = add(sum.planes, stats.planes)?;
                ships.push(Ship {
                    ship_id: Some(id.clone()),
                    stats,
                });
            }
        }
        if ships.is_empty()
            || totals.iter().any(|row| {
                modes
                    .get(&row.mode.as_deref())
                    .is_some_and(|&battles| row.battles > battles)
            })
        {
            return None;
        }
        output.push(Imported {
            seconds,
            totals: Totals {
                modes: totals,
                ships,
            },
        });
    }
    Some(output)
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Request {
    Choose {
        candidates: Vec<Candidate>,
        account: String,
        latest: i64,
        earliest: i64,
        current: Totals,
    },
    List {
        candidates: Vec<Candidate>,
        account: String,
        latest: i64,
    },
    Delta {
        current: Totals,
        previous: Totals,
    },
    Import {
        modes: Vec<Stats>,
        payload: String,
        latest: i64,
    },
    Range {
        days: i32,
        today: i32,
        cutoff_day: i32,
        now: i64,
        date_only: bool,
    },
    Encode {
        id: String,
        hidden: bool,
        totals: Totals,
    },
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Reply<T> {
    result: T,
}

#[no_mangle]
pub unsafe extern "C" fn water_player_snapshots_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(
        input,
        length,
        output,
        capacity,
        |bytes| match serde_json::from_slice(bytes).ok()? {
            Request::Choose {
                candidates,
                account,
                latest,
                earliest,
                current,
            } => serde_json::to_vec(&Reply {
                result: choose(candidates, &account, latest, earliest, &current),
            })
            .ok(),
            Request::List {
                candidates,
                account,
                latest,
            } => serde_json::to_vec(&Reply {
                result: list(candidates, &account, latest),
            })
            .ok(),
            Request::Delta { current, previous } => serde_json::to_vec(&Reply {
                result: difference(&current, &previous),
            })
            .ok(),
            Request::Import {
                modes,
                payload,
                latest,
            } => serde_json::to_vec(&Reply {
                result: imported_floor(&modes, &payload, latest),
            })
            .ok(),
            Request::Range {
                days,
                today,
                cutoff_day,
                now,
                date_only,
            } => serde_json::to_vec(&Reply {
                result: range(days, today, cutoff_day, now, date_only),
            })
            .ok(),
            Request::Encode { id, hidden, totals } => serde_json::to_vec(&Reply {
                result: encode(&id, hidden, totals),
            })
            .ok(),
        },
    )
}
