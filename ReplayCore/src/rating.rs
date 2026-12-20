use serde::{Deserialize, Serialize};

#[derive(Deserialize, Clone, Copy)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Reference {
    pub(super) damage: f64,
    pub(super) frags: f64,
    /// The benchmark is a percentage, so 50 represents a 50% win rate.
    pub(super) wins: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct ShipResult {
    pub(super) battles: i64,
    pub(super) wins: i64,
    pub(super) damage: Option<f64>,
    pub(super) frags: Option<f64>,
    pub(super) reference: Option<Reference>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Rating {
    pub(super) value: f64,
    pub(super) battles: i64,
    pub(super) total: i64,
}

pub(super) fn normalize(actual: f64, expected: f64, floor: f64) -> f64 {
    let normalized = (actual / expected - floor) / (1.0 - floor);
    // Preserve NaN for the caller's finite-result check, as Math.Max does.
    if normalized <= 0.0 {
        0.0
    } else {
        normalized
    }
}

pub(super) fn calculate(rows: &[ShipResult], total: Option<i64>) -> Option<Rating> {
    let (mut rated, mut all) = (0_i64, 0_i64);
    let (mut damage, mut frags, mut wins) = (0.0, 0.0, 0.0);
    let (mut expected_damage, mut expected_frags, mut expected_wins) = (0.0, 0.0, 0.0);

    let positive = |value: f64| value.is_finite() && value > 0.0;
    for ship in rows {
        // C# accumulates the coverage denominator before checking the row.
        all = all.wrapping_add(ship.battles);
        let (Some(dealt), Some(sunk), Some(reference)) = (ship.damage, ship.frags, ship.reference)
        else {
            continue;
        };
        if ship.battles <= 0
            || ship.wins < 0
            || !positive(reference.damage)
            || !positive(reference.frags)
            || !positive(reference.wins)
            || reference.wins > 100.0
        {
            continue;
        }

        rated = rated.wrapping_add(ship.battles);
        damage += dealt;
        frags += sunk;
        wins += ship.wins as f64;
        let battles = ship.battles as f64;
        expected_damage += battles * reference.damage;
        expected_frags += battles * reference.frags;
        expected_wins += battles * reference.wins / 100.0;
    }
    if rated == 0 {
        return None;
    }

    let value = 700.0 * normalize(damage, expected_damage, 0.4)
        + 300.0 * normalize(frags, expected_frags, 0.1)
        + 150.0 * normalize(wins, expected_wins, 0.7);
    value.is_finite().then_some(Rating {
        value,
        battles: rated,
        total: all.max(total.unwrap_or(0)),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample() -> ShipResult {
        ShipResult {
            battles: 2,
            wins: 1,
            damage: Some(80_000.0),
            frags: Some(2.0),
            reference: Some(Reference {
                damage: 40_000.0,
                frags: 1.0,
                wins: 50.0,
            }),
        }
    }

    #[test]
    fn personal_rating_keeps_coverage_for_missing_reference() {
        let unrated = ShipResult {
            battles: 3,
            reference: None,
            ..sample()
        };
        let rating = calculate(&[sample(), unrated], Some(4)).unwrap();
        assert_eq!(rating.value, 1150.0);
        assert_eq!((rating.battles, rating.total), (2, 5));
        assert_eq!(calculate(&[sample()], Some(9)).unwrap().total, 9);
    }

    #[test]
    fn personal_rating_skips_invalid_benchmarks() {
        let ship = ShipResult {
            reference: Some(Reference {
                wins: 101.0,
                ..sample().reference.unwrap()
            }),
            ..sample()
        };
        assert!(calculate(&[ship], None).is_none());
        let nonfinite = ShipResult {
            damage: Some(f64::NAN),
            ..sample()
        };
        assert!(calculate(&[nonfinite], None).is_none());
    }
}
