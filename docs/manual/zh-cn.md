# 水质检测器 · 图文使用指南

[English](en-us.md) · [繁體中文](zh-tw.md) · [简体中文](zh-cn.md) · [日本語](ja-jp.md) · [한국어](ko-kr.md) · [Русский](ru-ru.md) · [Deutsch](de-de.md) · [Français](fr-fr.md) · [Português](pt-br.md) · [Español](es-es.md)

**[← 水质检测器 · 战舰世界](../README.zh-CN.md)**　·　⬇ [water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

[安装与语言](#install) | [开局快速判断对手水平](#teams) | [设置 → 通用](#settings)
:--- | :--- | :---
[查找对局](#history) | [回看战斗聊天](#chat) | [看懂战报](#report)
[查询玩家](#stats) | [追踪常遇到的玩家](#tracker) | [数据共享与更新](#data)

> 从对局名单到赛后战报，跟着示例看一遍。截图中的账号和战绩均为演示数据。

## 国服（360 服）设置

水质检测器支持《战舰世界》国服（360 服）。在「设置 → 通用」中选择包含 WorldOfWarships.exe 的国服游戏目录。如果自动识别失败，请将服务器设为「国服（CN）」，选择 Vortex API 并保存。进入对局后，打开「队伍战绩」即可查看双方的公开战绩。国服和亚服的数据相互独立，亚服云端每日建档不包含国服玩家。

![打开《战舰世界》时自动启动水质检测器](../gallery/zh-cn-start.png)

<a name="install"></a>

## 01　安装与语言

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. 只需下载此文件，已包含 .NET。右键选择「全部解压缩」，保留整个文件夹。
2. 完整解压 Windows x64 版后运行「水質檢測器.exe」。进入「设置 → 通用」，选择包含 WorldOfWarships.exe 的游戏目录，确认服务器。
3. 「舰名语言」选简体中文即可显示国际服中文舰名。想保留中文界面和英文舰名，把舰名语言改为 English。开启简称后，Vittorio Veneto 会显示为 V. Veneto。确认预览后点「保存」。

![安装与语言](images/zh-cn-settings.png)

<a name="teams"></a>

## 02　开局快速判断对手水平

进入战斗时打开「队伍战绩」。左侧是己方，右侧是敌方。先找同类型、同等级的对手，通过整行底色查看生涯 PR，再看对方使用这艘船的场次和表现。点击图片可放大。

![队伍战绩](images/zh-cn-teams.png)

> 第一行的 Captain_P 账号胜率为 59.5%，但驾驶大和的 207 场里，单舰胜率为 52.2%。留意样本量，场次少时胜率波动很大。「—」代表数据不足。

![敌方 · Captain_P](images/zh-cn-enemy.png)

### 队伍战绩 · 业力

玩家名右侧的小数字是业力，反映游戏中的称赞与举报。短横线代表暂无数据，0 代表实际为零。历史对局补查的青色数字是当前业力。

<details>
<summary>队伍战绩 · 业力</summary>

![队伍战绩 · 业力](../gallery/zh-cn-karma.png)

</details>

### 两队对比

进入战斗后，从「队伍战绩」查看双方的账号和单舰数据。整行底色对应生涯 PR。侧栏还能按舰种对比两队，或查看对局聊天记录。

![两队对比](../gallery/zh-cn-compare.png)

<a name="settings"></a>

## 03　设置 → 通用

**打开《战舰世界》时自动启动水质检测器**

登录 Windows 后会在后台检测游戏。关闭水质检测器后，下次打开游戏时仍可自动启动。

**外观**　可以分别调整玩家名和数据的字号。

<details>
<summary>外观</summary>

![外观](../gallery/zh-cn-appearance.png)

</details>

**背景**　选择背景图片并调整透明度，让表格更清晰。

**更新与支持**　自动下载并安装更新

<a name="history"></a>

## 04　查找对局

打开「历史对局」，选择游戏账号，按日期、地图或舰名搜索。展开日期，选中左侧的 North，点「在主界面显示」查看两队，或点「赛后战报」查看本局表现。导出 CSV 保存单局数据，也可以导出全部筛选结果。

![查找对局](images/zh-cn-history.png)

<details>
<summary>历史对局 · North</summary>

![历史对局 · North](../gallery/zh-cn-filter.png)

</details>

<a name="chat"></a>

## 05　回看战斗聊天

打开「对局聊天」并选择回放文件。00:22 时 Captain_B 在队伍频道发言，00:26 时 Captain_A 只回复了分舰队。时间从回放开始计算，只能看到录制者收到的消息。

![对局聊天](images/zh-cn-chat.png)

<a name="report"></a>

## 06　看懂战报

Captain_A 驾驶大和打出 123,456 伤害，击沉 2 艘、击落 4 架，获得 1,840 基础经验（BXP）。单场 PR 2,090 反映本局表现与同舰基准的对比。MC 根据结算数据估算贡献。

![看懂战报](images/zh-cn-report.png)

> 「—」表示没有可靠数据，0 表示实际为零。在战报中选择观看回放可回看本局。打不开时请检查原始 .wowsreplay 文件是否还在，以及客户端版本是否兼容。

<details>
<summary>赛后战报 · 显示详细栏位</summary>

![赛后战报 · 显示详细栏位](../gallery/zh-cn-score.png)

</details>

<a name="stats"></a>

## 07　查询玩家

从「查水表」进入「近期战绩」。选择自己的账号，或输入其他玩家的完整昵称，选好服务器再点「查询」。核对报表上方的昵称，更改统计周期，或点「账号总战绩」查看生涯数据。

![查询玩家](images/zh-cn-recent.png)

> 示例中近 7 天打了 3 场，获胜 2 场，场均伤害 103,456。PR 旁的 35/43 表示 43 场里有 35 场参与计算。隐藏战绩、快照缺失或回放缺少结算数据都会影响统计。

<a name="tracker"></a>

## 08　追踪常遇到的玩家

「玩家追踪」统计队友和对手，不含自己。同一玩家每局只计一次。选择时间范围，搜索并选中玩家，点「追踪」加星。只显示已追踪的玩家即可快速找到他们。图中的 Captain_B 共遇到 7 次。

![追踪常遇到的玩家](images/zh-cn-tracker.png)

<a name="data"></a>

## 09　数据共享与更新

自动记录默认开启，会发送双方玩家的服务器和账号 ID，用于每天记录公开战绩。在「设置 → 通用」关闭后仍能手动查询。对局缺失时先清空筛选条件，再检查账号、游戏目录和回放文件。

 - 设置 → 更新与支持 → 检查更新
 - 设置 → 更新与支持 → 图文使用指南
