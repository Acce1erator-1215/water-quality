//! Counter coverage for the existing Recent report, independent of WPF formatting.
use crate::{online_recent::recent_reply, rating};
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};

#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct ReportStats<K> {
    mode: K,
    battles: i64,
    wins: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    xp: Option<i64>,
    planes: Option<i64>,
}

type Stats<'a> = ReportStats<&'a str>;

impl ReportStats<String> {
    fn borrow(&self) -> Stats<'_> {
        Stats {
            mode: &self.mode,
            battles: self.battles,
            wins: self.wins,
            damage: self.damage,
            frags: self.frags,
            xp: self.xp,
            planes: self.planes,
        }
    }
}

#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Ship<'a> {
    id: &'a str,
    #[serde(borrow)]
    stats: Stats<'a>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Replay<'a> {
    arena_id: i64,
    id: &'a str,
    mode: Option<&'a str>,
    played_at: Option<i64>,
    xp: i64,
    damage: Option<i64>,
    frags: Option<i64>,
    planes: Option<i64>,
    won: Option<bool>,
}

impl<'a> Replay<'a> {
    fn row(&self) -> Ship<'a> {
        Ship {
            id: self.id,
            stats: Stats {
                mode: self.mode.unwrap_or("unknown"),
                battles: 1,
                wins: self.won.map_or(-1, i64::from),
                damage: self.damage,
                frags: self.frags,
                xp: Some(self.xp),
                planes: self.planes,
            },
        }
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Supplement<'a> {
    start: i64,
    #[serde(borrow)]
    ships: Vec<Ship<'a>>,
    #[serde(borrow)]
    verified: Vec<Ship<'a>>,
    #[serde(borrow)]
    inferred: Vec<Ship<'a>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Request<'a> {
    #[serde(borrow)]
    online: Vec<Stats<'a>>,
    #[serde(borrow)]
    ships: Vec<Ship<'a>>,
    #[serde(borrow)]
    career: Vec<Ship<'a>>,
    #[serde(borrow)]
    replays: Vec<Replay<'a>>,
    #[serde(borrow)]
    outside: Option<Vec<Replay<'a>>>,
    matched: Vec<usize>,
    #[serde(borrow)]
    tail: Vec<Ship<'a>>,
    #[serde(borrow)]
    supplement: Option<Supplement<'a>>,
    #[serde(borrow)]
    references: Option<HashMap<&'a str, rating::Reference>>,
}

#[derive(Clone, Copy, Default, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Metric {
    sum: i64,
    covered: i64,
}

impl Metric {
    fn add(&mut self, battles: i64, value: Option<i64>) -> Option<()> {
        if let Some(value) = value {
            self.sum = self.sum.checked_add(value)?;
            self.covered = self.covered.checked_add(battles)?;
        }
        Some(())
    }

    fn merge(mut self, other: Self) -> Option<Self> {
        self.add(other.covered, Some(other.sum))?;
        Some(self)
    }

    fn valid(self, battles: i64) -> Option<Self> {
        (self.covered != 0 && self.covered <= battles).then_some(self)
    }
}

#[derive(Default)]
struct Group {
    battles: i64,
    wins: Metric,
    damage: Metric,
    frags: Metric,
    planes: Metric,
    xp: Metric,
    estimated_xp: Metric,
    estimated_rows: usize,
    rating_rows: Vec<rating::ShipResult>,
}

impl Group {
    fn total(&mut self, row: Stats<'_>) -> Option<()> {
        self.battles = self.battles.checked_add(row.battles)?;
        self.wins
            .add(row.battles, (row.wins >= 0).then_some(row.wins))?;
        self.damage.add(row.battles, row.damage)
    }

    fn rating(
        &mut self,
        row: Ship<'_>,
        refs: Option<&HashMap<&str, rating::Reference>>,
    ) -> Option<()> {
        let stats = row.stats;
        self.frags.add(stats.battles, stats.frags)?;
        if let Some(refs) = refs {
            self.rating_rows.push(rating::ShipResult {
                battles: stats.battles,
                wins: stats.wins,
                damage: stats.damage.map(|value| value as f64),
                frags: stats.frags.map(|value| value as f64),
                reference: refs.get(row.id).copied(),
            });
        }
        Some(())
    }

