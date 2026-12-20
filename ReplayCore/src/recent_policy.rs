//! Decisions about combining public history and locally saved snapshots.
use serde::Deserialize;
use std::collections::HashMap;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Battles {
    mode: String,
    battles: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct SupplementShip {
    ship: String,
    mode: String,
    battles: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct SupplementReplay {
    ship: String,
    mode: Option<String>,
    at: Option<i64>,
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Request {
    CanAppend {
        modes: Vec<Battles>,
        ships: Vec<Battles>,
    },
    KeepsEarlier {
        complete: Vec<Battles>,
        earlier: Vec<Battles>,
        later: Vec<Battles>,
    },
    PreferOnline {
        snapshot_battles: i64,
        online: Vec<i64>,
        partial: bool,
        duration_ticks: i64,
        complete_days: i32,
        online_from: i32,
        snapshot_from: i32,
    },
    PreferCloud {
        cloud_from: i64,
        cloud_battles: i64,
        local_from: Option<i64>,
        local_battles: i64,
    },
    AcceptSupplement {
        remote: Vec<Battles>,
        earlier: Vec<Battles>,
        existing: Vec<Battles>,
        has_tail: bool,
        snapshot_count: i64,
        start: i64,
        ships: Vec<SupplementShip>,
        replays: Vec<SupplementReplay>,
    },
}

impl Request {
    fn decide(&self) -> Option<bool> {
        match self {
            Self::CanAppend { modes, ships } => {
                let divisions: Vec<_> = modes
                    .iter()
                    .filter(|row| row.mode != "pvp" && row.battles > 0)
                    .collect();
                if divisions.is_empty() {
                    return Some(false);
                }
                let count = divisions
                    .iter()
                    .try_fold(0_i64, |total, row| total.checked_add(row.battles))?;
                if count != modes.iter().find(|row| row.mode == "pvp")?.battles {
                    return Some(false);
                }
                let mut ship_counts: HashMap<&str, i64> = HashMap::new();
                for ship in ships {
                    let total = ship_counts.entry(ship.mode.as_str()).or_default();
                    *total = total.checked_add(ship.battles)?;
                }
                Some(divisions.iter().all(|row| {
                    ship_counts.get(row.mode.as_str()).copied().unwrap_or(0) == row.battles
                }))
            }
            Self::KeepsEarlier {
                complete,
                earlier,
                later,
            } => {
                let battles = |rows: &[Battles], mode: &str| {
                    rows.iter()
                        .find(|row| row.mode == mode)
                        .map_or(0, |row| row.battles)
                };
                Some(
                    earlier.iter().any(|row| row.battles > 0)
                        && complete.iter().all(|row| {
                            battles(earlier, &row.mode).wrapping_add(battles(later, &row.mode))
                                >= row.battles
                        }),
                )
            }
            Self::PreferOnline {
                snapshot_battles,
                online,
                partial,
                duration_ticks,
                complete_days,
                online_from,
                snapshot_from,
            } => {
                const TICKS_PER_DAY: i64 = 864_000_000_000;
                let online_battles = online.iter().copied().try_fold(0_i64, i64::checked_add)?;
                if (*snapshot_battles > 0 && *snapshot_battles >= online_battles) || !partial {
                    return Some(false);
                }
                let covered = i64::from(*complete_days).checked_mul(TICKS_PER_DAY)?;
                Some(
                    (online_battles > 0 && *snapshot_battles == 0)
                        || covered > *duration_ticks
                        || (online_battles > *snapshot_battles && online_from < snapshot_from),
                )
            }
            Self::PreferCloud {
                cloud_from,
                cloud_battles,
                local_from,
                local_battles,
            } => Some(
                local_from
                    .is_none_or(|local| *cloud_from < local && cloud_battles >= local_battles),
            ),
            Self::AcceptSupplement {
                remote,
                earlier,
                existing,
                has_tail,
                snapshot_count,
                start,
                ships,
                replays,
            } => {
                let earlier_count = earlier
                    .iter()
                    .try_fold(0_i64, |total, row| total.checked_add(row.battles))?;
                let existing_count = existing
                    .iter()
                    .try_fold(0_i64, |total, row| total.checked_add(row.battles))?
                    .checked_add(if *has_tail { *snapshot_count } else { 0 })?;
                let mut by_mode = HashMap::<&str, i64>::new();
                let mut by_ship = HashMap::<(&str, &str), i64>::new();
                let mut combined = earlier_count;
                for row in ships {
                    combined = combined.checked_add(row.battles)?;
                    let total = by_mode.entry(&row.mode).or_default();
                    *total = total.checked_add(row.battles)?;
                    let maximum = by_ship.entry((&row.ship, &row.mode)).or_insert(row.battles);
                    *maximum = (*maximum).max(row.battles);
                }
                if combined < existing_count
                    || combined <= *snapshot_count
                    || combined < replays.len() as i64
                {
                    return Some(false);
                }
                for row in remote {
                    let before = earlier
                        .iter()
                        .find(|other| other.mode == row.mode)
                        .map_or(0, |row| row.battles);
                    if row.battles
                        > before
                            .checked_add(by_mode.get(row.mode.as_str()).copied().unwrap_or(0))?
                    {
                        return Some(false);
                    }
                }
                let mut samples = HashMap::<(&str, &str), i64>::new();
                for sample in replays
                    .iter()
                    .filter(|row| row.at.is_some_and(|at| at >= *start))
                {
                    let Some(mode) = sample.mode.as_deref() else {
                        return Some(false);
                    };
                    let key = (sample.ship.as_str(), mode);
                    let count = samples.entry(key).or_default();
                    *count += 1;
                    if by_ship.get(&key).copied().unwrap_or(0) < *count {
                        return Some(false);
                    }
                }
                Some(true)
            }
        }
    }
}

#[no_mangle]
unsafe extern "C" fn water_recent_policy_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    crate::online_recent::recent_reply(input, length, output, capacity, |data| {
        let request: Request = serde_json::from_slice(data).ok()?;
        serde_json::to_vec(&Decision {
            allow: request.decide()?,
        })
        .ok()
    })
}

#[derive(serde::Serialize)]
#[serde(rename_all = "PascalCase")]
struct Decision {
    allow: bool,
}
