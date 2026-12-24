//! Extract a previously verified release and apply its files with rollback.
use serde::Deserialize;
use std::{
    ffi::c_void,
    fs::{self, File, OpenOptions},
    io::{self, Read, Seek, SeekFrom, Write},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicU64, Ordering},
        Mutex,
    },
    thread,
    time::Duration,
};

const APP: &str = "水質檢測器.exe";
const PREFIX: &str = "水質檢測器/";
const REPARSE: u32 = 0x400;
const MAX_EXTRACTED: u64 = 400_000_000;
const MAX_FILES: usize = 600;

type Stop = extern "C" fn(*mut c_void) -> i32;

pub struct Output(Mutex<File>);

#[no_mangle]
pub unsafe extern "C" fn water_update_output_open_v1(
    path: *const u16,
    len: usize,
    truncate: u32,
    output: *mut *mut Output,
) -> i32 {
    if path.is_null() || output.is_null() || !(1..=32767).contains(&len) {
        return -1;
    }
    *output = std::ptr::null_mut();
    use std::os::windows::ffi::OsStringExt;
    let path = PathBuf::from(std::ffi::OsString::from_wide(std::slice::from_raw_parts(
        path, len,
    )));
    match OpenOptions::new()
        .write(true)
        .create(truncate == 1)
        .truncate(truncate == 1)
        .share_mode(0)
        .open(path)
    {
        Ok(file) => {
            *output = Box::into_raw(Box::new(Output(Mutex::new(file))));
            0
        }
        Err(error) => error.raw_os_error().unwrap_or(-1),
    }
}

#[no_mangle]
pub unsafe extern "C" fn water_update_output_resize_v1(output: *const Output, bytes: u64) -> i32 {
    if bytes > 200_000_000 {
        return -1;
    }
    let Some(output) = output.as_ref() else {
        return -1;
    };
    let Ok(file) = output.0.lock() else {
        return -1;
    };
    file.set_len(bytes)
        .map_or_else(|error| error.raw_os_error().unwrap_or(-1), |()| 0)
}

#[no_mangle]
pub unsafe extern "C" fn water_update_output_write_v1(
    output: *const Output,
    bytes: *const u8,
    count: usize,
    offset: u64,
) -> i32 {
    if bytes.is_null() || count > 128 * 1024 || offset.saturating_add(count as u64) > 200_000_000 {
        return -1;
    }
    let Some(output) = output.as_ref() else {
        return -1;
    };
    let Ok(mut file) = output.0.lock() else {
        return -1;
    };
    file.seek(SeekFrom::Start(offset))
        .and_then(|_| file.write_all(std::slice::from_raw_parts(bytes, count)))
        .map_or_else(|error| error.raw_os_error().unwrap_or(-1), |()| 0)
}

