//! Project only the public counters and the owner's economy fields. Keep map order
//! (including interactions) so C# sees exactly the same roster and summation order.
use arrayvec::ArrayVec;
use serde::{
    de::{MapAccess, Visitor},
    Deserialize, Deserializer, Serialize,
};
use serde_json::{from_str, value::RawValue as Raw};
use std::fmt;

type Row<'a> = ArrayVec<&'a Raw, 550>;
struct Ordered<'a>(Vec<(&'a str, &'a Raw)>);
impl<'de> Deserialize<'de> for Ordered<'de> {
    fn deserialize<D: Deserializer<'de>>(d: D) -> Result<Self, D::Error> {
        struct Entries;
        impl<'a> Visitor<'a> for Entries {
            type Value = Ordered<'a>;
            fn expecting(&self, f: &mut fmt::Formatter) -> fmt::Result {
                f.write_str("ordered replay entries")
            }
            fn visit_map<M: MapAccess<'a>>(self, mut map: M) -> Result<Self::Value, M::Error> {
                let mut items = Vec::new();
                while let Some((key, value)) = map.next_entry::<&str, &Raw>()? {
                    if items.len() >= 128 || items.iter().any(|(k, _)| *k == key) {
                        return Err(serde::de::Error::custom("invalid roster"));
                    }
                    items.push((key, value));
                }
                Ok(Ordered(items))
            }
        }
        d.deserialize_map(Entries)
    }
}

#[derive(Deserialize)]
struct Document<'a> {
    #[serde(borrow, rename = "arenaUniqueID")]
    arena: &'a Raw,
    #[serde(borrow, rename = "accountDBID")]
    owner: &'a Raw,
    #[serde(borrow, rename = "playersPublicInfo")]
    roster: &'a Raw,
    #[serde(borrow, rename = "commonList")]
    common: &'a Raw,
    #[serde(borrow, rename = "privateDataList")]
    economy: Option<&'a Raw>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Interaction<'a> {
    target: &'a str,
    damage: i64,
    spotting: i64,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Player<'a> {
    account: &'a str,
    name: String,
    clan: String,
    ship: String,
    team: i32,
    experience: Option<i32>,
    damage: Option<i32>,
    frags: Option<i32>,
    spotting: Option<i32>,
    potential: Option<i64>,
    planes: Option<i32>,
    max_health: Option<i32>,
    interactions: Option<Vec<Interaction<'a>>>,
    objective_points: f64,
    anti_air_points: f64,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Report<'a> {
    arena: i64,
    owner: &'a str,
    winner: Option<i32>,
    players: Vec<Player<'a>>,
    divisions: Vec<Option<i64>>,
    economy: Option<&'a [&'a Raw]>,
    #[serde(skip_serializing_if = "Option::is_none")]
    net_credits: Option<i64>,
}

fn scalar(v: &Raw) -> &str {
    v.get()
        .strip_prefix('"')
        .and_then(|s| s.strip_suffix('"'))
        .unwrap_or(v.get())
}
fn counter(v: &Raw) -> Option<i32> {
    v.get().parse::<i32>().ok().filter(|n| *n >= 0)
}
fn number(v: &Raw) -> Option<f64> {
    v.get()
        .parse::<f64>()
        .ok()
        .filter(|v| (0.0..=i32::MAX as f64).contains(v))
}
fn group(v: &Raw) -> Option<i64> {
    scalar(v).parse::<i64>().ok().filter(|n| *n >= 0)
}

const DAMAGE: &[usize] = &[
    49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 62, 63, 64, 65, 67, 68, 69, 70, 71, 72, 73, 74,
    75, 77, 78, 79, 81, 82, 83, 84, 85, 86, 87, 88, 89, 94,
];
const LEGACY: &[usize] = &[
    48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 61, 62, 63, 64, 66, 67, 68, 69, 70, 71, 72, 73,
    74, 76, 77, 78, 80, 81, 82, 83, 84, 85, 86, 87, 91,
];

fn interactions(input: &Raw, modern: bool) -> Option<Vec<Interaction<'_>>> {
    let (damage, spot) = if modern { (DAMAGE, 237) } else { (LEGACY, 233) };
    let targets: Ordered = from_str(input.get()).ok()?;
    let mut result = Vec::with_capacity(targets.0.len());
    for (target, data) in targets.0 {
        let fields: Row = from_str(data.get()).ok()?;
        if fields.len() <= spot {
            return None;
        }
        result.push(Interaction {
            target,
            damage: damage
                .iter()
                .map(|&i| counter(fields[i]).unwrap_or(0) as i64)
                .sum(),
            spotting: number(fields[spot]).unwrap_or(0.) as i64,
        });
    }
    Some(result)
}

