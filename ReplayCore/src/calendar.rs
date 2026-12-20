//! Date validation and snapshot window decisions. Local time conversion remains in .NET.
use std::slice;

pub(super) fn valid_date(year: u32, month: u32, day: u32) -> bool {
    let leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);
    let days = match month {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 => {
            if leap {
                29
            } else {
                28
            }
        }
        _ => return false,
    };
    (1..=9999).contains(&year) && (1..=days).contains(&day)
}

fn legacy_date(s: &[u16]) -> Option<i32> {
    if s.len() != 10 || s[4] != u16::from(b'-') || s[7] != u16::from(b'-') {
        return None;
    }
    let number = |digits: &[u16]| {
        digits.iter().try_fold(0, |total, &digit| {
            let digit = digit.checked_sub(u16::from(b'0'))?;
            (digit <= 9).then_some(total * 10 + u32::from(digit))
        })
    };
    let (year, month, day) = (number(&s[..4])?, number(&s[5..7])?, number(&s[8..])?);
    if valid_date(year, month, day) && (year, month, day) != (1, 1, 1) {
        Some((year * 10000 + month * 100 + day) as i32)
    } else {
        None
    }
}

#[no_mangle]
pub unsafe extern "C" fn water_snapshot_date_v1(date: *const u16, length: usize) -> i32 {
    if date.is_null() || length != 10 {
        return -1;
    }
    let date = slice::from_raw_parts(date, length);
    if date.iter().any(|&c| c > 127) {
        return -1;
    }
    legacy_date(date).unwrap_or(0)
}

#[no_mangle]
pub extern "C" fn water_snapshot_window_v1(
    baseline: i64,
    latest: i64,
    earliest: i64,
    has_time: u32,
) -> i32 {
    if has_time > 1 {
        return -1;
    }
    if baseline >= latest {
        0
    } else if earliest > 0 && (has_time == 0 || baseline > earliest) {
        2
    } else {
        1
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn validates_legacy_dates_and_keeps_partial_windows_distinct() {
        let parse = |s: &str| legacy_date(&s.encode_utf16().collect::<Vec<_>>());
        assert_eq!(parse("2024-02-29"), Some(20240229));
        assert_eq!(parse("0001-01-01"), None);
        assert_eq!(parse("1900-02-29"), None);
        assert_eq!(water_snapshot_window_v1(100, 100, 0, 1), 0);
        assert_eq!(water_snapshot_window_v1(10, 100, 10, 1), 1);
        assert_eq!(water_snapshot_window_v1(10, 100, 10, 0), 2);
        assert_eq!(water_snapshot_window_v1(11, 100, 10, 1), 2);
    }
}
