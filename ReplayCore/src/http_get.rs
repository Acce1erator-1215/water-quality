//! Statistics transfers with shared clients and bounded response bodies.
use reqwest::{header, redirect, Client, Url};
use std::{ffi::c_void, ptr, slice, sync::OnceLock, time::Duration};
use tokio::{
    runtime::Runtime,
    time::{timeout, Instant},
};

const MAX_BODY: usize = 8_000_000;
const UNAVAILABLE: i32 = -1;
const TIMEOUT: i32 = 1;
const CANCELLED: i32 = 2;
const FAILED: i32 = 3;
const TOO_LARGE: i32 = 4;
type Cancelled = extern "C" fn(*mut c_void) -> i32;

struct HttpClient {
    runtime: Runtime,
    client: Client,
    no_redirects: Client,
}

static HTTP: OnceLock<Option<HttpClient>> = OnceLock::new();

pub(super) fn runtime() -> Option<&'static Runtime> {
    client().map(|http| &http.runtime)
}

fn client() -> Option<&'static HttpClient> {
    HTTP.get_or_init(|| {
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .worker_threads(2)
            .enable_all()
            .build()
            .ok()?;
        let (client, no_redirects) = {
            let _runtime = runtime.enter();
            let builder = || {
                Client::builder()
                    // The host selects this backend only for a direct route.
                    .no_proxy()
                    .http1_only()
                    .referer(false)
                    .retry(reqwest::retry::never())
            };
            let same_origin = builder()
                .redirect(redirect::Policy::custom(|hop| {
                    // Do not bypass the managed proxy decision for another origin.
                    if hop.previous().len() <= 50
                        && hop
                            .previous()
                            .first()
                            .is_some_and(|origin| origin.origin() == hop.url().origin())
                    {
                        hop.follow()
                    } else {
                        hop.stop()
                    }
                }))
                .build()
                .ok()?;
            (
                same_origin,
                builder().redirect(redirect::Policy::none()).build().ok()?,
            )
        };
        Some(HttpClient {
            runtime,
            client,
            no_redirects,
        })
    })
    .as_ref()
}

pub struct Response {
    status: u16,
    body: Vec<u8>,
    content_type: Vec<u8>,
    retry_after: Vec<u8>,
    redirect_target: Vec<u8>,
}

#[repr(C)]
pub struct ResponseView {
    status: i32,
    body: *const u8,
    body_len: usize,
    content_type: *const u8,
    content_type_len: usize,
    retry_after: *const u8,
    retry_after_len: usize,
}

struct Transfer {
    fleet: bool,
    ajax: bool,
    shared_post: bool,
    user_agent: Option<header::HeaderValue>,
}

async fn fetch(clients: &HttpClient, url: Url, transfer: Transfer) -> Result<Response, i32> {
    let intel = transfer.user_agent.is_some();
    let wait = if transfer.shared_post {
        18
    } else if intel {
        10
    } else {
        12
    };
    let max_body = if transfer.shared_post || intel {
        2_000_000
    } else {
        MAX_BODY
    };
    let deadline = Instant::now() + Duration::from_secs(wait);
    let mut request = if transfer.shared_post {
        clients.no_redirects.post(url).body(Vec::new())
    } else {
        clients.client.get(url)
    };
    if let Some(agent) = transfer.user_agent {
        request = request.header(header::USER_AGENT, agent);
    }
    if transfer.ajax {
        request = request.header("X-Requested-With", "XMLHttpRequest");
    }
    let mut response = tokio::time::timeout_at(deadline, request.send())
        .await
        .map_err(|_| TIMEOUT)?
        .map_err(|_| FAILED)?;
    let status = response.status();
    let headers = response.headers();
    let header_bytes = |name| {
        headers
            .get(name)
            .filter(|h| h.as_bytes().len() <= 8192)
            .map(|h| h.as_bytes().to_vec())
            .unwrap_or_default()
    };
    let mut result = Response {
        status: status.as_u16(),
        body: Vec::new(),
        content_type: header_bytes(header::CONTENT_TYPE),
        retry_after: header_bytes(header::RETRY_AFTER),
        redirect_target: match status.as_u16() {
            300 | 301 | 302 | 303 | 307 | 308 if !transfer.shared_post => headers
                .get(header::LOCATION)
                .and_then(|value| value.to_str().ok())
                .and_then(|value| response.url().join(value).ok())
                .filter(|next| {
                    next.origin() != response.url().origin()
                        && (next.scheme() == "https"
                            || response.url().scheme() == "http" && next.scheme() == "http")
                        && next.username().is_empty()
                        && next.password().is_none()
                        && next.as_str().len() <= 8192
                })
                .map(|next| next.as_str().as_bytes().to_vec())
                .unwrap_or_default(),
            _ => Vec::new(),
        },
    };
    if !result.redirect_target.is_empty() || transfer.fleet && !status.is_success() {
        return Ok(result);
    }
    if response
        .content_length()
        .is_some_and(|length| length > max_body as u64)
    {
        return Err(TOO_LARGE);
    }
    let deadline = if transfer.fleet {
        Instant::now() + Duration::from_secs(45)
    } else {
        deadline
    };
    timeout(deadline.saturating_duration_since(Instant::now()), async {
        while let Some(chunk) = response.chunk().await.map_err(|_| FAILED)? {
            if chunk.len() > max_body - result.body.len() {
                return Err(TOO_LARGE);
            }
            result.body.extend_from_slice(&chunk);
        }
        Ok(result)
    })
    .await
    .map_err(|_| TIMEOUT)?
}

