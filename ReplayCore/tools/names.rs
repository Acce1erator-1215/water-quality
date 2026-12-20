//! Rebuild the embedded ship names from plaintext gettext and a saved Vortex response.
use serde::Serialize;
use serde_json::Value;
use std::{
    collections::{BTreeMap, HashMap},
    fs::File,
    io::{self, Read},
    path::Path,
};

const LOCALES: [(&str, &str); 10] = [
    ("EN_US", "en"),
    ("ZH_TW", "zh_tw"),
    ("ZH_CN", "zh_sg"),
    ("JA_JP", "ja"),
    ("KO_KR", "ko"),
    ("RU_RU", "ru"),
    ("DE_DE", "de"),
    ("FR_FR", "fr"),
    ("PT_BR", "pt_br"),
    ("ES_ES", "es"),
];

#[derive(Serialize)]
pub(super) struct Output {
    ships: usize,
    vortex: usize,
    locales: BTreeMap<&'static str, String>,
}

fn invalid(message: impl Into<String>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, message.into())
}

fn read(path: &Path, limit: u64) -> io::Result<Vec<u8>> {
    let mut bytes = Vec::new();
    File::open(path)?.take(limit + 1).read_to_end(&mut bytes)?;
    if bytes.len() as u64 > limit {
        return Err(invalid("ship-name input too large"));
    }
    Ok(bytes)
}

fn json(path: &Path) -> io::Result<Value> {
    let raw = read(path, 64 * 1024 * 1024)?;
    serde_json::from_slice(raw.strip_prefix(b"\xef\xbb\xbf").unwrap_or(&raw))
        .map_err(io::Error::from)
}

fn catalog(raw: &[u8]) -> Option<HashMap<&str, &str>> {
    let word = |i: usize| {
        Some(u32::from_le_bytes(raw.get(i..i.checked_add(4)?)?.try_into().ok()?) as usize)
    };
    if word(0)? != 0x950412DE {
        return None;
    }
    let count = word(8)?;
    let keys = word(12)?;
    let values = word(16)?;
    if count > 300_000
        || keys.checked_add(count.checked_mul(8)?)? > raw.len()
        || values.checked_add(count.checked_mul(8)?)? > raw.len()
    {
        return None;
    }
    let field = |table: usize, i: usize| {
        let length = word(table + 8 * i)?;
        let position = word(table + 8 * i + 4)?;
        std::str::from_utf8(raw.get(position..position.checked_add(length)?)?).ok()
    };
    let mut result = HashMap::with_capacity(count);
    for i in 0..count {
        result.insert(field(keys, i)?, field(values, i)?);
    }
    Some(result)
}

fn number(id: &str) -> io::Result<u32> {
    let value = id
        .parse::<u32>()
        .map_err(|_| invalid("unsupported ship ID"))?;
    if value.to_string() != id {
        return Err(invalid("noncanonical ship ID"));
    }
    Ok(value)
}

fn code_for_ship(id: u32, prefix: &str) -> String {
    let suffix = 4095 - (id >> 20);
    format!("{prefix}{suffix:03}")
}

// Include the additional separators treated as whitespace by Python.
fn whitespace(ch: char) -> bool {
    ch.is_whitespace() || ('\u{1c}'..='\u{1f}').contains(&ch)
}

