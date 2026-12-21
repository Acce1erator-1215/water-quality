//! Native services for Water Quality.
mod account_projection;
mod account_search;
mod analysis_density;
mod accounting;
mod arena_schedule;
mod battle_intel;
mod battle_stats;
mod blocks;
mod cached_reports;
mod calendar;
mod calculations;
mod chat_fields;
mod clan_season;
mod contribution;
mod counter_delta;
mod desktop;
mod csv_export;
mod economy;
mod encounters;
mod fleet_projection;
mod game_log_results;
mod history_merge;
mod history_view;
mod history_outcomes;
mod history_rows;
mod http_get;
mod query_control;
mod online_recent;
mod player_snapshots;
mod player_statistics;
mod recent_enrichment;
mod recent_fetch;
mod recent_policy;
mod recent_replays;
mod recent_report;
mod rating;
mod replay_chat_identity;
mod replay_index;
mod replay_files;
mod replay_metadata;
mod result;
mod schedule;
mod settings_section;
mod shared_history;
mod ship_catalog;
mod ship_names;
mod sqlite_write;
mod storage;
mod update_manifest;
mod update_ranges;
mod update_files;
mod windows_startup;
mod yuyuko_history;
const MAX_ACCOUNT_ID: u64 = 9_007_199_254_740_991;

use flate2::read::ZlibDecoder;
use std::{
    ffi::OsString,
    fs::File,
    io::{self, BufRead, BufReader, Read, Seek},
    os::windows::ffi::OsStringExt,
    sync::Mutex,
};

fn word(r: &mut impl Read) -> io::Result<u32> {
    let mut buf = [0; 4];
    r.read_exact(&mut buf)?;
    Ok(u32::from_le_bytes(buf))
}

struct Decrypt {
    file: File,
    previous: u64,
    remaining: usize,
    cancelled: extern "C" fn() -> i32,
}

impl Read for Decrypt {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        if (self.cancelled)() != 0 {
            return Err(io::Error::other("cancelled"));
        }
        let n = self.remaining.min(buf.len() & !7);
        if n == 0 && self.remaining > 0 {
            return Err(io::ErrorKind::InvalidInput.into());
        }
        let blocks = &mut buf[..n.next_multiple_of(8)];
        self.file.read_exact(blocks)?;
        blocks::decode(blocks, &mut self.previous);
        self.remaining -= n;
        Ok(n)
    }
}

fn scan(mut file: File, cancelled: extern "C" fn() -> i32, out: &mut [u8]) -> io::Result<usize> {
    let invalid = io::ErrorKind::InvalidData;
    if word(&mut file)? != 0x11343212 {
        return Err(invalid.into());
    }
    let count = word(&mut file)?;
    if !(1..=8).contains(&count) {
        return Err(invalid.into());
    }
    let mut id = None;
    for i in 0..count {
        let size = word(&mut file)?;
        if size > 2_000_000 {
            return Err(invalid.into());
        }
        if i == 2 && (3..=48).contains(&size) {
            let mut tag = [0; 48];
            let tag = &mut tag[..size as usize];
            file.read_exact(tag)?;
            id = std::str::from_utf8(tag)
                .ok()
                .and_then(|s| s.split_once('.'))
                .and_then(|(_, n)| n.parse::<i64>().ok());
        } else {
            file.seek_relative(size as i64)?;
        }
    }
    let left = word(&mut file)? as usize;
    let packed = word(&mut file)? as usize;
    if !(12..=160_000_000).contains(&left)
        || !(8..=48_000_000).contains(&packed)
        || file.stream_position()? + packed.next_multiple_of(8) as u64 > file.metadata()?.len()
    {
        return Err(invalid.into());
    }
    let id = id.ok_or(invalid)?;
    let compressed = Decrypt {
        file,
        previous: 0,
        remaining: packed,
        cancelled,
    };
    // Keep one reusable workspace for sequential scans. Concurrent callers take
    // their own buffers, never waiting on another replay's IO or decompression.
    let mut work = SPARE.lock().unwrap().take().unwrap_or_else(Workspace::new);
    let result = work.read(compressed, left, id, out);
    // Never keep file handles, callbacks or a partially decoded stream in the pool.
    if result.is_ok() && work.body.capacity() <= 512 * 1024 {
        let unread = work.stream.buffer().len();
        work.stream.consume(unread);
        work.stream.get_mut().reset(Source(None));
        SPARE.lock().unwrap().get_or_insert(work);
    }
    result
}

struct Source(Option<Decrypt>);
impl Read for Source {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        self.0
            .as_mut()
            .ok_or(io::ErrorKind::InvalidInput)?
            .read(buf)
    }
}

struct Workspace {
    stream: BufReader<ZlibDecoder<Source>>,
    body: Vec<u8>,
}

static SPARE: Mutex<Option<Workspace>> = Mutex::new(None);

impl Workspace {
    fn new() -> Self {
        Self {
            stream: BufReader::with_capacity(
                65536,
                ZlibDecoder::new_with_buf(Source(None), vec![0; 65536]),
            ),
            body: Vec::new(),
        }
    }

    fn read(
        &mut self,
        compressed: Decrypt,
        mut left: usize,
        id: i64,
        out: &mut [u8],
    ) -> io::Result<usize> {
        let invalid = io::ErrorKind::InvalidData;
        let stream = &mut self.stream;
        stream.get_mut().get_mut().0 = Some(compressed);
        while left >= 12 {
            let mut size = word(stream)? as usize;
            let kind = word(stream)?;
            word(stream)?;
            left = left.checked_sub(12 + size).ok_or(invalid)?;
            if kind == 0x22 && (5..=5_000_000).contains(&size) {
                if word(stream)? as usize != size - 4 {
                    return Err(invalid.into());
                }
                self.body.resize(size - 4, 0);
                stream.read_exact(&mut self.body)?;
                return result::project(&self.body, id, out).ok_or_else(|| invalid.into());
            }
            while size > 0 {
                let n = size.min(stream.fill_buf()?.len());
                if n == 0 {
                    return Err(io::ErrorKind::UnexpectedEof.into());
                }
                stream.consume(n);
                size -= n;
            }
        }
        Ok(0)
    }
}

// Positive length = projected report, zero = no report, negative = retry in C#.
// SAFETY: caller pins the UTF-16 path and writable buffer for this synchronous call.
// The cancellation callback cannot unwind and no borrowed memory escapes the call.
#[no_mangle]
pub unsafe extern "C" fn water_replay_v1(
    path: *const u16,
    len: usize,
    output: *mut u8,
    capacity: usize,
    cancelled: extern "C" fn() -> i32,
    allocated: *mut u64,
) -> i32 {
    if path.is_null()
        || output.is_null()
        || allocated.is_null()
        || len > 32768
        || capacity > 5_000_000
    {
        return -1;
    }
    accounting::reset();
    let status = std::panic::catch_unwind(|| {
        let path = OsString::from_wide(std::slice::from_raw_parts(path, len));
        let out = std::slice::from_raw_parts_mut(output, capacity);
        File::open(path)
            .and_then(|f| scan(f, cancelled, out))
            .map_or(-1, |n| n as i32)
    })
    .unwrap_or(-1);
    *allocated = accounting::total();
    status
}