#[no_mangle]
pub unsafe extern "C" fn water_update_output_close_v1(output: *mut Output) {
    if !output.is_null() {
        drop(Box::from_raw(output));
    }
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Job {
    Extract {
        archive: PathBuf,
        payload: PathBuf,
    },
    Install {
        payload: PathBuf,
        installation: PathBuf,
        backup: PathBuf,
    },
}

#[link(name = "kernel32")]
extern "system" {
    fn CompareStringOrdinal(
        a: *const u16,
        a_len: i32,
        b: *const u16,
        b_len: i32,
        ignore_case: i32,
    ) -> i32;
}

fn same_name(a: &[u16], b: &[u16]) -> bool {
    unsafe { CompareStringOrdinal(a.as_ptr(), a.len() as i32, b.as_ptr(), b.len() as i32, 1) == 2 }
}

fn invalid() -> io::Error {
    io::ErrorKind::InvalidData.into()
}

fn release_path(relative: &str) -> bool {
    let components_ok = relative.split('/').all(|part| {
        if part.is_empty()
            || part.ends_with(['.', ' '])
            || part
                .chars()
                .any(|c| c <= '\u{1f}' || "<>:\"\\|?*".contains(c))
        {
            return false;
        }
        let device = part
            .split('.')
            .next()
            .unwrap_or("")
            .trim_end()
            .to_ascii_uppercase();
        !matches!(
            device.as_str(),
            "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
        ) && !device
            .strip_prefix("COM")
            .or_else(|| device.strip_prefix("LPT"))
            .is_some_and(|n| {
                matches!(
                    n,
                    "0" | "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
                )
            })
    });
    let extension = Path::new(relative)
        .extension()
        .and_then(|rest| rest.to_str())
        .unwrap_or("");
    components_ok
        && (matches!(
            relative,
            APP | "edition-lite"
                | "README.txt"
                | "LICENSE.txt"
                | "log4net.config"
                | "水質檢測器.dll.config"
        ) || !relative.contains('/') && extension.eq_ignore_ascii_case("dll")
            || relative.starts_with("Resources/Json/") && extension.eq_ignore_ascii_case("json")
            || relative.starts_with("ThirdParty/"))
}

fn check_links(root: &Path, relative: &Path) -> io::Result<()> {
    let mut path = root.to_owned();
    let acceptable = |path: &Path| match fs::symlink_metadata(path) {
        Ok(meta) if meta.file_attributes() & REPARSE != 0 => Err(invalid()),
        Ok(_) => Ok(()),
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
        Err(error) => Err(error),
    };
    acceptable(root)?;
    for part in relative.components() {
        let std::path::Component::Normal(part) = part else {
            return Err(invalid());
        };
        path.push(part);
        acceptable(&path)?;
    }
    Ok(())
}

fn extract(archive: &Path, payload: &Path, stop: impl Fn() -> bool) -> io::Result<()> {
    let mut archive = zip::ZipArchive::new(File::open(archive)?)?;
    let mut paths: Vec<Vec<u16>> = Vec::new();
    let mut total = 0u64;
    for index in 0..archive.len() {
        if stop() {
            return Err(io::ErrorKind::Interrupted.into());
        }
        let mut entry = archive.by_index(index)?;
        let relative = entry
            .name()
            .strip_prefix(PREFIX)
            .ok_or_else(invalid)?
            .to_owned();
        if entry.is_dir() {
            continue;
        }
        let name: Vec<_> = relative.encode_utf16().collect();
        if entry.is_symlink()
            || !release_path(&relative)
            || paths.len() == MAX_FILES
            || paths.iter().any(|p| same_name(p, &name))
        {
            return Err(invalid());
        }
        let count = entry.size();
        total = total
            .checked_add(count)
            .filter(|&n| n <= MAX_EXTRACTED)
            .ok_or_else(invalid)?;
        paths.push(name);
        let relative = Path::new(&relative);
        check_links(payload, relative)?;
        let dest = payload.join(relative);
        fs::create_dir_all(dest.parent().ok_or_else(invalid)?)?;
        let mut file = OpenOptions::new().write(true).create_new(true).open(dest)?;
        if io::copy(&mut (&mut entry).take(count + 1), &mut file)? != count {
            return Err(invalid());
        }
    }
    Ok(())
}

fn retry<T>(mut operation: impl FnMut() -> io::Result<T>) -> io::Result<T> {
    for attempt in 0.. {
        match operation() {
            Err(error) if attempt < 15 && matches!(error.raw_os_error(), Some(5 | 32 | 33)) => {
                thread::sleep(Duration::from_millis(500))
            }
            result => return result,
        }
    }
    unreachable!()
}

fn same_contents(source: &Path, target: &Path) -> io::Result<bool> {
    let mut source = OpenOptions::new().read(true).share_mode(1).open(source)?;
    let mut target = OpenOptions::new().read(true).share_mode(1).open(target)?;
    let mut length = source.metadata()?.len();
    if target.metadata()?.len() != length {
        return Ok(false);
    }
    let (mut left, mut right) = ([0; 32768], [0; 32768]);
    while length > 0 {
        let size = length.min(left.len() as u64) as usize;
        source.read_exact(&mut left[..size])?;
        target.read_exact(&mut right[..size])?;
        if left[..size] != right[..size] {
            return Ok(false);
        }
        length -= size as u64;
    }
    Ok(true)
}

fn contents(payload: &Path) -> io::Result<Vec<PathBuf>> {
    check_links(payload, Path::new(""))?;
    let mut files = Vec::new();
    let mut pending = vec![payload.to_owned()];
    while let Some(dir) = pending.pop() {
        for item in fs::read_dir(dir)? {
            let path = item?.path();
            let meta = fs::symlink_metadata(&path)?;
            if meta.file_attributes() & REPARSE != 0 {
                return Err(invalid());
            }
            if meta.is_dir() {
                pending.push(path);
            } else if meta.is_file() {
                let relative = path
                    .strip_prefix(payload)
                    .map_err(|_| invalid())?
                    .to_owned();
                let name = relative.to_str().ok_or_else(invalid)?.replace('\\', "/");
                if !release_path(&name) || files.len() == MAX_FILES {
                    return Err(invalid());
                }
                files.push(relative);
            }
        }
    }
    files.sort_by_key(|file| file.file_name().is_some_and(|name| name == APP));
    Ok(files)
}

struct Temporary(PathBuf);
impl Drop for Temporary {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}

static NEXT_TEMP: AtomicU64 = AtomicU64::new(0);

fn replace(source: &Path, target: &Path) -> io::Result<()> {
    let parent = target.parent().ok_or_else(invalid)?;
    let (temp, file) = loop {
        let path = parent.join(format!(
            ".waterquality-{}-{}.update",
            std::process::id(),
            NEXT_TEMP.fetch_add(1, Ordering::Relaxed)
        ));
        match OpenOptions::new().write(true).create_new(true).open(&path) {
            Ok(file) => break (Temporary(path), file),
            Err(error) if error.kind() == io::ErrorKind::AlreadyExists => continue,
            Err(error) => return Err(error),
        }
    };
    drop(file);
    retry(|| fs::copy(source, &temp.0))?;
    retry(|| fs::rename(&temp.0, target))
}

fn install(payload: &Path, installation: &Path, backup: &Path) -> io::Result<()> {
    let paths = contents(payload)?;
    let mut changes: Vec<(PathBuf, Option<PathBuf>)> = Vec::new();
    let result = (|| {
        for path in paths {
            check_links(installation, &path)?;
            check_links(backup, &path)?;
            let source = payload.join(&path);
            let target = installation.join(&path);
            fs::create_dir_all(target.parent().ok_or_else(invalid)?)?;
            let saved = if target.is_file() {
                if retry(|| same_contents(&source, &target))? {
                    continue;
                }
                let saved = backup.join(&path);
                fs::create_dir_all(saved.parent().ok_or_else(invalid)?)?;
                retry(|| fs::copy(&target, &saved))?;
                Some(saved)
            } else {
                None
            };
            replace(&source, &target)?;
            changes.push((target, saved));
        }
        Ok(())
    })();
    if result.is_err() {
        let mut restored = true;
        for (target, saved) in changes.into_iter().rev() {
            let restore = match saved {
                Some(saved) => retry(|| fs::rename(&saved, &target)),
                None => retry(|| fs::remove_file(&target)),
            };
            restored &= restore.is_ok();
        }
        if !restored {
            return Err(io::Error::other("An update backup could not be restored"));
        }
    }
    result
}

#[no_mangle]
pub unsafe extern "C" fn water_update_files_v1(
    input: *const u8,
    len: usize,
    stop: Stop,
    state: *mut c_void,
) -> i32 {
    if input.is_null() || !(1..=256 * 1024).contains(&len) {
        return -1;
    }
    std::panic::catch_unwind(|| {
        let Ok(job) = serde_json::from_slice(std::slice::from_raw_parts(input, len)) else {
            return -1;
        };
        let result = match job {
            Job::Extract { archive, payload } if archive.is_absolute() && payload.is_absolute() => {
                extract(&archive, &payload, || stop(state) != 0)
            }
            Job::Install {
                payload,
                installation,
                backup,
            } if payload.is_absolute() && installation.is_absolute() && backup.is_absolute() => {
                install(&payload, &installation, &backup)
            }
            _ => return -1,
        };
        match result {
            Ok(()) => 0,
            Err(error) if error.kind() == io::ErrorKind::Interrupted => -2,
            Err(error) if error.kind() == io::ErrorKind::InvalidData => -1,
            Err(error) => error.raw_os_error().unwrap_or(-3),
        }
    })
    .unwrap_or(-3)
}
