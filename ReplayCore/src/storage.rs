//! Own the desktop databases using the same Windows SQLite library as older releases.
use serde::{Deserialize, Serialize};
use std::{
    ffi::{c_char, c_void, CString},
    path::Path,
    ptr, slice,
};

const OK: i32 = 0;
const ROW: i32 = 100;
const DONE: i32 = 101;
const BAD_REQUEST: i32 = 21;
const CORRUPT: i32 = 11;
const CANT_OPEN: i32 = 14;

#[link(name = "winsqlite3")]
extern "C" {
    fn sqlite3_open_v2(
        path: *const c_char,
        db: *mut *mut c_void,
        flags: i32,
        vfs: *const c_char,
    ) -> i32;
    fn sqlite3_close_v2(db: *mut c_void) -> i32;
    fn sqlite3_busy_timeout(db: *mut c_void, milliseconds: i32) -> i32;
    fn sqlite3_exec(
        db: *mut c_void,
        sql: *const c_char,
        cb: *const c_void,
        state: *mut c_void,
        error: *mut *mut c_char,
    ) -> i32;
    fn sqlite3_prepare_v2(
        db: *mut c_void,
        sql: *const c_char,
        len: i32,
        stmt: *mut *mut c_void,
        tail: *mut *const c_char,
    ) -> i32;
    fn sqlite3_finalize(stmt: *mut c_void) -> i32;
    fn sqlite3_reset(stmt: *mut c_void) -> i32;
    fn sqlite3_clear_bindings(stmt: *mut c_void) -> i32;
    fn sqlite3_bind_parameter_count(stmt: *mut c_void) -> i32;
    fn sqlite3_bind_text(
        stmt: *mut c_void,
        i: i32,
        ptr: *const c_char,
        len: i32,
        release: Option<extern "C" fn(*mut c_void)>,
    ) -> i32;
    fn sqlite3_bind_int64(stmt: *mut c_void, i: i32, value: i64) -> i32;
    fn sqlite3_bind_null(stmt: *mut c_void, i: i32) -> i32;
    fn sqlite3_step(stmt: *mut c_void) -> i32;
    fn sqlite3_changes(db: *mut c_void) -> i32;
    fn sqlite3_column_count(stmt: *mut c_void) -> i32;
    fn sqlite3_column_type(stmt: *mut c_void, i: i32) -> i32;
    fn sqlite3_column_int64(stmt: *mut c_void, i: i32) -> i64;
    fn sqlite3_column_double(stmt: *mut c_void, i: i32) -> f64;
    fn sqlite3_column_text(stmt: *mut c_void, i: i32) -> *const u8;
    fn sqlite3_column_bytes(stmt: *mut c_void, i: i32) -> i32;
    fn sqlite3_create_collation_v2(
        db: *mut c_void,
        name: *const c_char,
        encoding: i32,
        user: *mut c_void,
        cmp: extern "C" fn(*mut c_void, i32, *const u16, i32, *const u16) -> i32,
        drop: Option<extern "C" fn(*mut c_void)>,
    ) -> i32;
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

extern "C" fn path_compare(
    _: *mut c_void,
    a_len: i32,
    a: *const u16,
    b_len: i32,
    b: *const u16,
) -> i32 {
    // SQLite supplies UTF-16 byte counts. Windows ordinal matching preserves non-ASCII paths.
    unsafe { CompareStringOrdinal(a, a_len / 2, b, b_len / 2, 1).saturating_sub(2) }
}

type Result<T> = std::result::Result<T, i32>;

fn check(code: i32) -> Result<()> {
    if code == OK {
        Ok(())
    } else {
        Err(code)
    }
}

struct Db(*mut c_void);
impl Drop for Db {
    fn drop(&mut self) {
        unsafe {
            sqlite3_close_v2(self.0);
        }
    }
}

impl Db {
    fn open(path: &str, write: bool) -> Result<Self> {
        let pathstr = CString::new(path).map_err(|_| BAD_REQUEST)?;
        if write {
            if let Some(dir) = Path::new(path)
                .parent()
                .filter(|dir| !dir.as_os_str().is_empty())
            {
                std::fs::create_dir_all(dir).map_err(|_| CANT_OPEN)?;
            }
        }
        let mut raw = ptr::null_mut();
        let rc = unsafe {
            sqlite3_open_v2(
                pathstr.as_ptr(),
                &mut raw,
                (if write { 6 } else { 1 }) | 0x10000,
                ptr::null(),
            )
        };
        let db = Self(raw);
        check(rc)?;
        check(unsafe { sqlite3_busy_timeout(db.0, 5000) })?;
        Ok(db)
    }

    fn exec(&self, sql: &str) -> Result<()> {
        let sql = CString::new(sql).map_err(|_| BAD_REQUEST)?;
        check(unsafe {
            sqlite3_exec(
                self.0,
                sql.as_ptr(),
                ptr::null(),
                ptr::null_mut(),
                ptr::null_mut(),
            )
        })
    }

    fn prepare(&self, sql: &str) -> Result<Statement> {
        let sql = CString::new(sql).map_err(|_| BAD_REQUEST)?;
        let mut statement = Statement(ptr::null_mut());
        check(unsafe {
            sqlite3_prepare_v2(self.0, sql.as_ptr(), -1, &mut statement.0, ptr::null_mut())
        })?;
        if statement.0.is_null() {
            return Err(BAD_REQUEST);
        }
        Ok(statement)
    }

    fn has_table(&self, name: &str) -> Result<bool> {
        let args = [Cell::Text(name.to_owned())];
        let statement =
            self.prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?1")?;
        statement.bind(&args)?;
        statement.read()
    }

    fn transaction<T>(&self, write: impl FnOnce() -> Result<T>) -> Result<T> {
        self.exec("BEGIN IMMEDIATE")?;
        let result = write().and_then(|value| {
            self.exec("COMMIT")?;
            Ok(value)
        });
        if result.is_err() {
            let _ = self.exec("ROLLBACK");
        }
        result
    }
}

struct Statement(*mut c_void);
impl Drop for Statement {
    fn drop(&mut self) {
        unsafe {
            sqlite3_finalize(self.0);
        }
    }
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(untagged)]
enum Cell {
    Int(i64),
    Text(String),
    Real(f64),
    Null,
}

impl Statement {
    fn bind(&self, args: &[Cell]) -> Result<()> {
        if args.len() != unsafe { sqlite3_bind_parameter_count(self.0) } as usize {
            return Err(BAD_REQUEST);
        }
        for (i, cell) in args.iter().enumerate() {
            let i = i as i32 + 1;
            check(unsafe {
                match cell {
                    Cell::Int(n) => sqlite3_bind_int64(self.0, i, *n),
                    Cell::Text(s) => sqlite3_bind_text(
                        self.0,
                        i,
                        s.as_ptr().cast(),
                        i32::try_from(s.len()).map_err(|_| BAD_REQUEST)?,
                        None,
                    ),
                    Cell::Null => sqlite3_bind_null(self.0, i),
                    Cell::Real(_) => return Err(BAD_REQUEST),
                }
            })?;
        }
        Ok(())
    }

    fn read(&self) -> Result<bool> {
        match unsafe { sqlite3_step(self.0) } {
            ROW => Ok(true),
            DONE => Ok(false),
            code => Err(code),
        }
    }

    fn run(&self, db: &Db, args: &[Cell]) -> Result<i32> {
        let result = self.bind(args).and_then(|()| {
            if self.read()? {
                return Err(BAD_REQUEST);
            }
            Ok(unsafe { sqlite3_changes(db.0) })
        });
        let reset = check(unsafe { sqlite3_reset(self.0) });
        let clear = check(unsafe { sqlite3_clear_bindings(self.0) });
        let changed = result?;
        reset?;
        clear?;
        Ok(changed)
    }

    fn row(&self, bytes: &mut Vec<u8>) -> Result<()> {
        use serde::ser::SerializeSeq;
        let columns = unsafe { sqlite3_column_count(self.0) };
        let mut writer = serde_json::Serializer::new(bytes);
        let mut row = serde::Serializer::serialize_seq(&mut writer, Some(columns as usize))
            .map_err(|_| CORRUPT)?;
        for i in 0..columns {
            unsafe {
                match sqlite3_column_type(self.0, i) {
                    1 => row.serialize_element(&sqlite3_column_int64(self.0, i)),
                    2 => row.serialize_element(&sqlite3_column_double(self.0, i)),
                    3 => {
                        let ptr = sqlite3_column_text(self.0, i);
                        if ptr.is_null() {
                            return Err(CORRUPT);
                        }
                        let bytes =
                            slice::from_raw_parts(ptr, sqlite3_column_bytes(self.0, i) as usize);
                        row.serialize_element(&String::from_utf8_lossy(bytes))
                    }
                    _ => row.serialize_element(&Cell::Null),
                }
                .map_err(|_| CORRUPT)?;
            }
        }
        row.end().map_err(|_| CORRUPT)
    }
}

const PLAYER: &str = "CREATE TABLE IF NOT EXISTS favorites (region TEXT, name TEXT COLLATE NOCASE, PRIMARY KEY(region,name));
CREATE TABLE IF NOT EXISTS reports (region TEXT,id TEXT,day TEXT,totals TEXT NOT NULL,PRIMARY KEY(region,id,day));
CREATE TABLE IF NOT EXISTS player_snapshots (region TEXT,id TEXT,captured INTEGER NOT NULL,day TEXT NOT NULL,totals TEXT NOT NULL,PRIMARY KEY(region,id,captured));
CREATE TABLE IF NOT EXISTS favorite_checks (region TEXT,name TEXT COLLATE NOCASE,day TEXT NOT NULL,PRIMARY KEY(region,name));";
const BATTLES: &str = "CREATE TABLE IF NOT EXISTS battles (stamp TEXT,owner TEXT,map TEXT,ship TEXT,data TEXT,UNIQUE(stamp,owner,map));";
const REPORTS: &str = "CREATE TABLE IF NOT EXISTS battle_reports (stamp TEXT NOT NULL,owner TEXT NOT NULL,region TEXT NOT NULL,revision TEXT NOT NULL,report TEXT NOT NULL,PRIMARY KEY(stamp,owner,region));";
const CACHE: &str = "CREATE TABLE IF NOT EXISTS replay_scan_cache (name TEXT PRIMARY KEY,build TEXT NOT NULL,data TEXT NOT NULL);";
const RANKS: &str = "CREATE TABLE IF NOT EXISTS team_ranks (
    stamp TEXT NOT NULL, owner TEXT NOT NULL, region TEXT NOT NULL, ship TEXT NOT NULL,
    revision TEXT NOT NULL, place INTEGER NOT NULL, team_size INTEGER NOT NULL, tied INTEGER NOT NULL,
    PRIMARY KEY(stamp,owner,region,ship))";
