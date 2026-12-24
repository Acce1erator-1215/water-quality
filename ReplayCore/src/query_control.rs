//! Admission and retry policy shared by foreground account queries and fleet downloads.
use std::{
    ffi::c_void,
    ptr,
    sync::{Arc, OnceLock},
    time::Duration,
};
use tokio::{
    sync::{OwnedSemaphorePermit, Semaphore},
    time::sleep,
};

static REQUESTS: OnceLock<Arc<Semaphore>> = OnceLock::new();
static FLEETS: OnceLock<Arc<Semaphore>> = OnceLock::new();

pub struct Permit {
    _permit: OwnedSemaphorePermit,
}

type Stop = extern "C" fn(*mut c_void) -> i32;
type Completed = extern "C" fn(*mut c_void, *mut Permit);

#[no_mangle]
pub extern "C" fn water_query_acquire_v1(
    kind: u32,
    delay: u32,
    stop: Stop,
    completed: Completed,
    state: usize,
) -> i32 {
    let gate = match kind {
        0 => REQUESTS.get_or_init(|| Arc::new(Semaphore::new(12))),
        1 => FLEETS.get_or_init(|| Arc::new(Semaphore::new(4))),
        _ => return -1,
    };
    acquire(Arc::clone(gate), delay, stop, completed, state)
}

pub struct Queue(Arc<Semaphore>);

#[no_mangle]
pub extern "C" fn water_query_queue_open_v1(limit: u32) -> *mut Queue {
    if !(1..=12).contains(&limit) {
        return ptr::null_mut();
    }
    Box::into_raw(Box::new(Queue(Arc::new(Semaphore::new(limit as usize)))))
}

#[no_mangle]
pub unsafe extern "C" fn water_query_queue_enter_v1(
    queue: *const Queue,
    stop: Stop,
    completed: Completed,
    state: usize,
) -> i32 {
    let Some(queue) = queue.as_ref() else {
        return -1;
    };
    acquire(Arc::clone(&queue.0), 0, stop, completed, state)
}

#[no_mangle]
pub unsafe extern "C" fn water_query_queue_close_v1(queue: *mut Queue) {
    if !queue.is_null() {
        drop(Box::from_raw(queue));
    }
}

fn acquire(
    gate: Arc<Semaphore>,
    delay: u32,
    stop: Stop,
    completed: Completed,
    state: usize,
) -> i32 {
    let Some(runtime) = crate::http_get::runtime() else {
        return -1;
    };
    runtime.spawn(async move {
        let wait = async {
            if delay != 0 {
                sleep(Duration::from_millis(u64::from(delay))).await;
            }
            gate.acquire_owned().await.ok()
        };
        let cancelled = async {
            while stop(state as *mut c_void) == 0 {
                sleep(Duration::from_millis(20)).await;
            }
        };
        let acquired = tokio::select! { biased; _ = cancelled => None, result = wait => result };
        let permit = acquired.map_or(ptr::null_mut(), |permit| {
            Box::into_raw(Box::new(Permit { _permit: permit }))
        });
        completed(state as *mut c_void, permit);
    });
    0
}

#[no_mangle]
pub unsafe extern "C" fn water_query_release_v1(permit: *mut Permit) {
    if !permit.is_null() {
        drop(Box::from_raw(permit));
    }
}

#[no_mangle]
pub extern "C" fn water_query_retry_v1(
    attempt: u32,
    status: i32,
    jitter: u32,
    retry_after_ms: i64,
) -> i32 {
    if status == 429 && retry_after_ms > 30_000 {
        return -2;
    }
    if attempt >= 2 || !matches!(status, 0 | 408 | 429 | 500..=999) {
        return -1;
    }
    let delay = i64::from((500 << attempt) + jitter.min(249));
    delay.max(if status == 429 { retry_after_ms } else { 0 }) as i32
}
