//! Assign local replay samples to the provider's division and ship intervals.
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Period {
    from: i32,
    to: i32,
    battles: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Mode {
    name: String,
    battles: i64,
    periods: Vec<Period>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    mode: String,
    id: String,
    battles: i64,
    periods: Vec<Period>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Key {
    mode: String,
    id: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Replay {
    arena_id: i64,
    ship_id: String,
    mode: Option<String>,
    day: Option<i32>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Request {
    coverage_only: bool,
    modes: Vec<Mode>,
    ships: Vec<Ship>,
    known_ships: Vec<Key>,
    replays: Vec<Replay>,
}

#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Reply<'a> {
    outside: Vec<usize>,
    modes: Vec<Samples<'a>>,
    ships: Vec<Samples<'a>>,
    matched: Vec<usize>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Samples<'a> {
    name: &'a str,
    battles: i64,
    indexes: Vec<usize>,
}

fn within(day: i32, period: &Period) -> bool {
    period.from <= day && day <= period.to
}

fn select(samples: &[(usize, i32)], periods: &[Period]) -> Vec<(usize, i32)> {
    let mut selected = Vec::new();
    for period in periods.iter().filter(|period| period.battles > 0) {
        let mark = selected.len();
        for sample in samples.iter().filter(|sample| within(sample.1, period)) {
            selected.push(*sample);
            if (selected.len() - mark) as i64 > period.battles {
                selected.truncate(mark);
                break;
            }
        }
    }
    selected
}

// Keep the first insertion position even if a source later replaces the same key.
fn put<'a, T>(
    positions: &mut HashMap<&'a str, usize>,
    values: &mut Vec<T>,
    name: &'a str,
    value: T,
) {
    let position = positions.entry(name).or_insert(values.len());
    if *position == values.len() {
        values.push(value);
    } else {
        values[*position] = value;
    }
}

impl Request {
    fn project(&self) -> Option<Reply<'_>> {
        let mut reply = Reply::default();
        let mut seen = HashSet::new();
        if self.coverage_only {
            let mode_intervals: HashMap<_, _> = self
                .modes
                .iter()
                .map(|mode| (mode.name.as_str(), &mode.periods))
                .collect();
            for (index, replay) in self.replays.iter().enumerate() {
                if !seen.insert(replay.arena_id) {
                    continue;
                }
                let Some(day) = replay.day else {
                    continue;
                };
                let covered = if let Some(mode) = replay.mode.as_deref() {
                    mode_intervals
                        .get(mode)
                        .is_some_and(|rows| rows.iter().any(|interval| within(day, interval)))
                } else {
                    self.modes
                        .iter()
                        .any(|mode| mode.periods.iter().any(|interval| within(day, interval)))
                };
                if !covered {
                    reply.outside.push(index);
                }
            }
            return Some(reply);
        }

        let mut by_mode: HashMap<&str, Vec<_>> = HashMap::new();
        for (index, replay) in self.replays.iter().enumerate() {
            if let (Some(mode), Some(day)) = (replay.mode.as_deref(), replay.day) {
                if seen.insert(replay.arena_id) {
                    by_mode.entry(mode).or_default().push((index, day));
                }
            }
        }
        let mut mode_index = HashMap::new();
        let mut label_index = HashMap::new();
        let mut mode_samples = Vec::new();
        for mode in self.modes.iter().filter(|mode| mode.battles > 0) {
            let rows = by_mode
                .get(mode.name.as_str())
                .map(Vec::as_slice)
                .unwrap_or_default();
            let picked = select(rows, &mode.periods);
            if !picked.is_empty() {
                put(
                    &mut label_index,
                    &mut reply.modes,
                    &mode.name,
                    Samples {
                        name: &mode.name,
                        battles: mode.battles,
                        indexes: picked.iter().map(|row| row.0).collect(),
                    },
                );
            }
            put(&mut mode_index, &mut mode_samples, &mode.name, picked);
        }

        let mut ship_index = HashMap::new();
        let mut groups: Vec<Samples<'_>> = Vec::new();
        for ship in &self.ships {
            let position = *ship_index.entry(ship.id.as_str()).or_insert(groups.len());
            if position == groups.len() {
                groups.push(Samples {
                    name: &ship.id,
                    battles: 0,
                    indexes: Vec::new(),
                });
            }
            let group = &mut groups[position];
            group.battles = group.battles.checked_add(ship.battles)?;
            let samples = &mode_samples[*mode_index.get(ship.mode.as_str())?];
            let ship_samples = samples
                .iter()
                .filter(|(index, _)| self.replays[*index].ship_id == ship.id)
                .copied()
                .collect::<Vec<_>>();
            group.indexes.extend(
                select(&ship_samples, &ship.periods)
                    .into_iter()
                    .map(|sample| sample.0),
            );
        }
        for group in groups {
            if !group.indexes.is_empty() {
                reply.matched.extend_from_slice(&group.indexes);
                reply.ships.push(group);
            }
        }
        let known: HashSet<_> = self
            .known_ships
            .iter()
            .map(|key| (key.mode.as_str(), key.id.as_str()))
            .collect();
        for (index, _) in mode_samples.into_iter().flatten() {
            let replay = &self.replays[index];
            if !known.contains(&(replay.mode.as_deref()?, replay.ship_id.as_str())) {
                reply.matched.push(index);
            }
        }
        Some(reply)
    }
}

#[no_mangle]
unsafe extern "C" fn water_recent_replays_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    crate::online_recent::recent_reply(input, length, output, capacity, |data| {
        let request: Request = serde_json::from_slice(data).ok()?;
        serde_json::to_vec(&request.project()?).ok()
    })
}
