//! Career summaries and opening roster projections. Transport and presentation stay in the host.
use crate::{
    account_projection::{project_roster, Mode, Roster, MODES},
    online_recent::recent_reply,
    rating, MAX_ACCOUNT_ID,
};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::{HashMap, HashSet};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    id: String,
    stats: Mode,
    #[serde(default)]
    class: String,
    #[serde(default)]
    tier: i32,
    reference: Option<rating::Reference>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct RatedMode {
    stats: Mode,
    rating: Option<rating::Rating>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Class {
    name: String,
    stats: Mode,
    has_ships: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Tier {
    tier: i32,
    battles: i64,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Career {
    overall: RatedMode,
    divisions: Vec<RatedMode>,
    classes: Vec<Class>,
    tiers: Vec<Tier>,
}

fn empty(mode: &'static str) -> Mode {
    Mode {
        mode,
        battles: 0,
        wins: 0,
        damage: Some(0),
        frags: Some(0),
        xp: Some(0),
        planes: Some(0),
    }
}

fn merge(sum: &mut Mode, row: Mode) -> Option<()> {
    let add = |left: Option<i64>, right: Option<i64>| match left.zip(right) {
        Some((left, right)) => Some(Some(left.checked_add(right)?)),
        None => Some(None),
    };
    sum.battles = sum.battles.checked_add(row.battles)?;
    sum.wins = sum.wins.checked_add(row.wins)?;
    sum.damage = add(sum.damage, row.damage)?;
    sum.frags = add(sum.frags, row.frags)?;
    sum.xp = add(sum.xp, row.xp)?;
    sum.planes = add(sum.planes, row.planes)?;
    Some(())
}

fn career(modes: Vec<Mode>, ships: Vec<Ship>) -> Option<Career> {
    let mut rated = HashMap::<_, Vec<_>>::new();
    let mut classes = [
        "Destroyer",
        "Cruiser",
        "Battleship",
        "AirCarrier",
        "Submarine",
    ]
    .into_iter()
    .map(|name| Class {
        name: name.to_owned(),
        stats: empty("pvp"),
        has_ships: false,
    })
    .collect::<Vec<_>>();
    let mut class_index: HashMap<_, _> = classes
        .iter()
        .enumerate()
        .map(|(i, row)| (row.name.clone(), i))
        .collect();
    let mut tiers = HashMap::<i32, i64>::new();
    let mut has_ships = false;
    for row in ships {
        let stats = row.stats;
        rated
            .entry(stats.mode)
            .or_default()
            .push(rating::ShipResult {
                battles: stats.battles,
                wins: stats.wins,
                damage: stats.damage.map(|n| n as f64),
                frags: stats.frags.map(|n| n as f64),
                reference: row.reference,
            });
        if stats.mode != "pvp" {
            continue;
        }
        has_ships = true;
        let i = *class_index.entry(row.class.clone()).or_insert_with(|| {
            classes.push(Class {
                name: row.class,
                stats: empty("pvp"),
                has_ships: false,
            });
            classes.len() - 1
        });
        classes[i].has_ships = true;
        merge(&mut classes[i].stats, stats)?;
        let tier = tiers.entry(row.tier).or_default();
        *tier = tier.checked_add(stats.battles)?;
    }
    let rate = |stats: Mode| RatedMode {
        stats,
        rating: rating::calculate(
            rated.get(stats.mode).map_or(&[], Vec::as_slice),
            Some(stats.battles),
        ),
    };
    let overall = rate(*modes.iter().find(|row| row.mode == "pvp")?);
    let divisions = modes
        .into_iter()
        .filter(|row| row.mode != "pvp" && row.battles > 0)
        .map(rate)
        .collect();
    let tiers = (1..=11)
        .chain(tiers.contains_key(&0).then_some(0))
        .filter(|_| has_ships)
        .map(|tier| Tier {
            tier,
            battles: tiers.get(&tier).copied().unwrap_or(0),
        })
        .collect();
    if !has_ships {
        classes.clear();
    }
    Some(Career {
        overall,
        divisions,
        classes,
        tiers,
    })
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Fleet {
    modes: Vec<Mode>,
    indexes: Vec<usize>,
}

fn fleet(mut modes: Vec<Mode>, ships: Vec<Ship>) -> Option<Fleet> {
    let mut seen = HashSet::new();
    let mut indexes = Vec::new();
    let mut totals: Vec<_> = MODES.into_iter().map(empty).collect();
    let fill = modes.iter().any(|row| row.xp.is_none() && row.battles != 0);
    for (i, row) in ships.into_iter().enumerate() {
        if !seen.insert((row.id, row.stats.mode)) {
            continue;
        }
        indexes.push(i);
        if fill {
            let pos = MODES.iter().position(|&mode| mode == row.stats.mode)?;
            merge(&mut totals[pos], row.stats)?;
        }
    }
    if fill {
        for row in &mut modes {
            if let Some(matching) = totals.iter().find(|other| {
                other.mode == row.mode && other.battles == row.battles && other.wins == row.wins
            }) {
                row.xp = row.xp.or(matching.xp);
            }
        }
    }
    Some(Fleet { modes, indexes })
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Weights {
    solo: f64,
    duo: f64,
    trio: f64,
    maximum: f64,
    at_battles: f64,
}

fn weighted(rates: [f64; 4], battles: [f64; 4], settings: Weights) -> f64 {
    if rates.iter().chain(&battles).any(|n| *n < 0.0) || settings.at_battles <= 0.0 {
        return -1.0;
    }
    let [solo, duo, trio] = [
        battles[0] * settings.solo,
        battles[1] * settings.duo,
        battles[2] * settings.trio,
    ];
    let sum = solo + duo + trio;
    if sum <= 0.0 {
        return -1.0;
    }
    let account = (rates[0] * solo + rates[1] * duo + rates[2] * trio) / sum;
    let ship = if battles[3] >= settings.at_battles {
        settings.maximum
    } else {
        settings.maximum * battles[3] / settings.at_battles
    } / 100.0;
    let value = account * (1.0 - ship) + rates[3] * ship;
    if value.is_finite() {
        value
    } else {
        -1.0
    }
}

fn scalar(value: &Value) -> Option<String> {
    match value {
        Value::String(s) => Some(s.clone()),
        Value::Number(n) => Some(n.to_string()),
        Value::Bool(b) => Some(if *b { "True" } else { "False" }.to_owned()),
        _ => None,
    }
}

fn id(value: &Value) -> Option<String> {
    let value = scalar(value)?;
    if !value.bytes().all(|byte| byte.is_ascii_digit()) {
        return None;
    }
    value
        .parse::<u64>()
        .ok()
        .filter(|n| (1..=MAX_ACCOUNT_ID).contains(n))
        .map(|id| id.to_string())
}

fn clan_color(value: &Value) -> Option<String> {
    if let Some(rgb) = value.as_array().filter(|rgb| rgb.len() == 3) {
        let byte = |i: usize| rgb[i].as_u64().and_then(|byte| u8::try_from(byte).ok());
        return Some(format!("#{:02X}{:02X}{:02X}", byte(0)?, byte(1)?, byte(2)?));
    }
    let value = scalar(value)?;
    if value.len() == 7
        && value.starts_with('#')
        && value[1..].bytes().all(|byte| byte.is_ascii_hexdigit())
    {
        return Some(value.to_ascii_uppercase());
    }
    value
        .trim()
        .parse::<u32>()
        .ok()
        .filter(|n| (1..=0xFF_FFFF).contains(n))
        .map(|n| format!("#{n:06X}"))
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct RosterRow {
    name: String,
    relation: String,
    ship: String,
    secondary: bool,
    lookup: bool,
    bot: bool,
}

fn is_player(name: &str) -> bool {
    // U+0085 is whitespace on Windows. U+001C..U+001F remain ordinary controls.
    !name.chars().all(char::is_whitespace) && !name.starts_with(':')
}

fn roster_plan(vehicles: &[Value]) -> Vec<RosterRow> {
    vehicles
        .iter()
        .filter(|row| row.is_object())
        .map(|row| {
            let name = scalar(&row["name"]).unwrap_or_default();
            let relation = scalar(&row["relation"]).unwrap_or_else(|| "2".to_owned());
            let ship = scalar(&row["shipId"]).unwrap_or_else(|| "-1".to_owned());
            let bot = row["id"]
                .as_i64()
                .or_else(|| row["id"].as_str()?.trim().parse().ok())
                .is_some_and(|n| n <= 30);
            let lookup = is_player(&name) && !bot;
            RosterRow {
                name,
                ship,
                secondary: relation == "2",
                relation,
                lookup,
                bot,
            }
        })
        .collect()
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Vortex {
    account: Value,
    clan: Value,
    ship: Value,
    ship_present: bool,
    account_id: String,
    ship_id: String,
    include_ship_stats: bool,
    weights: Weights,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct ProjectedRoster {
    hidden: bool,
    complete: bool,
    clan: Option<String>,
    clan_id: Option<String>,
    color: Option<String>,
    counters: Option<Roster>,
    weighted: f64,
}

fn vortex(input: Vortex) -> Option<ProjectedRoster> {
    let account = &input.account[&input.account_id];
    let clan = &input.clan["clan"];
    let tag = scalar(&clan["tag"]).filter(|tag| !tag.is_empty());
    let clan_id = if tag.is_some() {
        id(&input.clan["clan_id"]).or_else(|| {
            if clan["id"].is_null() {
                id(&clan["clan_id"])
            } else {
                id(&clan["id"])
            }
        })
    } else {
        None
    };
    let mut reply = ProjectedRoster {
        hidden: account["hidden_profile"].as_bool() == Some(true),
        complete: true,
        color: tag.as_ref().and_then(|_| clan_color(&clan["color"])),
        clan: tag,
        clan_id,
        counters: None,
        weighted: -1.0,
    };
    if reply.hidden {
        return Some(reply);
    }
    let ship = &input.ship[&input.account_id]["statistics"];
    let row = project_roster(&account["statistics"], &ship[&input.ship_id]["pvp"])?;
    let metrics = [&row.solo, &row.duo, &row.trio, &row.ship];
    reply.weighted = weighted(
        metrics.map(|row| row.win_rate),
        metrics.map(|row| row.battles),
        input.weights,
    );
    let base = &row.overall;
    reply.complete = (!input.include_ship_stats || !input.ship_present || ship.is_object())
        && (base.battles == 0.0
            || base.battles > 0.0
                && (0.0..=1.0).contains(&base.win_rate)
                && base.mean_damage.is_finite()
                && base.mean_damage >= 0.0);
    reply.counters = Some(row);
    Some(reply)
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct WgInput {
    account: Value,
    clan: Value,
    ship: Value,
    account_id: String,
    weights: Weights,
}

#[derive(Serialize, Clone, Copy)]
#[serde(rename_all = "PascalCase")]
struct WgMode {
    battles: f64,
    wins: f64,
    damage: f64,
    rate: f64,
    mean_damage: f64,
}

impl WgMode {
    const MISSING: Self = Self {
        battles: -1.0,
        wins: -1.0,
        damage: -1.0,
        rate: -1.0,
        mean_damage: -1.0,
    };
    const EMPTY: Self = Self {
        battles: 0.0,
        wins: 0.0,
        damage: 0.0,
        rate: 0.0,
        mean_damage: 0.0,
    };
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct WgOpening {
    hidden: bool,
    clan: Option<String>,
    clan_id: Option<String>,
    account: [WgMode; 4],
    ship: [WgMode; 4],
    weighted: f64,
}

fn wg_mode(row: &Value, with_ship_damage: bool) -> Option<WgMode> {
    let field = |key: &str| {
        row[key]
            .as_f64()
            .or_else(|| row[key].as_str()?.trim().parse::<f64>().ok())
            .filter(|n| n.is_finite())
    };
    let battles = field("battles")?;
    let wins = field("wins")?;
    let damage = if with_ship_damage {
        field("damage_dealt")?
    } else {
        field("damage_dealt").unwrap_or(-1.0)
    };
    let rate = if battles == 0.0 { 0.0 } else { wins / battles };
    let mean_damage = if with_ship_damage {
        if battles == 0.0 {
            0.0
        } else {
            damage / battles
        }
    } else if battles > 0.0 && field("damage_dealt").is_some() {
        damage / battles
    } else {
        -1.0
    };
    if !rate.is_finite() || !mean_damage.is_finite() {
        return None;
    }
    Some(WgMode {
        battles,
        wins,
        damage,
        rate,
        mean_damage,
    })
}

fn project_wg(input: WgInput) -> Option<WgOpening> {
    let account = &input.account["data"][&input.account_id];
    let clan = &input.clan["data"][&input.account_id];
    let privacy = &account["hidden_profile"];
    let hidden = privacy
        .as_bool()
        .or_else(|| privacy.as_i64().map(|n| n != 0))
        .or_else(|| {
            let value = privacy.as_str()?.trim();
            if value.eq_ignore_ascii_case("true") {
                Some(true)
            } else if value.eq_ignore_ascii_case("false") {
                Some(false)
            } else {
                None
            }
        })
        .unwrap_or(false);
    let tag = scalar(&clan["clan"]["tag"]).filter(|tag| !tag.is_empty());
    let mut reply = WgOpening {
        hidden,
        clan_id: tag.as_ref().and_then(|_| scalar(&clan["clan_id"])),
        clan: tag,
        account: [WgMode::MISSING; 4],
        ship: [WgMode::MISSING; 4],
        weighted: -1.0,
    };
    let stats = &account["statistics"];
    if !hidden && stats["pvp"].is_object() {
        for (i, mode) in MODES.into_iter().enumerate() {
            reply.account[i] = if stats[mode].as_object().is_some_and(|row| !row.is_empty()) {
                wg_mode(&stats[mode], false)?
            } else {
                WgMode {
                    damage: -1.0,
                    mean_damage: -1.0,
                    ..WgMode::EMPTY
                }
            };
        }
    }
    if input.ship["status"] == "ok" {
        match input.ship["data"][&input.account_id]
            .as_array()
            .map(Vec::as_slice)
        {
            Some([row]) if row["pvp"].is_object() => {
                for (i, mode) in MODES.into_iter().enumerate() {
                    reply.ship[i] = wg_mode(&row[mode], true)?;
                }
                let samples = [
                    reply.account[1],
                    reply.account[2],
                    reply.account[3],
                    reply.ship[0],
                ];
                reply.weighted = weighted(
                    samples.map(|row| row.rate),
                    samples.map(|row| row.battles),
                    input.weights,
                );
            }
            None | Some([]) if !hidden => {
                reply.ship[0] = WgMode::EMPTY;
                reply.weighted = reply.account[0].rate;
            }
            _ => (),
        }
    }
    Some(reply)
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Request {
    Career { modes: Vec<Mode>, ships: Vec<Ship> },
    Fleet { modes: Vec<Mode>, ships: Vec<Ship> },
    RosterPlan { vehicles: Vec<Value> },
    Vortex { input: Vortex },
    Wg { input: WgInput },
    DecodeFleet { payload: String, account: String },
}

#[no_mangle]
pub unsafe extern "C" fn water_player_statistics_v1(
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
            Request::Career { modes, ships } => serde_json::to_vec(&career(modes, ships)?).ok(),
            Request::Fleet { modes, ships } => serde_json::to_vec(&fleet(modes, ships)?).ok(),
            Request::RosterPlan { vehicles } => serde_json::to_vec(&roster_plan(&vehicles)).ok(),
            Request::Vortex { input } => serde_json::to_vec(&vortex(input)?).ok(),
            Request::Wg { input } => serde_json::to_vec(&project_wg(input)?).ok(),
            Request::DecodeFleet { payload, account } => {
                crate::fleet_projection::complete(&payload, &account)
            }
        },
    )
}
