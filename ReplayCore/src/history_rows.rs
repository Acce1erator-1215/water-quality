//! Decode already-loaded history JSON. SQLite and the history schema stay in the host.
use serde::{
    de::{self, Visitor},
    Deserialize, Deserializer,
};
use std::{borrow::Cow, fmt, io::Write, marker::PhantomData};

const INPUT_LIMIT: usize = 256 * 1024;
const OUTPUT_LIMIT: usize = 512 * 1024;
const TEAM_LIMIT: usize = 128;
const COLUMN_COUNT: usize = 20;

struct Text<'a>(Cow<'a, str>);

impl<'de: 'a, 'a> Deserialize<'de> for Text<'a> {
    fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        struct ReadText<'a>(PhantomData<&'a str>);
        impl<'de: 'a, 'a> Visitor<'de> for ReadText<'a> {
            type Value = Text<'a>;

            fn expecting(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
                f.write_str("a JSON string")
            }

            fn visit_borrowed_str<E: de::Error>(self, value: &'de str) -> Result<Text<'a>, E> {
                Ok(Text(Cow::Borrowed(value)))
            }

            fn visit_str<E: de::Error>(self, value: &str) -> Result<Text<'a>, E> {
                Ok(Text(Cow::Owned(value.to_owned())))
            }

            fn visit_string<E: de::Error>(self, value: String) -> Result<Text<'a>, E> {
                Ok(Text(Cow::Owned(value)))
            }
        }

        deserializer.deserialize_str(ReadText(PhantomData))
    }
}

macro_rules! named_columns {
    ($($field:ident),+ $(,)?) => {
        // The managed parser still handles unusual spellings, aliases and scalar conversions.
        #[derive(Deserialize)]
        #[serde(rename_all = "PascalCase", deny_unknown_fields)]
        struct NamedRow<'a> {
            $(#[serde(borrow)] $field: Option<Text<'a>>),+
        }

        impl<'a> NamedRow<'a> {
            fn cells(&self) -> [Option<&str>; COLUMN_COUNT] {
                [$(self.$field.as_ref().map(|text| text.0.as_ref())),+]
            }
        }
    };
}

named_columns!(
    player,
    ship,
    battles,
    win_rate,
    damage,
    ship_battles,
    ship_win_rate,
    ship_damage,
    karma,
    clan_color,
    weighted_win_rate,
    ship_id,
    tier,
    ship_type,
    current_karma,
    current_clan_color,
    devastating_strikes,
    account_id,
    account_server,
    clan_id,
);

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct StoredBattle<'a> {
    version: u32,
    #[serde(borrow)]
    teams: [Vec<NamedRow<'a>>; 2],
    #[serde(rename = "MatchGroup", borrow)]
    _match_group: Option<Text<'a>>,
}

type LegacyBattle<'a> = [Vec<Vec<Option<Text<'a>>>>; 2];

fn put_count(out: &mut impl Write, count: usize) -> Option<()> {
    out.write_all(&u32::try_from(count).ok()?.to_le_bytes())
        .ok()
}

fn put_row<'a>(out: &mut impl Write, columns: impl Iterator<Item = Option<&'a str>>) -> Option<()> {
    for (index, cell) in columns.enumerate() {
        let value = cell.unwrap_or(if (2..=8).contains(&index) { "—" } else { "" });
        put_count(out, value.len())?;
        out.write_all(value.as_bytes()).ok()?;
    }
    Some(())
}

fn decode(input: &[u8], output: &mut [u8]) -> Option<usize> {
    let mut writer = std::io::Cursor::new(output);
    match input
        .iter()
        .copied()
        .find(|byte| !byte.is_ascii_whitespace())?
    {
        b'{' => {
            let battle: StoredBattle<'_> = serde_json::from_slice(input).ok()?;
            if battle.version != 2 {
                return None;
            }
            for team in &battle.teams {
                if team.len() > TEAM_LIMIT {
                    return None;
                }
                put_count(&mut writer, team.len())?;
                for row in team {
                    put_row(&mut writer, row.cells().into_iter())?;
                }
            }
        }
        b'[' => {
            let teams: LegacyBattle<'_> = serde_json::from_slice(input).ok()?;
            for team in &teams {
                if team.len() > TEAM_LIMIT {
                    return None;
                }
                put_count(&mut writer, team.len())?;
                for row in team {
                    if row.len() < 2 {
                        return None;
                    }
                    let columns = (0..COLUMN_COUNT).map(|i| {
                        row.get(i)
                            .and_then(Option::as_ref)
                            .map(|text| text.0.as_ref())
                    });
                    put_row(&mut writer, columns)?;
                }
            }
        }
        _ => return None,
    }
    usize::try_from(writer.position()).ok()
}

// Safety: both buffers are distinct, caller-owned and pinned until return.
// Wire reply: two teams, each with a u32 row count followed by 20 length-prefixed UTF-8
// strings per row. Counts and string lengths are little-endian u32. Rejection returns -1.
#[no_mangle]
pub unsafe extern "C" fn water_history_rows_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    if input.is_null()
        || output.is_null()
        || length == 0
        || length > INPUT_LIMIT
        || !(8..=OUTPUT_LIMIT).contains(&capacity)
    {
        return -1;
    }
    std::panic::catch_unwind(|| {
        decode(
            std::slice::from_raw_parts(input, length),
            std::slice::from_raw_parts_mut(output, capacity),
        )
    })
    .ok()
    .flatten()
    .map_or(-1, |size| size as i32)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn project(input: &[u8]) -> Option<Vec<u8>> {
        let mut result = vec![0; 1024];
        let size = decode(input, &mut result)?;
        result.truncate(size);
        Some(result)
    }

    #[test]
    fn exact_defaults_and_unicode_are_shared_by_both_history_formats() {
        let legacy = br#"[[["\u8247","Yamato",null,"",null,null,null,null,null,null,null,null,null,null,"7"]],[]]"#;
        let v2 = br#"{"Version":2,"Teams":[[{"Player":"\u8247","Ship":"Yamato","WinRate":"","CurrentKarma":"7","AccountId":null}],[]],"MatchGroup":"pvp"}"#;
        let expected = project(legacy).unwrap();
        assert_eq!(project(v2), Some(expected.clone()));
        assert_eq!(&expected[..8], &[1, 0, 0, 0, 3, 0, 0, 0]);
        let mut data = &expected[4..];
        let mut cells = vec![];
        for _ in 0..COLUMN_COUNT {
            let size = u32::from_le_bytes(data[..4].try_into().unwrap()) as usize;
            cells.push(std::str::from_utf8(&data[4..4 + size]).unwrap());
            data = &data[4 + size..];
        }
        assert_eq!(&cells[..5], &["艇", "Yamato", "—", "", "—"]);
        assert_eq!(cells[14], "7");
        assert_eq!(data, [0; 4]);
    }

    #[test]
    fn unsupported_contract_uses_managed_decoder() {
        for malformed in [
            &br#"{"version":2,"Teams":[[],[]]}"#[..],
            br#"{"Version":3,"Teams":[[],[]]}"#,
            br#"{"Version":2,"Teams":[[{"Player":17}],[]]}"#,
            br#"{"Version":2,"Teams":[[{"player":"case variant"}],[]]}"#,
            br#"[[["short"]],[]]"#,
            br#"[[],[],[]]"#,
        ] {
            assert!(project(malformed).is_none());
        }
        assert!(decode(b"[[],[]]", &mut [0; 7]).is_none());
    }
}
