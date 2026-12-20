//! Versioned, synchronous calls for already-decoded statistics.
use crate::{battle_stats, history_merge, rating};
use serde::{de::DeserializeOwned, Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Personal {
    rows: Vec<rating::ShipResult>,
    total: Option<i64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct PersonalResult {
    rating: Option<rating::Rating>,
}

// Both callers supply distinct pinned buffers. No pointer or borrow survives this call.
unsafe fn calculate<I: DeserializeOwned, O: Serialize>(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
    f: impl FnOnce(I) -> Option<O>,
) -> i32 {
    calculate_bytes(input, size, output, capacity, |bytes| {
        f(serde_json::from_slice(bytes).ok()?)
    })
}

unsafe fn calculate_bytes<O: Serialize>(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
    f: impl FnOnce(&[u8]) -> Option<O>,
) -> i32 {
    if input.is_null() || output.is_null() || size == 0 || size > 2_000_000 || capacity > 262_144 {
        return -1;
    }
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        let bytes = std::slice::from_raw_parts(input, size);
        let reply = f(bytes)?;
        let mut writer = std::io::Cursor::new(std::slice::from_raw_parts_mut(output, capacity));
        serde_json::to_writer(&mut writer, &reply).ok()?;
        i32::try_from(writer.position()).ok()
    }))
    .ok()
    .flatten()
    .unwrap_or(-1)
}

#[no_mangle]
pub unsafe extern "C" fn water_battle_stats_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(input, size, output, capacity, |r: battle_stats::Request| {
        r.build()
    })
}

#[no_mangle]
pub unsafe extern "C" fn water_personal_rating_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(input, size, output, capacity, |r: Personal| {
        Some(PersonalResult {
            rating: rating::calculate(&r.rows, r.total),
        })
    })
}

#[no_mangle]
pub unsafe extern "C" fn water_encounters_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |items: Vec<crate::encounters::Appearance>| {
            // The summary refers to IDs in the input. Serialize inside the call
            // before the request is dropped.
            serde_json::to_value(crate::encounters::summarize(&items)?).ok()
        },
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_history_merge_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |rows: Vec<history_merge::Source>| history_merge::merge(&rows),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_history_links_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |request: history_merge::LinksRequest| request.link(),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_ship_names_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |request: crate::ship_names::Request| request.choose(),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_account_totals_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        crate::account_projection::totals,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_roster_counters_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        crate::account_projection::roster,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_history_outcomes_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |request: crate::history_outcomes::Request| request.resolve(),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_shared_history_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        crate::shared_history::project,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_account_search_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |request: crate::account_search::Request| request.find(u64::from(u32::MAX)),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_account_search_v2(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |request: crate::account_search::Request| request.find(crate::MAX_ACCOUNT_ID),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_apply_cached_reports_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(input, size, output, capacity, crate::cached_reports::apply)
}

#[no_mangle]
pub unsafe extern "C" fn water_decode_cached_reports_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(input, size, output, capacity, crate::cached_reports::decode)
}

#[no_mangle]
pub unsafe extern "C" fn water_game_log_results_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(input, size, output, capacity, |lines: Vec<String>| {
        if lines.len() > 64 || lines.iter().any(|line| line.len() > 16384) {
            return None;
        }
        serde_json::to_value(
            lines
                .iter()
                .map(|line| crate::game_log_results::read(line))
                .collect::<Vec<_>>(),
        )
        .ok()
    })
}

#[no_mangle]
pub unsafe extern "C" fn water_replay_metadata_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate_bytes(
        input,
        size,
        output,
        capacity,
        crate::replay_metadata::catalog,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_replay_speakers_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        crate::replay_chat_identity::speakers,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_replay_division_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |request: crate::replay_chat_identity::Division| request.members(),
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_replay_index_cache_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate_bytes(
        input,
        size,
        output,
        capacity,
        crate::replay_index::persisted,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_query_cache_expiry_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        crate::replay_index::expiry_order,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_settings_section_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        crate::settings_section::select,
    )
}

#[no_mangle]
pub unsafe extern "C" fn water_update_manifest_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate_bytes(input, size, output, capacity, crate::update_manifest::read)
}

#[no_mangle]
pub unsafe extern "C" fn water_update_ranges_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(input, size, output, capacity, crate::update_ranges::ranges)
}

#[no_mangle]
pub unsafe extern "C" fn water_update_prefix_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    calculate(
        input,
        size,
        output,
        capacity,
        |partial: crate::update_ranges::Partial| {
            crate::update_ranges::prefix(partial).map(serde_json::Value::from)
        },
    )
}
