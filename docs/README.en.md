# Water Quality for World of Warships

[繁體中文](../README.md) · **English** · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

Browse team lineups, open a post-battle scoreboard or check how a player has been doing lately. The app reads your own replays. You don’t need to install a separate replay viewer.

⬇　**[Download for Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[Illustrated user guide](manual/en-us.md)**

![Teams](manual/images/en-us-teams.png)

[Set up the game and ship names](manual/en-us.md#install)　 · 　[Read the opposition at a glance](manual/en-us.md#teams)　 · 　[Find a battle](manual/en-us.md#history)　 · 　[Read the scoreboard](manual/en-us.md#report)　 · 　[Look up a player](manual/en-us.md#stats)

---

## Get started

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> Download only this file. It includes .NET. Right-click it, select Extract All and keep the folder intact.

1. Extract the entire archive and run `水質檢測器.exe`.
2. In **Settings → General**, select the folder containing `WorldOfWarships.exe`, your server and the interface language. Ship names have a separate setting.
3. Open **Match history** and select a battle to see both teams or export a CSV. The progress bar tracks background lookups for roster-only entries. Saved progress survives a restart.

**Karma**　The small number beside a player's name is Karma, based on in-game compliments and reports. A dash means unavailable. Zero is a real value. Teal numbers in refreshed history show current Karma.

**Settings → General**　Start Water Quality when World of Warships opens

Detects the game in the background after you sign in to Windows, even when this window is closed.

---

## Reading the stats

In **Player stats**, switch between **Recent** and **Overall**. BXP is base XP. A figure like 35/43 next to PR means only 35 of 43 battles counted toward the rating. A dash means no verified value. A fresh lookup shows today’s public stats, not what the player had at the start of that battle.

## Shared history and local files

Automatic tracking is on by default. Upgrading from 2.4.27 or earlier turns it on once, even if previously disabled. Turn it off in **Settings → General** to stop new automatic submissions. Manual lookups still work.

Only server and account ID are submitted per player on both teams for daily public Vortex snapshots. Names, team assignments, battle IDs, chat and replay files aren’t included. History lasts about 31 days after the latest lookup or enrollment and is cleared once a profile is confirmed private. Your first lookup can only cover days already recorded. Cache, history and reduced logs stay in local app data. An existing PotatoAlert database is read only.

## Updates

The app checks at launch and every hour, notifying you once per version per session. With automatic installation enabled under **Updates and help**, the 60-second countdown pauses while the game has focus. Downloads can resume and are checked for size and SHA-256 before the app restarts.

<details>
<summary><strong>Build and verify</strong></summary>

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

</details>
