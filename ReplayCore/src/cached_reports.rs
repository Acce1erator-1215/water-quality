//! Apply already-loaded battle reports without opening replays or the database.
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Fields {
    outcome: u8,
    damage: Option<f64>,
    frags: Option<i32>,
    experience: Option<i32>,
    planes: Option<i32>,
    division: Option<i32>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Row {
    current: Fields,
    report: Option<Fields>,
    has_path: bool,
    has_revision: bool,
    revision_matches: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Applied {
    fields: Fields,
    needs_replay: bool,
}

fn known(outcome: u8) -> bool {
    (1..=3).contains(&outcome)
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub(super) struct StoredReport {
    outcome: String,
    damage: Option<i32>,
    frags: Option<i32>,
    experience: Option<i32>,
    planes: Option<i32>,
    division: Option<i32>,
}

pub(super) fn decode(rows: Vec<String>) -> Option<Vec<Option<StoredReport>>> {
    if rows.len() > 256 {
        return None;
    }
    Some(
        rows.iter()
            .map(|raw| {
                if raw.len() > 16384 {
                    return None;
                }
                // The original .NET JSON converter still handles legacy capitalization,
                // string counters and other representations outside the writer's schema.
                serde_json::from_str(raw).ok()
            })
            .collect(),
    )
}

pub(super) fn apply(rows: Vec<Row>) -> Option<Vec<Applied>> {
    if rows.len() > 512 {
        return None;
    }
    rows.into_iter()
        .map(|row| {
            let mut fields = row.current;
            if let Some(saved) = row.report {
                if known(saved.outcome) {
                    fields.outcome = saved.outcome;
                }
                fields.damage = saved.damage.or(fields.damage);
                fields.frags = saved.frags.or(fields.frags);
                fields.experience = saved.experience.or(fields.experience);
                fields.planes = saved.planes.or(fields.planes);
                fields.division = saved.division.or(fields.division);
            }
            if fields.outcome > 3 || fields.damage.is_some_and(|n| !n.is_finite()) {
                return None;
            }
            // A stale report is still usable for display. The replay should
            // be checked again if its current revision is available.
            let needs_replay = row.has_path
                && row.has_revision
                && !(row.report.is_some() && row.revision_matches && known(fields.outcome));
            Some(Applied {
                fields,
                needs_replay,
            })
        })
        .collect()
}