#[no_mangle]
pub unsafe extern "C" fn water_stats_get_v1(
    url: *const u8,
    length: usize,
    flags: u32,
    stop: Option<Cancelled>,
    state: *mut c_void,
    output: *mut *mut Response,
) -> i32 {
    if flags & !3 != 0 {
        return UNAVAILABLE;
    }
    let transfer = Transfer {
        fleet: flags & 1 != 0,
        ajax: flags & 2 != 0,
        shared_post: false,
        user_agent: None,
    };
    send(url, length, transfer, stop, state, output)
}

#[no_mangle]
pub unsafe extern "C" fn water_stats_send_v2(
    url: *const u8,
    length: usize,
    profile: u32,
    agent: *const u8,
    agent_len: usize,
    stop: Option<Cancelled>,
    state: *mut c_void,
    output: *mut *mut Response,
) -> i32 {
    let user_agent = match profile {
        1 if agent_len == 0 => None,
        2 if !agent.is_null() && (1..=256).contains(&agent_len) => {
            match header::HeaderValue::from_bytes(slice::from_raw_parts(agent, agent_len)) {
                Ok(value) => Some(value),
                Err(_) => return UNAVAILABLE,
            }
        }
        _ => return UNAVAILABLE,
    };
    let transfer = Transfer {
        fleet: false,
        ajax: false,
        shared_post: profile == 1,
        user_agent,
    };
    send(url, length, transfer, stop, state, output)
}

unsafe fn send(
    url: *const u8,
    length: usize,
    transfer: Transfer,
    stop: Option<Cancelled>,
    state: *mut c_void,
    output: *mut *mut Response,
) -> i32 {
    if url.is_null() || output.is_null() || !(1..=16384).contains(&length) {
        return UNAVAILABLE;
    }
    ptr::write(output, ptr::null_mut());
    let url = match std::str::from_utf8(slice::from_raw_parts(url, length))
        .ok()
        .and_then(|s| Url::parse(s).ok())
    {
        Some(url)
            if url.scheme() == "https"
                || url.scheme() == "http" && url.host_str() == Some("127.0.0.1") =>
        {
            url
        }
        _ => return UNAVAILABLE,
    };
    if !url.username().is_empty() || url.password().is_some() {
        return UNAVAILABLE;
    }
    let Some(client) = client() else {
        return UNAVAILABLE;
    };
    let Some(stop) = stop else {
        return UNAVAILABLE;
    };
    if stop(state) != 0 {
        return CANCELLED;
    }
    let result = client.runtime.block_on(async {
        tokio::select! {
            biased;
            _ = async {
                while stop(state) == 0 {
                    tokio::time::sleep(Duration::from_millis(20)).await;
                }
            } => Err(CANCELLED),
            result = fetch(client, url, transfer) => result,
        }
    });
    match result {
        Ok(response) => {
            ptr::write(output, Box::into_raw(Box::new(response)));
            0
        }
        Err(rc) => rc,
    }
}

#[no_mangle]
pub unsafe extern "C" fn water_stats_response_v1(
    response: *const Response,
    view: *mut ResponseView,
) {
    let response = &*response;
    ptr::write(
        view,
        ResponseView {
            status: i32::from(response.status),
            body: response.body.as_ptr(),
            body_len: response.body.len(),
            content_type: response.content_type.as_ptr(),
            content_type_len: response.content_type.len(),
            retry_after: response.retry_after.as_ptr(),
            retry_after_len: response.retry_after.len(),
        },
    );
}

#[no_mangle]
pub unsafe extern "C" fn water_stats_redirect_v1(
    response: *const Response,
    length: *mut usize,
) -> *const u8 {
    let target = &(*response).redirect_target;
    ptr::write(length, target.len());
    target.as_ptr()
}

#[no_mangle]
pub unsafe extern "C" fn water_stats_free_v1(response: *mut Response) {
    drop(Box::from_raw(response));
}
