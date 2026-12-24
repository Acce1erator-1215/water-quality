//! Imported history, daily lists and summaries for the local history window.
use crate::{
    calendar::valid_date, online_recent::recent_reply, rating, replay_metadata::resolve_group,
};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::HashMap;

const DAY_TICKS: i64 = 864_000_000_000;

fn number(bytes: &[u8]) -> Option<u32> {
    bytes.iter().try_fold(0_u32, |n, &digit| {
        digit
            .checked_sub(b'0')
            .filter(|&d| d <= 9)
            .and_then(|d| n.checked_mul(10)?.checked_add(u32::from(d)))
    })
}

pub(super) fn day_number(bytes: &[u8]) -> Option<i32> {
    if bytes.len() != 10 {
        return None;
    }
    let (year, month, day) = match (bytes[2], bytes[4], bytes[5], bytes[7]) {
        (_, b'-', _, b'-') | (_, b'.', _, b'.') => (
            number(&bytes[..4])?,
            number(&bytes[5..7])?,
            number(&bytes[8..])?,
        ),
        (b'.', _, b'.', _) => (
            number(&bytes[6..])?,
            number(&bytes[3..5])?,
            number(&bytes[..2])?,
        ),
        _ => return None,
    };
    if !valid_date(year, month, day) {
        return None;
    }
    let years = year - 1;
    let start = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334][month as usize - 1];
    Some(
        (years * 365 + years / 4 - years / 100 + years / 400 + start + day - 1
            + u32::from(month > 2 && valid_date(year, 2, 29))) as i32,
    )
}

pub(super) fn timestamp(bytes: &[u8]) -> Option<i64> {
    if bytes.len() != 19
        || bytes[13] != b':'
        || bytes[16] != b':'
        || !(bytes[10] == b' ' || bytes[10] == b'T' && bytes[4] == b'-')
    {
        return None;
    }
    let day = i64::from(day_number(&bytes[..10])?);
    let (h, m, s) = (
        number(&bytes[11..13])?,
        number(&bytes[14..16])?,
        number(&bytes[17..19])?,
    );
    if h > 23 || m > 59 || s > 59 {
        return None;
    }
    Some(day * DAY_TICKS + i64::from(h * 3600 + m * 60 + s) * 10_000_000)
}

#[no_mangle]
pub unsafe extern "C" fn water_history_date_v1(input: *const u16, len: usize, full: u32) -> i64 {
    if input.is_null() || len < 10 {
        return -1;
    }
    let width = if full == 1 {
        if len != 19 {
            return -1;
        }
        19
    } else {
        if len > 10 && !matches!(*input.add(10), 32 | 84) {
            return -1;
        }
        10
    };
    let mut bytes = [0; 19];
    for (dest, &unit) in bytes
        .iter_mut()
        .zip(std::slice::from_raw_parts(input, width))
    {
        let Ok(byte) = u8::try_from(unit) else {
            return -1;
        };
        *dest = byte;
    }
    if full == 1 {
        timestamp(&bytes).unwrap_or(-1)
    } else {
        day_number(&bytes[..10]).map_or(-1, i64::from)
    }
}

fn known(value: &str) -> bool {
    matches!(value, "win" | "loss" | "draw")
}
fn random(value: &str) -> bool {
    value.eq_ignore_ascii_case("pvp")
}

#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Results {
    wins: usize,
    losses: usize,
    draws: usize,
    unknown: usize,
}

