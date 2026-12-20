//! Recent counter comparison and verified base experience coverage.
use crate::account_projection::{Mode, MODES};
use std::{collections::HashMap, panic::catch_unwind, slice};

const MAX_ROWS: usize = 16_384;
const METRICS: u32 = 0b1111;
pub(super) const PRESENT: u32 = 0b1_0000;
const AGGREGATE: u32 = 0;
const RANDOM: u32 = 0;

// Layout must match NativeCounterDelta.Row on the Windows x64 ABI.
#[derive(Clone, Copy, Default)]
#[repr(C)]
pub(super) struct Row {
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

impl Row {
    pub(super) fn from_mode(ship: u32, stats: Mode) -> Option<Self> {
        let mode = MODES.iter().position(|&mode| mode == stats.mode)? as u32;
        Some(Self::pack(
            ship,
            mode,
            stats.battles,
            stats.wins,
            [stats.damage, stats.frags, stats.xp, stats.planes],
        ))
    }

    pub(super) fn pack(
        ship: u32,
        mode: u32,
        battles: i64,
        wins: i64,
        metrics: [Option<i64>; 4],
    ) -> Self {
        let [damage, frags, xp, planes] = metrics;
        let flags = u32::from(damage.is_some())
            | (u32::from(frags.is_some()) << 1)
            | (u32::from(xp.is_some()) << 2)
            | (u32::from(planes.is_some()) << 3);
        Self {
            ship,
            mode,
            flags,
            battles,
            wins,
            damage: damage.unwrap_or(0),
            frags: frags.unwrap_or(0),
            xp: xp.unwrap_or(0),
            planes: planes.unwrap_or(0),
            reserved: 0,
        }
    }

    pub(super) fn values(self) -> Option<(i64, i64, [Option<i64>; 4])> {
        if self.flags & PRESENT == 0 {
            return None;
        }
        let metric = |bit, value| (self.flags & bit != 0).then_some(value);
        Some((
            self.battles,
            self.wins,
            [
                metric(1_u32, self.damage),
                metric(2, self.frags),
                metric(4, self.xp),
                metric(8, self.planes),
            ],
        ))
    }

    pub(super) fn stats(self) -> Option<Mode> {
        let (battles, wins, [damage, frags, xp, planes]) = self.values()?;
        Some(Mode {
            mode: *MODES.get(self.mode as usize)?,
            battles,
            wins,
            damage,
            frags,
            xp,
            planes,
        })
    }
}

fn fill_xp(rows: &mut [Row], present_only: bool) -> Option<()> {
    let active = |row: &Row| !present_only || row.flags & PRESENT != 0;
    if !rows
        .iter()
        .any(|row| active(row) && row.ship == AGGREGATE && row.flags & 4 == 0 && row.battles != 0)
    {
        return Some(());
    }
    let mut totals = [(0_i64, 0_i64, Some(0_i64)); 4];
    for row in rows
        .iter()
        .filter(|row| active(row) && row.ship != AGGREGATE)
    {
        let Some((battles, wins, xp)) = totals.get_mut(row.mode as usize) else {
            continue;
        };
        *battles = battles.checked_add(row.battles)?;
        *wins = wins.checked_add(row.wins)?;
        *xp = match *xp {
            Some(sum) if row.flags & 4 != 0 => Some(sum.checked_add(row.xp)?),
            _ => None,
        };
    }
    for row in rows
        .iter_mut()
        .filter(|row| active(row) && row.ship == AGGREGATE && row.flags & 4 == 0)
    {
        let Some(&(battles, wins, xp)) = totals.get(row.mode as usize) else {
            continue;
        };
        if let Some(xp) = xp.filter(|_| row.battles == battles && row.wins == wins) {
            row.xp = xp;
            row.flags |= 4;
        }
    }
    Some(())
}

pub(super) fn compare_with_xp(
    current: &mut [Row],
    previous: &mut [Row],
    output: &mut [Row],
) -> Option<bool> {
    compare_indexed(current, previous, output, MODES.len())
}

pub(super) fn compare_indexed(
    current: &mut [Row],
    previous: &mut [Row],
    output: &mut [Row],
    mode_count: usize,
) -> Option<bool> {
    fill_xp(current, false)?;
    fill_xp(previous, false)?;
    let found = compare(current, previous, output, mode_count)?;
    if found {
        fill_xp(output, true)?;
    }
    Some(found)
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
fn compare(
    current: &[Row],
    previous: &[Row],
    output: &mut [Row],
    mode_count: usize,
) -> Option<bool> {
    let mut old = HashMap::with_capacity(previous.len());
    let mut old_ship_battles = vec![0_i64; mode_count];
    for &row in previous {
        if row.mode as usize >= mode_count || row.flags & !METRICS != 0 {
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
        if row.mode as usize >= mode_count || row.flags & !METRICS != 0 {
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

    let mut ship_battles = vec![0_i64; mode_count];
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

    let mut consistent = vec![false; mode_count];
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
            MODES.len(),
        )
    })
    .ok()
    .flatten()
    .map_or(-1, i32::from)
}

#[no_mangle]
unsafe extern "C" fn water_counter_delta_v2(
    current: *mut Row,
    current_count: usize,
    previous: *mut Row,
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
    catch_unwind(|| {
        compare_with_xp(
            slice::from_raw_parts_mut(current, current_count),
            slice::from_raw_parts_mut(previous, previous_count),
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
            compare(&current, &[row(0, 0, 10, 6)], &mut output, MODES.len()),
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
        assert_eq!(
            compare(&current, &previous, &mut output, MODES.len()),
            Some(true)
        );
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
        assert_eq!(
            compare(&current, &previous, &mut output, MODES.len()),
            Some(true)
        );
        assert_eq!(output[0].flags, PRESENT);
        assert_eq!(output[1].flags, PRESENT);
        assert_eq!(output[1].battles, 2);
    }
}
