//! Pure package file rules; PowerShell retains filesystem and archive operations.

#[derive(Clone, Copy)]
pub(super) enum Mode {
    Source,
    Runtime,
}

pub(super) fn include(path: &str, mode: Mode) -> Option<bool> {
    // Let PowerShell retain its original comparisons for non-ASCII case folds.
    // Chinese product filenames have no such folds.
    if !path
        .chars()
        .all(|ch| ch.is_ascii() || ('\u{3400}'..='\u{9fff}').contains(&ch))
    {
        return None;
    }
    let name = path.rsplit(['\\', '/']).next()?.to_ascii_lowercase();
    if name.is_empty() {
        return None;
    }
    let local_data =
        name.ends_with(".wowsreplay") || name.ends_with(".db") || name.contains(".db-");
    Some(match mode {
        Mode::Source => {
            let excluded_component = path.split(['\\', '/']).any(|part| {
                matches!(
                    part.to_ascii_lowercase().as_str(),
                    "obj"
                        | "bin"
                        | "target"
                        | ".vs"
                        | "log"
                        | "screenshot"
                        | "node_modules"
                        | ".wrangler"
                )
            });
            !local_data
                && !excluded_component
                && !matches!(name.as_str(), "user.config" | "placement.config")
                && !name.starts_with(".env")
                && !name.starts_with(".dev.vars")
        }
        Mode::Runtime => {
            !name.contains("regression")
                && !local_data
                && name != "water_build_tools.exe"
                && !name.ends_with(".pdb")
                && !matches!(name.as_str(), "user.config" | "edition-lite")
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keeps_source_and_runtime_rules_distinct() {
        assert_eq!(
            include("ReplayCore/TARGET/release/game.dll", Mode::Source),
            Some(false)
        );
        assert_eq!(include("Usage/.env.release", Mode::Source), Some(false));
        assert_eq!(include("Usage/.env-prod", Mode::Source), Some(false));
        assert_eq!(
            include("WaterQuality/local.db-wal", Mode::Source),
            Some(false)
        );
        assert_eq!(include("water_build_tools.exe", Mode::Runtime), Some(false));
        assert_eq!(
            include("WaterQuality/Resources/bin", Mode::Source),
            Some(false)
        );
        assert_eq!(
            include("WaterQuality/Resources/bin-guide.txt", Mode::Source),
            Some(true)
        );
        assert_eq!(include("水質檢測器.exe", Mode::Runtime), Some(true));
        assert_eq!(include("Regression-helper.dll", Mode::Runtime), Some(false));
        assert_eq!(include("snapshot.wowsreplay", Mode::Runtime), Some(false));
        assert_eq!(include("é.txt", Mode::Runtime), None);
    }
}