impl Results {
    fn add(&mut self, outcome: &str) {
        match outcome {
            "win" => self.wins += 1,
            "loss" => self.losses += 1,
            "draw" => self.draws += 1,
            _ => self.unknown += 1,
        }
    }
    fn total(&self) -> usize {
        self.wins + self.losses + self.draws + self.unknown
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct VisibleRow {
    day: Option<i32>,
    mode: String,
    outcome: String,
    search_match: bool,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Day {
    day: Option<i32>,
    results: Results,
    indexes: Vec<usize>,
}

fn days(rows: Vec<VisibleRow>, mode: Option<String>, outcome: Option<String>) -> Vec<Day> {
    let mut days = Vec::<Day>::new();
    let mut lookup = HashMap::new();
    for (i, row) in rows.iter().enumerate() {
        let bucket = if random(&row.mode) {
            "pvp"
        } else if row.mode.trim().is_empty() {
            "unknown"
        } else {
            "other"
        };
        let key = if known(&row.outcome) {
            row.outcome.as_str()
        } else {
            "unknown"
        };
        let address = *lookup.entry(row.day).or_insert_with(|| {
            days.push(Day {
                day: row.day,
                results: Results::default(),
                indexes: Vec::new(),
            });
            days.len() - 1
        });
        let day = &mut days[address];
        if bucket == "pvp" {
            day.results.add(&row.outcome);
        }
        if row.search_match
            && mode.as_deref().is_none_or(|m| m == bucket)
            && outcome.as_deref().is_none_or(|o| o == key)
        {
            day.indexes.push(i);
        }
    }
    if mode.is_some() || outcome.is_some() || rows.iter().any(|row| !row.search_match) {
        days.retain(|day| !day.indexes.is_empty());
        days.sort_by_key(|day| day.indexes[0]);
    }
    days
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Recorded {
    day: Option<i32>,
    mode: String,
    outcome: String,
    ship_key: String,
    has_ship: bool,
    division: Option<i32>,
    damage: Option<f64>,
    frags: Option<f64>,
    planes: Option<f64>,
    xp: Option<f64>,
    masked: bool,
    reference: Option<rating::Reference>,
}

#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Sample {
    sum: f64,
    count: usize,
}

#[derive(Default)]
struct Stats {
    results: Results,
    damage: Sample,
    frags: Sample,
    planes: Sample,
    xp: Sample,
    ratings: Vec<rating::ShipResult>,
}

impl Stats {
    fn add(&mut self, row: &Recorded) {
        self.results.add(&row.outcome);
        for (value, sample) in [
            (row.damage, &mut self.damage),
            (row.frags, &mut self.frags),
            (row.planes, &mut self.planes),
            (row.xp, &mut self.xp),
        ] {
            if let Some(value) = value {
                sample.sum += value;
                sample.count += 1;
            }
        }
        self.ratings.push(rating::ShipResult {
            battles: 1,
            wins: match row.outcome.as_str() {
                "win" => 1,
                "loss" | "draw" => 0,
                _ => -1,
            },
            damage: row.damage,
            frags: row.frags,
            reference: row.reference,
        });
    }

    fn finish(self) -> Metrics {
        let rating = rating::calculate(&self.ratings, Some(self.results.total() as i64));
        Metrics {
            results: self.results,
            damage: self.damage,
            frags: self.frags,
            planes: self.planes,
            xp: self.xp,
            rating,
        }
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Metrics {
    results: Results,
    damage: Sample,
    frags: Sample,
    planes: Sample,
    xp: Sample,
    rating: Option<rating::Rating>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Division {
    size: Option<i32>,
    metrics: Metrics,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Ship {
    index: usize,
    metrics: Metrics,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct RecordedReport {
    from: Option<i32>,
    to: Option<i32>,
    overall: Metrics,
    divisions: Vec<Division>,
    ships: Vec<Ship>,
}

fn recorded(rows: Vec<Recorded>, since: Option<i32>, today: i32) -> RecordedReport {
    let mut overall = Stats::default();
    let mut divisions = Vec::<(Option<i32>, Stats)>::new();
    let mut ships = Vec::<(usize, Stats)>::new();
    let mut division_keys = HashMap::new();
    let mut ship_keys = HashMap::new();
    let mut from = None::<i32>;
    let mut to = None::<i32>;
    for (i, row) in rows.iter().enumerate() {
        if row.masked
            || !random(&row.mode)
            || since.is_some_and(|start| row.day.is_none_or(|d| d < start || d > today))
        {
            continue;
        }
        if let Some(day) = row.day {
            from = Some(from.map_or(day, |before| before.min(day)));
            to = Some(to.map_or(day, |before| before.max(day)));
        }
        overall.add(row);
        let d = *division_keys.entry(row.division).or_insert_with(|| {
            divisions.push((row.division, Stats::default()));
            divisions.len() - 1
        });
        divisions[d].1.add(row);
        let s = *ship_keys.entry(&row.ship_key).or_insert_with(|| {
            ships.push((i, Stats::default()));
            ships.len() - 1
        });
        if row.has_ship && !rows[ships[s].0].has_ship {
            ships[s].0 = i;
        }
        ships[s].1.add(row);
    }
    divisions.sort_by_key(|(division, _)| division.unwrap_or(4));
    RecordedReport {
        from,
        to,
        overall: overall.finish(),
        divisions: divisions
            .into_iter()
            .map(|(size, stats)| Division {
                size,
                metrics: stats.finish(),
            })
            .collect(),
        ships: ships
            .into_iter()
            .map(|(index, stats)| Ship {
                index,
                metrics: stats.finish(),
            })
            .collect(),
    }
}

fn scalar(value: &Value) -> Option<String> {
    value
        .as_str()
        .map(str::to_owned)
        .or_else(|| value.as_i64().map(|n| n.to_string()))
        .or_else(|| value.as_u64().map(|n| n.to_string()))
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Import {
    mode: String,
    arena: String,
    summary: String,
    owner: Option<String>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Imported {
    mode: String,
    outcome: String,
    damage: Option<f64>,
    frags: Option<i32>,
    planes: Option<i32>,
    ships: Option<Vec<u32>>,
    owner_ship: Option<u32>,
}

// Collect the ship IDs while decoding the existing arena header. A partial header
// falls back to the stored roster instead of inventing ships or counting the owner.
fn arena_ships(arena: &Value, owner: &str) -> Option<(u32, Vec<u32>)> {
    let mut own_ship = None;
    let mut enemy = false;
    let mut ships = Vec::new();
    let vehicles = arena["vehicles"].as_array()?;
    if vehicles.len() > 128 {
        return None;
    }
    for row in vehicles {
        let id = scalar(&row["shipId"])?
            .parse::<u32>()
            .ok()
            .filter(|id| *id != 0)?;
        match row["relation"].as_i64()? {
            0 if own_ship.is_none() && row["name"].as_str()?.eq_ignore_ascii_case(owner) => {
                own_ship = Some(id)
            }
            1 => ships.push(id),
            2 => {
                enemy = true;
                ships.push(id);
            }
            _ => return None,
        }
    }
    if !enemy {
        return None;
    }
    Some((own_ship?, ships))
}

fn import(row: Import) -> Imported {
    let header = serde_json::from_str::<Value>(&row.arena).ok();
    let roster = header
        .as_ref()
        .and_then(|arena| arena_ships(arena, row.owner.as_deref()?));
    let mode = if random(&row.mode) {
        header
            .map(|v| {
                resolve_group(
                    scalar(&v["matchGroup"]).as_deref(),
                    scalar(&v["gameType"]).as_deref(),
                    scalar(&v["scenario"]).as_deref(),
                )
            })
            .filter(|value| !value.is_empty())
            .unwrap_or(row.mode)
    } else {
        row.mode
    };
    let data: Value = serde_json::from_str(&row.summary).unwrap_or(Value::Null);
    let outcome = scalar(&data["outcome"]).unwrap_or_else(|| "unknown".to_owned());
    let ribbons = data["ribbons"].as_object();
    let recorded = known(&outcome)
        || ribbons.is_some_and(|r| !r.is_empty())
        || [
            "damage_dealt",
            "damage_taken",
            "damage_spotting",
            "damage_potential",
        ]
        .iter()
        .any(|&name| data[name].as_f64().is_some_and(|n| n > 0.0));
    let ribbon = |key: &str| {
        if !recorded {
            return None;
        }
        match ribbons?.get(key) {
            None => Some(0),
            Some(v) => v
                .as_i64()
                .filter(|&n| n >= 0)
                .and_then(|n| i32::try_from(n).ok()),
        }
    };
    let damage = data["damage_dealt"]
        .as_f64()
        .filter(|&n| recorded && n >= 0.0 && n.is_finite());
    Imported {
        owner_ship: roster.as_ref().map(|v| v.0),
        ships: roster.map(|v| v.1),
        mode,
        outcome,
        damage,
        frags: ribbon("Destroyed"),
        planes: ribbon("PlaneShotDown"),
    }
}

#[derive(Clone, Copy, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Snapshot {
    time: i64,
    account_battles: i32,
    battles: i32,
    wins: i32,
}

fn snapshot(payload: &str, owner: Option<&str>, stamp: &str) -> Option<Snapshot> {
    let time = timestamp(stamp.as_bytes())?;
    let data: Value = serde_json::from_str(payload).ok()?;
    let row = match owner {
        Some(owner) => data["team1"]["players"]
            .as_array()?
            .iter()
            .find(|p| scalar(&p["name"]).as_deref() == Some(owner))?,
        None => &data,
    };
    let stat = |name| scalar(&row[name]["string"]);
    let battles: i32 = stat("battles_ship")?.trim().parse().ok()?;
    let account_battles: i32 = stat("battles")?.trim().parse().ok()?;
    if battles < 0 || account_battles < battles {
        return None;
    }
    let rate = stat("win_rate_ship")?;
    let (whole, fractional) = rate.split_once('.').unwrap_or((&rate, ""));
    if whole.is_empty() && fractional.is_empty()
        || !whole.bytes().all(|n| n.is_ascii_digit())
        || !fractional.bytes().all(|n| n.is_ascii_digit())
    {
        return None;
    }
    let whole = whole.trim_start_matches('0');
    let whole: i128 = if whole.is_empty() {
        0
    } else {
        whole.parse().ok()?
    };
    let fractional = fractional.trim_end_matches('0');
    if fractional.len() > 23 {
        return None;
    }
    let scale = 10_i128.pow(fractional.len().max(2) as u32);
    let part = if fractional.is_empty() {
        0
    } else {
        fractional.parse::<i128>().ok()?
            * 10_i128.pow(2_usize.saturating_sub(fractional.len()) as u32)
    };
    let point = whole.checked_mul(scale)?.checked_add(part)?;
    if !(0..=100 * scale).contains(&point) {
        return None;
    }
    let margin = scale / 20;
    let divisor = 100 * scale;
    let count = i128::from(battles);
    let low = -((margin - point) * count).div_euclid(divisor);
    let high = ((point + margin) * count).div_euclid(divisor);
    (low == high).then(|| Snapshot {
        time,
        account_battles,
        battles,
        wins: low as i32,
    })
}

fn infer(before: Snapshot, after: Snapshot) -> Option<bool> {
    if after.time.checked_sub(before.time)? < 9_000_000_000
        || after.account_battles <= before.account_battles
        || i64::from(after.battles) != i64::from(before.battles) + 1
    {
        return None;
    }
    match i64::from(after.wins) - i64::from(before.wins) {
        1 => Some(true),
        0 => Some(false),
        _ => None,
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Reply<T> {
    value: T,
}

#[derive(Deserialize)]
#[serde(tag = "Kind", rename_all_fields = "PascalCase")]
enum Request {
    BattleRank {
        owner: String,
        team: i32,
        players: Vec<RankPlayer>,
    },
    HistoryStatistics {
        matches: Vec<StatisticsMatch>,
    },
    Days {
        rows: Vec<VisibleRow>,
        mode: Option<String>,
        outcome: Option<String>,
    },
    Recorded {
        rows: Vec<Recorded>,
        since: Option<i32>,
        today: i32,
    },
    Import {
        rows: Vec<Import>,
    },
    Snapshot {
        payload: String,
        owner: Option<String>,
        stamp: String,
    },
    Infer {
        before: Snapshot,
        after: Snapshot,
    },
}

#[no_mangle]
pub unsafe extern "C" fn water_history_view_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(
        input,
        length,
        output,
        capacity,
        |bytes| match serde_json::from_slice(bytes).ok()? {
            Request::BattleRank {
                owner,
                team,
                players,
            } => serde_json::to_vec(&Reply {
                value: battle_rank(&owner, team, &players),
            })
            .ok(),
            Request::HistoryStatistics { matches } => {
                serde_json::to_vec(&history_statistics(matches)).ok()
            }
            Request::Days {
                rows,
                mode,
                outcome,
            } => serde_json::to_vec(&days(rows, mode, outcome)).ok(),
            Request::Recorded { rows, since, today } => {
                serde_json::to_vec(&recorded(rows, since, today)).ok()
            }
            Request::Import { rows } => {
                serde_json::to_vec(&rows.into_iter().map(import).collect::<Vec<_>>()).ok()
            }
            Request::Snapshot {
                payload,
                owner,
                stamp,
            } => serde_json::to_vec(&Reply {
                value: snapshot(&payload, owner.as_deref(), &stamp),
            })
            .ok(),
            Request::Infer { before, after } => serde_json::to_vec(&Reply {
                value: infer(before, after),
            })
            .ok(),
        },
    )
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct RankPlayer {
    account: String,
    team: i32,
    experience: Option<i32>,
}

#[derive(Debug, PartialEq, Serialize)]
#[serde(rename_all = "PascalCase")]
struct BattleRank {
    place: usize,
    team_size: usize,
    tied: bool,
}

fn battle_rank(owner: &str, team: i32, players: &[RankPlayer]) -> Option<BattleRank> {
    if owner.is_empty() || !matches!(team, 0 | 1) {
        return None;
    }
    let mut ids = std::collections::HashSet::new();
    let mut scores = Vec::new();
    let mut own_score = None;
    for player in players.iter().filter(|row| row.team == team) {
        if player.account.is_empty() || !ids.insert(player.account.as_str()) {
            return None;
        }
        let experience = player.experience.filter(|xp| *xp >= 0)?;
        if player.account == owner {
            own_score = Some(experience);
        }
        scores.push(experience);
    }
    let xp = own_score?;
    if scores.len() < 2 {
        return None;
    }
    Some(BattleRank {
        place: 1 + scores.iter().filter(|&&score| score > xp).count(),
        team_size: scores.len(),
        tied: scores.iter().filter(|&&score| score == xp).count() > 1,
    })
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct StatisticsMatch {
    mode: String,
    ships: Option<Vec<String>>,
    rank: Option<usize>,
    #[serde(default)]
    has_replay: bool,
}

#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct RankAverage {
    matches: usize,
    ranked: usize,
    sum: usize,
    missing_file: usize,
}

#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct ShipFrequency {
    battles: usize,
    appearances: usize,
}

#[derive(Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct HistoryStatistics {
    matches: usize,
    rosters: usize,
    ships: std::collections::BTreeMap<String, ShipFrequency>,
    random: RankAverage,
    ranked: RankAverage,
}

fn history_statistics(matches: Vec<StatisticsMatch>) -> HistoryStatistics {
    let mut result = HistoryStatistics {
        matches: matches.len(),
        ..Default::default()
    };
    for row in matches {
        if let Some(average) = if random(&row.mode) {
            Some(&mut result.random)
        } else if row.mode.eq_ignore_ascii_case("ranked")
            || row.mode.eq_ignore_ascii_case("RankedBattle")
        {
            Some(&mut result.ranked)
        } else {
            None
        } {
            average.matches += 1;
            if let Some(place) = row.rank.filter(|&place| place != 0) {
                average.ranked += 1;
                average.sum = average.sum.saturating_add(place);
            } else if !row.has_replay {
                average.missing_file += 1;
            }
        }
        if let Some(ships) = row.ships {
            result.rosters += 1;
            let mut seen = std::collections::HashSet::new();
            for key in &ships {
                let count = result.ships.entry(key.clone()).or_default();
                count.appearances += 1;
                if seen.insert(key.as_str()) {
                    count.battles += 1;
                }
            }
        }
    }
    result
}

#[cfg(test)]
mod encounter_statistics_tests {
    use super::*;

    #[test]
    fn rank_uses_only_the_owners_team_and_retains_ties() {
        let mut rows = vec![
            RankPlayer {
                account: "a".into(),
                team: 0,
                experience: Some(1000),
            },
            RankPlayer {
                account: "own".into(),
                team: 0,
                experience: Some(900),
            },
            RankPlayer {
                account: "b".into(),
                team: 0,
                experience: Some(900),
            },
            RankPlayer {
                account: "other".into(),
                team: 1,
                experience: Some(1200),
            },
        ];
        assert_eq!(
            battle_rank("own", 0, &rows),
            Some(BattleRank {
                place: 2,
                team_size: 3,
                tied: true
            })
        );
        assert_eq!(battle_rank("missing", 0, &rows), None);
        rows[0].experience = None;
        assert_eq!(battle_rank("own", 0, &rows), None);
    }

    #[test]
    fn historical_rosters_keep_both_sides_without_the_owner() {
        let header = serde_json::json!({"vehicles":[{"name":"Owner","relation":0,"shipId":3},
            {"name":"a","relation":1,"shipId":3},{"name":"b","relation":2,"shipId":7}]});
        assert_eq!(arena_ships(&header, "Owner"), Some((3, vec![3, 7])));
        assert_eq!(arena_ships(&header, "Other"), None);
    }

    #[test]
    fn appearances_and_battle_presence_use_separate_counts() {
        let result = history_statistics(vec![
            StatisticsMatch {
                mode: "pvp".into(),
                ships: Some(vec!["x".into(), "x".into()]),
                rank: Some(2),
                has_replay: true,
            },
            StatisticsMatch {
                mode: "PVP".into(),
                ships: None,
                rank: None,
                has_replay: false,
            },
            StatisticsMatch {
                mode: "RankedBattle".into(),
                ships: Some(vec!["y".into()]),
                rank: Some(4),
                has_replay: true,
            },
        ]);
        assert_eq!((result.matches, result.rosters), (3, 2));
        assert_eq!(result.random.missing_file, 1);
        assert_eq!(
            (result.ships["x"].battles, result.ships["x"].appearances),
            (1, 2)
        );
        assert_eq!(
            (
                result.random.matches,
                result.random.ranked,
                result.random.sum
            ),
            (2, 1, 2)
        );
        assert_eq!(
            (
                result.ranked.matches,
                result.ranked.ranked,
                result.ranked.sum
            ),
            (1, 1, 4)
        );
    }
}
