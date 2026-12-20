//! Identify the only eligible legacy settings section. Values never enter this module.
use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Section {
    name: String,
    in_default_namespace: bool,
    overrides: Vec<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Selection {
    index: Option<usize>,
}

pub(super) fn select(sections: Vec<Section>) -> Option<Selection> {
    if sections.len() > 128 || sections.iter().any(|section| section.overrides.len() > 512) {
        return None;
    }
    let mut candidates = sections.iter().enumerate().filter(|(_, section)| {
        section.in_default_namespace
            && section.name.ends_with(".Properties.Settings")
            && section.overrides.iter().any(|setting| {
                matches!(
                    setting.as_str(),
                    "SettingsUpgradeDone" | "GamePath" | "RecordEncounters"
                )
            })
    });
    let first = candidates.next().map(|(index, _)| index);
    Some(Selection {
        index: if candidates.next().is_none() {
            first
        } else {
            None
        },
    })
}
