# 水质检测器 · 战舰世界

[繁體中文](../README.md) · [English](README.en.md) · **简体中文** · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

> **支持国服（360 服）**　在「设置 → 通用」中选择包含 WorldOfWarships.exe 的国服游戏目录。如果自动识别失败，请将服务器设为「国服（CN）」，选择 Vortex API 并保存。进入对局后，打开「队伍战绩」即可查看双方的公开战绩。国服和亚服的数据相互独立，亚服云端每日建档不包含国服玩家。

⬇　**[下载 Windows 版](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[图文使用指南](manual/zh-cn.md)**

![队伍战绩](manual/images/zh-cn-teams.png)

[安装与语言](manual/zh-cn.md#install)　 · 　[开局快速判断对手水平](manual/zh-cn.md#teams)　 · 　[查找对局](manual/zh-cn.md#history)　 · 　[看懂战报](manual/zh-cn.md#report)　 · 　[查询玩家](manual/zh-cn.md#stats)

---

查看双方阵容、复盘单场表现，也可以查玩家最近的战绩。程序直接读取游戏回放，无需安装其他回放工具。

## 下载与设置

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> 只需下载此文件，已包含 .NET。右键选择「全部解压缩」，保留整个文件夹。

1. 完整解压安装包，双击 `水質檢測器.exe`。文件名是繁体中文。
2. 在**设置 → 通用**中选择包含 `WorldOfWarships.exe` 的游戏目录、服务器和界面语言。舰名语言可以单独设置。
3. 打开**历史对局**，选中一场即可查看双方战绩或导出 CSV。只有阵容的对局会在后台自动补查，进度显示在窗口底部，下次启动时继续。

**业力**　玩家名右侧的小数字是业力，反映游戏中的称赞与举报。短横线代表暂无数据，0 代表实际为零。历史对局补查的青色数字是当前业力。

**设置 → 通用**　打开《战舰世界》时自动启动水质检测器

登录 Windows 后会在后台检测游戏。关闭水质检测器后，下次打开游戏时仍可自动启动。

---

## 怎么看战绩

在**查水表**里切换近期战绩和账号总战绩。BXP 指基础经验。PR 旁的 35/43 表示 43 场中有 35 场参与评分。短横线表示暂无可核实的数据。补查显示的是查询时的公开战绩，不能还原开战时的数据。

## 云端记录与本地数据

默认开启自动记录。由 2.4.27 或更早的版本升级时，即使之前关闭过也会自动开启一次。可在**设置 → 通用**中关闭，之后仍可手动查询。

程序逐个提交双方玩家的服务器和账号 ID，以便云端每天通过 Vortex 记录公开战绩。不会上传昵称、所属队伍、对局编号、聊天内容或回放文件。数据自最后一次查询或建档起保留约 31 天，确认隐藏战绩后清除。首次查询能看到多少天取决于已有记录。缓存、历史和精简日志存放在 Windows 本地应用数据目录，已有的 PotatoAlert 数据库只读访问。

## 自动更新

启动时和每小时检查更新，每次运行对同一版本只提醒一次。在**更新与支持**中开启自动安装后，倒计时 60 秒，切到游戏时暂停。下载支持断点续传，安装前校验文件大小和 SHA-256，安装完成后重启。

<details>
<summary><strong>编译与验证</strong></summary>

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

</details>
