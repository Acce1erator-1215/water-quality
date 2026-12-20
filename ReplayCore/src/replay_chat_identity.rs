//! Match chat speaker entities and compare platoon membership.
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Vehicle {
    id: Option<i32>,
    name: Option<String>,
    ship: Option<String>,
    relation: Option<i32>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Speaker {
    id: i32,
    name: String,
    ship: String,
    side: u8,
}

pub(super) fn speakers(rows: Vec<Vehicle>) -> Option<Vec<Speaker>> {
    if rows.len() > 128 {
        return None;
    }
    let mut seen = HashSet::new();
    Some(
        rows.into_iter()
            .filter_map(|row| {
                let id = row.id?;
                let name = row.name.filter(|name| !name.is_empty())?;
                if !seen.insert(id) {
                    return None;
                }
                Some(Speaker {
                    id,
                    name,
                    ship: row.ship.unwrap_or_default(),
                    side: match row.relation {
                        Some(0) => 1,
                        Some(1) => 2,
                        Some(2) => 3,
                        _ => 0,
                    },
                })
            })
            .collect(),
    )
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Division {
    account: String,
    name_key: i32,
    ship: String,
    players: Vec<Player>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Player {
    key: String,
    width: usize,
    account: Option<String>,
    name: Option<String>,
    name_key: Option<i32>,
    ship: Option<String>,
    team: Option<i32>,
    initial: Option<i64>,
    group: Option<i64>,
}

impl Player {
    fn group(&self) -> Option<i64> {
        self.initial
            .filter(|&n| n >= 0)
            .or(self.group.filter(|&n| n >= 0))
    }
}

impl Division {
    pub(super) fn members(self) -> Option<Vec<String>> {
        if self.players.len() > 128 {
            return None;
        }
        let Some(owner) = self
            .players
            .iter()
            .find(|player| player.key == self.account)
        else {
            return Some(Vec::new());
        };
        if !matches!(owner.width, 538 | 550)
            || owner.account.as_deref() != Some(self.account.as_str())
            || owner.name_key != Some(self.name_key)
            || owner.ship.as_deref() != Some(self.ship.as_str())
            || !matches!(owner.team, Some(0 | 1))
        {
            return Some(Vec::new());
        }
        let Some(group) = owner.group().filter(|&n| n > 0) else {
            return Some(Vec::new());
        };
        let mut seen = HashSet::new();
        let names: Vec<_> = self
            .players
            .iter()
            .filter(|player| {
                player.width == owner.width
                    && player.team == owner.team
                    && player.group() == Some(group)
            })
            .filter_map(|player| {
                let key = player.name_key?;
                if seen.insert(key) {
                    player.name.clone()
                } else {
                    None
                }
            })
            .collect();
        Some(if matches!(names.len(), 2 | 3) {
            names
        } else {
            Vec::new()
        })
    }
}
