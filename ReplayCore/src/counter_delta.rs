//! Numerical portions of recent counter comparison. The host selects snapshots and fills BXP.
use std::{collections::HashMap, panic::catch_unwind, slice};

const MAX_ROWS: usize = 16_384;
const METRICS: u32 = 0b1111;
const PRESENT: u32 = 0b1_0000;
const AGGREGATE: u32 = 0;
const RANDOM: u32 = 0;

// Layout must match NativeCounterDelta.Row on the Windows x64 ABI.
#[derive(Clone, Copy, Default)]
#[repr(C)]
struct Row {
    battles: i64,
    wins: i64,
    damage: i64,
    frags: i64,
    xp: i64,
    planes: i64,
    ship: u32,
    mode: u32,
    flags: u32,
    reserved: u32,
}

fn difference(now: Row, then: Option<Row>, was_absent: bool) -> Option<Option<Row>> {
    let Some(then) = then else {
        return Some(was_absent.then_some(now));
    };
    let battles = now.battles.checked_sub(then.battles)?;
    let wins = now.wins.checked_sub(then.wins)?;
    if battles < 0 || wins < 0 || wins > battles {
        return Some(None);
    }
    if then.battles == 0 {
        return Some(Some(now));
    }
    let mut row = Row {
        battles,
        wins,
        ship: now.ship,
        mode: now.mode,
        ..Row::default()
    };
    for (index, (current, old, dest)) in [
        (now.damage, then.damage, &mut row.damage),
        (now.frags, then.frags, &mut row.frags),
        (now.xp, then.xp, &mut row.xp),
        (now.planes, then.planes, &mut row.planes),
    ]
    .into_iter()
    .enumerate()
    {
        let bit = 1 << index;
        if now.flags & then.flags & bit != 0 && current >= old {
            *dest = current.checked_sub(old)?;
            row.flags |= bit;
        }
    }
    Some(Some(row))
}

// None requests fallback, Some(false) is a valid result with no overall delta.
fn compare(current: &[Row], previous: &[Row], output: &mut [Row]) -> Option<bool> {
    let mut old = HashMap::with_capacity(previous.len());
    let mut old_ship_battles = [0_i64; 4];
    for &row in previous {
        if row.mode >= 4 || row.flags & !METRICS != 0 {
            return None;
        }
        if old.insert((row.ship, row.mode), row).is_some() {
            return None;
        }
        if row.ship != AGGREGATE {
            let sum = &mut old_ship_battles[row.mode as usize];
            *sum = sum.checked_add(row.battles)?;
        }
    }

    let mut total_index = None;
    let mut divided_battles = 0_i64;
    for (index, &row) in current.iter().enumerate() {
        if row.mode >= 4 || row.flags & !METRICS != 0 {
            return None;
        }
        output[index] = Row::default();
        if row.ship == AGGREGATE {
            if let Some(mut delta) =
                difference(row, old.get(&(AGGREGATE, row.mode)).copied(), false)?
            {
                if row.mode == RANDOM {
                    total_index.get_or_insert(index);
                } else {
                    divided_battles = divided_battles.checked_add(delta.battles)?;
                }
                delta.flags |= PRESENT;
                output[index] = delta;
            }
        }
    }
    let Some(total) = total_index else {
        return Some(false);
    };
    if divided_battles > output[total].battles {
        for (i, row) in output.iter_mut().enumerate() {
            if i != total {
                row.flags = 0;
            }
        }
    }

    let mut ship_battles = [0_i64; 4];
    for (index, &row) in current.iter().enumerate() {
        if row.ship == AGGREGATE {
            continue;
        }
        let was_absent = old
            .get(&(AGGREGATE, row.mode))
            .is_some_and(|prior| prior.battles == old_ship_battles[row.mode as usize]);
        if let Some(mut delta) =
            difference(row, old.get(&(row.ship, row.mode)).copied(), was_absent)?
        {
            if delta.battles > 0 {
                let sum = &mut ship_battles[row.mode as usize];
                *sum = sum.checked_add(delta.battles)?;
                delta.flags |= PRESENT;
                output[index] = delta;
            }
        }
    }

    let mut consistent = [false; 4];
    for row in output
        .iter()
        .filter(|row| row.ship == AGGREGATE && row.flags & PRESENT != 0)
    {
        if ship_battles[row.mode as usize] <= row.battles {
            consistent[row.mode as usize] = true;
        }
    }
    for row in output
        .iter_mut()
        .filter(|row| row.ship != AGGREGATE && row.flags & PRESENT != 0)
    {
        if !consistent[row.mode as usize] {
            row.flags = 0;
        }
    }
    Some(true)
}

#[no_mangle]
unsafe extern "C" fn water_counter_delta_v1(
    current: *const Row,
    current_count: usize,
    previous: *const Row,
    previous_count: usize,
    output: *mut Row,
) -> i32 {
    if current.is_null()
        || previous.is_null()
        || output.is_null()
        || current_count > MAX_ROWS
        || previous_count > MAX_ROWS
    {
        return -1;
    }
    // The caller holds three disjoint, pinned arrays for this synchronous call.
    catch_unwind(|| {
        compare(
            slice::from_raw_parts(current, current_count),
            slice::from_raw_parts(previous, previous_count),
            slice::from_raw_parts_mut(output, current_count),
        )
    })
    .ok()
    .flatten()
    .map_or(-1, i32::from)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn row(ship: u32, mode: u32, battles: i64, wins: i64) -> Row {
        Row {
            ship,
            mode,
            battles,
            wins,
            ..Row::default()
        }
    }

    #[test]
    fn incomplete_baseline_does_not_invent_ship_delta() {
        let current = [row(0, 0, 14, 9), row(501, 0, 12, 9)];
        let mut output = [Row::default(); 2];
        assert_eq!(
            compare(&current, &[row(0, 0, 10, 6)], &mut output),
            Some(true)
        );
        assert_eq!(output[0].battles, 4);
        assert_eq!(output[1].flags, 0);
    }

    #[test]
    fn preserves_totals_when_ship_or_division_counts_disagree() {
        let current = [row(0, 0, 3, 3), row(0, 1, 4, 3), row(501, 0, 4, 4)];
        let previous = [row(0, 0, 0, 0), row(0, 1, 0, 0)];
        let mut output = [Row::default(); 3];
        assert_eq!(compare(&current, &previous, &mut output), Some(true));
        assert_eq!(output[0].flags, PRESENT);
        assert_eq!(output[1].flags, 0);
        assert_eq!(output[2].flags, 0);
    }

    #[test]
    fn complete_baseline_allows_new_ship_but_not_extra_metric() {
        let current = [
            Row {
                damage: 4,
                flags: 1,
                ..row(0, 0, 4, 4)
            },
            row(502, 0, 2, 2),
        ];
        let previous = [
            Row {
                damage: 7,
                flags: 1,
                ..row(0, 0, 2, 2)
            },
            row(501, 0, 2, 2),
        ];
        let mut output = [Row::default(); 2];
        assert_eq!(compare(&current, &previous, &mut output), Some(true));
        assert_eq!(output[0].flags, PRESENT);
        assert_eq!(output[1].flags, PRESENT);
        assert_eq!(output[1].battles, 2);
    }
}
