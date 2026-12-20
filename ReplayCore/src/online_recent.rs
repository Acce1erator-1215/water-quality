//! Select and aggregate the already decoded public history buckets.
use serde::{Deserialize, Serialize};
use std::{
    collections::{HashMap, HashSet},
    ptr, slice,
};

const MAX_MESSAGE: usize = 64 * 1024 * 1024;
const LAST_DAY: i32 = 3_652_058;

#[derive(Clone, Copy, Deserialize, PartialEq, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Bucket {
    from: i32,
    to: i32,
    battles: i64,
    win_rate: Option<f64>,
    damage: Option<f64>,
}

impl Bucket {
    fn key(&self) -> (i32, i32) {
        (self.from, self.to)
    }

    fn valid(&self) -> bool {
        (0..=LAST_DAY).contains(&self.from) && (self.from..=LAST_DAY).contains(&self.to)
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct ShipRow {
    id: String,
    battles: i64,
    frags: Option<i64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Trend {
    id: String,
    daily: Vec<Bucket>,
    weekly: Vec<Bucket>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Mode {
    name: String,
    daily: Vec<Bucket>,
    weekly: Vec<Bucket>,
    daily_ships: Option<Vec<ShipRow>>,
    weekly_ships: Option<Vec<ShipRow>>,
    trends: Option<Vec<Trend>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Request {
    source: Vec<Mode>,
    start: i32,
    today: i32,
    before: Option<i32>,
    all_days: bool,
    include_weekly: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Counters {
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Ship<'a> {
    id: &'a str,
    stats: Counters,
    intervals: Vec<Bucket>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Division<'a> {
    name: &'a str,
    stats: Counters,
    intervals: Vec<Bucket>,
    ships: Vec<Ship<'a>>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Summary<'a> {
    from: i32,
    to: i32,
    partial: bool,
    complete_days: i32,
    divisions: Vec<Division<'a>>,
}

// Match the unchecked double-to-long conversion on the x64 Windows client.
fn long(value: f64) -> i64 {
    if (-9_223_372_036_854_775_808.0..9_223_372_036_854_775_808.0).contains(&value) {
        value as i64
    } else {
        i64::MIN
    }
}

pub(super) fn whole_count(battles: i64, rate: f64, uncertainty: f64) -> Option<i64> {
    let lower = long((battles as f64 * (rate - uncertainty).max(0.0) - 1e-8).ceil());
    let upper = long((battles as f64 * (rate + uncertainty) + 1e-8).floor());
    (lower == upper).then_some(lower)
}

fn aggregate(buckets: &[Bucket]) -> Option<Counters> {
    let played = || buckets.iter().filter(|bucket| bucket.battles > 0);
    let battles = played().try_fold(0_i64, |total, bucket| total.checked_add(bucket.battles))?;
    let win_values = played().map(|bucket| {
        bucket
            .win_rate
            .and_then(|rate| whole_count(bucket.battles, rate / 100.0, 0.0005))
    });
    let wins = if win_values.clone().all(|value| value.is_some()) {
        win_values.flatten().try_fold(0_i64, i64::checked_add)?
    } else {
        -1
    };
    let damage = if played().all(|bucket| bucket.damage.is_some()) {
        Some(played().try_fold(0_i64, |total, bucket| {
            total.checked_add(long(
                (bucket.battles as f64 * bucket.damage?).round_ties_even(),
            ))
        })?)
    } else {
        None
    };
    Some(Counters {
        battles,
        wins,
        damage,
        frags: None,
    })
}

fn chart_index(buckets: &[Bucket]) -> HashMap<(i32, i32), &Bucket> {
    let mut index = HashMap::with_capacity(buckets.len());
    for bucket in buckets {
        index.entry(bucket.key()).or_insert(bucket);
    }
    index
}

fn summary_index(rows: Option<&[ShipRow]>) -> HashMap<&str, &ShipRow> {
    let rows = rows.unwrap_or_default();
    let mut index = HashMap::with_capacity(rows.len());
    for row in rows {
        index.entry(row.id.as_str()).or_insert(row);
    }
    index
}

fn proven_frags(
    row: Option<&&ShipRow>,
    chart: &[Bucket],
    used: &HashSet<(i32, i32)>,
    battles: i64,
) -> Option<i64> {
    let row = row?;
    let frags = row.frags?;
    if row.battles != battles
        || chart
            .iter()
            .try_fold(0_i64, |count, row| count.checked_add(row.battles))?
            != battles
        || chart
            .iter()
            .any(|bucket| bucket.battles > 0 && !used.contains(&bucket.key()))
    {
        return None;
    }
    Some(frags)
}

fn coverage(intervals: &[Bucket]) -> Vec<(i32, i32)> {
    let mut ranges: Vec<_> = intervals.iter().map(Bucket::key).collect();
    ranges.sort_unstable();
    let mut union: Vec<(i32, i32)> = Vec::new();
    for (start, end) in ranges {
        match union.last_mut() {
            Some(last) if start <= last.1 + 1 => last.1 = last.1.max(end),
            _ => union.push((start, end)),
        }
    }
    union
}

fn intersection(left: &[(i32, i32)], right: &[(i32, i32)]) -> Vec<(i32, i32)> {
    let (mut i, mut j) = (0, 0);
    let mut shared = Vec::new();
    while let (Some(&a), Some(&b)) = (left.get(i), right.get(j)) {
        let start = a.0.max(b.0);
        let end = a.1.min(b.1);
        if start <= end {
            shared.push((start, end));
        }
        if a.1 <= b.1 {
            i += 1;
        } else {
            j += 1;
        }
    }
    shared
}

impl Request {
    fn select(&self) -> Result<Option<Summary<'_>>, ()> {
        let included = |bucket: &&Bucket| {
            bucket.from >= self.start
                && bucket.to <= self.today
                && self.before.is_none_or(|before| bucket.to < before)
        };
        let mut from = LAST_DAY;
        let mut to = 0;
        let mut divisions = Vec::new();
        let mut shared: Option<Vec<(i32, i32)>> = None;
        for mode in &self.source {
            let weekly: Vec<_> = if self.include_weekly {
                mode.weekly.iter().filter(included).copied().collect()
            } else {
                Vec::new()
            };
            let mut selected = weekly.clone();
            selected.extend(
                mode.daily
                    .iter()
                    .filter(included)
                    .filter(|bucket| {
                        !weekly
                            .iter()
                            .any(|week| week.from <= bucket.from && week.to >= bucket.to)
                    })
                    .copied(),
            );
            if selected.is_empty() {
                continue;
            }
            if selected.iter().any(|bucket| !bucket.valid()) {
                return Err(());
            }
            let range = coverage(&selected);
            from = from.min(range.first().ok_or(())?.0);
            to = to.max(range.last().ok_or(())?.1);
            shared = Some(match shared {
                Some(earlier) => intersection(&earlier, &range),
                None => range,
            });
            let stats = aggregate(&selected).ok_or(())?;
            let mut ships = Vec::new();
            let daily_ships = summary_index(mode.daily_ships.as_deref());
            let weekly_ships = summary_index(mode.weekly_ships.as_deref());
            for trend in mode.trends.as_deref().unwrap_or_default() {
                let days = chart_index(&trend.daily);
                let weeks = chart_index(&trend.weekly);
                let ship_buckets: Vec<_> = selected
                    .iter()
                    .filter_map(|interval| {
                        let index = if weekly.contains(interval) {
                            &weeks
                        } else {
                            &days
                        };
                        index.get(&interval.key()).map(|bucket| **bucket)
                    })
                    .collect();
                let mut totals = aggregate(&ship_buckets).ok_or(())?;
                if totals.battles <= 0 {
                    continue;
                }
                let used: HashSet<_> = ship_buckets.iter().map(Bucket::key).collect();
                totals.frags = proven_frags(
                    daily_ships.get(trend.id.as_str()),
                    &trend.daily,
                    &used,
                    totals.battles,
                )
                .or_else(|| {
                    proven_frags(
                        weekly_ships.get(trend.id.as_str()),
                        &trend.weekly,
                        &used,
                        totals.battles,
                    )
                });
                ships.push(Ship {
                    id: &trend.id,
                    stats: totals,
                    intervals: ship_buckets,
                });
            }
            let ship_battles = ships
                .iter()
                .try_fold(0_i64, |count, ship| count.checked_add(ship.stats.battles))
                .ok_or(())?;
            if ship_battles > stats.battles {
                ships.clear();
            }
            divisions.push(Division {
                name: &mode.name,
                stats,
                intervals: selected,
                ships,
            });
        }
        let Some(shared) = shared else {
            return Ok(None);
        };
        let complete_days = if divisions.len() == 3 {
            shared.into_iter().map(|(start, end)| end - start + 1).sum()
        } else {
            0
        };
        let start = if self.all_days { from } else { self.start };
        Ok(Some(Summary {
            from,
            to,
            partial: divisions.len() != 3 || self.today - start + 1 != complete_days,
            complete_days,
            divisions,
        }))
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Reply<'a> {
    summary: Option<Summary<'a>>,
}

/// The return length can exceed capacity; in that case the output is untouched.
/// The caller supplies disjoint valid buffers for the duration of this call.
#[no_mangle]
unsafe extern "C" fn water_online_recent_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |data| {
        let request: Request = serde_json::from_slice(data).ok()?;
        serde_json::to_vec(&Reply {
            summary: request.select().ok()?,
        })
        .ok()
    })
}

// The two recent-history calls accept larger messages than roster statistics.
pub(super) unsafe fn recent_reply(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
    project: impl FnOnce(&[u8]) -> Option<Vec<u8>> + std::panic::UnwindSafe,
) -> i32 {
    if input.is_null()
        || output.is_null()
        || length == 0
        || length > MAX_MESSAGE
        || capacity > MAX_MESSAGE
    {
        return -1;
    }
    std::panic::catch_unwind(|| {
        let bytes = project(slice::from_raw_parts(input, length))?;
        if bytes.len() > MAX_MESSAGE {
            return None;
        }
        if bytes.len() <= capacity {
            ptr::copy_nonoverlapping(bytes.as_ptr(), output, bytes.len());
        }
        i32::try_from(bytes.len()).ok()
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}
