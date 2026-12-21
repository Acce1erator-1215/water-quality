//! Format a bounded group of CSV rows. The host chooses columns and owns the file.
use serde::Deserialize;
use std::io::Write;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Cell {
    value: String,
    prefix: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Batch {
    rows: Vec<Vec<Cell>>,
    new_line: String,
}

fn csv(batch: Batch, mut out: impl Write) -> Option<()> {
    if batch.rows.len() > 64 || !matches!(batch.new_line.as_str(), "\r\n" | "\n") {
        return None;
    }
    for row in batch.rows {
        if row.len() > 64 {
            return None;
        }
        for (i, cell) in row.into_iter().enumerate() {
            if i > 0 {
                out.write_all(b",").ok()?;
            }
            out.write_all(if cell.prefix { b"\"'" } else { b"\"" })
                .ok()?;
            let mut parts = cell.value.split('"');
            if let Some(first) = parts.next() {
                out.write_all(first.as_bytes()).ok()?;
                for part in parts {
                    out.write_all(b"\"\"").ok()?;
                    out.write_all(part.as_bytes()).ok()?;
                }
            }
            out.write_all(b"\"").ok()?;
        }
        out.write_all(batch.new_line.as_bytes()).ok()?;
    }
    Some(())
}

#[no_mangle]
unsafe extern "C" fn water_csv_export_v1(
    input: *const u8,
    size: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    if input.is_null() || output.is_null() || size > 512 * 1024 || capacity > 1024 * 1024 {
        return -1;
    }
    // Both buffers are caller-owned and valid for the duration of this call.
    std::panic::catch_unwind(|| {
        let request = serde_json::from_slice(std::slice::from_raw_parts(input, size)).ok()?;
        let mut writer = std::io::Cursor::new(std::slice::from_raw_parts_mut(output, capacity));
        csv(request, &mut writer)?;
        i32::try_from(writer.position()).ok()
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}