pub fn project(body: &[u8], id: i64, out: &mut [u8]) -> Option<usize> {
    let doc: Document = serde_json::from_slice(body).ok()?;
    if scalar(doc.arena).parse::<i64>().ok()? != id {
        return None;
    }
    let owner = scalar(doc.owner);
    let common: Row = from_str(doc.common.get()).ok()?;
    let winner = common
        .get(3)?
        .get()
        .parse::<i32>()
        .ok()
        .filter(|v| (-1..=2).contains(v));
    let roster: Ordered = from_str(doc.roster.get()).ok()?;
    let mut players = Vec::with_capacity(roster.0.len());
    let mut divisions = Vec::with_capacity(roster.0.len());
    let mut width = None;
    for (account, raw) in roster.0 {
        let row: Row = from_str(raw.get()).ok()?;
        let s = match row.len() {
            538 => 0,
            550 => 12,
            _ => return None,
        };
        if width.replace(s).is_some_and(|old| s != old) || scalar(row[0]) != account {
            return None;
        }
        let team = counter(row[6]).filter(|n| *n <= 2)?;
        let name: String = from_str(row[1].get()).ok()?;
        if !(1..=128).contains(&name.encode_utf16().count()) {
            return None;
        }
        let ship = scalar(row[7]).parse::<u32>().ok()?;
        if ship == 0 || ship.to_string() != scalar(row[7]) {
            return None;
        }
        let clan = if row[3].get().starts_with('"') {
            from_str::<String>(row[3].get()).ok()?
        } else {
            String::new()
        };
        let sum = |start: usize, n: usize| {
            row[start + s..start + s + n]
                .iter()
                .map(|v| number(v).unwrap_or(0.))
                .sum::<f64>()
        };
        let targets = row[405 + s];
        let hits = if targets.get().starts_with('{') {
            Some(interactions(targets, s != 0)?)
        } else {
            None
        };
        players.push(Player {
            account,
            name,
            clan: clan.trim_matches(['[', ']']).to_owned(),
            ship: ship.to_string(),
            team,
            experience: counter(row[404 + s]),
            damage: counter(row[426 + s]),
            frags: counter(row[32]),
            spotting: counter(row[412 + s]),
            potential: row[416 + s..420 + s]
                .iter()
                .map(|v| number(v).map(|n| n as i64))
                .sum(),
            planes: counter(row[280 + s]).and_then(|a| a.checked_add(counter(row[281 + s])?)),
            max_health: counter(row[15]),
            interactions: hits,
            objective_points: (sum(431, 3) + sum(435, 7) + sum(452, 3) + 0.25 * sum(434, 1)) / 100.,
            anti_air_points: 3. * sum(468, 4)
                + 0.75 * sum(466, 2)
                + number(row[422 + s]).unwrap_or(0.) / 2000.,
        });
        divisions.push(group(row[14]).or_else(|| group(row[8])));
    }
    // C# uses fields 4 and 7..9 only. Omit the large, unrelated private
    // statistics tail before crossing the ABI or retaining a cached report.
    let economy: Option<Row> = match doc.economy {
        Some(data) if data.get().starts_with('[') => Some(from_str(data.get()).ok()?),
        _ => None,
    };
    let economy = economy.as_ref().and_then(|fields| fields.get(..10));
    let mut report = Report {
        arena: id,
        owner,
        winner,
        players,
        divisions,
        economy,
        net_credits: economy.and_then(crate::economy::net_credits),
    };
    let mut writer = std::io::Cursor::new(out);
    if serde_json::to_writer(&mut writer, &report).is_err() {
        report.net_credits.take()?;
        writer.set_position(0);
        serde_json::to_writer(&mut writer, &report).ok()?;
    }
    Some(writer.position() as usize)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{json, Value};

    #[test]
    fn valid_layouts_same_projection_and_reject_other_versions() {
        for width in [538, 539, 550] {
            let mut row = vec![json!(0); width];
            row[0] = json!(41);
            row[1] = json!("Player");
            row[7] = json!(3298768880_u32);
            let shift = width - 538;
            row[404 + shift] = json!(1234);
            row[426 + shift] = json!(92000);
            row[280 + shift] = json!(5);
            row[281 + shift] = json!(2);
            let bytes = serde_json::to_vec(&json!({
                "arenaUniqueID": 123, "accountDBID": 41, "commonList":[1,2,3,0],
                "playersPublicInfo":{"41":row}
            }))
            .unwrap();
            let mut out = [0; 4096];
            assert!(project(&bytes, 124, &mut out).is_none());
            assert!(project(&bytes, 123, &mut out[..1]).is_none());
            let result = project(&bytes, 123, &mut out);
            if width == 539 {
                assert!(result.is_none());
                continue;
            }
            let report: Value = serde_json::from_slice(&out[..result.unwrap()]).unwrap();
            let player = &report["Players"][0];
            assert_eq!(player["Damage"], 92000);
            assert_eq!(player["Experience"], 1234);
            assert_eq!(player["Planes"], 7);
        }
    }
}
