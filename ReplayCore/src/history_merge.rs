//! Merge source rows for the same battle. The caller normalizes the identity.
use crate::{
    history_view::{day_number, timestamp},
    online_recent::recent_reply,
};
use serde::{Deserialize, Serialize};
use std::collections::HashMap;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Source {
    key: usize,
    replay_only: bool,
    imported: bool,
    present: u16,
}

// Each field has its own source. Returning row indexes retains the original values
// and keeps timestamps, counters and source paths on the managed side.
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Battle {
    first: usize,
    sources: [Option<usize>; 8],
}

const INFERRED_WIN: usize = 0;
const MATCH_GROUP: usize = 7;
const ALL_FIELDS: u16 = 0xff;

pub(super) fn merge(rows: &[Source]) -> Option<Vec<Battle>> {
    if rows.iter().any(|r| r.present & !ALL_FIELDS != 0) {
        return None;
    }

    let mut by_key = HashMap::with_capacity(rows.len());
    let mut groups: Vec<Battle> = Vec::new();
    for (i, row) in rows.iter().enumerate() {
        let group = *by_key.entry(row.key).or_insert_with(|| {
            let index = groups.len();
            groups.push(Battle {
                first: i,
                sources: [None; 8],
            });
            index
        });
        let battle = &mut groups[group];
        let first = &rows[battle.first];
        if (row.replay_only, row.imported) < (first.replay_only, first.imported) {
            battle.first = i;
        }
        for (field, source) in battle.sources.iter_mut().enumerate() {
            if row.present & (1 << field) != 0 && source.is_none() {
                *source = Some(i);
            }
        }
    }

    for battle in &mut groups {
        for (field, source) in battle.sources.iter_mut().enumerate() {
            // These two fields are always taken from the first usable source.
            if field != INFERRED_WIN
                && field != MATCH_GROUP
                && rows[battle.first].present & (1 << field) != 0
            {
                *source = Some(battle.first);
            }
        }
    }
    Some(groups)
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct LinksRequest {
    entries: Vec<usize>,
    replays: Vec<usize>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Links {
    matched: Vec<Option<usize>>,
    unmatched: Vec<usize>,
}

impl LinksRequest {
    pub(super) fn link(&self) -> Option<Links> {
        if self.entries.len() > 16000 || self.replays.len() > 16000 {
            return None;
        }
        Some(links(
            self.entries.iter().copied(),
            self.replays.iter().copied(),
        ))
    }
}

fn links<T: Eq + std::hash::Hash>(
    entries: impl Iterator<Item = T>,
    replays: impl Iterator<Item = T>,
) -> Links {
    let mut replay_indexes = HashMap::new();
    for (i, key) in replays.enumerate() {
        replay_indexes.entry(key).or_insert((i, false));
    }
    let matched = entries
        .map(|key| {
            let (index, matched) = replay_indexes.get_mut(&key)?;
            *matched = true;
            Some(*index)
        })
        .collect();
    let mut unmatched: Vec<_> = replay_indexes
        .into_values()
        .filter_map(|(i, matched)| (!matched).then_some(i))
        .collect();
    unmatched.sort_unstable();
    Links { matched, unmatched }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct LinkRow {
    stamp: String,
    owner: String,
}

impl LinkRow {
    fn key(&self) -> (Option<i64>, &str, &str) {
        let parsed = timestamp(self.stamp.as_bytes());
        (
            parsed,
            if parsed.is_none() { &self.stamp } else { "" },
            &self.owner,
        )
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct CatalogLinks {
    entries: Vec<LinkRow>,
    replays: Vec<LinkRow>,
}

#[no_mangle]
pub unsafe extern "C" fn water_catalog_history_links_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let rows: CatalogLinks = serde_json::from_slice(bytes).ok()?;
        serde_json::to_vec(&links(
            rows.entries.iter().map(LinkRow::key),
            rows.replays.iter().map(LinkRow::key),
        ))
        .ok()
    })
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct HistoryRow {
    stamp: String,
    owner: String,
    region: String,
    path: String,
    id: i64,
    replay_only: bool,
    imported: bool,
    present: u16,
}

fn consolidate(entries: Vec<HistoryRow>) -> Option<Vec<Battle>> {
    let mut groups = HashMap::with_capacity(entries.len());
    let mut dates = Vec::with_capacity(entries.len());
    let mut rows = Vec::with_capacity(entries.len());
    for entry in &entries {
        let stamp = timestamp(entry.stamp.as_bytes());
        let day = day_number(entry.stamp.split([' ', 'T']).next()?.as_bytes());
        dates.push((day, stamp));
        let unidentified = if stamp.is_none() || entry.owner.is_empty() {
            (entry.path.as_str(), entry.id)
        } else {
            ("", 0)
        };
        let key = (
            stamp,
            entry.owner.as_str(),
            entry.region.as_str(),
            unidentified,
        );
        let next = groups.len();
        let key = *groups.entry(key).or_insert(next);
        rows.push(Source {
            key,
            replay_only: entry.replay_only,
            imported: entry.imported,
            present: entry.present,
        });
    }
    let mut reports = merge(&rows)?;
    reports.sort_by(|a, b| {
        dates[b.first].cmp(&dates[a.first]).then_with(|| {
            entries[b.first]
                .stamp
                .encode_utf16()
                .cmp(entries[a.first].stamp.encode_utf16())
        })
    });
    Some(reports)
}

#[no_mangle]
pub unsafe extern "C" fn water_consolidate_history_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let rows = serde_json::from_slice(bytes).ok()?;
        serde_json::to_vec(&consolidate(rows)?).ok()
    })
}
