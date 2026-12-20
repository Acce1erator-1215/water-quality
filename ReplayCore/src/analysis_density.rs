//! Win-rate distribution and team summaries for the existing WPF analysis.
use std::{cmp::Ordering, f64::consts::PI, slice};

#[no_mangle]
pub unsafe extern "C" fn water_winrate_positions_v1(
    rated: *const u8,
    count: usize,
    steps: usize,
    ranked: u32,
    output: *mut f64,
) -> i32 {
    if rated.is_null()
        || output.is_null()
        || !(1..=128).contains(&count)
        || steps >= 128
        || steps + 1 < count
        || ranked > 1
    {
        return -1;
    }
    let rated = slice::from_raw_parts(rated, count);
    if rated.iter().any(|&flag| flag > 1) {
        return -1;
    }
    let output = slice::from_raw_parts_mut(output, count);
    let valid_count = rated.iter().filter(|&&flag| flag != 0).count();
    let mut rank = 0;
    for (i, (&flag, x)) in rated.iter().zip(output).enumerate() {
        if flag == 0 {
            *x = -1.0;
            continue;
        }
        *x = if ranked == 0 {
            i as f64
        } else if valid_count == 1 {
            steps as f64 / 2.0
        } else {
            rank as f64 * steps as f64 / (valid_count - 1) as f64
        };
        rank += 1;
    }
    0
}

#[repr(C)]
pub struct TeamMetrics {
    mean: f64,
    median: f64,
    mean_damage: f64,
}

#[no_mangle]
pub unsafe extern "C" fn water_analysis_team_v1(
    rates_ptr: *const f64,
    rate_count: usize,
    damage: *const f64,
    damage_count: usize,
    output: *mut TeamMetrics,
) -> i32 {
    if rate_count > 128
        || damage_count > 128
        || (rate_count != 0 && rates_ptr.is_null())
        || (damage_count != 0 && damage.is_null())
        || output.is_null()
    {
        return -1;
    }
    let mut sorted = [0.0; 128];
    let rates = &mut sorted[..rate_count];
    if rate_count != 0 {
        rates.copy_from_slice(slice::from_raw_parts(rates_ptr, rate_count));
    }
    let damage = if damage_count == 0 {
        &[]
    } else {
        slice::from_raw_parts(damage, damage_count)
    };
    if rates.iter().any(|rate| !(0.0..=1.0).contains(rate))
        || damage
            .iter()
            .any(|&value| !value.is_finite() || value < 0.0)
    {
        return -1;
    }

    // The existing chart averages sorted rates and averages damage in roster order.
    rates.sort_by(|a, b| a.partial_cmp(b).unwrap_or(Ordering::Equal));
    let (mean, median) = if rate_count == 0 {
        (-1.0, -1.0)
    } else {
        (
            rates.iter().sum::<f64>() / rate_count as f64,
            (rates[(rate_count - 1) / 2] + rates[rate_count / 2]) / 2.0,
        )
    };
    let mean_damage = if damage_count == 0 {
        -1.0
    } else {
        damage.iter().sum::<f64>() / damage_count as f64
    };
    if !mean_damage.is_finite() {
        return -1;
    }
    output.write(TeamMetrics {
        mean,
        median,
        mean_damage,
    });
    0
}

#[no_mangle]
pub unsafe extern "C" fn water_winrate_density_v1(
    rates: *const f64,
    count: usize,
    grid: *const f64,
    steps: usize,
    sigma: f64,
    output: *mut f64,
    capacity: usize,
) -> i32 {
    if rates.is_null()
        || grid.is_null()
        || output.is_null()
        || !(1..=128).contains(&count)
        || !(1..=256).contains(&steps)
        || capacity < steps
        || !(0.001..=1.0).contains(&sigma)
    {
        return -1;
    }
    // The WPF caller supplies disjoint, aligned arrays of the indicated lengths.
    let rates = slice::from_raw_parts(rates, count);
    let grid = slice::from_raw_parts(grid, steps);
    if rates.iter().chain(grid).any(|x| !(0.0..=1.0).contains(x)) {
        return -1;
    }
    let output = slice::from_raw_parts_mut(output, steps);
    output.fill(0.0);

    let normal = 1.0 / (2.0 * PI * sigma * sigma).sqrt();
    for &rate in rates {
        for (&x, y) in grid.iter().zip(output.iter_mut()) {
            let distance = rate - x;
            *y +=
                1.0 / count as f64 * normal * (-distance * distance / (2.0 * sigma * sigma)).exp();
        }
    }
    0
}
