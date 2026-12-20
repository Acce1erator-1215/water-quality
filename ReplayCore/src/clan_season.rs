//! Project one already-fetched season response. Network and cache stay in .NET.
use serde::Serialize;
use serde_json::Value;

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Season {
    participants: Vec<u64>,
    observed: Vec<u64>,
}

fn nonnegative(value: &Value) -> Option<i32> {
    i32::try_from(value.as_i64()?).ok().filter(|n| *n >= 0)
}

fn collect(page: &Value, latest: i32, max_id: u64) -> Option<Season> {
    let mut season = Season {
        participants: Vec::new(),
        observed: Vec::new(),
    };
    if page["status"] != "ok" || page["is_hidden_statistics"] != false {
        return Some(season);
    }
    let Some(items) = page["items"].as_array() else {
        return Some(season);
    };
    for member in items {
        if member["is_hidden_statistics"] != false
            || nonnegative(&member["season_id"]) != Some(latest)
        {
            continue;
        }
        let id = match &member["id"] {
            Value::String(s) if s.bytes().all(|byte| byte.is_ascii_digit()) => {
                s.parse::<u64>().ok()
            }
            Value::Number(n) if n.is_u64() || n.is_i64() => n.as_u64(),
            Value::Number(_) => return None, // C# formats a floating-point token before reading an ID.
            _ => None,
        };
        let (Some(id), Some(count)) = (
            id.filter(|id| *id > 0 && *id <= max_id),
            nonnegative(&member["battles_count"]),
        ) else {
            continue;
        };
        season.observed.push(id);
        if count > 0 {
            season.participants.push(id);
        }
    }
    Some(season)
}

#[no_mangle]
unsafe extern "C" fn water_clan_season_v1(
    input: *const u8,
    size: usize,
    latest: i32,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    reduce(input, size, latest, output, capacity, u64::from(u32::MAX))
}

#[no_mangle]
unsafe extern "C" fn water_clan_season_v2(
    input: *const u8,
    size: usize,
    latest: i32,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    reduce(input, size, latest, output, capacity, crate::MAX_ACCOUNT_ID)
}

unsafe fn reduce(
    input: *const u8,
    size: usize,
    latest: i32,
    output: *mut u8,
    capacity: usize,
    max_id: u64,
) -> i32 {
    if input.is_null() || output.is_null() || size > 512 * 1024 || capacity > 65536 {
        return -1;
    }
    // Buffers remain disjoint and valid for this synchronous call.
    std::panic::catch_unwind(|| {
        let page = serde_json::from_slice(std::slice::from_raw_parts(input, size)).ok()?;
        let season = collect(&page, latest, max_id)?;
        let mut writer = std::io::Cursor::new(std::slice::from_raw_parts_mut(output, capacity));
        serde_json::to_writer(&mut writer, &season).ok()?;
        Some(writer.position() as i32)
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}
