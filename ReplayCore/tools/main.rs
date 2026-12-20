//! Developer-only commands. The release package still contains the Windows APP.
use std::{
    env,
    io::{self, Read},
    path::Path,
    process::ExitCode,
};

mod archive;
mod names;

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    let output = match args.as_slice() {
        [command, format] if command == "classify" => {
            let mut input = Vec::new();
            io::stdin().take(4_000_001).read_to_end(&mut input)?;
            if input.len() > 4_000_000 {
                return Err("path list too large".into());
            }
            let paths: Vec<String> = serde_json::from_slice(&input)?;
            if paths.len() > 4096 {
                return Err("too many package paths".into());
            }
            let mode = match format.to_str() {
                Some("source") => archive::Mode::Source,
                Some("runtime") => archive::Mode::Runtime,
                _ => return Err("expected source or runtime".into()),
            };
            serde_json::to_value(
                paths
                    .iter()
                    .map(|p| archive::include(p, mode))
                    .collect::<Vec<_>>(),
            )?
        }
        [command, texts, vehicles, ships] if command == "ship-names" => serde_json::to_value(
            names::build(Path::new(texts), Path::new(vehicles), Path::new(ships))?,
        )?,
        _ => return Err(
            "usage: water_build_tools classify source|runtime, or ship-names TEXTS VEHICLES SHIPS"
                .into(),
        ),
    };
    // Write UTF-8 explicitly, including when stdout is an old Windows console.
    serde_json::to_writer(io::stdout().lock(), &output)?;
    Ok(())
}

fn main() -> ExitCode {
    if let Err(error) = run() {
        eprintln!("water_build_tools: {error}");
        return ExitCode::FAILURE;
    }
    ExitCode::SUCCESS
}
