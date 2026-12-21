//! Windows desktop host. Views share a native event loop and an asynchronous data source.
use serde::{Deserialize, Serialize};
use std::{
    cell::{Cell, UnsafeCell},
    collections::BTreeMap,
    ffi::c_void,
    fs::File,
    io::{BufWriter, Write},
    mem::{size_of, zeroed},
    path::Path,
    ptr::{null, null_mut},
    slice,
    sync::mpsc,
    thread,
    time::{Duration, Instant},
};
use windows_sys::{
    core::PCWSTR,
    w,
    Win32::{
        Foundation::*,
        Graphics::Gdi::*,
        System::LibraryLoader::GetModuleHandleW,
        UI::{
            Controls::{Dialogs::*, *},
            HiDpi::GetDpiForWindow,
            WindowsAndMessaging::*,
        },
    },
};

type Query = extern "C" fn(*mut c_void, *const u8, usize, *mut *mut u8, *mut usize) -> i32;
type Free = extern "C" fn(*mut u8);
type Cancel = extern "C" fn(*mut c_void);

const PAGES: usize = 5;
const NAV: usize = 100;
const REFRESH: usize = 120;
const ACTION: usize = 121;
const SEARCH: usize = 122;
const MORE: usize = 123;
const EXPORT: usize = 124;
const CHART: usize = 125;
const PLAY: usize = 126;
const LOCATE: usize = 127;
const CHAT: usize = 128;
const DETAILS: usize = 129;
const CHECK_UPDATE: usize = 130;
const INSTALL: usize = 131;
const LATER: usize = 132;
const CANCEL_SETTINGS: usize = 133;
const TABS: usize = 140;
const CHOICE: usize = 500;
const TIMER: usize = 1;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Labels {
    title: String,
    pages: [String; PAGES],
    refresh: String,
    report: String,
    open_replay: String,
    track: String,
    save: String,
    loading: String,
    empty: String,
    more: String,
    export: String,
    export_failed: String,
    chart: String,
    play: String,
    locate: String,
    chat: String,
    details: String,
    check_update: String,
    install: String,
    later: String,
    cancel: String,
    teams: String,
    matches: String,
    recent: String,
    overall: String,
    look_up: String,
    startup_notice: Option<String>,
    initial_replay: Option<String>,
    dark: bool,
    test: bool,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Table {
    columns: Vec<String>,
    rows: Vec<Row>,
    title: Option<String>,
    export_columns: Option<Vec<String>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Row {
    key: String,
    cells: Vec<String>,
    export: Option<Vec<String>>,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct View {
    primary: Table,
    secondary: Option<Table>,
    status: Option<String>,
    #[serde(default)]
    unchanged: bool,
    chart: Option<Chart>,
    update: Option<String>,
    auto_install: bool,
    automatic_updates: Option<bool>,
    #[serde(default)]
    close: bool,
    dark: Option<bool>,
    background: Option<u32>,
    font: Option<String>,
    font_size: Option<f64>,
    backdrop: Option<Backdrop>,
    #[serde(default)]
    choices: Vec<Choice>,
    screen: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Choice {
    label: String,
    command: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Backdrop {
    width: i32,
    height: i32,
    pixels: Vec<u32>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Chart {
    title: String,
    labels: Vec<String>,
    series: Vec<Series>,
    #[serde(default)]
    line: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Series {
    name: String,
    values: Vec<f64>,
    color: u32,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Request {
    page: usize,
    history: String,
    replay: String,
    track: String,
    setting: String,
    value: String,
    automatic: bool,
    command: String,
}

struct Job {
    revision: u64,
    request: Request,
}
struct Response {
    revision: u64,
    page: usize,
    view: Option<View>,
    command: String,
}

fn worker(
    queue: mpsc::Receiver<Job>,
    results: mpsc::Sender<Response>,
    state: usize,
    query: Query,
    free: Free,
) {
    let mut deferred = None;
    while let Some(mut job) = deferred.take().or_else(|| queue.recv().ok()) {
        // Drop obsolete navigation requests but preserve explicit setting edits.
        while job.request.setting.is_empty()
            && job.request.track.is_empty()
            && job.request.command.is_empty()
        {
            match queue.try_recv() {
                Ok(newer)
                    if newer.request.setting.is_empty()
                        && newer.request.track.is_empty()
                        && newer.request.command.is_empty() =>
                {
                    job = newer
                }
                Ok(newer) => {
                    deferred = Some(newer);
                    break;
                }
                _ => break,
            }
        }
        let Ok(input) = serde_json::to_vec(&job.request) else {
            continue;
        };
        let mut ptr = null_mut();
        let mut len = 0;
        let rc = query(
            state as *mut c_void,
            input.as_ptr(),
            input.len(),
            &mut ptr,
            &mut len,
        );
        let view = if rc == 0 && !ptr.is_null() && len <= 32 * 1024 * 1024 {
            unsafe { serde_json::from_slice(slice::from_raw_parts(ptr, len)).ok() }
        } else {
            None
        };
        if !ptr.is_null() {
            free(ptr);
        }
        if results
            .send(Response {
                revision: job.revision,
                page: job.request.page,
                view,
                command: job.request.command,
            })
            .is_err()
        {
            break;
        }
    }
}

fn wide(value: &str) -> Vec<u16> {
    value.encode_utf16().chain([0]).collect()
}

unsafe fn text(hwnd: HWND, value: &str) {
    SetWindowTextW(hwnd, wide(value).as_ptr());
}

unsafe fn value(hwnd: HWND) -> String {
    let count = GetWindowTextLengthW(hwnd).clamp(0, 32767);
    let mut buffer = vec![0; count as usize + 1];
    let read = GetWindowTextW(hwnd, buffer.as_mut_ptr(), count + 1).max(0);
    String::from_utf16_lossy(&buffer[..read as usize])
}

struct Shell {
    labels: Labels,
    buttons: [HWND; PAGES],
    heading: HWND,
    refresh: HWND,
    action: HWND,
    cancel_settings: HWND,
    history_tabs: [HWND; 3],
    more: HWND,
    offer: HWND,
    update_now: HWND,
    update_later: HWND,
    input: HWND,
    primary: HWND,
    secondary: HWND,
    primary_label: HWND,
    secondary_label: HWND,
    status: HWND,
    brush: HBRUSH,
    background: u32,
    font: HFONT,
    page: usize,
    revision: u64,
    view_page: usize,
    view: View,
    visible: [Vec<usize>; 2],
    history: String,
    replay: String,
    track: String,
    jobs: mpsc::Sender<Job>,
    results: mpsc::Receiver<Response>,
    tested: usize,
    test_commands: usize,
    test_failed: bool,
    started: Instant,
    next_game_poll: Instant,
    next_update_poll: Instant,
    chart_visible: bool,
    settings_draft: BTreeMap<String, String>,
    setting_key: Option<String>,
    update: Option<String>,
    ignored_update: Option<String>,
    install_countdown: u32,
    install_tick: Instant,
    plot: RECT,
}

impl Shell {
    unsafe fn children(&mut self, window: HWND, instance: HINSTANCE) -> bool {
        let create = |class: PCWSTR, style, id| {
            let control = CreateWindowExW(
                0,
                class,
                w!(""),
                WS_CHILD | WS_VISIBLE | style,
                0,
                0,
                1,
                1,
                window,
                id as HMENU,
                instance,
                null(),
            );
            SendMessageW(
                control,
                WM_SETFONT,
                GetStockObject(DEFAULT_GUI_FONT) as WPARAM,
                0,
            );
            control
        };
        for (i, button) in self.buttons.iter_mut().enumerate() {
            *button = create(w!("BUTTON"), WS_TABSTOP | BS_PUSHBUTTON as u32, NAV + i);
            text(*button, &self.labels.pages[i]);
        }
        self.heading = create(w!("STATIC"), 0, 0);
        self.status = create(w!("STATIC"), 0, 0);
        self.refresh = create(w!("BUTTON"), WS_TABSTOP, REFRESH);
        self.action = create(w!("BUTTON"), WS_TABSTOP, ACTION);
        self.cancel_settings = create(w!("BUTTON"), WS_TABSTOP, CANCEL_SETTINGS);
        text(self.cancel_settings, &self.labels.cancel);
        for (i, (control, label)) in self
            .history_tabs
            .iter_mut()
            .zip([
                &self.labels.matches,
                &self.labels.recent,
                &self.labels.overall,
            ])
            .enumerate()
        {
            *control = create(w!("BUTTON"), WS_TABSTOP, TABS + i);
            text(*control, label);
        }
        self.more = create(w!("BUTTON"), WS_TABSTOP, MORE);
        self.offer = create(w!("STATIC"), 0, 0);
        self.update_now = create(w!("BUTTON"), WS_TABSTOP, INSTALL);
        self.update_later = create(w!("BUTTON"), WS_TABSTOP, LATER);
        text(self.update_now, &self.labels.install);
        text(self.update_later, &self.labels.later);
        self.input = create(
            w!("EDIT"),
            WS_TABSTOP | WS_BORDER | ES_AUTOHSCROLL as u32,
            SEARCH,
        );
        self.primary = create(
            w!("SysListView32"),
            WS_TABSTOP | WS_BORDER | LVS_REPORT | LVS_SINGLESEL | LVS_OWNERDATA,
            0,
        );
        self.secondary = create(
            w!("SysListView32"),
            WS_TABSTOP | WS_BORDER | LVS_REPORT | LVS_SINGLESEL | LVS_OWNERDATA,
            0,
        );
        self.primary_label = create(w!("STATIC"), 0, 0);
        self.secondary_label = create(w!("STATIC"), 0, 0);
        for list in [self.primary, self.secondary] {
            SendMessageW(list, LVM_SETUNICODEFORMAT, 1, 0);
            SendMessageW(
                list,
                LVM_SETEXTENDEDLISTVIEWSTYLE,
                0,
                (LVS_EX_FULLROWSELECT | LVS_EX_DOUBLEBUFFER) as LPARAM,
            );
            if self.labels.dark {
                SendMessageW(list, LVM_SETBKCOLOR, 0, 0x333333);
                SendMessageW(list, LVM_SETTEXTBKCOLOR, 0, 0x333333);
                SendMessageW(list, LVM_SETTEXTCOLOR, 0, 0xf0f0f0);
            }
        }
        text(self.refresh, &self.labels.refresh);
        text(self.more, &self.labels.more);
        self.buttons
            .into_iter()
            .chain([
                self.primary,
                self.secondary,
                self.input,
                self.action,
                self.status,
                self.more,
                self.offer,
            ])
            .all(|control| !control.is_null())
    }

    unsafe fn schedule(&mut self, window: HWND, setting: String, value: String) {
        self.request(window, setting, value, "");
    }

    unsafe fn request(&mut self, window: HWND, setting: String, value: String, command: &str) {
        self.revision += 1;
        text(self.status, &self.labels.loading);
        if self
            .jobs
            .send(Job {
                revision: self.revision,
                request: Request {
                    page: self.page,
                    history: self.history.clone(),
                    replay: self.replay.clone(),
                    track: std::mem::take(&mut self.track),
                    setting,
                    value,
                    automatic: false,
                    command: command.to_owned(),
                },
            })
            .is_err()
        {
            PostMessageW(window, WM_CLOSE, 0, 0);
        }
    }

    unsafe fn navigate(&mut self, window: HWND, page: usize) {
        self.settings_draft.clear();
        self.setting_key = None;
        self.page = page;
        self.view_page = usize::MAX;
        self.view = View::default();
        self.chart_visible = false;
        text(self.heading, &self.labels.pages[page]);
        let action = match page {
            1 => &self.labels.teams,
            2 => &self.labels.open_replay,
            3 => &self.labels.track,
            _ => &self.labels.save,
        };
        text(self.action, action);
        ShowWindow(self.action, if page == 0 { SW_HIDE } else { SW_SHOW });
        text(self.input, "");
        self.update_lists(window);
        self.schedule(window, String::new(), String::new());
    }

    unsafe fn selected(&self) -> Option<&Row> {
        if self.page != self.view_page {
            return None;
        }
        let index = SendMessageW(
            self.primary,
            LVM_GETNEXTITEM,
            usize::MAX,
            LVNI_SELECTED as LPARAM,
        );
        self.visible[0]
            .get(usize::try_from(index).ok()?)
            .and_then(|&i| self.view.primary.rows.get(i))
    }

    unsafe fn command(&mut self, wnd: HWND, id: usize, notification: usize) {
        if (NAV..NAV + PAGES).contains(&id) && notification == 0 {
            self.test_commands += usize::from(self.labels.test);
            self.navigate(wnd, id - NAV);
        } else if id == REFRESH && notification == 0 {
            let command = match self.view.screen.as_deref() {
                Some("teams") => "RefreshTeams",
                Some("recent" | "overall") => "RefreshPersonal",
                _ => "",
            };
            if self.page != 4 {
                self.request(wnd, String::new(), String::new(), command);
            }
        } else if (TABS..TABS + 3).contains(&id) && notification == 0 && self.page == 1 {
            let command = ["HistoryMatches", "HistoryRecent", "HistoryOverall"][id - TABS];
            text(self.input, "");
            self.history.clear();
            self.replay.clear();
            self.request(wnd, String::new(), String::new(), command);
        } else if id == CANCEL_SETTINGS && notification == 0 && self.page == 4 {
            self.settings_draft.clear();
            self.setting_key = None;
            text(self.input, "");
            self.schedule(wnd, String::new(), String::new());
        } else if id == MORE && notification == 0 {
            self.menu(wnd);
        } else if matches!(id, INSTALL | LATER | CHART) && notification == 0 {
            self.run_menu_command(wnd, id);
        } else if id == ACTION && notification == 0 {
            if self.page == 4 {
                if let Ok(edits) = serde_json::to_string(&self.settings_draft) {
                    self.request(wnd, String::new(), edits, "SaveSettings");
                }
                return;
            }
            if self.page == 1 {
                match self.view.screen.as_deref() {
                    Some("recent" | "overall") => {
                        self.request(wnd, String::new(), value(self.input), "SearchPlayer")
                    }
                    Some("teams") if !self.history.is_empty() => self.navigate(wnd, 2),
                    _ => {
                        if let Some(key) = self.selected().map(|row| row.key.clone()) {
                            self.history = key;
                            self.replay.clear();
                            self.request(wnd, String::new(), String::new(), "HistoryTeams");
                        }
                    }
                }
                return;
            }
            if self.page == 2 {
                if let Some(path) = open_replay(wnd, &self.labels.open_replay) {
                    self.replay = path;
                    self.history.clear();
                    self.schedule(wnd, String::new(), String::new());
                }
                return;
            }
            let Some(key) = self.selected().map(|row| row.key.clone()) else {
                return;
            };
            match self.page {
                3 if !key.is_empty() => {
                    self.track = key;
                    self.schedule(wnd, String::new(), String::new());
                }
                _ => {}
            }
        } else if id == SEARCH && notification == EN_CHANGE as usize {
            if self.page == 4 {
                if let Some(key) = self.setting_key.clone() {
                    self.edit_setting(key, value(self.input));
                }
            } else if !matches!(self.view.screen.as_deref(), Some("recent" | "overall")) {
                self.filter();
            }
        }
    }

    unsafe fn edit_setting(&mut self, key: String, value: String) {
        if let Some(index) = self.view.primary.rows.iter().position(|row| row.key == key) {
            self.view.primary.rows[index].cells[1] = value.clone();
            if self.setting_key.as_ref() == Some(&key) && self.view_page == 4 {
                let input = self.input;
                if crate::desktop::value(input) != value {
                    text(input, &value);
                }
            }
            self.settings_draft.insert(key, value);
            SendMessageW(self.primary, LVM_REDRAWITEMS, index, index as LPARAM);
        }
    }

    unsafe fn menu(&mut self, window: HWND) {
        let menu = CreatePopupMenu();
        if menu.is_null() {
            return;
        }
        let item = |id, title: &str| {
            AppendMenuW(menu, MF_STRING, id, wide(title).as_ptr());
        };
        if self.page != 4 {
            item(EXPORT, &self.labels.export);
        }
        if self.view.chart.is_some() {
            item(CHART, &self.labels.chart);
        }
        if self.page == 2 {
            item(PLAY, &self.labels.play);
            item(LOCATE, &self.labels.locate);
            item(CHAT, &self.labels.chat);
            item(DETAILS, &self.labels.details);
        }
        if self.page == 1 && self.view.screen.as_deref() == Some("matches") {
            item(DETAILS, &self.labels.report);
        }
        item(CHECK_UPDATE, &self.labels.check_update);
        if self.update.is_some() {
            item(INSTALL, &self.labels.install);
            item(LATER, &self.labels.later);
        }
        for (index, option) in self.view.choices.iter().take(256).enumerate() {
            item(CHOICE + index, &option.label);
        }
        let mut where_at: RECT = zeroed();
        GetWindowRect(self.more, &mut where_at);
        let clicked = TrackPopupMenu(
            menu,
            TPM_RETURNCMD | TPM_NONOTIFY,
            where_at.left,
            where_at.bottom,
            0,
            window,
            null(),
        ) as usize;
        DestroyMenu(menu);
        self.run_menu_command(window, clicked);
    }

    unsafe fn run_menu_command(&mut self, window: HWND, clicked: usize) {
        if clicked == DETAILS && self.page == 1 {
            if let Some(key) = self.selected().map(|row| row.key.clone()) {
                self.history = key;
                self.replay.clear();
                self.navigate(window, 2);
            }
            return;
        }
        match clicked {
            EXPORT => self.export(window),
            CHART => {
                self.chart_visible = !self.chart_visible;
                self.layout(window);
                InvalidateRect(window, null(), 1);
            }
            LATER => {
                self.ignored_update = self.update.take();
                self.install_countdown = 0;
                self.layout(window);
            }
            PLAY | LOCATE | CHAT | DETAILS | CHECK_UPDATE | INSTALL => {
                let command = match clicked {
                    PLAY => "Play",
                    LOCATE => "Locate",
                    CHAT => "Chat",
                    DETAILS => "Details",
                    INSTALL => "Install",
                    _ => "CheckUpdate",
                };
                if clicked == INSTALL {
                    self.install_countdown = 0;
                }
                self.request(window, String::new(), String::new(), command);
            }
            other if other >= CHOICE => {
                if let Some(command) = self
                    .view
                    .choices
                    .get(other - CHOICE)
                    .map(|item| item.command.clone())
                {
                    if let Some((key, pending)) = command
                        .strip_prefix("Set:")
                        .and_then(|pair| pair.split_once(':'))
                    {
                        self.edit_setting(key.to_owned(), pending.to_owned());
                        return;
                    }
                    let selection = match command.as_str() {
                        "BrowseGame" => {
                            Some((w!("WorldOfWarships.exe\0WorldOfWarships.exe\0"), "GamePath"))
                        }
                        "BrowseBackground" => Some((
                            w!("Images\0*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp\0"),
                            "BackgroundImagePath",
                        )),
                        _ => None,
                    };
                    if let Some((filter, key)) = selection {
                        let caption = self.view.choices[other - CHOICE].label.clone();
                        if let Some(file) = file_dialog(window, &caption, false, filter) {
                            let folder = Path::new(&file).parent();
                            if key != "GamePath" || folder.is_some() {
                                let selected = if key == "GamePath" {
                                    folder.unwrap().to_string_lossy().into_owned()
                                } else {
                                    file
                                };
                                self.edit_setting(key.to_owned(), selected);
                            }
                        }
                    } else {
                        self.request(window, String::new(), String::new(), &command);
                    }
                }
            }
            _ => {}
        }
    }

    unsafe fn export(&self, window: HWND) {
        let Some(path) = file_dialog(window, &self.labels.export, true, w!("CSV\0*.csv\0")) else {
            return;
        };
        let rows = [&self.view.primary]
            .into_iter()
            .chain(self.view.secondary.iter())
            .zip(&self.visible)
            .enumerate()
            .flat_map(|(side, (table, indices))| {
                let header = table.export_columns.as_deref().unwrap_or(&table.columns);
                let same_columns = self.view.primary.export_columns.is_some()
                    && self.view.primary.export_columns == table.export_columns;
                (side == 0 || !same_columns)
                    .then_some(header)
                    .into_iter()
                    .chain(indices.iter().map(|&i| {
                        let row = &table.rows[i];
                        row.export.as_deref().unwrap_or(&row.cells)
                    }))
            });
        match File::create(path).and_then(|file| {
            let mut writer = BufWriter::new(file);
            crate::csv_export::write_rows(rows, &mut writer)?;
            writer.flush()
        }) {
            Ok(()) => text(self.status, &self.labels.export),
            Err(_) => text(self.status, &self.labels.export_failed),
        }
    }

    unsafe fn filter(&mut self) {
        let phrase = if self.page == 4
            || matches!(self.view.screen.as_deref(), Some("recent" | "overall"))
        {
            String::new()
        } else {
            value(self.input).trim().to_lowercase()
        };
        self.visible[0] = selected_rows(&self.view.primary, &phrase);
        self.visible[1] = self
            .view
            .secondary
            .as_ref()
            .map_or_else(Vec::new, |table| selected_rows(table, &phrase));
        for (list, indices) in [self.primary, self.secondary]
            .into_iter()
            .zip(&self.visible)
        {
            SendMessageW(list, LVM_SETITEMCOUNT, indices.len(), 0);
            InvalidateRect(list, null(), 1);
        }
    }

    unsafe fn update_lists(&mut self, window: HWND) {
        for (list, table) in [
            (self.primary, Some(&self.view.primary)),
            (self.secondary, self.view.secondary.as_ref()),
        ] {
            SendMessageW(list, LVM_SETITEMCOUNT, 0, 0);
            let header = SendMessageW(list, LVM_GETHEADER, 0, 0) as HWND;
            if !header.is_null() {
                let columns = SendMessageW(header, HDM_GETITEMCOUNT, 0, 0).clamp(0, 256);
                for _ in 0..columns {
                    SendMessageW(list, LVM_DELETECOLUMN, 0, 0);
                }
            }
            if let Some(table) = table {
                for (i, title) in table.columns.iter().enumerate() {
                    let mut name = wide(title);
                    let column = LVCOLUMNW {
                        mask: LVCF_TEXT | LVCF_WIDTH,
                        cx: if i == 0 { 168 } else { 106 },
                        pszText: name.as_mut_ptr(),
                        ..zeroed()
                    };
                    SendMessageW(list, LVM_INSERTCOLUMNW, i, &column as *const _ as LPARAM);
                }
            }
        }
        self.filter();
        self.layout(window);
    }

    unsafe fn notify(&mut self, window: HWND, event: *const NMHDR) {
        let source = (*event).hwndFrom;
        let Some(table) = [self.primary, self.secondary]
            .into_iter()
            .position(|v| v == source)
        else {
            return;
        };
        match (*event).code {
            LVN_GETDISPINFOW => {
                let event = &mut *(event as *mut NMLVDISPINFOW);
                let Some(&row) = self.visible[table].get(event.item.iItem as usize) else {
                    return;
                };
                let data = if table == 0 {
                    &self.view.primary
                } else if let Some(other) = &self.view.secondary {
                    other
                } else {
                    return;
                };
                if event.item.mask & LVIF_TEXT == 0
                    || event.item.pszText.is_null()
                    || event.item.cchTextMax <= 0
                {
                    return;
                }
                let cell = data.rows[row]
                    .cells
                    .get(event.item.iSubItem as usize)
                    .map_or("", String::as_str);
                let size = event.item.cchTextMax as usize;
                let output = slice::from_raw_parts_mut(event.item.pszText, size);
                let mut written = 0;
                for unit in cell.encode_utf16().take(size - 1) {
                    output[written] = unit;
                    written += 1;
                }
                output[written] = 0;
            }
            NM_DBLCLK if self.page == 1 && self.view.screen.as_deref() == Some("matches") => {
                self.command(window, ACTION, 0)
            }
            LVN_ITEMCHANGED | LVN_ODSTATECHANGED if self.page == 4 => {
                let item = self.selected().and_then(|row| {
                    row.cells
                        .get(1)
                        .map(|entry| (row.key.clone(), entry.clone()))
                });
                if let Some((key, entry)) = item {
                    self.setting_key = Some(key);
                    text(self.input, &entry);
                }
            }
            _ => {}
        }
    }

    unsafe fn layout(&mut self, window: HWND) {
        let mut bounds: RECT = zeroed();
        GetClientRect(window, &mut bounds);
        let scale = GetDpiForWindow(window).max(96) as i32;
        let s = |n| n * scale / 96;
        let width = bounds.right.max(s(540));
        let height = bounds.bottom.max(s(320));
        let left = s(188);
        for (i, button) in self.buttons.iter().enumerate() {
            MoveWindow(
                *button,
                s(10),
                s(20 + 47 * i as i32),
                left - s(20),
                s(38),
                1,
            );
        }
        MoveWindow(self.heading, left, s(14), width - left - s(16), s(24), 1);
        let tab_height = if self.page == 1 { s(34) } else { 0 };
        for (i, tab) in self.history_tabs.into_iter().enumerate() {
            MoveWindow(tab, left + (i as i32) * s(130), s(40), s(126), s(28), 1);
            ShowWindow(tab, if tab_height != 0 { SW_SHOW } else { SW_HIDE });
        }
        MoveWindow(
            self.input,
            left,
            s(47) + tab_height,
            (width - left - s(294)).max(s(100)),
            s(30),
            1,
        );
        MoveWindow(
            self.refresh,
            width - s(286),
            s(45) + tab_height,
            s(88),
            s(34),
            1,
        );
        MoveWindow(self.cancel_settings, width - s(286), s(45), s(88), s(34), 1);
        ShowWindow(self.refresh, if self.page == 4 { SW_HIDE } else { SW_SHOW });
        ShowWindow(
            self.cancel_settings,
            if self.page == 4 { SW_SHOW } else { SW_HIDE },
        );
        MoveWindow(
            self.action,
            width - s(192),
            s(45) + tab_height,
            s(88),
            s(34),
            1,
        );
        MoveWindow(
            self.more,
            width - s(100),
            s(45) + tab_height,
            s(88),
            s(34),
            1,
        );
        if self.page == 1 {
            text(
                self.action,
                match self.view.screen.as_deref() {
                    Some("recent" | "overall") => &self.labels.look_up,
                    Some("teams") => &self.labels.report,
                    _ => &self.labels.teams,
                },
            );
        }
        let area = width - left - s(15);
        let has_two = self.view.secondary.is_some();
        let first_width = if has_two { (area - s(10)) / 2 } else { area };
        let second_x = left + first_width + s(10);
        let labeled = self.view.primary.title.is_some() || has_two;
        let notice = if self.update.is_some() { s(25) } else { 0 };
        text(self.offer, self.update.as_deref().unwrap_or(""));
        MoveWindow(
            self.offer,
            left,
            s(86) + tab_height,
            (area - s(198)).max(s(120)),
            notice,
            1,
        );
        MoveWindow(
            self.update_now,
            width - s(189),
            s(81) + tab_height,
            s(85),
            s(24),
            1,
        );
        MoveWindow(
            self.update_later,
            width - s(96),
            s(81) + tab_height,
            s(83),
            s(24),
            1,
        );
        ShowWindow(self.update_now, if notice != 0 { SW_SHOW } else { SW_HIDE });
        ShowWindow(
            self.update_later,
            if notice != 0 { SW_SHOW } else { SW_HIDE },
        );
        ShowWindow(self.offer, if notice != 0 { SW_SHOW } else { SW_HIDE });
        let top = s(if labeled { 115 } else { 92 }) + notice + tab_height;
        let chart_height = if self.chart_visible && self.view.chart.is_some() {
            s(170)
        } else {
            0
        };
        let bottom = height - s(35) - chart_height;
        self.plot = RECT {
            left,
            top: bottom + s(4),
            right: width - s(15),
            bottom: height - s(35),
        };
        text(
            self.primary_label,
            self.view.primary.title.as_deref().unwrap_or(""),
        );
        text(
            self.secondary_label,
            self.view
                .secondary
                .as_ref()
                .and_then(|table| table.title.as_deref())
                .unwrap_or(""),
        );
        MoveWindow(
            self.primary_label,
            left,
            s(91) + notice + tab_height,
            first_width,
            s(23),
            1,
        );
        MoveWindow(
            self.secondary_label,
            second_x,
            s(91) + notice + tab_height,
            first_width,
            s(23),
            1,
        );
        MoveWindow(
            self.primary,
            left,
            top,
            first_width,
            (bottom - top).max(30),
            1,
        );
        MoveWindow(
            self.secondary,
            second_x,
            top,
            area - first_width - s(10),
            (bottom - top).max(30),
            1,
        );
        ShowWindow(self.secondary, if has_two { SW_SHOW } else { SW_HIDE });
        ShowWindow(
            self.secondary_label,
            if has_two { SW_SHOW } else { SW_HIDE },
        );
        MoveWindow(self.status, left, height - s(29), area, s(23), 1);
    }

    unsafe fn tick(&mut self, window: HWND) {
        if self.labels.test && self.started.elapsed() > Duration::from_secs(15) {
            self.test_failed = true;
            PostMessageW(window, WM_CLOSE, 0, 0);
            return;
        }
        while let Ok(response) = self.results.try_recv() {
            if response.command == "CheckUpdate" || response.command == "Install" {
                if let Some(view) = response.view {
                    let offered = view
                        .update
                        .filter(|update| self.ignored_update.as_ref() != Some(update));
                    if self.update != offered {
                        self.install_countdown = if view.auto_install && offered.is_some() {
                            60
                        } else {
                            0
                        };
                    }
                    self.update = offered;
                    if let Some(status) = view.status {
                        text(self.status, &status);
                    }
                    if view.close {
                        PostMessageW(window, WM_CLOSE, 0, 0);
                    }
                    self.layout(window);
                }
                continue;
            }
            if response.revision != self.revision {
                continue;
            }
            if response.view.as_ref().is_some_and(|view| view.unchanged) {
                continue;
            }
            if response
                .view
                .as_ref()
                .is_some_and(|view| view.primary.columns.is_empty() && view.status.is_some())
                && !response.command.is_empty()
            {
                if let Some(status) = response.view.and_then(|view| view.status) {
                    text(self.status, &status);
                }
                continue;
            }
            self.view_page = response.page;
            self.view = response.view.unwrap_or_default();
            if response.command == "SaveSettings"
                && self.view.screen.as_deref() != Some("settings-error")
            {
                self.settings_draft.clear();
                self.setting_key = None;
                text(self.input, "");
            }
            if self.page == 4 {
                for row in &mut self.view.primary.rows {
                    if let Some(draft) = self.settings_draft.get(&row.key) {
                        row.cells[1] = draft.clone();
                    }
                }
            }
            if self.view.automatic_updates == Some(false) {
                self.install_countdown = 0;
            }
            self.apply_appearance();
            self.update_lists(window);
            InvalidateRect(window, null(), 1);
            let status =
                self.view
                    .status
                    .as_deref()
                    .unwrap_or(if self.view.primary.rows.is_empty() {
                        &self.labels.empty
                    } else {
                        ""
                    });
            let startup_notice = self.labels.startup_notice.take();
            text(self.status, startup_notice.as_deref().unwrap_or(status));
            if self.labels.test {
                if self.view.primary.columns.is_empty() || self.visible[0].is_empty() {
                    self.test_failed = true;
                }
                self.run_menu_command(window, CHART);
                if !self.chart_visible || self.plot.bottom <= self.plot.top {
                    self.test_failed = true;
                }
                self.run_menu_command(window, CHART);
                if self.chart_visible {
                    self.test_failed = true;
                }
                self.tested += 1;
                if self.tested == PAGES {
                    PostMessageW(window, WM_CLOSE, 0, 0);
                } else {
                    PostMessageW(window, WM_COMMAND, NAV + self.tested, 0);
                }
            }
        }
        if self.install_countdown != 0 && self.install_tick <= Instant::now() {
            self.install_tick = Instant::now() + Duration::from_secs(1);
            if GetForegroundWindow() == window {
                self.install_countdown -= 1;
                if self.install_countdown == 0 {
                    self.request(window, String::new(), String::new(), "Install");
                } else if let Some(update) = &self.update {
                    text(
                        self.offer,
                        &format!("{update}  ·  {} s", self.install_countdown),
                    );
                }
            }
        }
        if !self.labels.test && self.next_update_poll <= Instant::now() {
            self.next_update_poll = Instant::now() + Duration::from_secs(3600);
            let _ = self.jobs.send(Job {
                revision: self.revision,
                request: Request {
                    page: self.page,
                    history: String::new(),
                    replay: String::new(),
                    track: String::new(),
                    setting: String::new(),
                    value: String::new(),
                    automatic: true,
                    command: "CheckUpdate".to_owned(),
                },
            });
        }
        if !self.labels.test
            && self.page == 0
            && self.view_page == 0
            && self.next_game_poll <= Instant::now()
        {
            self.next_game_poll = Instant::now() + Duration::from_secs(8);
            self.revision += 1;
            let _ = self.jobs.send(Job {
                revision: self.revision,
                request: Request {
                    page: 0,
                    history: String::new(),
                    replay: String::new(),
                    track: String::new(),
                    setting: String::new(),
                    value: String::new(),
                    automatic: true,
                    command: String::new(),
                },
            });
        }
    }

    unsafe fn apply_appearance(&mut self) {
        if let Some(dark) = self.view.dark {
            self.labels.dark = dark;
        }
        let color =
            self.view
                .background
                .unwrap_or(if self.labels.dark { 0x242424 } else { 0xf5f5f5 });
        self.background = color;
        DeleteObject(self.brush);
        self.brush = CreateSolidBrush(color);
        let face = wide(self.view.font.as_deref().unwrap_or("Segoe UI"));
        let font = CreateFontW(
            -(self.view.font_size.unwrap_or(14.0).clamp(10.0, 22.0) as i32),
            0,
            0,
            0,
            400,
            0,
            0,
            0,
            1,
            0,
            0,
            5,
            0,
            face.as_ptr(),
        );
        if !font.is_null() {
            for control in self
                .buttons
                .into_iter()
                .chain([
                    self.heading,
                    self.refresh,
                    self.action,
                    self.cancel_settings,
                    self.more,
                    self.offer,
                    self.status,
                    self.input,
                    self.primary_label,
                    self.secondary_label,
                    self.primary,
                    self.secondary,
                ])
                .chain(self.history_tabs)
            {
                SendMessageW(control, WM_SETFONT, font as WPARAM, 1);
            }
            if !self.font.is_null() {
                DeleteObject(self.font);
            }
            self.font = font;
        }
        for list in [self.primary, self.secondary] {
            let color = if self.labels.dark { 0x333333 } else { 0xffffff };
            SendMessageW(list, LVM_SETBKCOLOR, 0, color);
            SendMessageW(list, LVM_SETTEXTBKCOLOR, 0, color);
            SendMessageW(
                list,
                LVM_SETTEXTCOLOR,
                0,
                if self.labels.dark { 0xf0f0f0 } else { 0x161616 },
            );
        }
    }

    unsafe fn paint(&self, window: HWND) {
        let mut paint: PAINTSTRUCT = zeroed();
        let dc = BeginPaint(window, &mut paint);
        if self.chart_visible {
            if let Some(chart) = &self.view.chart {
                paint_chart(dc, self.plot, chart, self.labels.dark);
            }
        }
        EndPaint(window, &paint);
    }
}

unsafe fn paint_chart(dc: HDC, rect: RECT, chart: &Chart, dark: bool) {
    let width = rect.right - rect.left;
    let height = rect.bottom - rect.top;
    let count = chart.labels.len().min(120);
    if width < 32 || height < 65 || count == 0 || chart.series.is_empty() {
        return;
    }
    let ink = if dark { 0xf1f1f1 } else { 0x222222 };
    SetTextColor(dc, ink);
    SetBkMode(dc, TRANSPARENT as i32);
    let label = |x, y, text: &str| {
        let text = wide(text);
        TextOutW(dc, x, y, text.as_ptr(), (text.len() - 1) as i32);
    };
    label(rect.left + 10, rect.top + 3, &chart.title);
    let max = chart
        .series
        .iter()
        .flat_map(|item| &item.values)
        .filter(|value| value.is_finite())
        .copied()
        .fold(1.0, f64::max);
    let left = rect.left + 10;
    let bottom = rect.bottom - 28;
    let plot_height = (height - 57).max(8);
    let slot = ((width - 20) / count as i32).max(1);
    for (k, series) in chart.series.iter().enumerate() {
        let color = series.color & 0x00ffffff;
        let brush = CreateSolidBrush(color);
        let pen = CreatePen(PS_SOLID, 2, color);
        let old = if pen.is_null() {
            null_mut()
        } else {
            SelectObject(dc, pen)
        };
        let mut drawing_line = false;
        for (i, value) in series.values.iter().take(count).enumerate() {
            if !value.is_finite() || *value < 0.0 {
                drawing_line = false;
                continue;
            }
            let h = (value / max * f64::from(plot_height)) as i32;
            let x = left + i as i32 * slot;
            if chart.line {
                if drawing_line {
                    LineTo(dc, x + slot / 2, bottom - h);
                } else {
                    MoveToEx(dc, x + slot / 2, bottom - h, null_mut());
                    drawing_line = true;
                }
            } else {
                let bar = ((slot - 2) / chart.series.len() as i32).max(1);
                let x = x + 1 + k as i32 * bar;
                FillRect(
                    dc,
                    &RECT {
                        left: x,
                        right: x + bar,
                        top: bottom - h,
                        bottom,
                    },
                    brush,
                );
            }
        }
        if !old.is_null() {
            SelectObject(dc, old);
        }
        DeleteObject(brush);
        DeleteObject(pen);
        SetTextColor(dc, color);
        label(
            rect.left + 10 + k as i32 * 138,
            rect.bottom - 16,
            &series.name,
        );
    }
    SetTextColor(dc, ink);
    for (i, name) in chart.labels.iter().take(count).enumerate() {
        if slot >= 42 {
            label(
                left + i as i32 * slot,
                bottom + 1,
                &name.chars().take((slot / 8) as usize).collect::<String>(),
            );
        }
    }
}

unsafe fn open_replay(window: HWND, title: &str) -> Option<String> {
    file_dialog(window, title, false, w!("*.wowsreplay\0*.wowsreplay\0"))
}

unsafe fn file_dialog(window: HWND, title: &str, save: bool, filter: PCWSTR) -> Option<String> {
    let title = wide(title);
    let mut filename = vec![0u16; 32768];
    let mut dialog = OPENFILENAMEW {
        lStructSize: size_of::<OPENFILENAMEW>() as u32,
        hwndOwner: window,
        lpstrTitle: title.as_ptr(),
        lpstrFilter: filter,
        lpstrDefExt: if save { w!("csv") } else { null() },
        lpstrFile: filename.as_mut_ptr(),
        nMaxFile: filename.len() as u32,
        Flags: OFN_PATHMUSTEXIST
            | OFN_NOCHANGEDIR
            | if save {
                OFN_OVERWRITEPROMPT
            } else {
                OFN_FILEMUSTEXIST
            },
        ..zeroed()
    };
    if (if save {
        GetSaveFileNameW(&mut dialog)
    } else {
        GetOpenFileNameW(&mut dialog)
    }) == 0
    {
        return None;
    }
    Some(String::from_utf16_lossy(
        &filename[..filename.iter().position(|&c| c == 0)?],
    ))
}

fn selected_rows(table: &Table, phrase: &str) -> Vec<usize> {
    table
        .rows
        .iter()
        .enumerate()
        .filter(|(_, row)| {
            phrase.is_empty()
                || phrase.split_whitespace().all(|term| {
                    row.cells
                        .iter()
                        .any(|cell| cell.to_lowercase().contains(term))
                })
        })
        .map(|(i, _)| i)
        .collect()
}

struct WindowState {
    dispatching: Cell<bool>,
    shell: UnsafeCell<Shell>,
}

unsafe extern "system" fn window_proc(
    window: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    if msg == WM_NCCREATE {
        let creation = &*(lparam as *const CREATESTRUCTW);
        SetWindowLongPtrW(window, GWLP_USERDATA, creation.lpCreateParams as isize);
        return 1;
    }
    if msg == WM_DESTROY {
        KillTimer(window, TIMER);
        PostQuitMessage(0);
        return 0;
    }
    if msg == WM_NCDESTROY {
        SetWindowLongPtrW(window, GWLP_USERDATA, 0);
        return DefWindowProcW(window, msg, wparam, lparam);
    }
    let state = GetWindowLongPtrW(window, GWLP_USERDATA) as *const WindowState;
    let Some(state) = state.as_ref() else {
        return DefWindowProcW(window, msg, wparam, lparam);
    };
    // Native child controls may synchronously notify their parent during updates.
    if state.dispatching.replace(true) {
        return DefWindowProcW(window, msg, wparam, lparam);
    }
    struct Dispatch<'a>(&'a Cell<bool>);
    impl Drop for Dispatch<'_> {
        fn drop(&mut self) {
            self.0.set(false);
        }
    }
    let _dispatch = Dispatch(&state.dispatching);
    let ptr = state.shell.get();
    match msg {
        WM_CREATE => {
            if !(*ptr).children(window, (*(lparam as *const CREATESTRUCTW)).hInstance) {
                return -1;
            }
            if let Some(path) = (*ptr).labels.initial_replay.take() {
                (*ptr).replay = path;
                (*ptr).navigate(window, 2);
            } else {
                (*ptr).navigate(window, 0);
            }
            SetTimer(window, TIMER, 40, None);
        }
        WM_SIZE => (*ptr).layout(window),
        WM_DPICHANGED => {
            let rect = &*(lparam as *const RECT);
            SetWindowPos(
                window,
                null_mut(),
                rect.left,
                rect.top,
                rect.right - rect.left,
                rect.bottom - rect.top,
                SWP_NOZORDER | SWP_NOACTIVATE,
            );
            (*ptr).layout(window);
        }
        WM_COMMAND => (*ptr).command(window, wparam & 65535, wparam >> 16),
        WM_NOTIFY if lparam != 0 => (*ptr).notify(window, lparam as *const NMHDR),
        WM_TIMER => (*ptr).tick(window),
        WM_CTLCOLORSTATIC | WM_CTLCOLOREDIT if (*ptr).labels.dark => {
            SetTextColor(wparam as HDC, 0xf0f0f0);
            SetBkColor(wparam as HDC, (*ptr).background);
            return (*ptr).brush as LRESULT;
        }
        WM_PAINT => (*ptr).paint(window),
        WM_ERASEBKGND => {
            let mut bounds: RECT = zeroed();
            GetClientRect(window, &mut bounds);
            FillRect(wparam as HDC, &bounds, (*ptr).brush);
            if let Some(image) = &(*ptr).view.backdrop {
                if image.width > 0
                    && image.height > 0
                    && (image.width as usize).checked_mul(image.height as usize)
                        == Some(image.pixels.len())
                {
                    let info = BITMAPINFO {
                        bmiHeader: BITMAPINFOHEADER {
                            biSize: size_of::<BITMAPINFOHEADER>() as u32,
                            biWidth: image.width,
                            biHeight: -image.height,
                            biPlanes: 1,
                            biBitCount: 32,
                            biCompression: BI_RGB,
                            ..zeroed()
                        },
                        ..zeroed()
                    };
                    let width = bounds.right - bounds.left;
                    let height = bounds.bottom - bounds.top;
                    if width > 0 && height > 0 {
                        let scale = (width as f64 / image.width as f64)
                            .max(height as f64 / image.height as f64);
                        let scaled = (
                            (image.width as f64 * scale) as i32,
                            (image.height as f64 * scale) as i32,
                        );
                        StretchDIBits(
                            wparam as HDC,
                            (width - scaled.0) / 2,
                            (height - scaled.1) / 2,
                            scaled.0,
                            scaled.1,
                            0,
                            0,
                            image.width,
                            image.height,
                            image.pixels.as_ptr().cast(),
                            &info,
                            DIB_RGB_COLORS,
                            SRCCOPY,
                        );
                    }
                }
            }
            return 1;
        }
        _ => return DefWindowProcW(window, msg, wparam, lparam),
    }
    0
}

#[no_mangle]
pub unsafe extern "C" fn water_desktop_run_v1(
    input: *const u8,
    len: usize,
    query: Query,
    free: Free,
    cancel: Cancel,
    state: usize,
) -> i32 {
    if input.is_null() || len == 0 || len > 65536 {
        return 1;
    }
    let Ok(labels) = serde_json::from_slice::<Labels>(slice::from_raw_parts(input, len)) else {
        return 1;
    };
    InitCommonControlsEx(&INITCOMMONCONTROLSEX {
        dwSize: size_of::<INITCOMMONCONTROLSEX>() as u32,
        dwICC: ICC_LISTVIEW_CLASSES,
    });
    let instance = GetModuleHandleW(null());
    let class = w!("WaterQualityRustDesktop");
    let brush = CreateSolidBrush(0x242424);
    let window_class = WNDCLASSW {
        lpfnWndProc: Some(window_proc),
        hInstance: instance,
        lpszClassName: class,
        hCursor: LoadCursorW(null_mut(), IDC_ARROW),
        hbrBackground: if labels.dark {
            null_mut()
        } else {
            (COLOR_WINDOW + 1) as HBRUSH
        },
        ..zeroed()
    };
    if RegisterClassW(&window_class) == 0 {
        DeleteObject(brush);
        return 1;
    }
    let (jobs, queue) = mpsc::channel();
    let (responses, results) = mpsc::channel();
    let background = thread::spawn(move || worker(queue, responses, state, query, free));
    let state_box = Box::new(WindowState {
        dispatching: Cell::new(false),
        shell: UnsafeCell::new(Shell {
            labels,
            buttons: [null_mut(); PAGES],
            heading: null_mut(),
            refresh: null_mut(),
            action: null_mut(),
            cancel_settings: null_mut(),
            history_tabs: [null_mut(); 3],
            more: null_mut(),
            offer: null_mut(),
            update_now: null_mut(),
            update_later: null_mut(),
            input: null_mut(),
            primary: null_mut(),
            secondary: null_mut(),
            primary_label: null_mut(),
            secondary_label: null_mut(),
            status: null_mut(),
            brush,
            background: 0x242424,
            font: null_mut(),
            page: 0,
            revision: 0,
            view_page: usize::MAX,
            view: View::default(),
            visible: [Vec::new(), Vec::new()],
            history: String::new(),
            replay: String::new(),
            track: String::new(),
            jobs,
            results,
            tested: 0,
            test_commands: 0,
            test_failed: false,
            started: Instant::now(),
            next_game_poll: Instant::now() + Duration::from_secs(8),
            next_update_poll: Instant::now() + Duration::from_secs(2),
            chart_visible: false,
            settings_draft: BTreeMap::new(),
            setting_key: None,
            update: None,
            ignored_update: None,
            install_countdown: 0,
            install_tick: Instant::now(),
            plot: zeroed(),
        }),
    });
    let title = wide(&(*state_box.shell.get()).labels.title);
    let window = CreateWindowExW(
        WS_EX_CONTROLPARENT,
        class,
        title.as_ptr(),
        WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
        CW_USEDEFAULT,
        CW_USEDEFAULT,
        1260,
        760,
        null_mut(),
        null_mut(),
        instance,
        (&*state_box as *const WindowState).cast(),
    );
    let ready = !window.is_null();
    if ready {
        ShowWindow(window, SW_SHOW);
        let mut msg: MSG = zeroed();
        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            if IsDialogMessageW(window, &msg) == 0 {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
    }
    let shell = &*state_box.shell.get();
    let valid = ready
        && (!shell.labels.test
            || !shell.test_failed && shell.tested == PAGES && shell.test_commands == PAGES - 1);
    cancel(state as *mut c_void);
    DeleteObject(shell.brush);
    if !shell.font.is_null() {
        DeleteObject(shell.font);
    }
    drop(state_box);
    let _ = background.join();
    UnregisterClassW(class, instance);
    i32::from(!valid)
}