const REPLAYS: &str = "CREATE TABLE IF NOT EXISTS replay_supplements (replay_path TEXT PRIMARY KEY,queried_at TEXT NOT NULL,data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS replay_cache_metadata (replay_path TEXT PRIMARY KEY,queried_at TEXT NOT NULL,complete INTEGER NOT NULL,revision TEXT NOT NULL);";
const OUTCOMES: &str = "CREATE TABLE IF NOT EXISTS battle_outcomes (stamp TEXT,owner TEXT,outcome TEXT,PRIMARY KEY(stamp,owner));
CREATE TABLE IF NOT EXISTS battle_log_details (stamp TEXT,owner TEXT,damage INTEGER,frags INTEGER,PRIMARY KEY(stamp,owner));";

#[derive(Deserialize)]
enum Read {
    Favorites,
    PlayerSnapshots,
    PlayerWindow,
    CachedReports,
    TeamRanks,
    ScanCache,
    LocalMatches,
    ImportedMatches,
    ImportedHeaders,
    LocalRoster,
    ImportedRoster,
    LocalRosters,
    ImportedRosters,
    Outcomes,
    ReplayIndex,
    ReplaySnapshots,
    OneReplay,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Query {
    path: String,
    operation: Read,
    args: Vec<Cell>,
}

impl Read {
    fn schema(&self) -> Option<&'static str> {
        match self {
            Self::Favorites | Self::PlayerSnapshots | Self::PlayerWindow => Some(PLAYER),
            Self::Outcomes => Some(OUTCOMES),
            Self::ReplayIndex => Some(REPLAYS),
            _ => None,
        }
    }

