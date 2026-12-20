//! Numerical parts of the quota guard. The Worker supplies limits and settlement state.
const METRICS: usize = 4;

static mut INPUT: [[f64; 6]; METRICS] = [[0.0; 6]; METRICS];
static mut OUTPUT: [[f64; 4]; METRICS] = [[0.0; 4]; METRICS];

#[no_mangle]
pub extern "C" fn quota_input_v1() -> *mut f64 {
    (&raw mut INPUT).cast()
}

#[no_mangle]
pub extern "C" fn quota_output_v1() -> *mut f64 {
    (&raw mut OUTPUT).cast()
}

#[no_mangle]
pub extern "C" fn project_quota_v1(include_estimate: u32) -> i32 {
    if include_estimate > 1 {
        return -1;
    }
    // The caller fills and reads the buffers synchronously in a single Worker isolate.
    let input = unsafe { &*(&raw const INPUT) };
    let output = unsafe { &mut *(&raw mut OUTPUT) };
    for (row, out) in input.iter().zip(output) {
        let [estimated, settled, high, factor, background, overhead] = *row;
        if row.iter().any(|&value| !value.is_finite() || value < 0.0) || factor < 1.0 {
            return -1;
        }
        let raw = estimated - if settled <= estimated { settled } else { 0.0 };
        let pending = (raw * factor * 100.0).ceil() / 100.0;
        let minimum = if include_estimate == 1 {
            estimated
        } else {
            0.0
        };
        let effective = (high + pending).max(minimum) + overhead;
        let remaining = ((background - effective) / factor).max(0.0);
        let limit = estimated + remaining;
        *out = [pending, effective, remaining, limit];
        if out.iter().any(|value| !value.is_finite()) {
            return -1;
        }
    }
    0
}

#[no_mangle]
pub extern "C" fn calibrate_quota_v1(
    high: f64,
    previous_high: f64,
    current: f64,
    previous: f64,
    overhead: f64,
) -> f64 {
    if [high, previous_high, current, previous, overhead]
        .iter()
        .any(|&value| !value.is_finite() || value < 0.0)
        || overhead == 0.0
    {
        return f64::NAN;
    }
    let delta = current - previous;
    if delta < overhead / 4.0 {
        return 1.0;
    }
    let observed = (high - previous_high) / delta;
    ((observed * 110.0).ceil() / 100.0).clamp(1.0, 3.0)
}
