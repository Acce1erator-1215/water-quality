//! Aggregate normalized encounter identities. .NET owns display names and sorting.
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
    if items.len() > 16000 {
        return None;
    }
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