    fn metrics(self) -> Option<Metrics> {
        let xp = self.xp.merge(self.estimated_xp)?.valid(self.battles);
        Some(Metrics {
            battles: self.battles,
            wins: self.wins.valid(self.battles),
            damage: self.damage.valid(self.battles),
            frags: self.frags.valid(self.battles),
            planes: self.planes.valid(self.battles),
            xp,
            estimated: self.estimated_rows > 0 && xp.is_some(),
            rating: rating::calculate(&self.rating_rows, Some(self.battles)),
        })
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Metrics {
    battles: i64,
    wins: Option<Metric>,
    damage: Option<Metric>,
    frags: Option<Metric>,
    planes: Option<Metric>,
    xp: Option<Metric>,
    estimated: bool,
    rating: Option<rating::Rating>,
}

#[derive(Default)]
struct Groups<'a> {
    order: Vec<&'a str>,
    by_key: HashMap<&'a str, Group>,
}

impl<'a> Groups<'a> {
    fn add(&mut self, name: &'a str, row: Stats<'a>) -> Option<()> {
        self.by_key
            .entry(name)
            .or_insert_with(|| {
                self.order.push(name);
                Group::default()
            })
            .total(row)
    }

    fn metrics(mut self) -> Option<Vec<NamedMetrics<'a>>> {
        self.order
            .into_iter()
            .map(|name| {
                Some(NamedMetrics {
                    name,
                    stats: self.by_key.remove(name)?.metrics()?,
                })
            })
            .collect()
    }
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct NamedMetrics<'a> {
    name: &'a str,
    stats: Metrics,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Report<'a> {
    overall: Metrics,
    modes: Vec<NamedMetrics<'a>>,
    ships: Vec<NamedMetrics<'a>>,
    online_count: i64,
    outside_count: usize,
    ship_coverage: i64,
    measured_xp: Option<Metric>,
    measured_count: i64,
    estimated_rows: usize,
    supplement_count: i64,
    later_count: i64,
}

type ShipGroups<'a> = HashMap<(&'a str, &'a str), Vec<Ship<'a>>>;

fn by_ship<'a>(ships: impl IntoIterator<Item = Ship<'a>>) -> ShipGroups<'a> {
    let mut groups = HashMap::<_, Vec<_>>::new();
    for ship in ships {
        groups
            .entry((ship.id, ship.stats.mode))
            .or_default()
            .push(ship);
    }
    groups
}

fn count<'a>(rows: impl IntoIterator<Item = &'a Ship<'a>>) -> Option<i64> {
    rows.into_iter()
        .try_fold(0_i64, |total, ship| total.checked_add(ship.stats.battles))
}

