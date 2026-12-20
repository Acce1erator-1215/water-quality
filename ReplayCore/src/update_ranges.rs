//! Calculate byte ranges and the resumable prefix of a parallel download.
use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Transfer {
    offset: i64,
    bytes: i64,
    segments: usize,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Range {
    start: i64,
    end: i64,
}

pub(super) fn ranges(transfer: Transfer) -> Option<Vec<Range>> {
    if !(1..=16).contains(&transfer.segments) || transfer.offset < 0 {
        return None;
    }
    let size = transfer.bytes.checked_sub(transfer.offset)? / transfer.segments as i64;
    if size <= 0 {
        return None;
    }
    Some(
        (0..transfer.segments)
            .map(|i| {
                let start = transfer.offset + i as i64 * size;
                let end = if i + 1 == transfer.segments {
                    transfer.bytes - 1
                } else {
                    start + size - 1
                };
                Range { start, end }
            })
            .collect(),
    )
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Partial {
    offset: i64,
    segment_size: i64,
    written: Vec<i64>,
}

pub(super) fn prefix(partial: Partial) -> Option<i64> {
    if partial.offset < 0
        || partial.segment_size <= 0
        || partial.written.len() > 16
        || partial.written.iter().any(|&size| size < 0)
    {
        return None;
    }
    let mut prefix = partial.offset;
    for size in partial.written {
        prefix = prefix.checked_add(size)?;
        if size < partial.segment_size {
            break;
        }
    }
    Some(prefix)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plans_uneven_ranges_and_stops_at_first_gap() {
        let plan = ranges(Transfer {
            offset: 50,
            bytes: 351,
            segments: 3,
        })
        .unwrap();
        assert_eq!(
            plan.iter().map(|r| (r.start, r.end)).collect::<Vec<_>>(),
            [(50, 149), (150, 249), (250, 350)]
        );
        assert_eq!(
            prefix(Partial {
                offset: 50,
                segment_size: 100,
                written: vec![100, 13, 101]
            }),
            Some(163)
        );
        assert_eq!(
            prefix(Partial {
                offset: 50,
                segment_size: 100,
                written: vec![0, 100, 101]
            }),
            Some(50)
        );
    }
}
