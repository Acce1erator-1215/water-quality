//! Vortex fleet projection. The host supplies an already-downloaded response.
use serde::{
    de::{MapAccess, Visitor},
    Deserialize, Deserializer, Serialize,
};
use serde_json::{from_str, value::RawValue as Raw};
use std::{
    collections::{HashMap, HashSet},
    fmt,
    io::Write,
};

#[derive(Deserialize)]
struct Response<'a> {
    status: &'a str,
    #[serde(borrow)]
    data: Option<&'a Raw>,
}

#[derive(Default, Deserialize)]
struct Account<'a> {
    #[serde(borrow)]
    hidden_profile: Option<&'a Raw>,
    #[serde(borrow)]
    statistics: Option<&'a Raw>,
}

// Keep the JSON property order and detect duplicates for the managed fallback.
pub(super) struct Fields<'a>(pub(super) Vec<(String, &'a Raw)>);

impl<'de> Deserialize<'de> for Fields<'de> {
    fn deserialize<D: Deserializer<'de>>(d: D) -> Result<Self, D::Error> {
        struct Members;
        impl<'de> Visitor<'de> for Members {
            type Value = Fields<'de>;
            fn expecting(&self, f: &mut fmt::Formatter) -> fmt::Result {
                f.write_str("a bounded JSON object")
            }
            fn visit_map<M: MapAccess<'de>>(self, mut map: M) -> Result<Self::Value, M::Error> {
                let mut entries = Vec::new();
                while let Some(entry) = map.next_entry::<String, &Raw>()? {
                    if entries.len() >= 10000 {
                        return Err(serde::de::Error::custom("too many fleet rows"));
                    }
                    entries.push(entry);
                }
                Ok(Fields(entries))
            }
        }
        d.deserialize_map(Members)
    }
}

impl<'a> Fields<'a> {
    pub(super) fn field(&self, key: &str) -> Option<&'a Raw> {
        // System.Text.Json's property lookup is last-wins.
        self.0
            .iter()
            .rev()
            .find(|(name, _)| name == key)
            .map(|(_, value)| *value)
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct ShipMode<'a> {
    ship_id: &'a str,
    stats: Stats,
    premium_xp: Option<i64>,
    max_base_xp: Option<i64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Stats {
    mode: &'static str,
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    xp: Option<i64>,
    planes: Option<i64>,
}

fn project(
    input: &str,
    account_id: &str,
    writer: impl Write,
    allow_duplicates: bool,
) -> Option<()> {
    let root: Response<'_> = from_str(input).ok()?;
    use serde::ser::SerializeSeq;
    let mut serializer = serde_json::Serializer::new(writer);
    let mut sequence = serde::Serializer::serialize_seq(&mut serializer, None).ok()?;
    match root.status {
        "ok" => {
            let accounts: Fields<'_> = from_str(root.data?.get()).ok()?;
            if let Some(account) = accounts.field(account_id) {
                let account: Account<'_> = from_str(account.get()).ok()?;
                if account
                    .hidden_profile
                    .is_none_or(|value| value.get() != "true")
                {
                    if let Some(stats) = account
                        .statistics
                        .filter(|value| value.get().starts_with('{'))
                    {
                        let ships: Fields<'_> = from_str(stats.get()).ok()?;
                        let mut last = HashMap::new();
                        if allow_duplicates {
                            last.extend(ships.0.iter().map(|(id, value)| (id.as_str(), *value)));
                        }
                        let mut seen = HashSet::new();
                        for (id, ship) in &ships.0 {
                            if !id.bytes().all(|byte| byte.is_ascii_digit())
                                || !id.parse::<u32>().is_ok_and(|id| id > 0)
                            {
                                continue;
                            }
                            if !seen.insert(id) {
                                if allow_duplicates {
                                    continue;
                                } else {
                                    return None;
                                }
                            }
                            let ship = last.get(id.as_str()).copied().unwrap_or(*ship);
                            if !ship.get().starts_with('{') {
                                continue;
                            }
                            let modes: Fields<'_> = from_str(ship.get()).ok()?;
                            for mode in ["pvp", "pvp_solo", "pvp_div2", "pvp_div3"] {
                                let Some(row) =
                                    modes.field(mode).filter(|row| row.get().starts_with('{'))
                                else {
                                    continue;
                                };
                                let row: Fields<'_> = from_str(row.get()).ok()?;
                                let count = |key| {
                                    row.field(key)
                                        .and_then(|v| v.get().parse::<i64>().ok())
                                        .filter(|&n| n >= 0)
                                };
                                let (Some(battles), Some(wins)) =
                                    (count("battles_count"), count("wins"))
                                else {
                                    continue;
                                };
                                if battles == 0 || wins > battles {
                                    continue;
                                }
                                sequence
                                    .serialize_element(&ShipMode {
                                        ship_id: id,
                                        stats: Stats {
                                            mode,
                                            battles,
                                            wins,
                                            damage: count("damage_dealt"),
                                            frags: count("frags"),
                                            xp: count("original_exp"),
                                            planes: count("planes_killed"),
                                        },
                                        premium_xp: count("premium_exp"),
                                        max_base_xp: count("max_exp"),
                                    })
                                    .ok()?;
                            }
                        }
                    }
                }
            }
        }
        "not_found" => (),
        _ => return None,
    }
    sequence.end().ok()?;
    Some(())
}

#[no_mangle]
unsafe extern "C" fn water_fleet_projection_v1(
    input: *const u8,
    length: usize,
    id: u32,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    water_fleet_projection_v2(input, length, u64::from(id), output, capacity)
}

#[no_mangle]
unsafe extern "C" fn water_fleet_projection_v2(
    input: *const u8,
    length: usize,
    id: u64,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    if input.is_null()
        || output.is_null()
        || length > 4_000_000
        || capacity > 1_048_576
        || id == 0
        || id > crate::MAX_ACCOUNT_ID
    {
        return -1;
    }
    // The caller supplies distinct buffers valid for the duration of this call.
    std::panic::catch_unwind(|| {
        let mut out = std::io::Cursor::new(std::slice::from_raw_parts_mut(output, capacity));
        project(
            std::str::from_utf8(std::slice::from_raw_parts(input, length)).ok()?,
            &id.to_string(),
            &mut out,
            false,
        )?;
        Some(out.position() as usize)
    })
    .ok()
    .flatten()
    .map_or(-1, |n| n as i32)
}

pub(super) fn complete(input: &str, account: &str) -> Option<Vec<u8>> {
    let mut output = Vec::new();
    project(input, account, &mut output, true)?;
    Some(output)
}
