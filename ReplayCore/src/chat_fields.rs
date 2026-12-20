//! Identify text fields in already-read entity payloads. Text normalization stays in .NET.

fn take_string<'a>(rest: &mut &'a [u8], max: usize) -> Option<&'a [u8]> {
    let (prefix, size) = match *rest.first()? {
        0xff => {
            let bytes: [u8; 3] = rest.get(1..4)?.try_into().ok()?;
            (
                4,
                u32::from_le_bytes([bytes[0], bytes[1], bytes[2], 0]) as usize,
            )
        }
        n => (1, n as usize),
    };
    if size > max {
        return None;
    }
    let data = rest.get(prefix..prefix + size)?;
    *rest = rest.get(prefix + size..)?;
    Some(data)
}

fn fields(seconds: f32, payload: &[u8]) -> Option<(u32, u32, u32, u32)> {
    if !(0.0..86_400.0).contains(&seconds) || !(19..=8256).contains(&payload.len()) {
        return None;
    }
    let length = u32::from_le_bytes(payload[8..12].try_into().ok()?);
    if length as usize != payload.len() - 12 {
        return None;
    }
    let sender = u32::from_le_bytes(payload[12..16].try_into().ok()?);
    let mut rest = &payload[16..];
    let channel = match take_string(&mut rest, 32)? {
        b"battle_common" => 0,
        b"battle_team" => 1,
        b"battle_prebattle" => 2,
        _ => return None,
    };
    let offset = payload.len() - rest.len() + if rest.first() == Some(&0xff) { 4 } else { 1 };
    let body = take_string(&mut rest, 4096)?;
    take_string(&mut rest, 4096)?;
    rest.is_empty()
        .then_some((sender, channel, offset as u32, body.len() as u32))
}

// Input rows: little-endian float32 timestamp, u32 length, payload.
// Output rows: five little-endian u32 values (input index, sender bits,
// channel, text offset in the payload, text length). Success returns bytes.
fn batch(input: &[u8], output: &mut [u8]) -> Option<usize> {
    let mut remaining = input;
    let mut written = 0;
    let mut index = 0;
    while !remaining.is_empty() {
        if index >= 64 {
            return None;
        }
        let seconds = f32::from_le_bytes(remaining.get(..4)?.try_into().ok()?);
        let size = u32::from_le_bytes(remaining.get(4..8)?.try_into().ok()?) as usize;
        if !(19..=8256).contains(&size) {
            return None;
        }
        let payload = remaining.get(8..8 + size)?;
        remaining = &remaining[8 + size..];
        if let Some((sender, channel, offset, length)) = fields(seconds, payload) {
            let row = output.get_mut(written..written + 20)?;
            for (cell, value) in row
                .chunks_exact_mut(4)
                .zip([index, sender, channel, offset, length])
            {
                cell.copy_from_slice(&value.to_le_bytes());
            }
            written += 20;
        }
        index += 1;
    }
    Some(written)
}

#[no_mangle]
pub unsafe extern "C" fn water_chat_fields_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    if input.is_null() || output.is_null() || length > 64 * 8264 || capacity > 64 * 20 {
        return -1;
    }
    // The synchronous caller supplies distinct pinned buffers valid for these lengths.
    std::panic::catch_unwind(|| {
        batch(
            std::slice::from_raw_parts(input, length),
            std::slice::from_raw_parts_mut(output, capacity),
        )
    })
    .ok()
    .flatten()
    .map_or(-1, |size| size as i32)
}
