//! Read the installed ship catalogue. The protocol-2 scan projects scalars only.
use flate2::read::{DeflateDecoder, ZlibDecoder};
use serde::Serialize;
use std::{
    collections::{BTreeMap, HashMap},
    ffi::OsString,
    fs::File,
    io::{self, BufReader, ErrorKind::InvalidData, Read, Seek, SeekFrom},
    os::windows::ffi::OsStringExt,
    path::Path,
    rc::Rc,
};

const MIN_SHIPS: usize = 700;
const MAX_SHIPS: usize = 10_000;
const MAX_PAYLOAD: usize = 48_000_000;
const MAX_STREAM: u64 = 256_000_000;
const MAX_FIELD: usize = 128 * 1024;

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    code: String,
    group: String,
    tier: u32,
    name: String,
    disposition: u8,
}

// The field readers are only called on a validated header or fixed-stride row.
fn u32_at(bytes: &[u8], offset: usize) -> u32 {
    u32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap())
}
fn u64_at(bytes: &[u8], offset: usize) -> u64 {
    u64::from_le_bytes(bytes[offset..offset + 8].try_into().unwrap())
}

fn table(
    index: &[u8],
    number: usize,
    stride: usize,
) -> Option<impl Iterator<Item = (usize, &[u8])>> {
    let count = u32_at(index, 16 + number * 4) as usize;
    let start = usize::try_from(u64_at(index, 32 + number * 8))
        .ok()?
        .checked_add(16)?;
    if start < 56 || count == 0 {
        return None;
    }
    let rows = index.get(start..)?.get(..count.checked_mul(stride)?)?;
    Some(
        rows.chunks_exact(stride)
            .enumerate()
            .map(move |(i, row)| (start + i * stride, row)),
    )
}

fn string<'a>(index: &'a [u8], offset: usize, row: &[u8]) -> Option<&'a [u8]> {
    let start = offset.checked_add(u32_at(row, 8) as usize)?;
    index
        .get(start..)?
        .get(..u32_at(row, 0) as usize)?
        .strip_suffix(&[0])
}

struct Entry<'a> {
    package: &'a str,
    offset: u64,
    packed: usize,
    unpacked: usize,
    stored: bool,
}

fn entry(index: &[u8]) -> Option<Entry<'_>> {
    if index.len() < 56 || !index.starts_with(b"ISFP") {
        return None;
    }
    let (_, name) = table(index, 0, 32)?
        .find(|(offset, row)| string(index, *offset, row) == Some(b"GameParams.data"))?;
    let (_, file) = table(index, 1, 48)?.find(|(_, row)| u64_at(row, 0) == u64_at(name, 16))?;
    let (offset, volume) =
        table(index, 2, 24)?.find(|(_, row)| u64_at(row, 16) == u64_at(file, 8))?;
    let package = std::str::from_utf8(string(index, offset, volume)?).ok()?;
    let number = package.strip_prefix("system_data_")?.strip_suffix(".pkg")?;
    if !number.bytes().all(|byte| byte.is_ascii_digit()) {
        return None;
    }
    let packed = u32_at(file, 32) as usize;
    let unpacked = usize::try_from(u64_at(file, 40)).ok()?;
    if !(1..=MAX_PAYLOAD).contains(&packed) || !(1..=MAX_PAYLOAD).contains(&unpacked) {
        return None;
    }
    Some(Entry {
        package,
        offset: u64_at(file, 16),
        packed,
        unpacked,
        stored: u32_at(file, 24) == 0 && packed == unpacked,
    })
}

type Catalogue = BTreeMap<u32, Ship>;

fn read(game: &Path, build: u32) -> io::Result<Catalogue> {
    let file = File::open(
        game.join("bin")
            .join(build.to_string())
            .join("idx/system_data.idx"),
    )?;
    let mut index = Vec::new();
    file.take(4_000_001).read_to_end(&mut index)?;
    if index.len() > 4_000_000 {
        return Err(InvalidData.into());
    }
    let entry = entry(&index).ok_or(InvalidData)?;
    let mut file = File::open(game.join("res_packages").join(entry.package))?;
    if entry
        .offset
        .checked_add(entry.packed as u64)
        .ok_or(InvalidData)?
        > file.metadata()?.len()
    {
        return Err(InvalidData.into());
    }
    file.seek(SeekFrom::Start(entry.offset))?;
    let mut payload = vec![0; entry.unpacked];
    if entry.stored {
        file.read_exact(&mut payload)?;
    } else {
        let mut decoder = DeflateDecoder::new(file.take(entry.packed as u64));
        decoder.read_exact(&mut payload)?;
        if decoder.read(&mut [0])? != 0 || decoder.total_in() != entry.packed as u64 {
            return Err(InvalidData.into());
        }
    }

    payload.reverse();
    let decoder = ZlibDecoder::new(payload.as_slice());
    let mut stream = BufReader::with_capacity(MAX_FIELD, decoder.take(MAX_STREAM + 1));
    let ships = parse(&mut stream)?;
    // The stream must end at STOP. The decoder enforces the zlib checksum.
    if stream.get_ref().limit() == 0 || ships.len() < MIN_SHIPS {
        return Err(InvalidData.into());
    }
    let tail = &payload[stream.get_ref().get_ref().total_in() as usize..];
    if !tail.is_empty() && tail != b"nib%" {
        return Err(InvalidData.into());
    }
    Ok(ships)
}

