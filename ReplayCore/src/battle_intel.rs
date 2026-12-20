//! Decode the Battle Intel chart and table formats. No HTTP or UI dependencies.
use crate::{
    calendar::valid_date,
    online_recent::{recent_reply, whole_count},
};
use html_escape::decode_html_entities;
use regex_lite::Regex;
use serde::{Deserialize, Serialize};
use std::{
    borrow::Cow,
    collections::{HashMap, HashSet},
    sync::LazyLock,
};

static CHART: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r#"(?s)<svg class="trend-chart"[^>]*aria-label="([^"]+)"[^>]*>(.*?)</svg>"#).unwrap()
});
static POINT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"<title>([^<]*)</title>").unwrap());
static DAY: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"^Played [A-Z][a-z]{2} ([0-9]{1,2} [A-Z][a-z]{2}) \(nightly update of [^)]+\)$")
        .unwrap()
});
static WEEK: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"^Week of [0-9]{1,2} [A-Z][a-z]{2}: nightly updates ([0-9]{1,2} [A-Z][a-z]{2})[–-]([0-9]{1,2} [A-Z][a-z]{2})$").unwrap()
});
static TAG: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"<[^>]*>").unwrap());
static TABLE: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?s)<table\b[^>]*>(.*?)</table>").unwrap());
static ROW: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<tr\b[^>]*>(.*?)</tr>").unwrap());
static HEADER: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?s)<th\b[^>]*>(.*?)</th>").unwrap());
static CELL: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<td\b[^>]*>(.*?)</td>").unwrap());
static MONTH_ROW: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<tr>.*?</tr>").unwrap());
static MONTH_CELL: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?s)<td>(.*?)</td>").unwrap());
static EXACT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"title="([0-9,]+)""#).unwrap());
static SHIP_LINK: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"/GlobalReports/Ship/([0-9]+)").unwrap());
static ACCOUNT_SHIP_LINK: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r#"/GlobalReports/Player/([0-9]+)/Ship/([0-9]+)""#).unwrap());

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Request {
    html: String,
    #[serde(flatten)]
    kind: Kind,
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Kind {
    Chart {
        today: i32,
        latest: i32,
        latest_year: u32,
        weekly: bool,
    },
    Ships,
    Month {
        account: String,
        title: String,
        month: i32,
    },
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Bucket {
    from: i32,
    to: i32,
    battles: i64,
    win_rate: Option<f64>,
    damage: Option<f64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct ShipRow<'a> {
    id: &'a str,
    battles: i64,
    frags: Option<i64>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct MonthlyShip<'a> {
    id: &'a str,
    month: i32,
    battles: i64,
    wins: i64,
    avg_damage: i64,
    frags: i64,
}

fn number(raw: &str, decimal: bool, grouped: bool) -> Option<Cow<'_, str>> {
    let raw = raw.trim_end_matches('\0');
    if !raw.as_bytes().iter().any(u8::is_ascii_digit) {
        return None;
    }
    let mut after_decimal = false;
    for (i, b) in raw.bytes().enumerate() {
        match b {
            b'0'..=b'9' => {}
            b'.' if decimal && !after_decimal => after_decimal = true,
            b',' if grouped && !after_decimal && i > 0 => {}
            _ => return None,
        }
    }
    Some(if raw.contains(',') {
        Cow::Owned(raw.replace(',', ""))
    } else {
        Cow::Borrowed(raw)
    })
}

fn integer(raw: &str) -> Option<i64> {
    number(raw, false, true)?.parse().ok()
}

fn decimal(raw: &str, grouped: bool) -> Option<f64> {
    let value: f64 = number(raw, true, grouped)?.parse().ok()?;
    value.is_finite().then_some(value)
}

fn ship_id(value: &str) -> bool {
    !value.starts_with('0') && value.parse::<u32>().is_ok_and(|id| id > 0)
}

fn strip_tags(value: &str, decode: bool) -> String {
    let plain = TAG.replace_all(value, "");
    if decode {
        decode_html_entities(&plain).trim().to_owned()
    } else {
        plain.trim().to_owned()
    }
}

fn date(label: &str, latest: i32, latest_year: u32) -> Option<(i32, u32)> {
    let (day, name) = label.split_once(' ')?;
    let day: u32 = day.parse().ok()?;
    let month = [
        "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
    ]
    .iter()
    .position(|&entry| entry == name)? as u32
        + 1;
    const MONTH_START: [u32; 12] = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334];
    for year in [latest_year, latest_year.saturating_sub(1)] {
        if year < 1000 || !valid_date(year, month, day) {
            continue;
        }
        let years = year - 1;
        let leap = valid_date(year, 2, 29) && month > 2;
        let number = (years * 365 + years / 4 - years / 100
            + years / 400
            + MONTH_START[(month - 1) as usize]
            + day
            - 1
            + u32::from(leap)) as i32;
        if number <= latest {
            return Some((number, year));
        }
    }
    None
}

fn metric(html: &str, name: &str) -> Vec<(String, f64)> {
    let split = format!(" · {name}: ");
    let mut result = Vec::new();
    let mut indexes = HashMap::new();
    for point in POINT.captures_iter(html) {
        let label = decode_html_entities(point.get(1).map_or("", |m| m.as_str()));
        let Some((label, raw)) = label.rsplit_once(&split) else {
            continue;
        };
        let Some(value) = decimal(raw.trim_end_matches('%'), true) else {
            continue;
        };
        let index = *indexes.entry(label.to_owned()).or_insert(result.len());
        if index == result.len() {
            result.push((label.to_owned(), value));
        } else {
            result[index].1 = value;
        }
    }
    result
}

