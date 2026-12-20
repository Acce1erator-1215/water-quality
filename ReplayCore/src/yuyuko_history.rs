//! Yuyuko intervals and the evidence required to attach base experience.
use crate::online_recent::recent_reply;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::{HashMap, HashSet};

const MODES: [(&str, &str); 3] = [
    ("pvp_solo", "PVP_SOLO"),
    ("pvp_div2", "PVP_DIV2"),
    ("pvp_div3", "PVP_DIV3"),
];

#[derive(Clone, PartialEq, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Counters {
    mode: String,
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    xp: Option<i64>,
    planes: Option<i64>,
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    ship_id: String,
    stats: Counters,
    premium_xp: Option<i64>,
    max_base_xp: Option<i64>,
}

impl Ship {
    fn new(ship_id: String, stats: Counters) -> Self {
        Self {
            ship_id,
            stats,
            premium_xp: None,
            max_base_xp: None,
        }
    }

    fn key(&self) -> (&str, &str) {
        (&self.ship_id, &self.stats.mode)
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Period {
    start: i64,
    ships: Vec<Ship>,
    verified_scores: Option<Vec<Ship>>,
    inferred_scores: Option<Vec<Ship>>,
}

fn number(value: &Value) -> Option<i64> {
    value.as_i64().filter(|&n| n >= 0)
}

fn identity(value: &Value) -> Option<String> {
    value
        .as_str()
        .map(str::to_owned)
        .or_else(|| number(value).map(|n| n.to_string()))
}

fn read(modes: &Value, mode: &str, key: &str) -> Option<(Counters, Option<i64>)> {
    let stats = &modes[key]["battleInfo"];
    let counts = &stats["battleInfo"];
    let battles = number(&counts["battle"]).filter(|n| (1..=100_000).contains(n))?;
    let wins = number(&counts["wins"]).filter(|&n| n <= battles)?;
    let damage = number(&counts["damageDealt"]).filter(|&n| n <= battles * 10_000_000)?;
    let frags = number(&stats["fragsInfo"]["frags"]).filter(|&n| n <= battles * 100)?;
    let planes = number(&counts["planesKilled"]).filter(|&n| n <= battles * 10_000)?;
    let xp = number(&counts["basicXp"]).filter(|&n| n > 0 && n <= battles * 100_000);
    Some((
        Counters {
            mode: mode.to_owned(),
            battles,
            wins,
            damage: Some(damage),
            frags: Some(frags),
            xp,
            planes: Some(planes),
        },
        number(&counts["xp"]),
    ))
}

fn sum(mode: &str, ships: &[&Ship]) -> Option<Counters> {
    let mut stats = Counters {
        mode: mode.to_owned(),
        battles: 0,
        wins: 0,
        damage: Some(0),
        frags: Some(0),
        xp: None,
        planes: Some(0),
    };
    for ship in ships {
        let row = &ship.stats;
        stats.battles = stats.battles.checked_add(row.battles)?;
        stats.wins = stats.wins.checked_add(row.wins)?;
        stats.damage = Some(stats.damage?.checked_add(row.damage.unwrap_or(0))?);
        stats.frags = Some(stats.frags?.checked_add(row.frags.unwrap_or(0))?);
        stats.planes = Some(stats.planes?.checked_add(row.planes.unwrap_or(0))?);
    }
    Some(stats)
}

fn same_sample(left: &Counters, right: &Counters) -> bool {
    left.mode == right.mode
        && left.battles == right.battles
        && left.wins == right.wins
        && left.damage == right.damage
        && left.frags == right.frags
        && left.planes == right.planes
}

fn parse(data: &Value, region: &str, account: &str) -> Vec<Period> {
    if identity(&data["userInfo"]["accountId"]).as_deref() != Some(account)
        || data["userInfo"]["server"].as_str() != Some(region)
    {
        return Vec::new();
    }

    let records: Vec<_> = if let Some(rows) = data["recentInfo"].as_array() {
        rows.iter()
            .map(|record| {
                (
                    &record["recordTime"],
                    &record["battleTypeInfoList"],
                    &record["shipInfoBattleList"],
                )
            })
            .collect()
    } else {
        vec![(
            &data["recordTime"],
            &data["battleTypeInfo"],
            &data["shipInfoBattleList"],
        )]
    };
    let mut seen = HashSet::new();
    let mut result = Vec::new();
    for (stamp, totals, ships) in records {
        let (Some(start), Some((total, _)), Some(ships)) = (
            number(stamp).filter(|&n| n > 0 && n <= 253_402_300_799_999),
            read(totals, "pvp", "PVP"),
            ships.as_array(),
        ) else {
            continue;
        };
        if !seen.insert(start) {
            continue;
        }
        let mut rows = Vec::new();
        let mut keys = HashSet::new();
        let mut duplicate = false;
        for ship in ships {
            let Some(id) = identity(&ship["shipInfo"]["shipId"]).and_then(|id| {
                id.parse::<u32>()
                    .ok()
                    .filter(|&value| value > 0 && id.bytes().all(|digit| digit.is_ascii_digit()))
            }) else {
                continue;
            };
            for (mode, key) in MODES {
                if let Some((stats, premium_xp)) = read(&ship["typeInfo"], mode, key) {
                    duplicate |= !keys.insert((id, mode));
                    rows.push(Ship {
                        premium_xp,
                        ..Ship::new(id.to_string(), stats)
                    });
                }
            }
        }
        if rows.is_empty()
            || duplicate
            || !sum("pvp", &rows.iter().collect::<Vec<_>>())
                .is_some_and(|sum| same_sample(&sum, &total))
        {
            continue;
        }
        result.push(Period {
            start,
            ships: rows,
            verified_scores: None,
            inferred_scores: None,
        });
    }
    result.sort_by_key(|row| row.start);
    result
}

fn infer(game: &Ship, career: &Ship) -> Option<i64> {
    let paid = game.premium_xp?;
    let total = career.stats.xp?;
    let premium = career.premium_xp?;
    let max = career.max_base_xp?;
    if game.stats.battles != 1
        || game.stats.xp.is_some()
        || game.key() != career.key()
        || !(1..=100_000).contains(&paid)
        || !(1..=1_000_000).contains(&career.stats.battles)
        || !(1..=100_000_000_000).contains(&total)
        || premium < total
        || premium < paid
        || premium > 2 * total
        || !(1..=100_000).contains(&max)
    {
        return None;
    }
    let mut result = None;
    let others = career.stats.battles - 1;
    // A premium XP value proves base XP only if all permitted bonus rates yield the same result.
    for rate in [100, 150, 165] {
        let raw = paid * 100 / rate;
        if raw <= 0 || raw > max || (raw * rate + 99) / 100 != paid {
            continue;
        }
        let (left, rest) = (total - raw, premium - paid);
        if left < 0
            || left > others * max
            || rest < left
            || rest * 100 > 165 * left + 99 * others
            || raw < max && left < max
        {
            continue;
        }
        if result.is_some_and(|previous| previous != raw) {
            return None;
        }
        result = Some(raw);
    }
    result
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct TimedShips {
    start: i64,
    day: i32,
    ships: Vec<Ship>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Snapshot {
    id: String,
    from: i64,
    to: i64,
    has_time: bool,
    ships: Vec<Ship>,
}

fn select(
    mut periods: Vec<TimedShips>,
    first: i32,
    now: i64,
    account: Option<&str>,
    career: &[Ship],
    snapshot: Option<&Snapshot>,
) -> Option<Period> {
    periods.retain(|row| row.start <= now && row.day >= first);
    periods.sort_by_key(|row| std::cmp::Reverse(row.start));
    let start = periods.last()?.start;
    let snapshot = snapshot.filter(|row| {
        row.has_time && row.to == now && row.from < now && Some(row.id.as_str()) == account
    });
    let mut delta = HashMap::new();
    if let Some(snapshot) = snapshot {
        for ship in &snapshot.ships {
            delta.entry(ship.key()).or_insert(ship);
        }
    }
    let lookup: HashMap<_, _> = career.iter().map(|ship| (ship.key(), ship)).collect();
    let mut keys = HashMap::new();
    let mut groups: Vec<Vec<&Ship>> = Vec::new();
    for ship in periods.iter().flat_map(|period| &period.ships) {
        let index = *keys.entry(ship.key()).or_insert_with(|| {
            groups.push(Vec::new());
            groups.len() - 1
        });
        groups[index].push(ship);
    }
    let (mut ships, mut verified, mut inferred) = (Vec::new(), Vec::new(), Vec::new());
    for group in groups {
        let key = group[0].key();
        let mut total = sum(key.1, &group)?;
        let career = lookup.get(&key).copied();
        let mut skip = 0;
        if let Some(exact) = career.filter(|ship| {
            ship.stats.xp.is_some_and(|xp| xp > 0) && same_sample(&ship.stats, &total)
        }) {
            total = exact.stats.clone();
        } else if group.iter().all(|row| row.stats.xp.is_some()) {
            total.xp = Some(
                group
                    .iter()
                    .try_fold(0_i64, |sum, row| sum.checked_add(row.stats.xp?))?,
            );
        } else if let Some(saved) = delta.get(&key).copied().filter(|ship| {
            ship.stats.xp.is_some_and(|xp| xp > 0)
                && ship.stats.battles <= total.battles
                && snapshot
                    .is_some_and(|row| row.from >= start || ship.stats.battles == total.battles)
        }) {
            let mut count = 0_i64;
            let mut length = 0;
            for ship in &group {
                length += 1;
                count = count.checked_add(ship.stats.battles)?;
                if count >= saved.stats.battles {
                    break;
                }
            }
            if same_sample(&sum(key.1, &group[..length])?, &saved.stats) {
                if count == total.battles {
                    total = saved.stats.clone();
                } else {
                    verified.push(saved.clone());
                    skip = length;
                }
            }
        }
        if let Some(career) =
            career.filter(|ship| total.xp.is_none() && ship.stats.battles >= total.battles)
        {
            for &row in group.iter().skip(skip) {
                if row.stats.xp.is_some() {
                    verified.push(row.clone());
                } else if let Some(estimate) = infer(row, career) {
                    let mut row = row.clone();
                    row.stats.xp = Some(estimate);
                    inferred.push(row);
                }
            }
        }
        ships.push(Ship::new(key.0.to_owned(), total));
    }
    Some(Period {
        start,
        ships,
        verified_scores: Some(verified),
        inferred_scores: Some(inferred),
    })
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Request {
    Parse {
        data: Value,
        region: String,
        account: String,
    },
    Response {
        payload: String,
        region: String,
        account: String,
    },
    Select {
        periods: Vec<TimedShips>,
        first: i32,
        now: i64,
        account: Option<String>,
        career: Vec<Ship>,
        snapshot: Option<Snapshot>,
    },
    Infer {
        game: Ship,
        career: Option<Ship>,
    },
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Selected {
    period: Option<Period>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Inferred {
    xp: Option<i64>,
}

#[no_mangle]
pub unsafe extern "C" fn water_yuyuko_history_v1(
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
            Request::Parse {
                data,
                region,
                account,
            } => serde_json::to_vec(&parse(&data, &region, &account)).ok(),
            Request::Response {
                payload,
                region,
                account,
            } => {
                let response: Value = serde_json::from_str(&payload).ok()?;
                let code = &response["code"];
                let success = code
                    .as_f64()
                    .is_some_and(|value| value.round_ties_even() == 200.0)
                    || code
                        .as_str()
                        .and_then(|value| value.trim().parse::<i32>().ok())
                        == Some(200);
                let periods = if success {
                    parse(&response["data"], &region, &account)
                } else {
                    Vec::new()
                };
                serde_json::to_vec(&periods).ok()
            }
            Request::Select {
                periods,
                first,
                now,
                account,
                career,
                snapshot,
            } => serde_json::to_vec(&Selected {
                period: select(
                    periods,
                    first,
                    now,
                    account.as_deref(),
                    &career,
                    snapshot.as_ref(),
                ),
            })
            .ok(),
            Request::Infer { game, career } => serde_json::to_vec(&Inferred {
                xp: career.as_ref().and_then(|career| infer(&game, career)),
            })
            .ok(),
        },
    )
}
