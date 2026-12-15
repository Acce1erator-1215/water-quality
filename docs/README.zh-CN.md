# 水质检测器 · 战舰世界

[English](../README.md) · [繁體中文](README.zh-TW.md) · **简体中文** · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

《战舰世界》开局后，快速查看对手的账号和单舰战绩。赛后还能复盘、看聊天记录、查近期表现。**支持国服（360 服）**，参见[国服设置](#cn)。

⬇　**[下载 Windows 版](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## 开局看对手，赛后看回放

**首次使用** | **对局与回放** | **玩家战绩**
:--- | :--- | :---
[安装与语言](#install) | [队伍战绩](#teams) | [业力](#karma) · [★ 军团战](#clan-battles)
[设置 → 通用](#settings) | [两队对比](#compare) | [查水表](#stats)
[外观](#appearance) | [历史对局](#history) | [账号总战绩](#overall)
[隐藏侧栏](#wide) | [对局聊天](#chat) | [玩家追踪](#tracker)
[自动更新](#updates) | [本场战报](#report) | [云端记录与本地数据](#data)

> 从对局名单到赛后战报，跟着示例看一遍。截图中的账号和战绩均为演示数据。

<a name="teams"></a>

## 01　开局快速判断对手水平

进入战斗时打开「队伍战绩」。左侧是己方，右侧是敌方。先找同类型、同等级的对手，通过整行底色查看生涯 PR，再看对方使用这艘船的场次和表现。点击图片可放大。

[![队伍战绩](screenshots/zh-cn/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/teams.png)

> 右侧的 Captain_P 账号胜率为 59.5%，但驾驶大和的 207 场里，单舰胜率为 52.2%。留意样本量，场次少时胜率波动很大。「—」代表数据不足。

<a name="karma"></a>

### 队伍战绩 · 业力

玩家名右侧的小数字是业力，反映游戏中的称赞与举报。短横线代表暂无数据，0 代表实际为零。历史对局补查的青色数字是当前业力。

<a name="clan-battles"></a>

### ★ 军团战

玩家昵称旁的金色 ★ 表示该玩家在服务器返回的最新赛季或上个赛季中至少参加过一场军团战。战绩隐藏或查询失败时也不会显示星号。

此功能默认开启。如需隐藏星号并停止查询，请关闭以下选项。

**设置 → 外观 → 战绩表格 → 用 ★ 标记近两个赛季参加过军团战的玩家**

金色星号会随玩家昵称的字号一起缩放。两张图使用同一份示例名单，请对比我方第一行 NorthBay 昵称左侧的变化。

**开启军团战星号**

[![开启军团战星号](screenshots/zh-cn/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/clan-stars-on.png)

**关闭军团战星号**

[![关闭军团战星号](screenshots/zh-cn/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/clan-stars-off.png)

[↑ 目录](#guide)

<a name="wide"></a>

### 隐藏侧栏

点击“隐藏侧栏”让两队数据占满窗口，再点左上角的 ☰ 恢复侧栏。

[![隐藏侧栏](screenshots/zh-cn/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/wide.png)

<a name="compare"></a>

### 两队对比

点侧栏的“两队对比”。上图按胜率排列玩家，下图显示胜率分布。先确认右侧有多少人公开战绩，再比较两队的平均值、中位数和各舰种表现。

[![两队对比](screenshots/zh-cn/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/compare.png)

[↑ 目录](#guide)

<a name="install"></a>

## 02　安装与语言

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. 只需下载此文件，已包含 .NET。右键选择「全部解压缩」，保留整个文件夹。
2. 运行 `水質檢測器.exe`。进入「设置 → 通用」，选择包含 `WorldOfWarships.exe` 的游戏目录，确认服务器。
3. 「舰名语言」选简体中文即可显示国际服中文舰名。想保留中文界面和英文舰名，把舰名语言改为 English。开启简称后，Vittorio Veneto 会显示为 V. Veneto。确认预览后点「保存」。

[![安装与语言](screenshots/zh-cn/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/settings.png)

<a name="cn"></a>

### 国服（360 服）

在「设置 → 通用」中选择包含 WorldOfWarships.exe 的国服游戏目录。如果自动识别失败，请将服务器设为「国服（CN）」，选择 Vortex API 并保存。进入对局后，打开「队伍战绩」即可查看双方的公开战绩。国服和亚服的数据相互独立，亚服云端每日建档不包含国服玩家。

[↑ 目录](#guide)

<a name="settings"></a>

## 03　设置 → 通用

**打开《战舰世界》时自动启动水质检测器**

登录 Windows 后会在后台检测游戏。关闭水质检测器后，下次打开游戏时仍可自动启动。

[![打开《战舰世界》时自动启动水质检测器](screenshots/zh-cn/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/start.png)

<a name="appearance"></a>

**外观**　可以分别调整玩家名和数据的字号。

[![外观](screenshots/zh-cn/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/appearance.png)

**背景**　选择背景图片并调整透明度，让表格更清晰。

**更新与支持**　自动下载并安装更新

[↑ 目录](#guide)

<a name="history"></a>

## 04　查找对局

打开「历史对局」，选择游戏账号，按日期、地图或舰名搜索。展开日期，选中左侧的 North，点「在主界面显示」查看两队，或点「赛后战报」查看本局表现。导出 CSV 保存单局数据，也可以导出全部筛选结果。

[![查找对局](screenshots/zh-cn/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/history.png)

搜索 `North`，左侧的 12 场对局中只有 2 场符合条件。点搜索框旁的 × 清除筛选。

[![历史对局 · North](screenshots/zh-cn/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/filter.png)

只有阵容的对局会在后台自动补查，进度显示在窗口底部，下次启动时继续。

> 对局缺失时先清空筛选条件，再检查账号、游戏目录和回放文件。

[↑ 目录](#guide)

<a name="chat"></a>

## 05　回看战斗聊天

打开「对局聊天」并选择回放文件。00:22 时 Captain_B 在队伍频道发言，00:26 时 Captain_A 只回复了分舰队。时间从回放开始计算，只能看到录制者收到的消息。

[![对局聊天](screenshots/zh-cn/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/chat.png)

[↑ 目录](#guide)

<a name="report"></a>

## 06　看懂战报

Captain_A 驾驶大和打出 123,456 伤害，击沉 2 艘、击落 4 架，获得 1,840 基础经验（BXP）。单场 PR 2,090 反映本局表现与同舰基准的对比。MC 根据结算数据估算贡献。

[![赛后战报 · 显示详细栏位](screenshots/zh-cn/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/score.png)

> 「—」表示没有可靠数据，0 表示实际为零。在战报中选择观看回放可回看本局。打不开时请检查原始 .wowsreplay 文件是否还在，以及客户端版本是否兼容。

[↑ 目录](#guide)

<a name="stats"></a>

## 07　查询玩家

从「查水表」进入「近期战绩」。选择自己的账号，或输入其他玩家的完整昵称，选好服务器再点「查询」。核对报表上方的昵称，更改统计周期，或点「账号总战绩」查看生涯数据。

[![查询玩家](screenshots/zh-cn/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/recent.png)

> 示例中近 7 天打了 3 场，获胜 2 场，场均伤害 103,456。PR 旁的 35/43 表示 43 场里有 35 场参与计算。隐藏战绩、快照缺失或回放缺少结算数据都会影响统计。

### 怎么看战绩

BXP 指基础经验。短横线表示暂无可核实的数据。补查显示的是查询时的公开战绩，不能还原开战时的数据。

<a name="overall"></a>

### 账号总战绩

先对比单野和组队的场次与胜率，再从环形图查看常玩的舰种。下方柱状图按等级统计场次。

[![账号总战绩](screenshots/zh-cn/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/overall.png)

[↑ 目录](#guide)

<a name="tracker"></a>

## 08　追踪常遇到的玩家

「玩家追踪」统计队友和对手，不含自己。同一玩家每局只计一次。选择时间范围，搜索并选中玩家，点「追踪」加星。只显示已追踪的玩家即可快速找到他们。图中的 Captain_B 共遇到 7 次。

[![追踪常遇到的玩家](screenshots/zh-cn/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/tracker.png)

[↑ 目录](#guide)

<a name="data"></a>

## 09　云端记录与本地数据

默认开启自动记录。由 2.4.27 或更早的版本升级时，即使之前关闭过也会自动开启一次。可在**设置 → 通用**中关闭，之后仍可手动查询。

程序逐个提交双方玩家的服务器和账号 ID，以便云端每天通过 Vortex 记录公开战绩。不会上传昵称、所属队伍、对局编号、聊天内容或回放文件。数据自最后一次查询或建档起保留约 31 天，确认隐藏战绩后清除。首次查询能看到多少天取决于已有记录。缓存、历史和精简日志存放在 Windows 本地应用数据目录，已有的 PotatoAlert 数据库只读访问。

[↑ 目录](#guide)

<a name="updates"></a>

## 自动更新

**设置 → 更新与支持 → 检查更新**

[![自动更新](screenshots/zh-cn/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-cn/updates.png)

启动时和每小时检查更新，每次运行对同一版本只提醒一次。在**更新与支持**中开启自动安装后，倒计时 60 秒，切到游戏时暂停。下载支持断点续传，安装前校验文件大小和 SHA-256，安装完成后重启。

[↑ 目录](#guide) · [编译与验证](#build)

<a name="build"></a>

## 编译与验证

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust 负责流式解析回放，C# 负责评分、历史数据、界面和备用解析。发行版已包含原生库。使用 WG 公共 API 时需设置 `WATER_QUALITY_WG_APP_ID`，未设置时使用 Vortex。

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

请替换游戏目录和预期能匹配的战报数（示例为 649）。以下命令依次测试预热后的解析性能、绕过缓存比对 C# 和 Rust 的结果、以只读方式核对已保存的战报。

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

[↑ 目录](#guide)
