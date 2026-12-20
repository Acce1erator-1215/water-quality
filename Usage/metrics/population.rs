//! Population scheduler arithmetic. The Worker owns all I/O and persisted state.
const CAPACITY: usize = 4096;
static mut DATA: [f64; CAPACITY] = [0.0; CAPACITY];

#[no_mangle]
pub extern "C" fn population_data_v1() -> *mut f64 {
    (&raw mut DATA).cast()
}

// All callers fill and consume the buffer synchronously within one Worker isolate.
fn calculate(input: usize, op: impl FnOnce(&mut [f64; CAPACITY], usize) -> Option<usize>) -> i32 {
    if input > CAPACITY {
        return -1;
    }
    let data = unsafe { &mut *(&raw mut DATA) };
    if data[..input].iter().any(|v| !v.is_finite()) {
        return -1;
    }
    op(data, input)
        .filter(|&len| data[..len].iter().all(|v| v.is_finite()))
        .map_or(-1, |len| len as i32)
}

fn flag(value: bool) -> f64 {
    f64::from(u8::from(value))
}

fn js_round(value: f64) -> f64 {
    let base = value.floor();
    let result = base + flag(value - base >= 0.5);
    if result == 0.0 {
        0.0_f64.copysign(value)
    } else {
        result
    }
}

#[no_mangle]
pub extern "C" fn freshness_v1(count: usize, at: f64, cycle: f64, day: f64) -> i32 {
    calculate(count, |data, _| {
        if !at.is_finite() || !cycle.is_finite() || !day.is_finite() || day <= 0.0 {
            return None;
        }
        let mut out = [0.0; 5];
        for &stamp in &data[..count] {
            if stamp == 0.0 {
                continue;
            }
            out[0] += 1.0;
            out[1] += flag(stamp >= cycle);
            for i in 1..=3 {
                out[1 + i] += flag(at - stamp > (i as f64) * day);
            }
        }
        data[..5].copy_from_slice(&out);
        Some(5)
    })
}

#[no_mangle]
pub extern "C" fn dashboard_v1(rows: usize, at: f64, start: f64, target: f64) -> i32 {
    const WIDTH: usize = 6;
    if rows > CAPACITY / WIDTH || !at.is_finite() || !start.is_finite() || !target.is_finite() {
        return -1;
    }
    calculate(rows * WIDTH, |data, input| {
        let elapsed = (at - if rows == 0 { at } else { data[0] }).min(300.0);
        let (mut added, mut updated) = (0.0, 0.0);
        let (mut measured_start, mut attempts, mut successes) = (None, 0, 0);
        let (mut writes, mut requests, mut gb) = (0.0, 0.0, 0.0);
        for (i, row) in data[..input].chunks_exact(WIDTH).enumerate() {
            if i != 0 {
                added += row[1];
                if row[3] >= 0.0 {
                    attempts += 1;
                    successes += usize::from(row[1] > 0.0);
                    writes += row[3];
                    requests += row[4];
                    gb += row[5];
                }
            }
            if row[0] >= start && row[2] >= 0.0 {
                if measured_start.is_none() {
                    measured_start = Some(row[0]);
                } else {
                    updated += row[2];
                }
            }
        }
        let span = at - measured_start.unwrap_or(at);
        let speed = if elapsed >= 30.0 {
            js_round(added * 3600.0 / elapsed)
        } else {
            -1.0
        };
        let daily_speed = if span >= 30.0 {
            js_round(updated * 3600.0 / span)
        } else {
            -1.0
        };
        let capacity = if daily_speed >= 0.0 {
            target.min(daily_speed * 18.0)
        } else {
            -1.0
        };
        let cost = if successes >= 2 && elapsed >= 120.0 && added > 0.0 {
            [
                writes / added,
                requests / added,
                gb / added,
                attempts as f64 * 160.0 / added,
            ]
        } else {
            [-1.0; 4]
        };
        data[..4].copy_from_slice(&[elapsed, speed, daily_speed, capacity]);
        data[4..8].copy_from_slice(&cost);
        Some(8)
    })
}