    fn prepare(&self, db: &Db) -> Result<Option<Statement>> {
        let sql = match self {
            Self::Favorites => "SELECT f.name,f.region FROM favorites f LEFT JOIN favorite_checks c ON f.name=c.name AND f.region=c.region WHERE ?1 IS NULL OR c.day IS NULL OR c.day < ?1 ORDER BY f.name COLLATE NOCASE,f.region",
            Self::PlayerSnapshots => "SELECT day,captured,totals FROM (SELECT day,captured,totals FROM player_snapshots WHERE region=?1 AND id=?2 AND captured<?3 UNION ALL SELECT day,NULL,totals FROM reports WHERE region=?1 AND id=?2 AND day<=?4) ORDER BY day DESC,captured DESC",
            Self::PlayerWindow => "SELECT day,captured,totals FROM (SELECT day,captured,totals FROM player_snapshots WHERE region=?1 AND id=?2 AND day>=?3 AND captured>=?4 AND captured<?5 UNION ALL SELECT day,NULL,totals FROM reports WHERE region=?1 AND id=?2 AND day BETWEEN ?6 AND ?7) WHERE (?8 IS NULL AND ?9 IS NULL) OR captured=?8 OR (captured IS NULL AND day=?9) ORDER BY day,captured",
            Self::CachedReports => {
                if !db.has_table("battle_reports")? { return Ok(None); }
                "SELECT stamp,owner,region,revision,report FROM battle_reports"
            }
            Self::TeamRanks => {
                if !db.has_table("team_ranks")? { return Ok(None); }
                "SELECT stamp,owner,region,ship,revision,place,team_size,tied FROM team_ranks"
            }
            Self::ScanCache => {
                if !db.has_table("replay_scan_cache")? { return Ok(None); }
                "SELECT data FROM replay_scan_cache WHERE name=?1 AND build=?2"
            }
            Self::LocalMatches => "SELECT rowid,stamp,map,ship,owner,CASE WHEN json_valid(data) THEN json_extract(data,'$.MatchGroup') END FROM battles",
            Self::ImportedHeaders => "SELECT Id,Date,Map,Ship,Player,NULL,Region,MatchGroup,NULL,NULL FROM matches ORDER BY Date,Id",
            Self::ImportedMatches => {
                let columns = db.prepare("SELECT 1 FROM pragma_table_info('matches') WHERE lower(name) IN ('json','statsmode')")?;
                if columns.read()? && columns.read()? {
                    "SELECT Id,Date,Map,Ship,Player,ReplaySummary,Region,MatchGroup,ArenaInfo,CASE WHEN StatsMode='pvp' THEN Json END FROM matches ORDER BY Date,Id"
                } else { "SELECT Id,Date,Map,Ship,Player,ReplaySummary,Region,MatchGroup,ArenaInfo,NULL FROM matches ORDER BY Date,Id" }
            }
            Self::LocalRoster => "SELECT data FROM battles WHERE rowid=?1",
            Self::ImportedRoster => "SELECT Json,ArenaInfo FROM matches WHERE Id=?1",
            Self::LocalRosters => "SELECT rowid,data FROM battles",
            Self::ImportedRosters => "SELECT Id,Json,ArenaInfo FROM matches",
            Self::Outcomes => "SELECT stamp,owner,outcome,damage,frags FROM battle_outcomes LEFT JOIN battle_log_details USING(stamp,owner)",
            Self::ReplayIndex => "SELECT s.replay_path,s.queried_at,COALESCE(m.complete,0),m.revision FROM replay_supplements s LEFT JOIN replay_cache_metadata m ON s.replay_path=m.replay_path AND s.queried_at=m.queried_at",
            Self::ReplaySnapshots | Self::OneReplay => {
                if !db.has_table("replay_supplements")? { return Ok(None); }
                let metadata = db.has_table("replay_cache_metadata")?;
                let base = if metadata {
                    "SELECT s.replay_path,s.queried_at,s.data,COALESCE(m.complete,0),m.revision FROM replay_supplements s LEFT JOIN replay_cache_metadata m ON s.replay_path=m.replay_path AND s.queried_at=m.queried_at"
                } else { "SELECT s.replay_path,s.queried_at,s.data,0,NULL FROM replay_supplements s" };
                if matches!(self, Self::ReplaySnapshots) { return db.prepare(base).map(Some); }
                check(unsafe { sqlite3_create_collation_v2(db.0, c"PATH_NOCASE".as_ptr(), 4, ptr::null_mut(), path_compare, None) })?;
                return db.prepare(&format!("{base} WHERE s.replay_path=?1 COLLATE PATH_NOCASE")).map(Some);
            }
        };
        db.prepare(sql).map(Some)
    }
}

