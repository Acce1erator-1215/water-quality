//! Execute the host's existing parameterized writes on its Windows SQLite connection.
use std::{
    ffi::{c_char, c_void, CStr},
    ptr, slice,
};

#[link(name = "winsqlite3")]
extern "C" {
    fn sqlite3_prepare_v2(
        db: *mut c_void,
        sql: *const c_char,
        bytes: i32,
        statement: *mut *mut c_void,
        tail: *mut *const c_char,
    ) -> i32;
    fn sqlite3_stmt_readonly(statement: *mut c_void) -> i32;
    fn sqlite3_column_count(statement: *mut c_void) -> i32;
    fn sqlite3_bind_parameter_count(statement: *mut c_void) -> i32;
    fn sqlite3_bind_parameter_index(statement: *mut c_void, name: *const c_char) -> i32;
    fn sqlite3_bind_text16(
        statement: *mut c_void,
        index: i32,
        text: *const u16,
        bytes: i32,
        release: Option<extern "C" fn(*mut c_void)>,
    ) -> i32;
    fn sqlite3_bind_null(statement: *mut c_void, index: i32) -> i32;
    fn sqlite3_bind_int64(statement: *mut c_void, index: i32, value: i64) -> i32;
    fn sqlite3_step(statement: *mut c_void) -> i32;
    fn sqlite3_finalize(statement: *mut c_void) -> i32;
    fn sqlite3_changes(db: *mut c_void) -> i32;
}

#[repr(C)]
pub struct Parameter {
    name: *const u16,
    text: *const u16,
    integer: i64,
    name_len: i32,
    text_len: i32,
}

struct Statement(*mut c_void);
impl Drop for Statement {
    fn drop(&mut self) {
        unsafe { sqlite3_finalize(self.0) };
    }
}

impl Parameter {
    unsafe fn bind(&self, statement: *mut c_void) -> Result<u16, i32> {
        if self.name.is_null() || !(2..=63).contains(&self.name_len) {
            return Err(-1);
        }
        let mut utf8 = [0u8; 64];
        for (&ch, out) in slice::from_raw_parts(self.name, self.name_len as usize)
            .iter()
            .zip(utf8.iter_mut())
        {
            if !(1..=127).contains(&ch) {
                return Err(-1);
            }
            *out = ch as u8;
        }
        let index = sqlite3_bind_parameter_index(statement, utf8.as_ptr().cast());
        if !(1..=16).contains(&index) {
            return Err(-1);
        }
        let rc = match self.text_len {
            -2 => sqlite3_bind_null(statement, index),
            -1 => sqlite3_bind_int64(statement, index, self.integer),
            count if count >= 0 && count <= i32::MAX / 2 && !self.text.is_null() => {
                // The host pins every string until the statement is finalized.
                sqlite3_bind_text16(statement, index, self.text, count * 2, None)
            }
            _ => return Err(-1),
        };
        if rc == 0 {
            Ok(1 << (index - 1))
        } else {
            Err(rc)
        }
    }
}

/// -1 declines before executing. A nonzero SQLite code is a statement failure.
#[no_mangle]
pub unsafe extern "C" fn water_sqlite_write_v1(
    db: *mut c_void,
    sql: *const c_char,
    parameters: *const Parameter,
    count: usize,
    changed: *mut i32,
) -> i32 {
    if db.is_null()
        || sql.is_null()
        || parameters.is_null()
        || changed.is_null()
        || !(1..=16).contains(&count)
    {
        return -1;
    }
    let mut statement = Statement(ptr::null_mut());
    let mut tail: *const c_char = ptr::null();
    let rc = sqlite3_prepare_v2(db, sql, -1, &mut statement.0, &mut tail);
    if rc != 0 {
        return rc;
    }
    if statement.0.is_null()
        || tail.is_null()
        || !CStr::from_ptr(tail)
            .to_bytes()
            .iter()
            .all(u8::is_ascii_whitespace)
        || sqlite3_stmt_readonly(statement.0) != 0
        || sqlite3_column_count(statement.0) != 0
        || sqlite3_bind_parameter_count(statement.0) != count as i32
    {
        return -1;
    }
    let mut seen = 0;
    for parameter in slice::from_raw_parts(parameters, count) {
        let flag = match parameter.bind(statement.0) {
            Ok(flag) if seen & flag == 0 => flag,
            Ok(_) => return -1,
            Err(rc) => return rc,
        };
        seen |= flag;
    }
    let rc = sqlite3_step(statement.0);
    if rc != 101 {
        // SQLITE_DONE
        return rc;
    }
    *changed = sqlite3_changes(db);
    0
}
