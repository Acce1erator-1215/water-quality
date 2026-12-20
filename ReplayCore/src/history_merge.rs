//! Merge source rows for the same battle. The caller normalizes the identity.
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
    if rows.len() > 16000 || rows.iter().any(|r| r.present & !ALL_FIELDS != 0) {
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
        let mut replay_indexes = HashMap::with_capacity(self.replays.len());
        for (i, &key) in self.replays.iter().enumerate() {
            replay_indexes.entry(key).or_insert((i, false));
        }
        let matched = self
            .entries
            .iter()
            .map(|key| {
                let (index, matched) = replay_indexes.get_mut(key)?;
                *matched = true;
                Some(*index)
            })
            .collect();
        let mut unmatched: Vec<_> = replay_indexes
            .into_values()
            .filter_map(|(i, matched)| (!matched).then_some(i))
            .collect();
        unmatched.sort_unstable();
        Some(Links { matched, unmatched })
    }
}
