//! Choose the first exact account from an already-decoded Vortex search response.
use serde::{Deserialize, Serialize};
use serde_json::Value;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Request {
    name: String,
    rows: Vec<Value>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Reply {
    hit: Option<Hit>,
}

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct Hit {
    id: u64,
    battles: Option<f64>,
    wins: Option<f64>,
}

impl Request {
    pub(super) fn find(&self, max_id: u64) -> Option<Reply> {
        if !self.name.is_ascii() || self.rows.len() > 256 {
            return None;
        }
        for row in &self.rows {
            if !row.is_object() {
                continue;
            }
            let name = match &row["name"] {
                Value::String(name) if name.is_ascii() => name,
                Value::Null => continue,
                // OrdinalIgnoreCase and scalar coercion outside ASCII belong to .NET.
                _ => return None,
            };
            if !name.eq_ignore_ascii_case(&self.name) {
                continue;
            }

            let id = match &row["spa_id"] {
                Value::String(id) if id.bytes().all(|byte| byte.is_ascii_digit()) => {
                    id.parse::<u64>().ok()
                }
                Value::Number(n) if n.is_u64() || n.is_i64() => n.as_u64(),
                Value::Null => None,
                _ => return None,
            };
            let Some(id) = id.filter(|&id| id > 0 && id <= max_id) else {
                // Stop at the first matching name, even if its ID is absent.
                return Some(Reply { hit: None });
            };
            let mut hit = Hit {
                id,
                battles: None,
                wins: None,
            };
            if row["hidden"] == false {
                let stats = &row["statistics"]["pvp"];
                if let (Some(battles), Some(wins)) =
                    (stats["battles_count"].as_f64(), stats["wins"].as_f64())
                {
                    if battles > 0.0 && (0.0..=battles).contains(&wins) {
                        hit.battles = Some(battles);
                        hit.wins = Some(wins);
                    }
                }
            }
            return Some(Reply { hit: Some(hit) });
        }
        Some(Reply { hit: None })
    }
}
