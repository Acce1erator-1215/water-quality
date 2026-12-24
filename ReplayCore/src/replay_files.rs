//! Directory and plain replay header I/O. The replay payload is outside this service.
use crate::online_recent::recent_reply;
use serde::{Deserialize, Serialize};
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Read, Seek, SeekFrom},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
    ptr, slice,
};

const MAX_HEADER: usize = 2_000_000;
const SHARE: u32 = 1 | 2 | 4;
const REPARSE: u32 = 0x400;
const FILETIME_TO_TICKS: u64 = 504_911_232_000_000_000;

fn int(file: &mut File) -> io::Result<u32> {
    let mut bytes = [0; 4];
    file.read_exact(&mut bytes)?;
    Ok(u32::from_le_bytes(bytes))
}

pub struct PlainHeader {
    data: Vec<u8>,
    arena_id: Vec<u8>,
}

fn header(path: &Path, mode: u32) -> io::Result<PlainHeader> {
    let mut file = OpenOptions::new().read(true).share_mode(SHARE).open(path)?;
    let loaded = |bytes| PlainHeader {
        data: bytes,
        arena_id: Vec::new(),
    };
    if mode == 1 {
        let mut first = [0];
        let read = file.read(&mut first)?;
        file.rewind()?;
        if read == 0 || first[0] != 0x12 {
            let mut bytes = Vec::new();
            file.take((MAX_HEADER + 1) as u64).read_to_end(&mut bytes)?;
            if bytes.len() > MAX_HEADER {
                return Err(io::ErrorKind::InvalidData.into());
            }
            return Ok(loaded(bytes));
        }
    }
    if int(&mut file)? != 0x11343212 {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let blocks = int(&mut file)?;
    let len = int(&mut file)? as usize;
    if blocks == 0 || !(1..=MAX_HEADER).contains(&len) {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut answer = loaded(vec![0; len]);
    file.read_exact(&mut answer.data)?;
    if mode == 2 && blocks >= 3 {
        // Optional plain arena identifier. The file may still be growing.
        let arena = (|| -> io::Result<Vec<u8>> {
            let extra = i64::from(int(&mut file)? as i32);
            if extra < 0 {
                return Ok(Vec::new());
            }
            file.seek(SeekFrom::Current(extra))?;
            let count = int(&mut file)? as usize;
            if !(3..=48).contains(&count) {
                return Ok(Vec::new());
            }
            let mut bytes = vec![0; count];
            file.read_exact(&mut bytes)?;
            let Some(dot) = bytes
                .iter()
                .position(|&byte| byte == b'.')
                .filter(|&dot| dot > 0)
            else {
                return Ok(Vec::new());
            };
            Ok(bytes[dot + 1..]
                .iter()
                .map(|&byte| if byte <= 127 { byte } else { b'?' })
                .collect())
        })();
        answer.arena_id = arena.unwrap_or_default();
    }
    Ok(answer)
}

#[repr(C)]
pub struct HeaderView {
    data: *const u8,
    data_len: usize,
    arena: *const u8,
    arena_len: usize,
}

#[no_mangle]
pub unsafe extern "C" fn water_plain_replay_open_v1(
    path: *const u16,
    len: usize,
    mode: u32,
    result: *mut *mut PlainHeader,
) -> i32 {
    if path.is_null() || result.is_null() || !(1..=32767).contains(&len) || mode > 2 {
        return -1;
    }
    *result = ptr::null_mut();
    use std::os::windows::ffi::OsStringExt;
    let path = PathBuf::from(std::ffi::OsString::from_wide(slice::from_raw_parts(
        path, len,
    )));
    match header(&path, mode) {
        Ok(answer) => {
            *result = Box::into_raw(Box::new(answer));
            0
        }
        Err(error)
            if matches!(
                error.kind(),
                io::ErrorKind::InvalidData | io::ErrorKind::UnexpectedEof
            ) =>
        {
            -1
        }
        Err(error) => error.raw_os_error().unwrap_or(31),
    }
}

#[no_mangle]
pub unsafe extern "C" fn water_plain_replay_view_v1(
    header: *const PlainHeader,
    view: *mut HeaderView,
) {
    if let (Some(header), Some(view)) = (header.as_ref(), view.as_mut()) {
        *view = HeaderView {
            data: header.data.as_ptr(),
            data_len: header.data.len(),
            arena: header.arena_id.as_ptr(),
            arena_len: header.arena_id.len(),
        };
    }
}

#[no_mangle]
pub unsafe extern "C" fn water_plain_replay_close_v1(header: *mut PlainHeader) {
    if !header.is_null() {
        drop(Box::from_raw(header));
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Scan {
    directory: String,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Observation {
    path: String,
    size: i64,
    ticks: i64,
}

fn observe(directory: PathBuf) -> Vec<Observation> {
    let mut pending = vec![directory];
    let mut rows = Vec::new();
    while let Some(directory) = pending.pop() {
        let Ok(entries) = fs::read_dir(directory) else {
            continue;
        };
        for entry in entries.flatten() {
            let Ok(meta) = entry.metadata() else {
                continue;
            };
            if meta.file_attributes() & REPARSE != 0 {
                continue;
            }
            let path = entry.path();
            if meta.is_dir() {
                pending.push(path);
            } else if meta.is_file()
                && path
                    .extension()
                    .and_then(|e| e.to_str())
                    .is_some_and(|e| e.eq_ignore_ascii_case("wowsreplay"))
            {
                if let (Ok(path), Ok(size), Some(ticks)) = (
                    path.into_os_string().into_string(),
                    i64::try_from(meta.file_size()),
                    meta.last_write_time()
                        .checked_add(FILETIME_TO_TICKS)
                        .and_then(|n| i64::try_from(n).ok()),
                ) {
                    rows.push(Observation { path, size, ticks });
                }
            }
        }
    }
    rows
}

#[no_mangle]
pub unsafe extern "C" fn water_replay_directory_v1(
    input: *const u8,
    len: usize,
    out: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, len, out, capacity, |bytes| {
        let scan: Scan = serde_json::from_slice(bytes).ok()?;
        serde_json::to_vec(&observe(PathBuf::from(scan.directory))).ok()
    })
}
