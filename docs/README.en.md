# Water Quality for World of Warships

[繁體中文](../README.md) · **English** · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

[Download for Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest) · [Illustrated user guide](manual/en-us.md)

Browse team lineups, open a post-battle scoreboard or check how a player has been doing lately. The app reads your own replays. You don’t need to install a separate replay viewer.

## Get started

On Windows 10 version 2004 or later (x64), choose the full build to run it as is. The lite build requires the .NET 10 Desktop Runtime (x64).

1. Extract the entire archive and run `水質檢測器.exe`.
2. In **Settings → General**, select the folder containing `WorldOfWarships.exe`, your server and the interface language. Ship names have a separate setting.
3. Open **Match history** and select a battle to see both teams or export a CSV. The progress bar tracks background lookups for roster-only entries. Saved progress survives a restart.

## Reading the stats

In **Player stats**, switch between **Recent** and **Overall**. BXP is base XP. A figure like 35/43 next to PR means only 35 of 43 battles counted toward the rating. A dash means no verified value. A fresh lookup shows today’s public stats, not what the player had at the start of that battle.

## Shared history and local files

Automatic tracking is on by default. Upgrading from 2.4.27 or earlier turns it on once, even if previously disabled. Turn it off in **Settings → General** to stop new automatic submissions. Manual lookups still work.

Only server and account ID are submitted per player on both teams for daily public Vortex snapshots. Names, team assignments, battle IDs, chat and replay files aren’t included. History lasts about 31 days after the latest lookup or enrollment and is cleared once a profile is confirmed private. Your first lookup can only cover days already recorded. Cache, history and reduced logs stay in local app data. An existing PotatoAlert database is read only.

## Updates

The app checks at launch and every hour, notifying you once per version per session. With automatic installation enabled under **Updates and help**, the 60-second countdown pauses while the game has focus. Downloads can resume and are checked for size and SHA-256 before the app restarts. Lite stays on lite.

## Build and verify

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust handles streaming replay decoding. C# handles scoring, history and the UI and can take over parsing. Release builds include the native library. To use the WG Public API, set `WATER_QUALITY_WG_APP_ID`. Otherwise Vortex is used.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Replace the example game directory and the expected number of saved reports (649). The commands benchmark warmed-up parsing, compare C# and Rust results without the report cache, then check stored reports read-only.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```
