//! Collect and aggregate encounter identities. .NET supplies invariant case normalization.
use crate::online_recent::recent_reply;
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Appearance {
    server: i32,
    label: String,
    id: Option<String>,
    ticks: Option<i64>,
    battle_index: i32,
    has_clan: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Summary<'a> {
    source: usize,
    id: Option<&'a str>,
    times: Vec<usize>,
}

pub(super) fn summarize(items: &[Appearance]) -> Option<Vec<Summary<'_>>> {
    let mut known = HashMap::new();
    for a in items {
        if let Some(id) = a.id.as_deref() {
            known
                .entry((a.server, a.label.as_str()))
                .and_modify(|prior| {
                    if *prior != Some(id) {
                        *prior = None;
                    }
                })
                .or_insert(Some(id));
        }
    }
    struct Group<'a> {
        result: Summary<'a>,
        seen: HashSet<(Option<i64>, i32)>,
    }
    // Use a vector to retain original group discovery order for equal sort keys.
    let mut groups = Vec::<Group>::new();
    let mut indexes = HashMap::new();
    for (i, a) in items.iter().enumerate() {
        let id =
            a.id.as_deref()
                .or_else(|| known.get(&(a.server, a.label.as_str())).copied().flatten());
        let key = (
            a.server,
            id,
            if id.is_none() { a.label.as_str() } else { "" },
        );
        let group = *indexes.entry(key).or_insert_with(|| {
            let index = groups.len();
            groups.push(Group {
                result: Summary {
                    source: i,
                    id,
                    times: Vec::new(),
                },
                seen: HashSet::new(),
            });
            index
        });
        let group = &mut groups[group];
        let chosen = &items[group.result.source];
        if (a.ticks, a.has_clan) > (chosen.ticks, chosen.has_clan) {
            group.result.source = i;
        }
        if group
            .seen
            .insert((a.ticks, if a.ticks.is_none() { a.battle_index } else { 0 }))
        {
            group.result.times.push(i);
        }
    }
    Some(groups.into_iter().map(|group| group.result).collect())
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Participant {
    name: String,
    name_key: String,
    account_id: Option<String>,
    clan_tag: Option<String>,
    clan_key: Option<String>,
    clan_id: Option<String>,
    server: i32,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Battle {
    time: Option<i64>,
    server: i32,
    participants: Vec<Participant>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Encounter<'a> {
    name: &'a str,
    clan_tag: Option<&'a str>,
    server: i32,
    id: Option<&'a str>,
    times: Vec<Option<i64>>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Report<'a> {
    players: Vec<Encounter<'a>>,
    clans: Vec<Encounter<'a>>,
}

fn collect(
    battles: &[Battle],
) -> Option<(
    Vec<Appearance>,
    Vec<Appearance>,
    Vec<(&Participant, Option<&str>)>,
    Vec<&str>,
)> {
    let (mut players, mut clans) = (Vec::new(), Vec::new());
    let (mut names, mut tags) = (Vec::new(), Vec::new());
    for (index, battle) in battles.iter().enumerate() {
        for player in &battle.participants {
            if player.name.trim().is_empty()
                || player.name.starts_with(':')
                || matches!(player.name.as_str(), "—" | "-")
            {
                continue;
            }
            let server = if player.server == 0 {
                battle.server
            } else {
                player.server
            };
            let tag = player
                .clan_tag
                .as_deref()
                .map(str::trim)
                .filter(|tag| !tag.is_empty());
            players.push(Appearance {
                server,
                ticks: battle.time,
                battle_index: i32::try_from(index).ok()?,
                id: player.account_id.clone(),
                label: player.name_key.clone(),
                has_clan: tag.is_some(),
            });
            names.push((player, player.clan_tag.as_deref()));
            if let (Some(tag), Some(key)) = (tag, &player.clan_key) {
                clans.push(Appearance {
                    server,
                    ticks: battle.time,
                    battle_index: i32::try_from(index).ok()?,
                    id: player.clan_id.clone(),
                    label: key.clone(),
                    has_clan: false,
                });
                tags.push(tag);
            }
        }
    }
    Some((players, clans, names, tags))
}

fn details<'a>(
    appearances: &'a [Appearance],
    labels: impl Fn(usize) -> (&'a str, Option<&'a str>),
) -> Option<Vec<Encounter<'a>>> {
    Some(
        summarize(appearances)?
            .into_iter()
            .map(|row| {
                let (name, clan_tag) = labels(row.source);
                Encounter {
                    name,
                    clan_tag,
                    server: appearances[row.source].server,
                    id: row.id,
                    times: row
                        .times
                        .into_iter()
                        .map(|index| appearances[index].ticks)
                        .collect(),
                }
            })
            .collect(),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_encounter_report_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let battles: Vec<Battle> = serde_json::from_slice(bytes).ok()?;
        let (players, clans, names, tags) = collect(&battles)?;
        serde_json::to_vec(&Report {
            players: details(&players, |index| (&names[index].0.name, names[index].1))?,
            clans: details(&clans, |index| (tags[index], None))?,
        })
        .ok()
    })
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Identity {
    name: String,
    server: i32,
    id: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Record {
    #[serde(flatten)]
    identity: Identity,
    times: Vec<Option<i64>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Tracking {
    records: Vec<Record>,
    current: Vec<Identity>,
    cutoff: Option<i64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct TrackingView {
    counts: Vec<usize>,
    matched: Vec<Option<usize>>,
}

fn tracking_view(input: Tracking) -> TrackingView {
    let counts = input
        .records
        .iter()
        .map(|record| match input.cutoff {
            None => record.times.len(),
            Some(cutoff) => record
                .times
                .iter()
                .filter(|time| time.is_some_and(|v| v >= cutoff))
                .count(),
        })
        .collect();

    let mut same_id = HashMap::<_, Vec<_>>::new();
    let mut same_name = HashMap::<_, Vec<_>>::new();
    for (i, record) in input.records.iter().enumerate() {
        if let Some(id) = &record.identity.id {
            same_id.entry(id).or_default().push(i);
        }
        same_name.entry(&record.identity.name).or_default().push(i);
    }
    let matched = input
        .current
        .iter()
        .map(|player| {
            let ids = player
                .id
                .as_ref()
                .and_then(|id| same_id.get(id))
                .into_iter()
                .flatten();
            let names = same_name
                .get(&player.name)
                .into_iter()
                .flatten()
                .filter(|&&i| player.id.is_none() || input.records[i].identity.id.is_none());
            let mut candidates = ids.chain(names).copied().filter(|&i| {
                let server = input.records[i].identity.server;
                server == 0 || server == player.server
            });
            let first = candidates.next()?;
            candidates.next().is_none().then_some(first)
        })
        .collect();
    TrackingView { counts, matched }
}

#[no_mangle]
pub unsafe extern "C" fn water_encounter_tracking_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let request = serde_json::from_slice(bytes).ok()?;
        serde_json::to_vec(&tracking_view(request)).ok()
    })
}
