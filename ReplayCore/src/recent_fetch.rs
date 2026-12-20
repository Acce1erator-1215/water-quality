//! Battle Intel request order, shared concurrency limit and retry policy.
use crate::{calendar::valid_date, http_get, online_recent::recent_reply, MAX_ACCOUNT_ID};
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeSet, HashSet},
    time::Duration,
};
use tokio::{sync::Semaphore, task::JoinSet, time::sleep};

const MODES: [&str; 3] = ["pvp_solo", "pvp_div2", "pvp_div3"];
const MAX_REQUESTS: usize = 32_768;
const CONCURRENCY: usize = 6;
static REQUESTS: Semaphore = Semaphore::const_new(CONCURRENCY);

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Plan {
    Charts {
        account: String,
    },
    Ships {
        account: String,
        candidates: Vec<ShipCandidates>,
    },
    Months {
        account: String,
        ends: Vec<i32>,
    },
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct ShipCandidates {
    name: String,
    ids: Vec<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Page {
    url: String,
    mode_index: usize,
    id: String,
    month: Option<i32>,
}

fn month_for_day(day: i32) -> Option<(i32, u32, u32)> {
    // DateOnly starts on 0001-01-01 and the monthly card uses the next nightly boundary.
    let next = u32::try_from(day.checked_add(1)?).ok()?;
    if next > 3_652_058 {
        return None;
    }
    let year_start = |year: u32| {
        let years = year - 1;
        years * 365 + years / 4 - years / 100 + years / 400
    };
    let mut year = 1 + next / 366;
    while year_start(year + 1) <= next {
        year += 1;
    }
    let mut begin = year_start(year);
    for month in 1..=12 {
        let days = if month == 2 {
            if valid_date(year, 2, 29) {
                29
            } else {
                28
            }
        } else if valid_date(year, month, 31) {
            31
        } else {
            30
        };
        if next < begin + days {
            return Some((begin as i32, year, month));
        }
        begin += days;
    }
    None
}

fn plan(request: Plan) -> Option<Vec<Page>> {
    let account = match &request {
        Plan::Charts { account } | Plan::Ships { account, .. } | Plan::Months { account, .. } => {
            account
        }
    };
    let id = account.parse::<u64>().ok()?;
    if !(1..=MAX_ACCOUNT_ID).contains(&id) || account != &id.to_string() {
        return None;
    }
    let root = format!("https://api.battleintel.net/GlobalReports/Player/{id}");
    let mut pages = Vec::new();
    match request {
        Plan::Charts { .. } => {
            for (mode_index, mode) in MODES.into_iter().enumerate() {
                for period in ["day", "week"] {
                    pages.push(Page {
                        url: format!("{root}?mode={mode}&period={period}"),
                        mode_index,
                        id: mode.to_owned(),
                        month: None,
                    });
                }
            }
        }
        Plan::Ships { candidates, .. } => {
            for (mode_index, mode) in candidates.into_iter().enumerate() {
                let mut seen = HashSet::new();
                if !MODES.contains(&mode.name.as_str()) {
                    return None;
                }
                for id in &mode.ids {
                    if !id
                        .parse::<u32>()
                        .is_ok_and(|value| value > 0 && value.to_string() == *id)
                        || !seen.insert(id)
                    {
                        continue;
                    }
                    pages.push(Page {
                        url: format!("{root}/Ship/{id}?mode={}", mode.name),
                        mode_index,
                        id: id.clone(),
                        month: None,
                    });
                }
            }
        }
        Plan::Months { ends, .. } => {
            let months: BTreeSet<_> = ends.into_iter().filter_map(month_for_day).collect();
            for (begin, year, month) in months.into_iter().rev().take(3) {
                pages.push(Page {
                    url: format!("{root}/Month/{year:04}-{month:02}"),
                    mode_index: 0,
                    id: String::new(),
                    month: Some(begin),
                });
            }
        }
    }
    (pages.len() <= MAX_REQUESTS).then_some(pages)
}

#[no_mangle]
pub unsafe extern "C" fn water_recent_plan_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let pages = plan(serde_json::from_slice(bytes).ok()?)?;
        serde_json::to_vec(&pages).ok()
    })
}

type Attempt = extern "C" fn(usize) -> i32;
type Stop = extern "C" fn() -> i32;
const FAILED: i32 = -1;
const CANCELLED: i32 = -2;
const FATAL: i32 = -3;

async fn stopped(stop: Stop) {
    while stop() == 0 {
        sleep(Duration::from_millis(20)).await;
    }
}

async fn fetch(index: usize, attempt: Attempt, stop: Stop) -> i32 {
    for round in 0..2 {
        let permit = tokio::select! {
            biased;
            _ = stopped(stop) => return CANCELLED,
            permit = REQUESTS.acquire() => permit,
        };
        let Ok(permit) = permit else {
            return FATAL;
        };
        // Keep the callback alive until it returns, including on cancellation.
        let result = tokio::task::spawn_blocking(move || {
            if stop() != 0 {
                CANCELLED
            } else {
                attempt(index)
            }
        })
        .await
        .unwrap_or(FATAL);
        drop(permit);
        if round == 1 || !retryable(result) {
            return result;
        }
        tokio::select! {
            biased;
            _ = stopped(stop) => return CANCELLED,
            _ = sleep(Duration::from_millis(450)) => (),
        }
    }
    FAILED
}

fn retryable(result: i32) -> bool {
    result == FAILED || result > 0 && (!(400..500).contains(&result) || result == 429)
}

#[no_mangle]
pub extern "C" fn water_recent_run_v1(
    count: usize,
    attempt: Option<Attempt>,
    stop: Option<Stop>,
) -> i32 {
    let (Some(runtime), Some(attempt), Some(stop)) = (http_get::runtime(), attempt, stop) else {
        return FAILED;
    };
    if count > MAX_REQUESTS {
        return FAILED;
    }
    runtime.block_on(async {
        let mut tasks = JoinSet::new();
        let mut pending = 0..count;
        for index in pending.by_ref().take(CONCURRENCY * 2) {
            tasks.spawn(fetch(index, attempt, stop));
        }
        let mut fatal = false;
        while let Some(result) = tasks.join_next().await {
            fatal |= matches!(result, Ok(FATAL) | Err(_));
            if !fatal && stop() == 0 {
                if let Some(index) = pending.next() {
                    tasks.spawn(fetch(index, attempt, stop));
                }
            }
        }
        if stop() != 0 {
            CANCELLED
        } else if fatal {
            FATAL
        } else {
            0
        }
    })
}
