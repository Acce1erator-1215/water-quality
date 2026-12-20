//! Choose the localized name source. Windows handles traditional conversion.
use serde::Deserialize;

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Request {
    traditional: bool,
    simplified: bool,
    ships: Vec<Names>,
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Names {
    local: Option<String>,
    simplified: Option<String>,
    full: Option<String>,
    short: Option<String>,
}

const ORIGINAL: u8 = 0;
const FULL: u8 = 1;
const SHORT: u8 = 2;
const LOCAL: u8 = 3;
const SIMPLIFIED: u8 = 4;
const CONVERT: u8 = 8;

fn chinese(s: &str) -> bool {
    s.chars().any(|c| ('\u{4e00}'..='\u{9fff}').contains(&c))
}

impl Request {
    pub(super) fn choose(&self) -> Option<Vec<[u8; 2]>> {
        if self.ships.len() > 10000 {
            return None;
        }
        Some(
            self.ships
                .iter()
                .map(|ship| {
                    if self.traditional {
                        let long = if ship.full.as_deref().is_some_and(chinese)
                            && !ship
                                .local
                                .as_deref()
                                .or(ship.simplified.as_deref())
                                .is_some_and(chinese)
                        {
                            FULL | CONVERT
                        } else if ship.local.is_some() {
                            LOCAL
                        } else if ship.simplified.is_some() {
                            SIMPLIFIED | CONVERT
                        } else {
                            ORIGINAL
                        };
                        let short = if ship.short != ship.full
                            && ship.short.as_deref().is_some_and(chinese)
                        {
                            SHORT | CONVERT
                        } else {
                            long
                        };
                        [long, short]
                    } else {
                        let fallback = if self.simplified && ship.simplified.is_some() {
                            SIMPLIFIED
                        } else {
                            ORIGINAL
                        };
                        [
                            if ship.full.is_some() { FULL } else { fallback },
                            if ship.short.is_some() {
                                SHORT
                            } else {
                                fallback
                            },
                        ]
                    }
                })
                .collect(),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn traditional_overrides_an_english_local_name_and_preserves_a_chinese_one() {
        let request = Request {
            traditional: true,
            simplified: false,
            ships: vec![
                Names {
                    local: Some("Yamato".into()),
                    simplified: None,
                    full: Some("大和".into()),
                    short: Some("大和".into()),
                },
                Names {
                    local: Some("藏王(Zao)".into()),
                    simplified: Some("藏王".into()),
                    full: Some("藏王号".into()),
                    short: Some("藏王".into()),
                },
                Names {
                    local: None,
                    simplified: Some("舰艇".into()),
                    full: None,
                    short: None,
                },
            ],
        };
        assert_eq!(request.choose().unwrap(), [[9, 9], [3, 10], [12, 12]]);
    }
}
