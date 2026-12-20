//! Decide which logs to consult and how persisted counters fill history gaps.
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Request {
    rows: Vec<Row>,
    select_logs: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Row {
    key: usize,
    can_search: bool,
    outcome_known: bool,
    damage: Option<f64>,
    frags: Option<i32>,
    saved: Option<Confirmed>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Confirmed {
    outcome: u8,
    damage: Option<i64>,
    frags: Option<i32>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Reply {
    wanted: Vec<usize>,
    merged: Vec<Verdict>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Verdict {
    outcome: Option<u8>,
    damage: Option<f64>,
    frags: Option<i32>,
}

impl Request {
    pub(super) fn resolve(&self) -> Option<Reply> {
        if self.rows.len() > 16000
            || self.rows.iter().any(|row| {
                row.saved
                    .as_ref()
                    .is_some_and(|value| !(1..=3).contains(&value.outcome))
                    || row.damage.is_some_and(|value| !value.is_finite())
            })
        {
            return None;
        }

        let mut wanted = Vec::new();
        let mut selected = HashSet::new();
        let mut merged = Vec::with_capacity(self.rows.len());
        for (index, row) in self.rows.iter().enumerate() {
            if self.select_logs
                && row.can_search
                && ((!row.outcome_known && row.saved.is_none())
                    || row.damage.is_none()
                    || row.frags.is_none())
                && selected.insert(row.key)
            {
                wanted.push(index);
            }
            let saved = row.saved.as_ref();
            merged.push(Verdict {
                outcome: if row.outcome_known {
                    None
                } else {
                    saved.map(|result| result.outcome)
                },
                damage: row
                    .damage
                    .or_else(|| saved.and_then(|result| result.damage.map(|n| n as f64))),
                frags: row.frags.or_else(|| saved.and_then(|result| result.frags)),
            });
        }
        Some(Reply { wanted, merged })
    }
}
