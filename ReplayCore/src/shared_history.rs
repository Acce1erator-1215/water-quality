//! Validate the numeric shared-history rows after the host matches the snapshot identity.
use crate::account_projection::{Mode, MODES};
use serde::Serialize;
use std::collections::HashSet;

#[derive(Serialize)]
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
