//! Determine the next scan and the action to take for an observed arena file.
//! Host callers supply .NET UTC ticks (100 ns). Rust reads no clocks or files.
const SECOND: i64 = 10_000_000;

#[no_mangle]
extern "C" fn water_arena_schedule_v1(action: u32, now: i64, next: i64, state: u32) -> i64 {
    match (action, state) {
        // Poll: state bit 0 records a consumed Windows file-change event.
        (0, 0 | 1) => {
            if state == 0 && now < next {
                0
            } else {
                now.saturating_add(45 * SECOND)
            }
        }
        // Inspect: bit 0 is onlyNew, bit 1 is the last accepted file stamp.
        (1, 0..=3) => i64::from(state != 3),
        // Retry: bit 1 is the last unreadable file stamp. Only shift the poll
        // time on its first failed inspection, rather than on each retry.
        (2, 0..=3) => {
            if state == 1 {
                now.saturating_add(2 * SECOND)
            } else {
                0
            }
        }
        _ => -1,
    }
}