pub struct Cursor {
    // Finalize first; bound text lives until the statement is gone.
    statement: Option<Statement>,
    _db: Db,
    _args: Vec<Cell>,
    row: Vec<u8>,
}

impl Query {
    fn open(self) -> Result<Cursor> {
        let schema = self.operation.schema();
        let db = Db::open(&self.path, schema.is_some())?;
        if let Some(schema) = schema {
            db.exec(schema)?;
        }
        let statement = self.operation.prepare(&db)?;
        if let Some(statement) = &statement {
            statement.bind(&self.args)?;
        }
        Ok(Cursor {
            statement,
            _db: db,
            _args: self.args,
            row: Vec::new(),
        })
    }
}

#[derive(Deserialize)]
enum Write {
    Favorite,
    Unfavorite,
    FavoriteChecked,
    Capture,
    Import,
    Battle,
    Reports,
    TeamRank,
    ScanCache,
    ReplaySnapshot,
    Outcomes,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Mutation {
    path: String,
    operation: Write,
    rows: Vec<Vec<Cell>>,
}

impl Mutation {
    fn execute(&self) -> Result<i32> {
        if self.rows.is_empty() {
            return Ok(0);
        }
        let (schema, sql) = match self.operation {
            Write::Favorite => (PLAYER, "INSERT OR IGNORE INTO favorites(region,name) VALUES (?1,?2)"),
            Write::Unfavorite => (PLAYER, "DELETE FROM favorites WHERE region=?1 AND name=?2"),
            Write::FavoriteChecked => (PLAYER, "INSERT INTO favorite_checks(region,name,day) VALUES(?1,?2,?3) ON CONFLICT(region,name) DO UPDATE SET day=MAX(favorite_checks.day,excluded.day)"),
            Write::Capture => (PLAYER, "INSERT OR IGNORE INTO player_snapshots(region,id,captured,day,totals) SELECT ?1,?2,?3,?4,?5 WHERE ?5 IS NOT (SELECT totals FROM player_snapshots WHERE region=?1 AND id=?2 AND day=?4 AND captured<=?3 ORDER BY captured DESC LIMIT 1)"),
            Write::Import => (PLAYER, "INSERT OR IGNORE INTO player_snapshots(region,id,captured,day,totals) VALUES(?1,?2,?3,?4,?5)"),
            Write::Battle => (BATTLES, "INSERT INTO battles VALUES(?1,?2,?3,?4,?5) ON CONFLICT(stamp,owner,map) DO UPDATE SET data=excluded.data,ship=excluded.ship"),
            Write::Reports => (REPORTS, "INSERT INTO battle_reports VALUES(?1,?2,?3,?4,?5) ON CONFLICT(stamp,owner,region) DO UPDATE SET revision=excluded.revision,report=excluded.report"),
            Write::TeamRank => (RANKS, "INSERT INTO team_ranks VALUES(?1,?2,?3,?4,?5,?6,?7,?8)
                ON CONFLICT(stamp,owner,region,ship) DO UPDATE SET revision=excluded.revision,
                place=excluded.place,team_size=excluded.team_size,tied=excluded.tied"),
            Write::ScanCache => (CACHE, "INSERT OR REPLACE INTO replay_scan_cache(name,build,data) VALUES(?1,?2,?3)"),
            Write::ReplaySnapshot => (REPLAYS, "INSERT INTO replay_supplements VALUES(?1,?2,?3) ON CONFLICT(replay_path) DO UPDATE SET queried_at=excluded.queried_at,data=excluded.data"),
            Write::Outcomes => (OUTCOMES, "INSERT OR IGNORE INTO battle_outcomes VALUES(?1,?2,?3)"),
        };
        let db = Db::open(&self.path, true)?;
        db.exec(schema)?;
        db.transaction(|| {
            let primary = db.prepare(sql)?;
            let secondary = match self.operation {
                Write::Outcomes => Some(db.prepare("INSERT INTO battle_log_details VALUES(?1,?2,?3,?4) ON CONFLICT(stamp,owner) DO UPDATE SET damage=COALESCE(excluded.damage,damage),frags=COALESCE(excluded.frags,frags)")?),
                Write::ReplaySnapshot => Some(db.prepare("INSERT INTO replay_cache_metadata VALUES(?1,?2,?3,?4) ON CONFLICT(replay_path) DO UPDATE SET queried_at=excluded.queried_at,complete=excluded.complete,revision=excluded.revision")?),
                _ => None,
            };
            let mut changed = 0_i32;
            for row in &self.rows {
                if let Some(secondary) = &secondary {
                    if row.len() != 5 { return Err(BAD_REQUEST); }
                    changed = changed.checked_add(primary.run(&db, &row[..3])?).ok_or(BAD_REQUEST)?;
                    // Both statements use the same identity, and each keeps its own payload.
                    let args = [row[0].clone(), row[1].clone(), row[3].clone(), row[4].clone()];
                    secondary.run(&db, &args)?;
                } else {
                    changed = changed.checked_add(primary.run(&db, row)?).ok_or(BAD_REQUEST)?;
                }
            }
            Ok(changed)
        })
    }
}

fn guard(f: impl FnOnce() -> Result<i32>) -> i32 {
    std::panic::catch_unwind(std::panic::AssertUnwindSafe(f))
        .map_or(CORRUPT, |result| result.unwrap_or_else(|error| error))
}

unsafe fn request<T: serde::de::DeserializeOwned>(input: *const u8, len: usize) -> Result<T> {
    if input.is_null() || !(1..=128 * 1024 * 1024).contains(&len) {
        return Err(BAD_REQUEST);
    }
    serde_json::from_slice(slice::from_raw_parts(input, len)).map_err(|_| BAD_REQUEST)
}

#[no_mangle]
pub unsafe extern "C" fn water_storage_read_v1(
    input: *const u8,
    len: usize,
    cursor: *mut *mut Cursor,
) -> i32 {
    guard(|| {
        let cursor = cursor.as_mut().ok_or(BAD_REQUEST)?;
        *cursor = ptr::null_mut();
        *cursor = Box::into_raw(Box::new(request::<Query>(input, len)?.open()?));
        Ok(OK)
    })
}

#[no_mangle]
pub unsafe extern "C" fn water_storage_next_v1(
    cursor: *mut Cursor,
    ptr: *mut *const u8,
    len: *mut usize,
) -> i32 {
    guard(|| {
        let cursor = cursor.as_mut().ok_or(BAD_REQUEST)?;
        let (ptr, len) = (
            ptr.as_mut().ok_or(BAD_REQUEST)?,
            len.as_mut().ok_or(BAD_REQUEST)?,
        );
        let Some(statement) = &cursor.statement else {
            return Ok(DONE);
        };
        if !statement.read()? {
            cursor.statement = None;
            return Ok(DONE);
        }
        cursor.row.clear();
        statement.row(&mut cursor.row)?;
        *ptr = cursor.row.as_ptr();
        *len = cursor.row.len();
        Ok(ROW)
    })
}

#[no_mangle]
pub unsafe extern "C" fn water_storage_close_v1(cursor: *mut Cursor) {
    if !cursor.is_null() {
        drop(Box::from_raw(cursor));
    }
}

#[no_mangle]
pub unsafe extern "C" fn water_storage_write_v1(
    input: *const u8,
    len: usize,
    changed: *mut i32,
) -> i32 {
    guard(|| {
        *changed.as_mut().ok_or(BAD_REQUEST)? = request::<Mutation>(input, len)?.execute()?;
        Ok(OK)
    })
}
