//! Project fields from plain replay metadata. File framing stays in .NET.
use serde::{Deserialize, Serialize};
use serde_json::{value::RawValue, Value};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Header<'a> {
    date_time: Option<String>,
    player_name: Option<String>,
    map_display_name: Option<String>,
    map_name: Option<String>,
    match_group: Option<String>,
    game_type: Option<String>,
    scenario: Option<String>,
    #[serde(borrow)]
    teams_count: Option<&'a RawValue>,
    #[serde(borrow)]
    vehicles: Vec<Vehicle<'a>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Vehicle<'a> {
    name: &'a RawValue,
    relation: &'a RawValue,
    ship_id: &'a RawValue,
    #[serde(borrow)]
    id: Option<&'a RawValue>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Catalog {
    date_time: Option<String>,
    player_name: Option<String>,
    map: String,
    ship: String,
    match_group: Option<String>,
    game_type: Option<String>,
    scenario: Option<String>,
    has_two_teams: bool,
    catalog_stamp: Option<String>,
    catalog_group: Option<String>,
}

fn scalar(raw: &RawValue) -> Option<String> {
    match serde_json::from_str::<Value>(raw.get()).ok()? {
        Value::String(text) => Some(text),
        Value::Number(n) if n.is_i64() || n.is_u64() => Some(n.to_string()),
        _ => None,
    }
}

// Newtonsoft's reader uses a lower nesting limit than serde's default. Check
// it even in unused fields, which serde can otherwise skip without a depth check.
fn bounded_depth(input: &[u8]) -> bool {
    let mut quoted = false;
    let mut escaped = false;
    let mut depth = 0;
    for &byte in input {
        if quoted {
            if escaped {
                escaped = false;
            } else if byte == b'\\' {
                escaped = true;
            } else if byte == b'"' {
                quoted = false;
            }
        } else if byte == b'"' {
            quoted = true;
        } else if matches!(byte, b'[' | b'{') {
            depth += 1;
            if depth > 32 {
                return false;
            }
        } else if matches!(byte, b']' | b'}') {
            depth -= 1;
            if depth < 0 {
                return false;
            }
        }
    }
    !quoted && depth == 0
}

fn catalog_stamp(stamp: &str) -> Option<String> {
    let s = stamp.as_bytes();
    if s.len() != 19
        || s[2] != b'.'
        || s[5] != b'.'
        || s[10] != b' '
        || s[13] != b':'
        || s[16] != b':'
    {
        return None;
    }
    let num = |i, n| -> Option<u32> {
        let digits: &[u8] = s.get(i..i + n)?;
        digits.iter().try_fold(0, |total, digit| {
            digit
                .is_ascii_digit()
                .then(|| total * 10 + u32::from(digit - b'0'))
        })
    };
    let day = num(0, 2)?;
    let month = num(3, 2)?;
    let year = num(6, 4)?;
    if !crate::calendar::valid_date(year, month, day)
        || num(11, 2)? >= 24
        || num(14, 2)? >= 60
        || num(17, 2)? >= 60
    {
        return None;
    }
    Some(format!(
        "{}-{}-{}{}",
        &stamp[6..10],
        &stamp[3..5],
        &stamp[..2],
        &stamp[10..]
    ))
}

pub(super) fn catalog_group(
    group: Option<&str>,
    kind: Option<&str>,
    scenario: Option<&str>,
) -> Option<String> {
    if [group, kind, scenario]
        .into_iter()
        .flatten()
        .any(|value| !value.is_ascii())
    {
        return None;
    }
    Some(resolve_group(group, kind, scenario))
}