#[derive(Clone, Default)]
struct Field {
    text: Option<Rc<str>>,
    number: u32,
}
impl Field {
    fn text(bytes: &[u8]) -> Self {
        if (2..=120).contains(&bytes.len())
            && ((bytes.len() <= 26 && bytes[0].is_ascii_lowercase())
                || bytes.starts_with(b"demoWithoutStats")
                || (bytes.len() >= 7 && bytes[0] == b'P' && bytes[2] == b'S'))
        {
            Self {
                text: Some(String::from_utf8_lossy(bytes).into()),
                number: 0,
            }
        } else {
            Self::default()
        }
    }
    fn number(number: u32) -> Self {
        Self { text: None, number }
    }
}

fn disposition(id: u32, group: &str) -> u8 {
    if matches!(id, 3750639568 | 3765352432 | 3752802096 | 3709777872)
        || matches!(
            group,
            "start"
                | "upgradeable"
                | "premium"
                | "special"
                | "superShip"
                | "earlyAccess"
                | "ultimate"
                | "peculiar"
                | "upgradeableExclusive"
                | "event"
        )
    {
        2 // Explicitly released.
    } else if group.starts_with("demoWithoutStats") {
        1 // Testing.
    } else {
        0 // Keep the previous decision.
    }
}

fn collect(fields: &[Field], ships: &mut Catalogue) -> io::Result<()> {
    let (pairs, rest) = fields.as_chunks::<2>();
    if !rest.is_empty() {
        return Err(InvalidData.into());
    }
    if pairs.len() < 4 {
        return Ok(());
    }
    let (mut id, mut tier) = (0, 0);
    let (mut code, mut group, mut name) = (None, None, None);
    for [key, value] in pairs {
        match key.text.as_deref() {
            Some("id") => id = value.number,
            Some("level") => tier = value.number,
            Some("index") => code = value.text.as_ref(),
            Some("group") => group = value.text.as_ref(),
            Some("name") => name = value.text.as_deref(),
            _ => {}
        }
    }
    let (Some(code), Some(group)) = (code, group) else {
        return Ok(());
    };
    let bytes = code.as_bytes();
    if bytes.len() != 7
        || id == 0
        || !(1..=11).contains(&tier)
        || bytes[0] != b'P'
        || bytes[2] != b'S'
        || !b"ABCDS".contains(&bytes[3])
        || !bytes[4..].iter().all(u8::is_ascii_digit)
    {
        return Ok(());
    }
    let name = name
        .and_then(|name| name.strip_prefix(code.as_ref())?.strip_prefix('_'))
        .unwrap_or(code)
        .replace('_', " ");
    ships.insert(
        id,
        Ship {
            code: code.to_string(),
            group: group.to_string(),
            tier,
            name,
            disposition: disposition(id, group),
        },
    );
    if ships.len() > MAX_SHIPS {
        return Err(InvalidData.into());
    }
    Ok(())
}

fn take<const N: usize>(stream: &mut impl Read) -> io::Result<[u8; N]> {
    let mut bytes = [0; N];
    stream.read_exact(&mut bytes)?;
    Ok(bytes)
}
fn byte(stream: &mut impl Read) -> io::Result<u8> {
    Ok(take::<1>(stream)?[0])
}
fn word(stream: &mut impl Read) -> io::Result<u32> {
    Ok(u32::from_le_bytes(take(stream)?))
}

