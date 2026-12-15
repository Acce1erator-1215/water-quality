# Water Quality for World of Warships

**English** · [繁體中文](docs/README.zh-TW.md) · [简体中文](docs/README.zh-CN.md) · [日本語](docs/README.ja.md) · [Русский](docs/README.ru.md) · [Français](docs/README.fr.md) · [Deutsch](docs/README.de.md) · [한국어](docs/README.ko.md) · [Português (Brasil)](docs/README.pt-BR.md) · [Español](docs/README.es.md)

Browse team lineups, open a post-battle scoreboard or check how a player has been doing lately. The app reads your own replays. You don’t need to install a separate replay viewer.

⬇　**[Download for Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## From the opening lineup to the replay

**Getting started** | **Battles and replays** | **Player stats**
:--- | :--- | :---
[Set up the game and ship names](#install) | [Teams](#teams) | [Karma](#karma) · [★ Clan Battles](#clan-battles)
[Settings → General](#settings) | [Compare teams](#compare) | [Player stats](#stats)
[Appearance](#appearance) | [Match history](#history) | [Overall](#overall)
[Hide sidebar](#wide) | [Battle chat](#chat) | [Player tracker](#tracker)
[Updates](#updates) | [Battle report](#report) | [Shared history and local files](#data)

> Follow one battle from the team list to the final scoreboard. The screenshots use fictional captains and sample results.

<a name="teams"></a>

## 01　Read the opposition at a glance

When a battle loads, open Teams. Allies are on the left and enemies on the right. Match up ships of the same class and tier. Scan the row colors for career PR, then check how much experience each opponent has on this particular ship. Click an image to enlarge it.

[![Teams](docs/screenshots/en-us/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/teams.png)

> Captain_P has a 59.5% account win rate. In Yamato, the same player has won 52.2% over 207 battles. Check the sample size before drawing conclusions. A dash means unavailable data.

<a name="karma"></a>

### Teams · Karma

The number next to a player’s name is Karma. It reflects compliments and reports. A dash means unavailable. Teal numbers in refreshed history show current Karma.

<a name="clan-battles"></a>

### ★ Clan Battles

A gold ★ next to a name means the player took part in at least one Clan Battle in the latest season reported by the server or the season before it. No star can also mean the stats are private or unavailable.

Stars are on by default. Turn off this option to hide them and stop the lookups.

**Settings → Appearance → Team table → Show ★ for recent Clan Battles players**

The gold star scales with the player name. Compare NorthBay in the first row of the same sample roster below.

**Stars on**

[![Stars on](docs/screenshots/en-us/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/clan-stars-on.png)

**Stars off**

[![Stars off](docs/screenshots/en-us/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/clan-stars-off.png)

[↑ Contents](#guide)

<a name="wide"></a>

### Hide sidebar

Choose **Hide sidebar** to give both teams more room. Use ☰ at the top left to bring it back.

[![Hide sidebar](docs/screenshots/en-us/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/wide.png)

<a name="compare"></a>

### Compare teams

Select **Compare teams** in the sidebar. The top chart ranks players by win rate. The lower chart shows the distribution. Check how many players have public stats before comparing team averages, medians and ship classes.

[![Compare teams](docs/screenshots/en-us/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/compare.png)

[↑ Contents](#guide)

<a name="install"></a>

## 02　Set up the game and ship names

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. Download only this file. It includes .NET. Right-click it, select Extract All and keep the folder intact.
2. Run `水質檢測器.exe`. In Settings → General, choose the folder containing `WorldOfWarships.exe` and check the server.
3. Set Ship name language to English to keep English names in any interface. Turn on short names to see V. Veneto instead of Vittorio Veneto. Check the preview and select Save.

[![Set up the game and ship names](docs/screenshots/en-us/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/settings.png)

[↑ Contents](#guide)

<a name="settings"></a>

## 03　Settings → General

**Start Water Quality when World of Warships opens**

Detects the game in the background after you sign in to Windows, even when this window is closed.

[![Start Water Quality when World of Warships opens](docs/screenshots/en-us/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/start.png)

<a name="appearance"></a>

**Appearance**　Adjust the size of names and stats separately.

[![Appearance](docs/screenshots/en-us/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/appearance.png)

**Background**　Choose an image and set the transparency.

**Updates and help**　Download and install updates automatically

[↑ Contents](#guide)

<a name="history"></a>

## 04　Find a battle

In Match history, select your account and search by date, map or ship. Expand a day and select North. Show on main screen loads the teams. Post-battle report opens that battle’s results. Export CSV saves the selected battle, while the filtered export covers all matching battles.

[![Find a battle](docs/screenshots/en-us/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/history.png)

Enter `North` to narrow the list from 12 battles to two. Select × beside the search box to restore the list.

[![Match history · North](docs/screenshots/en-us/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/filter.png)

The progress bar tracks background lookups for roster-only entries. Saved progress survives a restart.

> If a battle is missing, clear filters and check your account, game folder and replay files.

[↑ Contents](#guide)

<a name="chat"></a>

## 05　Read a replay’s chat

Open Battle chat and select the replay. At 00:22 Captain_B writes to the team. At 00:26 Captain_A replies only to the division. Times start at the beginning of the replay. Only messages received by the recording player are available.

[![Battle chat](docs/screenshots/en-us/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/chat.png)

[↑ Contents](#guide)

<a name="report"></a>

## 06　Read the scoreboard

Captain_A dealt 123,456 damage in Yamato, sank two ships, shot down four aircraft and earned 1,840 base XP (BXP). The battle PR of 2,090 compares this performance with the ship’s benchmarks. MC estimates contribution from the available results.

[![Post-battle report · Detailed Columns](docs/screenshots/en-us/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/score.png)

> A dash means the value is unavailable. Zero is a recorded result. To watch the battle, use Watch Replay from the report. Check that the original .wowsreplay file is still available and your game version can open it.

[↑ Contents](#guide)

<a name="stats"></a>

## 07　Look up a player

Player stats opens on Recent. Select your own account or enter another player’s exact name, choose the server and click Look up. Check the name above the report, then change the period or switch to Overall for lifetime stats.

[![Look up a player](docs/screenshots/en-us/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/recent.png)

> Here Captain_A won two of three battles in seven days, averaging 103,456 damage. A PR marked 35/43 uses 35 battles out of 43. Private profiles, missing snapshots and incomplete replays can leave gaps.

### Reading the stats

BXP is base XP. A dash means no verified value. A fresh lookup shows the public stats available at the time of the lookup.

<a name="overall"></a>

### Overall

Compare solo and division win rates alongside the number of battles. The ring shows the ship classes you play most. The bars show battles by tier.

[![Overall](docs/screenshots/en-us/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/overall.png)

[↑ Contents](#guide)

<a name="tracker"></a>

## 08　Track familiar players

Player tracker counts allies and opponents once per battle, excluding you. Choose a period, search for a name, select the row and click Track. A star marks tracked players. Select Tracked only to narrow the list. Captain_B appears in seven battles here.

[![Track familiar players](docs/screenshots/en-us/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/tracker.png)

[↑ Contents](#guide)

<a name="data"></a>

## 09　Shared history and local files

Automatic tracking is on by default. Upgrading from 2.4.27 or earlier turns it on once, even if previously disabled. Turn it off in **Settings → General** to stop new automatic submissions. Manual lookups still work.

Only server and account ID are submitted per player on both teams for daily public Vortex snapshots. Names, team assignments, battle IDs, chat and replay files aren’t included. History lasts about 31 days after the latest lookup or enrollment and is cleared once a profile is confirmed private. Your first lookup can only cover days already recorded. Cache, history and reduced logs stay in local app data. An existing PotatoAlert database is read only.

[↑ Contents](#guide)

<a name="updates"></a>

## Updates

**Settings → Updates and help → Check for updates**

[![Updates](docs/screenshots/en-us/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/en-us/updates.png)

The app checks at launch and every hour, notifying you once per version per session. With automatic installation enabled under **Updates and help**, the 60-second countdown pauses while the game has focus. Downloads can resume and are checked for size and SHA-256 before the app restarts.

[↑ Contents](#guide) · [Build and verify](#build)

<a name="build"></a>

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

[↑ Contents](#guide)
