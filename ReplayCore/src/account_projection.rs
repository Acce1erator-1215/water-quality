//! Parse already-fetched Vortex counters. Requests and account identity stay with the host.
use serde::{Deserialize, Serialize};
use serde_json::Value;

pub(super) const MODES: [&str; 4] = ["pvp", "pvp_solo", "pvp_div2", "pvp_div3"];

#[derive(Serialize, Clone, Copy, PartialEq)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Mode {
    pub(super) mode: &'static str,
    pub(super) battles: i64,
    pub(super) wins: i64,
    pub(super) damage: Option<i64>,
    pub(super) frags: Option<i64>,
    pub(super) xp: Option<i64>,
    pub(super) planes: Option<i64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct IncomingMode {
    mode: String,
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    xp: Option<i64>,
    planes: Option<i64>,
}

impl<'de> Deserialize<'de> for Mode {
    fn deserialize<D: serde::Deserializer<'de>>(input: D) -> Result<Self, D::Error> {
        let row = IncomingMode::deserialize(input)?;
        let mode = MODES
            .into_iter()
            .find(|&mode| mode == row.mode)
            .ok_or_else(|| serde::de::Error::custom("unknown counter mode"))?;
        Ok(Self {
            mode,
            battles: row.battles,
            wins: row.wins,
            damage: row.damage,
            frags: row.frags,
            xp: row.xp,
            planes: row.planes,
        })
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Totals {
    hidden: bool,
    modes: Vec<Mode>,
    karma: Option<i64>,
}

fn counter(row: &Value, key: &str) -> Option<i64> {
    row[key].as_i64().filter(|&n| n >= 0)
}

pub(super) fn totals(account: Value) -> Option<Totals> {
    match &account["hidden_profile"] {
        Value::Bool(true) => {
            return Some(Totals {
                hidden: true,
                modes: Vec::new(),
                karma: None,
            })
        }
        Value::Bool(false) | Value::Null => (),
        Value::String(s) if s.trim().eq_ignore_ascii_case("false") => (),
        Value::Number(n) if n.as_f64() == Some(0.0) => (),
        value
            if value
                .as_str()
                .is_some_and(|s| s.trim().eq_ignore_ascii_case("true"))
                || value.is_number() =>
        {
            return Some(Totals {
                hidden: true,
                modes: Vec::new(),
                karma: None,
            });
        }
        _ => return None,
    }
    let stats = &account["statistics"];
    stats.as_object()?;
    let modes: Vec<_> = MODES
        .iter()
        .filter_map(|&mode| {
            let row = &stats[mode];
            let empty = row.as_object()?.is_empty();
            let battles = if empty {
                0
            } else {
                counter(row, "battles_count")?
            };
            let wins = if empty { 0 } else { counter(row, "wins")? };
            if wins > battles {
                return None;
            }
            Some(Mode {
                mode,
                battles,
                wins,
                damage: counter(row, "damage_dealt"),
                frags: counter(row, "frags"),
                xp: counter(row, "original_exp"),
                planes: counter(row, "planes_killed"),
            })
        })
        .collect();
    modes.iter().any(|m| m.mode == "pvp").then_some(Totals {
        hidden: false,
        modes,
        karma: counter(&stats["basic"], "karma"),
    })
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct RosterRequest {
    statistics: Value,
    ship: Value,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct RosterMode {
    pub(super) battles: f64,
    pub(super) wins: f64,
    pub(super) damage: f64,
    pub(super) xp: f64,
    pub(super) win_rate: f64,
    pub(super) mean_damage: f64,
    pub(super) mean_xp: f64,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Roster {
    karma: f64,
    pub(super) overall: RosterMode,
    pub(super) ship: RosterMode,
    pub(super) solo: RosterMode,
    pub(super) duo: RosterMode,
    pub(super) trio: RosterMode,
}

fn metric(row: &Value, key: &str) -> f64 {
    row[key].as_f64().unwrap_or(-1.0)
}

fn roster_mode(row: &Value) -> RosterMode {
    let battles = if row.as_object().is_some_and(|fields| fields.is_empty()) {
        0.0
    } else {
        metric(row, "battles_count")
    };
    let count = |key| {
        if battles == 0.0 {
            0.0
        } else {
            metric(row, key)
        }
    };
    let mean = |n| {
        if battles == 0.0 {
            0.0
        } else if battles > 0.0 && n >= 0.0 {
            n / battles
        } else {
            -1.0
        }
    };
    let wins = count("wins");
    let damage = count("damage_dealt");
    let xp = count("original_exp");
    RosterMode {
        battles,
        wins,
        damage,
        xp,
        win_rate: mean(wins),
        mean_damage: mean(damage),
        mean_xp: mean(xp),
    }
}

pub(super) fn roster(request: RosterRequest) -> Option<Roster> {
    project_roster(&request.statistics, &request.ship)
}

pub(super) fn project_roster(stats: &Value, ship: &Value) -> Option<Roster> {
    let reply = Roster {
        karma: metric(&stats["basic"], "karma"),
        overall: roster_mode(&stats["pvp"]),
        ship: roster_mode(ship),
        solo: roster_mode(&stats["pvp_solo"]),
        duo: roster_mode(&stats["pvp_div2"]),
        trio: roster_mode(&stats["pvp_div3"]),
    };
    [
        &reply.overall,
        &reply.ship,
        &reply.solo,
        &reply.duo,
        &reply.trio,
    ]
    .iter()
    .all(|row| row.win_rate.is_finite() && row.mean_damage.is_finite() && row.mean_xp.is_finite())
    .then_some(reply)
}