fn project<'a>(request: Request<'a>) -> Option<Report<'a>> {
    let Request {
        online,
        ships,
        career,
        replays,
        outside,
        matched,
        tail,
        supplement,
        references,
    } = request;
    let mut seen = HashSet::new();
    let extra: Vec<_> = match outside {
        Some(rows) => rows.iter().map(Replay::row).collect(),
        None => replays
            .iter()
            .filter(|row| seen.insert(row.arena_id))
            .map(Replay::row)
            .collect(),
    };
    let matched: Vec<_> = matched
        .into_iter()
        .map(|i| replays.get(i))
        .collect::<Option<_>>()?;
    let samples = by_ship(
        matched
            .iter()
            .filter(|row| row.mode.is_some())
            .map(|row| row.row()),
    );
    let lifetime: HashMap<_, _> = career
        .iter()
        .map(|ship| ((ship.id, ship.stats.mode), ship.stats))
        .collect();
    let public = supplement
        .as_ref()
        .map_or(&[][..], |period| period.ships.as_slice());
    let public_keys: HashSet<_> = public
        .iter()
        .map(|ship| (ship.id, ship.stats.mode))
        .collect();
    let details: Vec<_> = ships
        .into_iter()
        .map(|mut ship| {
            let key = (ship.id, ship.stats.mode);
            if let Some(all) = lifetime.get(&key) {
                let row = &mut ship.stats;
                if !public_keys.contains(&key)
                    && all.battles == row.battles
                    && all.wins == row.wins
                    && all
                        .damage
                        .zip(row.damage)
                        .is_some_and(|(actual, recorded)| {
                            actual.abs_diff(recorded) <= row.battles.max(0) as u64
                        })
                    && (row.frags.is_none() || row.frags == all.frags)
                {
                    *row = *all;
                } else if row.planes.is_none()
                    && all.planes == Some(0)
                    && all.battles >= row.battles
                {
                    row.planes = Some(0);
                }
            }
            ship
        })
        .collect();

    let later: Vec<_> = tail
        .into_iter()
        .filter(|row| row.stats.mode != "pvp")
        .collect();
    let added: Vec<_> = extra.iter().chain(&later).chain(public).copied().collect();
    let mut rated = added.clone();
    let mut air = added.clone();
    let mut xp = added.clone();
    let mut estimates = Vec::new();
    if let Some(period) = &supplement {
        seen.clear();
        let newer = by_ship(
            replays
                .iter()
                .filter(|row| {
                    row.played_at.is_some_and(|at| at >= period.start)
                        && seen.insert(row.arena_id)
                        && row.mode.is_some()
                })
                .map(Replay::row),
        );
        let verified = by_ship(period.verified.iter().copied());
        let inferred = by_ship(period.inferred.iter().copied());
        for ship in period.ships.iter().filter(|row| row.stats.xp.is_none()) {
            let key = (ship.id, ship.stats.mode);
            let scores = newer.get(&key).map_or(&[][..], Vec::as_slice);
            let saved = verified.get(&key).map_or(&[][..], Vec::as_slice);
            if scores.len() as i64 > ship.stats.battles || count(saved)? >= scores.len() as i64 {
                xp.extend_from_slice(saved);
            } else {
                xp.extend_from_slice(scores);
            }
            if scores.is_empty() {
                if let Some(rows) = inferred.get(&key) {
                    estimates.extend_from_slice(rows);
                }
            }
        }
    }
    for &ship in &details {
        let stats = ship.stats;
        let recorded = samples
            .get(&(ship.id, stats.mode))
            .filter(|rows| rows.len() as i64 <= stats.battles)
            .map_or(&[][..], Vec::as_slice);
        for (value, claims) in [
            (stats.frags, &mut rated),
            (stats.planes, &mut air),
            (stats.xp, &mut xp),
        ] {
            if value.is_some() {
                claims.push(ship);
            } else {
                claims.extend_from_slice(recorded);
            }
        }
    }
    let listed: HashSet<_> = details.iter().map(|row| (row.id, row.stats.mode)).collect();
    for sample in matched {
        if sample
            .mode
            .is_some_and(|mode| listed.contains(&(sample.id, mode)))
        {
            continue;
        }
        let row = sample.row();
        rated.push(row);
        air.push(row);
        xp.push(row);
    }

    let (mut overall, mut modes, mut ships) =
        (Group::default(), Groups::default(), Groups::default());
    for row in online.into_iter().filter(|mode| mode.battles > 0) {
        overall.total(row)?;
        modes.add(row.mode, row)?;
    }
    let online_count = overall.battles;
    for item in &added {
        overall.total(item.stats)?;
        modes.add(item.stats.mode, item.stats)?;
    }
    for item in details.iter().chain(&added) {
        ships.add(item.id, item.stats)?;
    }
    let refs = references.as_ref();
    for row in rated {
        each_group(&mut overall, &mut modes, &mut ships, row, |group| {
            group.rating(row, refs)
        })?;
    }
    for row in air {
        each_group(&mut overall, &mut modes, &mut ships, row, |group| {
            group.planes.add(row.stats.battles, row.stats.planes)
        })?;
    }
    for row in xp {
        each_group(&mut overall, &mut modes, &mut ships, row, |group| {
            group.xp.add(row.stats.battles, row.stats.xp)
        })?;
    }
    for &row in &estimates {
        each_group(&mut overall, &mut modes, &mut ships, row, |group| {
            group.estimated_rows += 1;
            group.estimated_xp.add(row.stats.battles, row.stats.xp)
        })?;
    }

    Some(Report {
        online_count,
        outside_count: extra.len(),
        ship_coverage: count(details.iter().chain(&added))?,
        later_count: count(&later)?,
        supplement_count: count(public)?,
        measured_xp: overall.xp.valid(overall.battles),
        measured_count: overall.xp.covered,
        estimated_rows: estimates.len(),
        overall: overall.metrics()?,
        modes: modes.metrics()?,
        ships: ships.metrics()?,
    })
}

fn each_group(
    overall: &mut Group,
    modes: &mut Groups<'_>,
    ships: &mut Groups<'_>,
    row: Ship<'_>,
    mut add: impl FnMut(&mut Group) -> Option<()>,
) -> Option<()> {
    add(overall)?;
    if let Some(group) = modes.by_key.get_mut(row.stats.mode) {
        add(group)?;
    }
    if let Some(group) = ships.by_key.get_mut(row.id) {
        add(group)?;
    }
    Some(())
}

#[no_mangle]
pub unsafe extern "C" fn water_recent_report_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let report = project(serde_json::from_slice(bytes).ok()?)?;
        serde_json::to_vec(&report).ok()
    })
}