pub(super) fn build(texts: &Path, vehicles: &Path, ships: &Path) -> io::Result<Output> {
    let ship_file = json(ships)?;
    let vehicle_file = json(vehicles)?;
    let ships: BTreeMap<&str, &Value> = ship_file["ships"]
        .as_object()
        .ok_or_else(|| invalid("missing ship dictionary"))?
        .iter()
        .map(|(id, entry)| (id.as_str(), entry))
        .collect();
    let vortex = vehicle_file["data"]
        .as_object()
        .ok_or_else(|| invalid("missing saved Vortex data"))?;
    if ships.len() > 10_000 || vortex.len() > 20_000 {
        return Err(invalid("too many ship names"));
    }

    let mut codes = HashMap::new();
    let mut prefixes = HashMap::<u32, String>::new();
    for (id, entry) in vortex {
        let ship = number(id)?;
        let base = entry["name"]
            .as_str()
            .and_then(|name| name.split('_').next())
            .filter(|name| name.is_ascii())
            .ok_or_else(|| invalid("unsupported Vortex ship key"))?;
        let code = format!("IDS_{}", base.to_ascii_uppercase());
        let prefix = code
            .get(..8)
            .ok_or_else(|| invalid("short Vortex ship key"))?;
        let known = prefixes
            .entry(ship & 0xfffff)
            .or_insert_with(|| prefix.to_owned());
        if code != code_for_ship(ship, known) {
            return Err(invalid(format!("unexpected Vortex ship key {id}")));
        }
        codes.insert(id.as_str(), code);
    }

    let mut locales = BTreeMap::new();
    for (lang, locale) in LOCALES {
        let resource = texts.join(locale).join("LC_MESSAGES").join("global.mo");
        let raw = read(&resource, 32 * 1024 * 1024)?;
        let messages =
            catalog(&raw).ok_or_else(|| invalid(format!("invalid gettext catalog {locale}")))?;
        let mut rows = String::from("{\n");
        for (index, (&id, entry)) in ships.iter().enumerate() {
            number(id)?;
            if !codes.contains_key(id) {
                let code = if id == "3247355152" {
                    "IDS_PXSC999".to_owned()
                } else {
                    let ship = number(id)?;
                    let prefix = prefixes
                        .get(&(ship & 0xfffff))
                        .ok_or_else(|| invalid(format!("missing ship family {id}")))?;
                    code_for_ship(ship, prefix)
                };
                let archived = entry["name_en-us"]
                    .as_str()
                    .ok_or_else(|| invalid("missing archived English name"))?;
                let short = messages
                    .get(code.as_str())
                    .ok_or_else(|| invalid("missing archived gettext name"))?;
                if locale != "en"
                    || !short
                        .split(whitespace)
                        .filter(|s| !s.is_empty())
                        .eq(archived.split(whitespace).filter(|s| !s.is_empty()))
                {
                    return Err(invalid(format!("unverified archived ship {id}")));
                }
                codes.insert(id, code);
            }

            let key = &codes[id];
            let full = *messages
                .get(format!("{key}_FULL").as_str())
                .ok_or_else(|| invalid(format!("missing full name {id} {locale}")))?;
            let short = *messages
                .get(key.as_str())
                .ok_or_else(|| invalid(format!("missing short name {id} {locale}")))?;
            if [full, short].iter().any(|name| {
                name.chars().all(whitespace) || name.starts_with("IDS_") || name.contains('\0')
            }) {
                return Err(invalid(format!("invalid ship name {id} {locale}")));
            }
            if let Some(vehicle) = vortex.get(id) {
                let translation = &vehicle["localization"];
                if translation["mark"][locale].as_str() != Some(full)
                    || translation["shortmark"][locale].as_str() != Some(short)
                {
                    return Err(invalid(format!("Vortex name mismatch {id} {locale}")));
                }
            }
            if index != 0 {
                rows.push_str(",\n");
            }
            rows.push_str(&format!(
                "  \"{id}\": [{}, {}]",
                serde_json::to_string(full)?,
                serde_json::to_string(short)?
            ));
        }
        rows.push_str("\n}\n");
        locales.insert(lang, rows);
    }
    Ok(Output {
        ships: ships.len(),
        vortex: ships.keys().filter(|&&id| vortex.contains_key(id)).count(),
        locales,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_bad_gettext_tables_without_indexing_outside_the_file() {
        assert!(catalog(&[]).is_none());
        let mut raw = Vec::new();
        for word in [0x950412de_u32, 0, 1, 20, 28, 3, 36, 3, 39] {
            raw.extend_from_slice(&word.to_le_bytes());
        }
        raw.extend_from_slice(b"keyval");
        assert_eq!(catalog(&raw).unwrap().get("key"), Some(&"val"));
        raw.pop();
        assert!(catalog(&raw).is_none());
    }
}
