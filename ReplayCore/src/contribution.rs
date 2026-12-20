//! Match contribution for battle reports. Uses only the visible scoreboard.
use super::{battle_stats::Player, rating::normalize};

pub(super) fn calculate(player: &Player, players: &[Player]) -> Option<f64> {
    if !eligible_target(player) {
        return None;
    }

    let damage = f64::from(player.damage?);
    let kills = f64::from(player.frags?);
    let interactions = player.interactions.as_ref()?;
    let reference = player.reference.as_ref()?;
    if !positive(reference.damage) || !positive(reference.frags) {
        return None;
    }

    let spotting_baseline = match player.class.as_str() {
        "Destroyer" | "Submarine" | "AirCarrier" => 75_000.0,
        "Cruiser" | "Battleship" => 35_000.0,
        _ => return None,
    };

    let (team_damage, damage_count) = players
        .iter()
        .filter(|row| !row.masked && row.team == player.team)
        .filter_map(|row| row.damage)
        .fold((0_i64, 0), |(total, count), value| {
            (total + i64::from(value), count + 1)
        });
    let output_share = if team_damage > 0 {
        200.0 * damage * f64::from(damage_count) / team_damage as f64
    } else {
        0.0
    };

    let mut priority_damage = 0.0;
    let mut spotted_ships = 0.0;
    for interaction in interactions {
        let Some(target) = players
            .iter()
            .find(|row| row.account == interaction.target && eligible_target(row))
        else {
            continue;
        };
        if matches!(target.class.as_str(), "Destroyer" | "Submarine") {
            priority_damage += interaction.damage as f64;
        }
        spotted_ships += interaction.spotting as f64 / f64::from(target.max_health?);
    }
    let spotting = player.spotting.map_or(0.0, |spotted| {
        0.2 * spotting_points(
            (f64::from(spotted) + spotted_ships * 65_000.0) / (2.0 * spotting_baseline),
        )
    });

    Some(
        550.0 * normalize(damage + 0.2 * priority_damage, reference.damage, 0.4)
            + 150.0 * normalize(kills, reference.frags, 0.1)
            + output_share
            + spotting
            + tanking_points(player, players)
            + player.objective_points.unwrap_or_default()
            + player.anti_air_points.unwrap_or_default(),
    )
}

fn positive(value: f64) -> bool {
    value.is_finite() && value > 0.0
}

fn eligible_target(player: &Player) -> bool {
    !player.masked && player.max_health.is_some_and(|health| health > 0)
}

fn tanking_points(player: &Player, players: &[Player]) -> f64 {
    let Some(potential) = player.potential else {
        return 0.0;
    };

    // Class peers include both sides and exclude the player. The team average
    // includes the player. Both comparisons count missing potential as zero.
    let scored = players.iter().filter(|row| eligible_target(row));
    let class_rows = scored
        .clone()
        .filter(|row| row.class == player.class && row.account != player.account);
    let team_rows = scored.filter(|row| row.team == player.team);
    let (Some(class_average), Some(team_average)) = (
        positive_potential_average(class_rows),
        positive_potential_average(team_rows),
    ) else {
        return 0.0;
    };
    let class_ratio = potential as f64 / class_average;
    let team_ratio = potential as f64 / team_average;
    let reward = (100.0 * (class_ratio.min(team_ratio) - 1.0)).clamp(0.0, 150.0);
    let max_penalty = match player.class.as_str() {
        "Cruiser" => 40.0,
        "Battleship" => 150.0,
        _ => 0.0,
    };
    reward - max_penalty * (1.0 - 2.0 * class_ratio).clamp(0.0, 1.0)
}

fn positive_potential_average<'a>(rows: impl Iterator<Item = &'a Player>) -> Option<f64> {
    let (total, count) = rows.fold((0.0, 0), |(total, count), row| {
        (total + row.potential.unwrap_or_default() as f64, count + 1)
    });
    (total > 0.0).then(|| total / f64::from(count))
}

fn spotting_points(ratio: f64) -> f64 {
    if ratio <= 1.0 {
        ratio * 1150.0
    } else if ratio <= 2.0 {
        1150.0 + (ratio - 1.0) * 600.0
    } else if ratio <= 7.0 / 3.0 {
        1750.0 + (ratio - 2.0) * 2100.0
    } else {
        2450.0 + (ratio - 7.0 / 3.0) * 975.0
    }
}
