//! Reconcile revisions observed by the host's replay directory scan.
use serde::{Deserialize, Serialize};
#[repr(C)]
#[derive(Clone, Copy)]
struct Observation {
    size: i64,
    write_ticks: i64,
    cached_size: i64,
    cached_write_ticks: i64,
}

fn reuse(row: Observation) -> bool {
    row.size >= 0 && row.size == row.cached_size && row.write_ticks == row.cached_write_ticks
}

// Both slices have length count and remain valid, aligned and disjoint during the call.
#[no_mangle]
unsafe extern "C" fn water_replay_index_reuse_v1(
    input: *const Observation,
    count: usize,
    output: *mut u8,
) -> i32 {
    if input.is_null() || output.is_null() || count > 256 {
        return -1;
    }
    let input = std::slice::from_raw_parts(input, count);
    let output = std::slice::from_raw_parts_mut(output, count);
    for (row, flag) in input.iter().zip(output) {
        *flag = u8::from(reuse(*row));
    }
    0
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub(super) struct Header {
    path: String,
    stamp: String,
    player: String,
    map: String,
    ship: String,
    revision: String,
    match_group: String,
    arena_id: Option<String>,
}

pub(super) fn persisted(input: &[u8]) -> Option<Vec<Header>> {
    let rows: Vec<Option<Header>> = serde_json::from_slice(input).ok()?;
    if rows.len() > 16000 {
        return None;
    }
    Some(
        rows.into_iter()
            .flatten()
            .filter(|row| {
                !row.path.is_empty()
                    && !row.stamp.is_empty()
                    && !row.player.is_empty()
                    && !row.ship.is_empty()
                    && !row.revision.is_empty()
            })
            .collect(),
    )
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Expiry {
    ticks: Vec<i64>,
    limit: usize,
}

pub(super) fn expiry_order(request: Expiry) -> Option<Vec<usize>> {
    let Expiry { ticks, limit } = request;
    if ticks.len() > 8192 || !(1..=64).contains(&limit) {
        return None;
    }
    // Preserve the original enumeration order when deadlines tie.
    let mut indexes: Vec<_> = (0..ticks.len()).collect();
    let key = |index: &usize| (ticks[*index], *index);
    if indexes.len() > limit {
        indexes.select_nth_unstable_by_key(limit, key);
        indexes.truncate(limit);
    }
    indexes.sort_unstable_by_key(key);
    Some(indexes)
}
