//! Worker arithmetic. SQL and request handling remain in JavaScript.
mod population;
mod quota;
const MAX_ROWS: usize = 8_641;
const MAX_POINTS: usize = 288;

// The sweep planner reuses this scratch area; each export completes synchronously.
const ROW_WORDS: usize = 18_750;
const _: () = assert!(ROW_WORDS >= MAX_ROWS * 2);
static mut ROWS: [f64; ROW_WORDS] = [0.0; ROW_WORDS];
static mut POINTS: [f64; MAX_POINTS] = [0.0; MAX_POINTS];

#[no_mangle]
pub extern "C" fn peak_rows() -> *mut f64 {
    (&raw mut ROWS).cast()
}

#[no_mangle]
pub extern "C" fn peak_points() -> *mut f64 {
    (&raw mut POINTS).cast()
}

/// The Worker writes the input and consumes the result in one synchronous call.
#[no_mangle]
pub extern "C" fn project_peaks(count: usize, start: f64, interval: f64, steps: usize) -> i32 {
    if count > MAX_ROWS
        || steps == 0
        || steps > MAX_POINTS
        || !start.is_finite()
        || start < 0.0
        || !interval.is_finite()
        || interval <= 0.0
    {
        return -1;
    }
    let rows = unsafe { std::slice::from_raw_parts(peak_rows(), count * 2) };
    let points = unsafe { std::slice::from_raw_parts_mut(peak_points(), steps) };
    let first = rows.first().copied();
    for (index, value) in points.iter_mut().enumerate() {
        let end = start + (index + 1) as f64 * interval;
        *value = if first.is_some_and(|tick| tick < end) {
            0.0
        } else {
            -1.0
        };
    }
    for row in rows.chunks_exact(2) {
        let time = row[0];
        let peak = row[1];
        if !time.is_finite() || time < 0.0 || !peak.is_finite() || peak < 0.0 {
            return -1;
        }
        if time < start {
            continue;
        }
        let index = ((time - start) / interval).floor();
        if index < steps as f64 {
            points[index as usize] = points[index as usize].max(peak);
        }
    }
    0
}