#[no_mangle]
pub extern "C" fn telemetry_v1(rows: usize) -> i32 {
    const WIDTH: usize = 7;
    if rows > CAPACITY / WIDTH {
        return -1;
    }
    calculate(rows * WIDTH, |data, input| {
        let mut out = [0.0_f64; 8];
        for row in data[..input].chunks_exact(WIDTH) {
            for (i, &value) in row.iter().enumerate() {
                out[i] = if i == 5 {
                    out[i].max(value)
                } else {
                    out[i] + value
                };
            }
        }
        out[7] = if out[0] != 0.0 {
            js_round(out[4] / out[0])
        } else {
            -1.0
        };
        data[..8].copy_from_slice(&out);
        Some(8)
    })
}

#[no_mangle]
pub extern "C" fn candidates_v1(rows: usize, now: f64, day: f64) -> i32 {
    if rows > CAPACITY / 2 || !now.is_finite() || !day.is_finite() {
        return -1;
    }
    calculate(rows * 2, |data, input| {
        let mut selected = 0;
        let cutoff = now - 30.0 * day;
        for i in (0..input).step_by(2) {
            let (id, stamp) = (data[i], data[i + 1]);
            if (1.0..=4_294_967_295.0).contains(&id)
                && id.fract() == 0.0
                && stamp.abs() <= 9_007_199_254_740_991.0
                && stamp.fract() == 0.0
                && stamp >= cutoff
                && stamp <= now
            {
                data[selected] = id;
                data[selected + 1] = stamp;
                selected += 2;
            }
        }
        let pairs = data[..selected].as_chunks_mut::<2>().0;
        pairs.sort_by(|a, b| b[1].partial_cmp(&a[1]).unwrap());
        for i in 0..selected / 2 {
            data[i] = data[i * 2];
        }
        Some(selected / 2)
    })
}

#[no_mangle]
pub extern "C" fn sweep_order_v1(count: usize) -> i32 {
    if count > 12_500 {
        return -1;
    }
    const _: () = assert!(super::ROW_WORDS * 8 >= 12_500 * 12);
    let rows =
        unsafe { std::slice::from_raw_parts_mut(super::peak_rows().cast::<[u32; 3]>(), count) };
    rows.sort_unstable_by(|a, b| b[1].cmp(&a[1]).then(b[2].cmp(&a[2])).then(b[0].cmp(&a[0])));
    0
}

#[no_mangle]
pub extern "C" fn ship_totals_v1(rows: usize) -> i32 {
    const WIDTH: usize = 6;
    if rows > CAPACITY / WIDTH - 1 {
        return -1;
    }
    calculate((rows + 1) * WIDTH, |data, input| {
        let (expected, ships) = data[..input].split_at(WIDTH);
        let mut total = [0.0; WIDTH];
        for ship in ships.chunks_exact(WIDTH) {
            for (sum, value) in total.iter_mut().zip(ship) {
                *sum += value;
            }
        }
        // Account and per-ship frag totals can legitimately differ on older accounts.
        let matches = total
            .iter()
            .zip(expected)
            .enumerate()
            .all(|(i, (sum, wanted))| i == 3 || sum == wanted);
        data[0] = flag(matches);
        Some(1)
    })
}

#[no_mangle]
pub extern "C" fn sweep_reserve_v1(
    size: f64,
    reads: f64,
    writes: f64,
    limit_reads: f64,
    limit_writes: f64,
) -> f64 {
    let reserve = 3.0 * size + 100.0;
    if reads + reserve > limit_reads || writes + 1.0 >= limit_writes {
        -1.0
    } else {
        reserve
    }
}

#[no_mangle]
pub extern "C" fn index_room_v1() -> i32 {
    calculate(7, |data, _| {
        let [writes, requests, gb, limit_writes, limit_requests, limit_gb, remaining] = data[..7]
        else {
            return None;
        };
        data[0] = flag(
            writes + 24.0 < limit_writes
                && requests + 20.0 < limit_requests
                && gb + 12.0 < limit_gb
                && remaining > 45.0,
        );
        Some(1)
    })
}

#[no_mangle]
pub extern "C" fn backoff_v1(limit: f64, base: f64, exponent: f64) -> f64 {
    if exponent.fract() != 0.0 || !(-32.0..=32.0).contains(&exponent) {
        return f64::NAN;
    }
    limit.min(base * 2.0_f64.powi(exponent as i32))
}

