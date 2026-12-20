//! Validate and compare a shared-history response against the current public counters.
use crate::account_projection::{Mode, MODES};
use crate::{
    counter_delta::{compare_with_xp, Row},
    online_recent::recent_reply,
};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    ship_id: String,
    stats: Mode,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Projection {
    modes: [Mode; 4],
    ships: Vec<Ship>,
}

fn counters(mode: &'static str, row: &[i64; 8]) -> Mode {
    Mode {
        mode,
        battles: row[2],
        wins: row[3],
        damage: Some(row[4]),
        frags: Some(row[5]),
        xp: Some(row[6]),
        planes: Some(row[7]),
    }
}

pub(super) fn project(rows: Vec<[i64; 8]>) -> Option<Projection> {
    if rows.is_empty() || rows.len() > 20000 {
        return None;
    }

    let mut headers = [None; 4];
    let mut sums = [[0_i64; 8]; 4];
    let mut ships = Vec::with_capacity(rows.len());
    let mut seen = HashSet::with_capacity(rows.len());
    for row in rows {
        let ship = u32::try_from(row[0]).ok()?;
        let mode = usize::try_from(row[1]).ok()?;
        let name = *MODES.get(mode)?;
        if !(1..=10_000_000).contains(&row[2])
            || row[3] > row[2]
            || row.iter().any(|&n| !(0..=100_000_000_000_000).contains(&n))
            || !seen.insert((ship, mode))
        {
            return None;
        }
        let stats = counters(name, &row);
        if ship == 0 {
            headers[mode] = Some(stats);
        } else {
            for i in 2..8 {
                sums[mode][i] = sums[mode][i].checked_add(row[i])?;
            }
            ships.push(Ship {
                ship_id: ship.to_string(),
                stats,
            });
        }
    }
    headers[0]?;
    let mut modes = std::array::from_fn(|i| counters(MODES[i], &sums[i]));
    for i in 0..4 {
        if let Some(header) = headers[i] {
            // Old snapshots can disagree on frags. Keep the account header value.
            if (Mode {
                frags: header.frags,
                ..modes[i]
            }) != header
            {
                return None;
            }
            modes[i] = header;
        } else if modes[i].battles != 0 {
            return None;
        }
    }
    Some(Projection { modes, ships })
}

#[derive(Deserialize)]
struct Snapshot {
    region: String,
    id: String,
    captured: i64,
    rows: Vec<[i64; 8]>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Request {
    payload: String,
    region: String,
    id: String,
    hidden: bool,
    observed: i64,
    days: i32,
    modes: Vec<Mode>,
    ships: Vec<Ship>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct ShipDelta {
    index: usize,
    stats: Mode,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Delta {
    modes: Vec<Mode>,
    ships: Vec<ShipDelta>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Report {
    baseline: i64,
    delta: Option<Delta>,
}

fn pack(modes: &[Mode], ships: &[Ship]) -> Option<Vec<Row>> {
    modes
        .iter()
        .map(|&mode| Row::from_mode(0, mode))
        .chain(ships.iter().map(|ship| {
            let id = ship.ship_id.parse::<u32>().ok()?;
            if id == 0 || ship.ship_id != id.to_string() {
                return None;
            }
            Row::from_mode(id, ship.stats)
        }))
        .collect()
}

fn build_recent(input: Request) -> Option<Report> {
    const TICKS_PER_SECOND: i64 = 10_000_000;
    let Snapshot {
        region,
        id,
        captured,
        rows,
    } = serde_json::from_str(&input.payload).ok()?;
    if input.hidden || input.region != region || input.id != id || !(0..=30).contains(&input.days) {
        return None;
    }
    let observed_seconds = input.observed.div_euclid(TICKS_PER_SECOND);
    let days = if input.days == 0 { 30 } else { input.days };
    if captured < observed_seconds.checked_sub(i64::from(days) * 86_400)?
        || captured > observed_seconds.checked_add(120)?
        || !(-62_135_596_800..=253_402_300_799).contains(&captured)
    {
        return None;
    }
    let before = project(rows)?;
    if captured.checked_mul(TICKS_PER_SECOND)? >= input.observed {
        return Some(Report {
            baseline: captured,
            delta: None,
        });
    }
    let mut previous = pack(&before.modes, &before.ships)?;
    let mut current = pack(&input.modes, &input.ships)?;
    let mut delta = vec![Row::default(); current.len()];
    if !compare_with_xp(&mut current, &mut previous, &mut delta)? {
        return None;
    }
    let (modes, ships) = delta.split_at(input.modes.len());
    let modes = modes.iter().filter_map(|row| row.stats()).collect();
    let ships = ships
        .iter()
        .enumerate()
        .filter_map(|(index, row)| {
            Some(ShipDelta {
                index,
                stats: row.stats()?,
            })
        })
        .collect();
    Some(Report {
        baseline: captured,
        delta: Some(Delta { modes, ships }),
    })
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Reply {
    report: Option<Report>,
}

#[no_mangle]
pub unsafe extern "C" fn water_shared_recent_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let request = serde_json::from_slice(bytes).ok()?;
        serde_json::to_vec(&Reply {
            report: build_recent(request),
        })
        .ok()
    })
}
