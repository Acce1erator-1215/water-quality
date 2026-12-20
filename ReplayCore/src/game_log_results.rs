//! Read result fields from bounded batches of plain text game-log lines.
use serde::Serialize;

#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct ResultRow<'a> {
    arena: &'a str,
    outcome: &'static str,
    damage: Option<i64>,
    frags: Option<i32>,
}

pub(super) fn read(line: &str) -> Option<ResultRow<'_>> {
    if !line.contains("[SysMessagesFactory] Got message:") || !line.contains("'winnerTeamId'") {
        return None;
    }
    let names = [
        "'arenaUniqueID':",
        "'winnerTeamId':",
        "'teamId':",
        "'damage':",
        "'shipsKilled':",
    ];
    let mut rest = line;
    let (mut arena, mut winner, mut team, mut damage, mut frags) = (None, None, None, None, None);
    while let Some(index) = rest.find('\'') {
        let at = &rest[index..];
        rest = &at[1..];
        let Some((field, after)) = names
            .iter()
            .enumerate()
            .find_map(|(i, name)| at.strip_prefix(name).map(|after| (i, after)))
        else {
            continue;
        };
        let start = after.trim_start();
        let sign = usize::from(start.starts_with('-'));
        let count = start.as_bytes()[sign..]
            .iter()
            .take_while(|byte| byte.is_ascii_digit())
            .count();
        if count == 0 {
            continue;
        }
        let value = &start[..sign + count];
        rest = &start[sign + count..];
        match field {
            0 => arena = Some(value),
            1 => winner = Some(value),
            2 => team = Some(value),
            3 => {
                if let Some(n) = value.parse::<i64>().ok().filter(|&n| n >= 0) {
                    damage = Some(n);
                }
            }
            4 => {
                if let Some(n) = value.parse::<i32>().ok().filter(|&n| n >= 0) {
                    frags = Some(n);
                }
            }
            _ => unreachable!(),
        }
    }
    let team = team?;
    if !matches!(team, "0" | "1") {
        return None;
    }
    let outcome = match winner? {
        "-1" => "draw",
        winner @ ("0" | "1") if winner == team => "win",
        "0" | "1" => "loss",
        _ => return None,
    };
    Some(ResultRow {
        arena: arena?,
        outcome,
        damage,
        frags,
    })
}
