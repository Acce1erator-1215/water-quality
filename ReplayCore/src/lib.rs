//! Bounded streaming scanner for WoWS result packets. No persistent state or database access.
mod accounting;
mod result;
use blowfish::{
    cipher::{BlockDecrypt, KeyInit},
    Blowfish,
};
use flate2::read::ZlibDecoder;
use std::{
    ffi::OsString,
    fs::File,
    io::{self, BufReader, Read, Seek},
    os::windows::ffi::OsStringExt,
    sync::LazyLock,
};

static CIPHER: LazyLock<Blowfish> = LazyLock::new(|| {
    Blowfish::new_from_slice(&[
        0x29, 0xb7, 0xc9, 0x09, 0x38, 0x3f, 0x84, 0x88, 0xfa, 0x98, 0xec, 0x4e, 0x13, 0x19, 0x79,
        0xfb,
    ])
    .unwrap()
});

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
        for chunk in blocks.chunks_exact_mut(8) {
            CIPHER.decrypt_block(chunk.into());
            self.previous ^= u64::from_le_bytes(chunk.try_into().unwrap());
            chunk.copy_from_slice(&self.previous.to_le_bytes());
        }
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
    let mut left = word(&mut file)? as usize;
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
    let mut stream =
        BufReader::with_capacity(65536, ZlibDecoder::new_with_buf(compressed, vec![0; 65536]));
    let mut scratch = [0; 8192];
    while left >= 12 {
        let mut size = word(&mut stream)? as usize;
        let kind = word(&mut stream)?;
        word(&mut stream)?;
        left = left.checked_sub(12 + size).ok_or(invalid)?;
        if kind == 0x22 && (5..=5_000_000).contains(&size) {
            if word(&mut stream)? as usize != size - 4 {
                return Err(invalid.into());
            }
            let mut body = vec![0; size - 4];
            stream.read_exact(&mut body)?;
            return result::project(&body, id, out).ok_or_else(|| invalid.into());
        }
        while size > 0 {
            let n = size.min(scratch.len());
            stream.read_exact(&mut scratch[..n])?;
            size -= n;
        }
    }
    Ok(0)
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