struct SnapshotRequest<'a> {
    modes: Vec<Stats<'a>>,
    ships: Vec<Ship<'a>>,
    replays: &'a [SnapshotReplay],
    references: Option<HashMap<&'a str, rating::Reference>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct SnapshotPayload {
    modes: Vec<ReportStats<String>>,
    ships: Vec<SnapshotShip>,
    replays: Vec<SnapshotReplay>,
    references: Option<HashMap<String, rating::Reference>>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct SnapshotShip {
    id: Option<String>,
    stats: ReportStats<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct SnapshotReplay {
    id: String,
    mode: Option<String>,
    xp: i64,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct SnapshotRow<'a> {
    name: &'a str,
    metrics: Metrics,
    sampled_xp: Option<Metric>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct SnapshotReport<'a> {
    overall: Metrics,
    modes: Vec<SnapshotRow<'a>>,
    ships: Vec<SnapshotRow<'a>>,
    division_coverage: i64,
    ship_coverage: i64,
}

fn snapshot_metric(battles: i64, value: Option<i64>) -> Option<Metric> {
    value.map(|sum| Metric {
        sum,
        covered: battles,
    })
}

fn snapshot_metrics(row: Stats<'_>, scores: &[rating::ShipResult]) -> Metrics {
    let battles = row.battles;
    let metric = |value| snapshot_metric(battles, value);
    Metrics {
        battles,
        wins: metric(Some(row.wins)),
        damage: metric(row.damage),
        frags: metric(row.frags),
        planes: metric(row.planes),
        xp: metric(row.xp),
        estimated: false,
        rating: rating::calculate(scores, Some(battles)),
    }
}

fn snapshot_score(ship: &Ship<'_>, refs: &HashMap<&str, rating::Reference>) -> rating::ShipResult {
    let row = ship.stats;
    rating::ShipResult {
        battles: row.battles,
        wins: row.wins,
        damage: row.damage.map(|x| x as f64),
        frags: row.frags.map(|x| x as f64),
        reference: refs.get(ship.id).copied(),
    }
}

fn sample_xp(stats: Stats<'_>, sample: Option<&Metric>) -> Option<Metric> {
    if stats.xp.is_some() {
        return None;
    }
    sample
        .copied()
        .filter(|sample| sample.covered > 0 && sample.covered <= stats.battles)
}

fn snapshot<'a>(request: SnapshotRequest<'a>) -> Option<SnapshotReport<'a>> {
    let SnapshotRequest {
        modes,
        ships,
        replays,
        references,
    } = request;
    let total = modes.iter().find(|row| row.mode == "pvp").copied()?;
    let mut mode_xp = HashMap::<_, Metric>::new();
    let mut ship_xp = HashMap::<_, Metric>::new();
    for replay in replays {
        if let Some(mode) = replay.mode.as_deref() {
            mode_xp.entry(mode).or_default().add(1, Some(replay.xp))?;
        }
        ship_xp
            .entry(replay.id.as_str())
            .or_default()
            .add(1, Some(replay.xp))?;
    }
    let mut scores = HashMap::<_, Vec<_>>::new();
    if let Some(refs) = &references {
        for ship in &ships {
            scores
                .entry(ship.stats.mode)
                .or_default()
                .push(snapshot_score(ship, refs));
        }
    }
    let overall = snapshot_metrics(total, scores.get("pvp").map_or(&[], Vec::as_slice));
    let mut division_coverage = 0_i64;
    let mut divisions = Vec::new();
    for mode in modes.into_iter().filter(|row| row.mode != "pvp") {
        division_coverage = division_coverage.checked_add(mode.battles)?;
        if mode.battles > 0 {
            divisions.push(SnapshotRow {
                name: mode.mode,
                metrics: snapshot_metrics(mode, scores.get(mode.mode).map_or(&[], Vec::as_slice)),
                sampled_xp: sample_xp(mode, mode_xp.get(mode.mode)),
            });
        }
    }
    let mut random: Vec<_> = ships
        .into_iter()
        .filter(|row| row.stats.mode == "pvp")
        .collect();
    let ship_coverage = count(&random)?;
    random.sort_by_key(|ship| std::cmp::Reverse(ship.stats.battles));
    let vessels = random
        .into_iter()
        .map(|ship| {
            let score = references.as_ref().map(|refs| snapshot_score(&ship, refs));
            SnapshotRow {
                name: ship.id,
                metrics: snapshot_metrics(ship.stats, score.as_slice()),
                sampled_xp: sample_xp(ship.stats, ship_xp.get(ship.id)),
            }
        })
        .collect();
    Some(SnapshotReport {
        overall,
        modes: divisions,
        ships: vessels,
        division_coverage,
        ship_coverage,
    })
}

#[no_mangle]
pub unsafe extern "C" fn water_recent_snapshot_report_v1(
    input: *const u8,
    length: usize,
    output: *mut u8,
    capacity: usize,
) -> i32 {
    recent_reply(input, length, output, capacity, |bytes| {
        let payload: SnapshotPayload = serde_json::from_slice(bytes).ok()?;
        let report = snapshot(SnapshotRequest {
            modes: payload.modes.iter().map(ReportStats::borrow).collect(),
            ships: payload
                .ships
                .iter()
                .map(|row| Ship {
                    id: row.id.as_deref().unwrap_or(""),
                    stats: row.stats.borrow(),
                })
                .collect(),
            replays: &payload.replays,
            references: payload.references.as_ref().map(|refs| {
                refs.iter()
                    .map(|(id, reference)| (id.as_str(), *reference))
                    .collect()
            }),
        })?;
        serde_json::to_vec(&report).ok()
    })
}
