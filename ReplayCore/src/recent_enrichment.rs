//! Fill optional public history counters only when the paired data proves their coverage.
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Counters {
    mode: String,
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    planes: Option<i64>,
    xp: Option<i64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Period {
    from: i32,
    to: i32,
    battles: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    id: String,
    stats: Counters,
    periods: Option<Vec<Period>>,
}

impl Ship {
    fn key(&self) -> (&str, &str) {
        (&self.stats.mode, &self.id)
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Card {
    id: String,
    from: i32,
    until: i32,
    battles: i64,
    wins: i64,
    avg_damage: i64,
    frags: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Key {
    mode: String,
    id: String,
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Request {
    Monthly {
        ships: Vec<Ship>,
        cards: Vec<Card>,
    },
    Snapshot {
        ships: Vec<Ship>,
        saved: Vec<Ship>,
        excluded: Vec<Key>,
        first_day: i32,
    },
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Patch {
    index: usize,
    frags: Option<i64>,
    planes: Option<i64>,
    xp: Option<i64>,
}

fn within_damage(observed: i64, expected: i64, battles: i64) -> bool {
    battles >= 0 && observed.abs_diff(expected) <= battles as u64
}

fn monthly(ships: &[Ship], cards: &[Card]) -> Vec<Patch> {
    let mut by_ship: HashMap<&str, Vec<&Card>> = HashMap::new();
    for card in cards {
        by_ship.entry(&card.id).or_default().push(card);
    }
    ships
        .iter()
        .enumerate()
        .filter_map(|(index, ship)| {
            let row = &ship.stats;
            let damage = row.damage?;
            let periods = ship.periods.as_ref()?;
            if row.frags.is_some() {
                return None;
            }
            let mut candidates = by_ship.get(ship.id.as_str())?.iter().filter(|card| {
                card.battles == row.battles
                    && card.wins == row.wins
                    && card
                        .avg_damage
                        .checked_mul(row.battles)
                        .is_some_and(|expected| within_damage(damage, expected, row.battles))
                    && periods
                        .iter()
                        .filter(|period| period.battles > 0)
                        .all(|period| period.from + 1 >= card.from && period.to + 1 < card.until)
            });
            let card = candidates.next()?;
            candidates.next().is_none().then_some(Patch {
                index,
                frags: Some(card.frags),
                planes: row.planes,
                xp: row.xp,
            })
        })
        .collect()
}

fn snapshot(
    ships: &[Ship],
    saved: &[Ship],
    excluded: &[Key],
    first_day: i32,
) -> Option<Vec<Patch>> {
    let mut paired = HashMap::with_capacity(saved.len());
    for ship in saved {
        if paired.insert(ship.key(), &ship.stats).is_some() {
            return None;
        }
    }
    let excluded: HashSet<_> = excluded
        .iter()
        .map(|key| (key.mode.as_str(), key.id.as_str()))
        .collect();
    Some(
        ships
            .iter()
            .enumerate()
            .filter_map(|(index, ship)| {
                let row = &ship.stats;
                let key = ship.key();
                if excluded.contains(&key) {
                    return None;
                }
                let prior = paired.get(&key)?;
                let periods = ship.periods.as_ref()?;
                if row.battles != prior.battles
                    || row.wins != prior.wins
                    || !within_damage(row.damage?, prior.damage?, row.battles)
                    || row.frags.is_some() && row.frags != prior.frags
                    || !periods
                        .iter()
                        .any(|period| period.battles > 0 && period.to >= first_day)
                {
                    return None;
                }
                Some(Patch {
                    index,
                    frags: row.frags.or(prior.frags),
                    planes: row.planes.or(prior.planes),
                    xp: row.xp.or(prior.xp),
                })
            })
            .collect(),
    )
}

#[no_mangle]
unsafe extern "C" fn water_recent_enrichment_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    crate::online_recent::recent_reply(input, length, output, capacity, |data| {
        let request: Request = serde_json::from_slice(data).ok()?;
        let patches = match request {
            Request::Monthly { ships, cards } => monthly(&ships, &cards),
            Request::Snapshot {
                ships,
                saved,
                excluded,
                first_day,
            } => snapshot(&ships, &saved, &excluded, first_day)?,
        };
        serde_json::to_vec(&patches).ok()
    })
}