pub(super) fn resolve_group(
    group: Option<&str>,
    kind: Option<&str>,
    scenario: Option<&str>,
) -> String {
    let group = group.unwrap_or("").trim();
    let kind = kind.unwrap_or("").trim();
    let result = if scenario.is_some_and(|s| s.eq_ignore_ascii_case("ST_Test"))
        || kind
            .get(..8)
            .is_some_and(|s| s.eq_ignore_ascii_case("Training"))
    {
        "training"
    } else if [
        "clan",
        "clanbattle",
        "clanbattles",
        "clanwar",
        "clanwars",
        "cw",
    ]
    .iter()
    .any(|value| kind.eq_ignore_ascii_case(value))
    {
        kind
    } else if group.is_empty() {
        if kind.eq_ignore_ascii_case("RandomBattle") {
            "pvp"
        } else {
            kind
        }
    } else if group.eq_ignore_ascii_case("pvp")
        && !kind.is_empty()
        && !kind.eq_ignore_ascii_case("RandomBattle")
    {
        kind
    } else {
        group
    };
    result.to_owned()
}

pub(super) fn catalog(input: &[u8]) -> Option<Catalog> {
    let input = std::str::from_utf8(input).ok()?;
    if !bounded_depth(input.as_bytes()) {
        return None;
    }
    let header: Header<'_> = serde_json::from_str(input).ok()?;
    if !(1..=128).contains(&header.vehicles.len()) {
        return None;
    }
    let mut ship = None;
    for vehicle in header.vehicles {
        let name = scalar(vehicle.name)?;
        if !(1..=128).contains(&name.encode_utf16().count()) {
            return None;
        }
        let relation = scalar(vehicle.relation)?.parse::<i32>().ok()?;
        if !(0..=2).contains(&relation) {
            return None;
        }
        let candidate = scalar(vehicle.ship_id)?;
        candidate.parse::<u32>().ok()?;
        if let Some(id) = vehicle.id {
            scalar(id)?.parse::<i32>().ok()?;
        }
        if relation == 0 && ship.is_none() {
            ship = Some(candidate);
        }
    }
    let has_two_teams = match header.teams_count {
        Some(count) => scalar(count)? == "2",
        None => false,
    };
    Some(Catalog {
        catalog_stamp: header.date_time.as_deref().and_then(catalog_stamp),
        catalog_group: catalog_group(
            header.match_group.as_deref(),
            header.game_type.as_deref(),
            header.scenario.as_deref(),
        ),
        date_time: header.date_time,
        player_name: header.player_name,
        map: header
            .map_display_name
            .or(header.map_name)
            .unwrap_or_default(),
        ship: ship.unwrap_or_else(|| "-1".into()),
        match_group: header.match_group,
        game_type: header.game_type,
        scenario: header.scenario,
        has_two_teams,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn formats_dates_and_observes_mode_priority() {
        assert_eq!(
            catalog_stamp("29.02.2024 13:10:02").as_deref(),
            Some("2024-02-29 13:10:02")
        );
        assert!(catalog_stamp("29.02.1900 13:10:02").is_none());
        assert!(catalog_stamp("01.01.0000 13:10:02").is_none());
        assert!(catalog_stamp("01.01.2026 24:10:02").is_none());
        assert_eq!(
            catalog_group(Some("pvp"), Some(" CW "), Some("st_test")).as_deref(),
            Some("training")
        );
        assert_eq!(
            catalog_group(Some("pvp"), Some(" CW "), None).as_deref(),
            Some("CW")
        );
        assert_eq!(
            catalog_group(None, Some("RandomBattle"), None).as_deref(),
            Some("pvp")
        );
        assert!(catalog_group(None, Some("日本語"), None).is_none());
    }

    #[test]
    fn projects_first_self_and_defers_nonstandard_fields() {
        let data = br#"{"teamsCount":2,"mapName":"test","vehicles":[
            {"name":"a","shipId":"0001","relation":"0","id":null},
            {"name":"b","shipId":2,"relation":0}
        ]}"#;
        let header = catalog(data).unwrap();
        assert_eq!(header.ship, "0001");
        assert_eq!(header.map, "test");
        assert!(header.has_two_teams);
        assert!(catalog(br#"{"vehicles":[{"name":"a","shipId":1,"relation":3}]}"#).is_none());
        assert!(catalog(br#"{"vehicles":[{"name":"a","shipId":1.0,"relation":0}]}"#).is_none());
    }
}