fn chart(html: &str, today: i32, latest: i32, latest_year: u32, weekly: bool) -> Vec<Bucket> {
    let suffix = if weekly { "week" } else { "day" };
    let names =
        ["Battles", "Win rate", "Average damage"].map(|name| format!("{name} · per {suffix}"));
    let mut charts = [None; 3];
    for svg in CHART.captures_iter(html) {
        let name = decode_html_entities(svg.get(1).unwrap().as_str());
        if let Some(index) = names.iter().position(|wanted| wanted == name.as_ref()) {
            charts[index].get_or_insert_with(|| svg.get(2).unwrap().as_str());
        }
    }
    let wins: HashMap<_, _> = metric(charts[1].unwrap_or_default(), "Win rate")
        .into_iter()
        .collect();
    let damage: HashMap<_, _> = metric(charts[2].unwrap_or_default(), "Avg damage")
        .into_iter()
        .collect();
    let mut buckets: Vec<_> = metric(charts[0].unwrap_or_default(), "Battles")
        .into_iter()
        .filter_map(|(label, count)| {
            if !(0.0..=f64::from(i32::MAX)).contains(&count) || count.fract() != 0.0 {
                return None;
            }
            let (first, last) = if weekly {
                let groups = WEEK.captures(&label)?;
                (Some(groups.get(1)?.as_str()), groups.get(2)?.as_str())
            } else {
                let groups = DAY.captures(&label)?;
                (None, groups.get(1)?.as_str())
            };
            let (end, year) = date(last, latest, latest_year)?;
            let (from, to) = if weekly {
                (
                    first
                        .and_then(|label| date(label, end, year))
                        .map_or(end, |(day, _)| day - 1),
                    end - 1,
                )
            } else {
                (end, end)
            };
            (from <= to && from <= today).then(|| Bucket {
                from,
                to,
                battles: count as i64,
                win_rate: wins
                    .get(&label)
                    .copied()
                    .filter(|rate| (0.0..=100.0).contains(rate)),
                damage: damage.get(&label).copied().filter(|value| *value >= 0.0),
            })
        })
        .collect();
    buckets.sort_by_key(|bucket| bucket.from);
    buckets
}

fn ships(html: &str) -> Vec<ShipRow<'_>> {
    let Some(table) = TABLE
        .find_iter(html)
        .map(|m| m.as_str())
        .find(|table| table.contains("Avg Frags") && table.contains("/GlobalReports/Ship/"))
    else {
        return Vec::new();
    };
    let headers: Vec<_> = HEADER
        .captures_iter(table)
        .map(|m| strip_tags(&m[1], true))
        .collect();
    let (Some(battles), Some(frags)) = (
        headers.iter().position(|h| h == "Battles"),
        headers.iter().position(|h| h == "Avg Frags"),
    ) else {
        return Vec::new();
    };
    let mut seen = HashSet::new();
    ROW.captures_iter(table)
        .filter_map(|row| {
            let row = row.get(0)?.as_str();
            let id = SHIP_LINK.captures(row)?.get(1)?.as_str();
            if !ship_id(id) {
                return None;
            }
            let cells: Vec<_> = CELL
                .captures_iter(row)
                .map(|m| strip_tags(&m[1], true))
                .collect();
            let count = integer(cells.get(battles)?)?;
            let rate = decimal(cells.get(frags)?, false);
            (count > 0 && seen.insert(id)).then(|| ShipRow {
                id,
                battles: count,
                frags: rate.and_then(|value| whole_count(count, value, 0.005)),
            })
        })
        .collect()
}

fn monthly<'a>(html: &'a str, account: &str, title: &str, month: i32) -> Vec<MonthlyShip<'a>> {
    if !html.contains(&format!("{title} | Battle Intel</title>")) {
        return Vec::new();
    }
    MONTH_ROW
        .find_iter(html)
        .filter_map(|row| {
            let row = row.as_str();
            let link = ACCOUNT_SHIP_LINK
                .captures_iter(row)
                .find(|link| link.get(1).is_some_and(|id| id.as_str() == account))?;
            let id = link.get(2)?.as_str();
            if !ship_id(id) {
                return None;
            }
            let cells: Vec<_> = MONTH_CELL
                .captures_iter(row)
                .map(|m| m.get(1).unwrap().as_str())
                .collect();
            let [_, _, count, wr, _, damage, frags, _] = cells.as_slice() else {
                return None;
            };
            let battles: i64 = count.trim().parse().ok()?;
            let rate = decimal(strip_tags(wr, false).trim_end_matches('%'), false)?;
            let exact = EXACT.captures(damage);
            let avg_damage = if let Some(value) = exact {
                integer(&value[1])?
            } else {
                integer(&strip_tags(damage, false))?
            };
            let kills = decimal(&strip_tags(frags, false), false)?;
            if !(1..=100_000).contains(&battles)
                || !(0.0..=100.0).contains(&rate)
                || !(0..=10_000_000).contains(&avg_damage)
                || !(0.0..=100.0).contains(&kills)
            {
                return None;
            }
            Some(MonthlyShip {
                id,
                month,
                battles,
                wins: whole_count(battles, rate / 100.0, 0.00005)?,
                avg_damage,
                frags: whole_count(battles, kills, 0.005)?,
            })
        })
        .collect()
}

#[no_mangle]
unsafe extern "C" fn water_battle_intel_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |data| {
        let request: Request = serde_json::from_slice(data).ok()?;
        match request.kind {
            Kind::Chart {
                today,
                latest,
                latest_year,
                weekly,
            } => serde_json::to_vec(&chart(&request.html, today, latest, latest_year, weekly)).ok(),
            Kind::Ships => serde_json::to_vec(&ships(&request.html)).ok(),
            Kind::Month {
                account,
                title,
                month,
            } => serde_json::to_vec(&monthly(&request.html, &account, &title, month)).ok(),
        }
    })
}
