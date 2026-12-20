//! Ratings and team summaries from one snapshot of the public scoreboard.
use crate::{
    contribution,
    rating::{self, Rating, Reference, ShipResult},
};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Player {
    pub(super) account: String,
    pub(super) team: i32,
    pub(super) class: String,
    pub(super) masked: bool,
    pub(super) experience: Option<i32>,
    pub(super) damage: Option<i32>,
    pub(super) frags: Option<i32>,
    pub(super) spotting: Option<i32>,
    pub(super) potential: Option<i64>,
    pub(super) max_health: Option<i32>,
    pub(super) interactions: Option<Vec<Interaction>>,
    pub(super) objective_points: Option<f64>,
    pub(super) anti_air_points: Option<f64>,
    pub(super) reference: Option<Reference>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Interaction {
    pub(super) target: String,
    pub(super) damage: i64,
    pub(super) spotting: i64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Request {
    owner_team: i32,
    winner: Option<i32>,
    rate: bool,
    players: Vec<Player>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Report {
    allies: Team,
    enemies: Team,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Team {
    rows: Vec<Row>,
    rating: Mean,
    median_rating: Option<f64>,
    experience: Mean,
    damage: Mean,
    total_damage: Option<i64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Row {
    index: usize,
    rating: Option<Rating>,
    contribution: Option<f64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Mean {
    value: Option<f64>,
    count: usize,
    total: usize,
}

fn mean(values: impl Iterator<Item = f64>, total: usize) -> Mean {
    let (sum, count) = values.fold((0.0, 0), |(sum, count), value| (sum + value, count + 1));
    Mean {
        value: (count != 0).then(|| sum / count as f64),
        count,
        total,
    }
}

impl Request {
    pub(super) fn build(&self) -> Option<Report> {
        let mut accounts = HashSet::new();
        if !(0..=1).contains(&self.owner_team)
            || self.players.len() > 128
            || self.players.iter().any(|p| !accounts.insert(&p.account))
        {
            return None;
        }
        Some(Report {
            allies: self.team(self.owner_team)?,
            enemies: self.team(1 - self.owner_team)?,
        })
    }

    fn team(&self, team: i32) -> Option<Team> {
        let mut rows = Vec::new();
        let mut ratings = Vec::new();
        let mut visible = 0;
        let mut damage = Vec::new();
        let mut experience = Vec::new();
        for (index, player) in self
            .players
            .iter()
            .enumerate()
            .filter(|(_, p)| p.team == team)
        {
            let (mut pr, mut mc) = (None, None);
            if !player.masked {
                visible += 1;
                damage.extend(player.damage);
                experience.extend(player.experience);
                if self.rate {
                    if let Some(winner) = self.winner {
                        pr = rating::calculate(
                            &[ShipResult {
                                battles: 1,
                                wins: i64::from(winner == self.owner_team),
                                damage: player.damage.map(f64::from),
                                frags: player.frags.map(f64::from),
                                reference: player.reference,
                            }],
                            None,
                        );
                        if let Some(value) = &mut pr {
                            value.value = value.value.trunc();
                            ratings.push(value.value);
                        }
                    }
                    mc = contribution::calculate(player, &self.players);
                    if mc.is_some_and(|value| !value.is_finite()) {
                        return None;
                    }
                }
            }
            rows.push(Row {
                index,
                rating: pr,
                contribution: mc,
            });
        }
        let rating = mean(ratings.iter().copied(), visible);
        ratings.sort_by(f64::total_cmp);
        let n = ratings.len();
        let median_rating = (n != 0).then(|| (ratings[(n - 1) / 2] + ratings[n / 2]) / 2.0);
        let total_damage = (visible != 0 && damage.len() == visible)
            .then(|| damage.iter().map(|&v| i64::from(v)).sum());
        Some(Team {
            rows,
            rating,
            median_rating,
            experience: mean(experience.into_iter().map(f64::from), visible),
            damage: mean(damage.into_iter().map(f64::from), visible),
            total_damage,
        })
    }
}