#[no_mangle]
pub extern "C" fn cadence_v1() -> i32 {
    calculate(7, |data, _| {
        let [pending, rsec, rint, remaining, oldest, cutoff, tier]: [f64; 7] =
            data[..7].try_into().ok()?;
        let seconds = 3.0_f64.max(rsec).max(rint);
        let pressure = pending * seconds / remaining.max(1.0);
        let cadence: f64 = if pending < 100.0 && pressure < 0.35 && oldest >= cutoff {
            1.0
        } else if pressure >= 0.95 || seconds >= 4.8 {
            12.0
        } else if pressure >= 0.8 || seconds >= 4.2 {
            8.0
        } else {
            5.0
        };
        data[0] = if tier == 70.0 {
            (cadence * 2.0).max(12.0)
        } else {
            cadence
        };
        Some(1)
    })
}

#[no_mangle]
pub extern "C" fn import_room_v1() -> i32 {
    calculate(13, |data, _| {
        let [pending, daily_writes, batch, round_gb, round_batches, reads, writes, requests,
            gb, limit_reads, limit_writes, limit_requests, limit_gb]: [f64; 13] = data[..13].try_into().ok()?;
        let room = reads + (pending + 1.0) * 160.0 <= limit_reads
            && writes + pending * daily_writes + 3.0 * batch + 6.0 + batch * 6.0 <= limit_writes
            && requests + pending * 3.0 + 2.0 * batch + 4.0 <= limit_requests
            && gb + pending * (round_gb / round_batches.max(1.0)).max(0.8) + 12.0 <= limit_gb;
        data[0] = flag(room);
        Some(1)
    })
}

#[no_mangle]
pub extern "C" fn batch_cost_v1() -> i32 {
    calculate(11, |data, _| {
        let [legacy, fresh, daily_writes, enrollment_writes, batch, writes, requests, gb,
            limit_writes, limit_requests, limit_gb]: [f64; 11] = data[..11].try_into().ok()?;
        let write_cost = if legacy != 0.0 {
            3.0 * batch + 6.0
        } else if fresh != 0.0 {
            enrollment_writes
        } else {
            daily_writes
        };
        let request_cost = if legacy != 0.0 || fresh != 0.0 {
            batch + 4.0
        } else {
            3.0
        };
        let blocked = writes + write_cost + batch * 6.0 > limit_writes
            || requests + request_cost + batch > limit_requests
            || gb + 12.0 > limit_gb;
        data[..3].copy_from_slice(&[write_cost, request_cost, flag(blocked)]);
        Some(3)
    })
}

#[no_mangle]
pub extern "C" fn next_interval_v1() -> i32 {
    calculate(8, |data, _| {
        let [floor, busy, ms, failed, requests, errors, interval, good]: [f64; 8] =
            data[..8].try_into().ok()?;
        let (delay, good) = if busy != 0.0
            || ms > 9000.0
            || failed >= 2.0
            || (requests >= 30.0 && errors / requests >= 0.08)
        {
            ((interval + 2.0).clamp(8.0, 15.0), 0.0)
        } else if ms > 6500.0 {
            ((ms / 1000.0).ceil().min(8.0), 0.0)
        } else if good + 1.0 >= 2.0 {
            (interval.min(8.0) - 1.0, 0.0)
        } else {
            (interval, good + 1.0)
        };
        data[..2].copy_from_slice(&[floor.max(delay), good]);
        Some(2)
    })
}

#[no_mangle]
pub extern "C" fn smooth_refresh_v1(interval: f64, ms: f64, previous: f64) -> f64 {
    let elapsed = interval.max(ms / 1000.0 + 0.25);
    let prior = if previous < 0.0 { elapsed } else { previous };
    js_round((prior * 0.9 + elapsed * 0.1) * 100.0) / 100.0
}

#[no_mangle]
pub extern "C" fn batch_duration_v1(ms: f64) -> f64 {
    (ms * 0.015).ceil() / 100.0 + 0.2
}

#[no_mangle]
pub extern "C" fn enrollment_blend_v1(previous: f64, value: f64, weight: f64) -> f64 {
    js_round((previous * (1.0 - weight) + value * weight) * 100.0) / 100.0
}