fn parse(stream: &mut impl Read) -> io::Result<Catalogue> {
    if take::<2>(stream)? != [0x80, 2] {
        return Err(InvalidData.into());
    }
    let mut stack = Vec::<Field>::new();
    let mut marks = Vec::new();
    let mut memo = HashMap::<u32, Field>::new();
    let mut scratch = vec![0; MAX_FIELD];
    let mut ships = Catalogue::new();
    loop {
        if stack.len() >= 32_768 || marks.len() > 256 || memo.len() > 131_072 {
            return Err(InvalidData.into());
        }
        let opcode = byte(stream)?;
        let field = match opcode {
            b'(' => {
                marks.push(stack.len());
                continue;
            }
            b'u' | b'e' | b'o' | b't' => {
                let from = marks.pop().ok_or(InvalidData)?;
                let fields = stack.get(from..).ok_or(InvalidData)?;
                if opcode == b'u' {
                    collect(fields, &mut ships)?;
                }
                stack.truncate(from);
                if matches!(opcode, b'u' | b'e') {
                    continue;
                }
                Field::default()
            }
            b's' | b'a' | b'b' | 0x81 | 0x85..=0x87 => {
                let n = match opcode {
                    b's' | 0x81 | 0x86 => 2,
                    0x87 => 3,
                    _ => 1,
                };
                stack.truncate(stack.len().checked_sub(n).ok_or(InvalidData)?);
                if matches!(opcode, b's' | b'a' | b'b') {
                    continue;
                }
                Field::default()
            }
            // Only consume the shape of GLOBAL, OBJ and BUILD. Never execute or resolve anything.
            b'c' => {
                for _ in 0..2 {
                    while byte(stream)? != b'\n' {}
                }
                Field::default()
            }
            b'q' | b'r' => {
                let key = if opcode == b'q' {
                    u32::from(byte(stream)?)
                } else {
                    word(stream)?
                };
                let field = stack.last().ok_or(InvalidData)?;
                if field.text.is_some() {
                    memo.insert(key, field.clone());
                }
                continue;
            }
            b'h' | b'j' => {
                let key = if opcode == b'h' {
                    u32::from(byte(stream)?)
                } else {
                    word(stream)?
                };
                memo.get(&key).cloned().unwrap_or_default()
            }
            b'U' | b'T' | b'X' => {
                let len = if opcode == b'U' {
                    usize::from(byte(stream)?)
                } else {
                    word(stream)? as usize
                };
                let bytes = scratch.get_mut(..len).ok_or(InvalidData)?;
                stream.read_exact(bytes)?;
                Field::text(bytes)
            }
            b'K' => Field::number(u32::from(byte(stream)?)),
            b'M' => Field::number(u32::from(u16::from_le_bytes(take(stream)?))),
            b'J' => Field::number(word(stream)?),
            0x8a => {
                let len = usize::from(byte(stream)?);
                stream.read_exact(&mut scratch[..len])?;
                if matches!(len, 4 | 5) {
                    Field::number(u32_at(&scratch, 0))
                } else {
                    Field::default()
                }
            }
            b'G' => {
                take::<8>(stream)?;
                Field::default()
            }
            b'}' | b']' | b')' | b'N' | 0x88 | 0x89 => Field::default(),
            b'.' if stack.len() == 1 && marks.is_empty() && stream.read(&mut [0])? == 0 => {
                return Ok(ships)
            }
            _ => return Err(InvalidData.into()),
        };
        stack.push(field);
    }
}

// SAFETY: callers supply a valid UTF-16 path and distinct, pinned output buffer.
#[no_mangle]
pub unsafe extern "C" fn water_ship_catalog_v1(
    folder: *const u16,
    length: usize,
    build: u32,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    if folder.is_null()
        || length == 0
        || length > 32768
        || build == 0
        || output.is_null()
        || capacity == 0
        || capacity > 4_000_000
    {
        return -1;
    }
    std::panic::catch_unwind(|| {
        let folder = OsString::from_wide(std::slice::from_raw_parts(folder, length));
        let ships = read(Path::new(&folder), build).ok()?;
        let mut writer = io::Cursor::new(std::slice::from_raw_parts_mut(output, capacity));
        serde_json::to_writer(&mut writer, &ships).ok()?;
        i32::try_from(writer.position()).ok()
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn projects_only_ship_scalars() {
        let raw: &[u8] = b"\x80\x02}(U\x02id\x8a\x05\x00\x00\x00\xef\x00U\x05indexU\x07PASC001U\x05groupU\x10demoWithoutStatsU\x05levelK\x09U\x04nameU\x10PASC001_New_Yorku.";
        let ships = parse(&mut &raw[..]).unwrap();
        let ship = &ships[&4009754624];
        assert_eq!(
            (&*ship.name, &*ship.code, &*ship.group, ship.tier),
            ("New York", "PASC001", "demoWithoutStats", 9)
        );
        assert!(parse(&mut &raw[..raw.len() - 1]).is_err());
    }
}
