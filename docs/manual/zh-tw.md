# 水質檢測器 · 圖文使用手冊

[English](en-us.md) · [繁體中文](zh-tw.md) · [简体中文](zh-cn.md) · [日本語](ja-jp.md) · [한국어](ko-kr.md) · [Русский](ru-ru.md) · [Deutsch](de-de.md) · [Français](fr-fr.md) · [Português](pt-br.md) · [Español](es-es.md)

**[← 水質檢測器](../../README.md)**　·　⬇ [water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

[安裝與語言](#install) | [開局先看對手實力](#teams) | [設定 → 通用](#settings)
:--- | :--- | :---
[找一場對局](#history) | [回看對局聊天](#chat) | [讀懂戰報](#report)
[查自己或其他玩家](#stats) | [追蹤常遇到的玩家](#tracker) | [資料分享與更新](#data)

> 從第一場對局開始。下圖使用示範帳號與模擬戰績，實際數字會依你的重播和可查到的公開紀錄而異。

<a name="install"></a>

## 01　安裝與語言

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. 只下載這個檔案，已內含 .NET。右鍵選「全部解壓縮」，保留整個資料夾。
2. 完整解壓縮 Windows x64 版，執行「水質檢測器.exe」。開啟「設定 → 通用」，選取含 WorldOfWarships.exe 的資料夾，確認伺服器。
3. 「艦名語言」選繁體中文就會顯示「大和」和「米諾陶」。想保留繁中介面和英文艦名，將艦名語言改為 English。開啟簡稱後，Vittorio Veneto 會顯示為 V. Veneto。確認預覽後按「儲存」。

![安裝與語言](images/zh-tw-settings.png)

<a name="teams"></a>

## 02　開局先看對手實力

進入一場遊戲時，開啟「隊伍戰績」。左邊是我方，右邊是敵方。先找出與你同艦種、同階的對手，從整列底色看生涯 PR，再看他使用這艘船的場數與表現。點圖可放大。

![隊伍戰績](images/zh-tw-teams.png)

> 以右側第一列的 Captain_P 為例，帳號勝率是 59.5%，但開大和的 207 場中，單艦勝率是 52.2%。比較時要一起看場數，場數少時，幾場勝敗就能讓數字大幅變動。「—」代表資料不足。

![敵方隊伍 · Captain_P](images/zh-tw-enemy.png)

### 隊伍戰績 · 業力

玩家名稱右側的小數字是業力，反映遊戲內的稱讚與檢舉。「—」表示查不到，0 表示已知為零。歷史對局補查的青色數字是目前業力。

<details>
<summary>隊伍戰績 · 業力</summary>

![隊伍戰績 · 業力](../gallery/zh-tw-karma.png)

</details>

### 兩隊比較

進入對局後，從「隊伍戰績」比較雙方的帳號與單艦表現。整列底色代表生涯 PR。要看雙方各艦種或還原聊天內容，可從側欄切換兩隊比較或對局聊天。

![兩隊比較](../gallery/zh-tw-compare.png)

<a name="settings"></a>

## 03　設定 → 通用

**開啟《戰艦世界》時自動啟動水質檢測器**

登入 Windows 後在背景偵測遊戲。關閉水質檢測器後，仍可在下一次開啟遊戲時自動啟動。

![開啟《戰艦世界》時自動啟動水質檢測器](../gallery/zh-tw-start.png)

**外觀**　玩家名稱和數據可以分開調整字級。

<details>
<summary>外觀</summary>

![外觀](../gallery/zh-tw-appearance.png)

</details>

**背景**　選擇背景圖片並調整透明度，讓表格更容易閱讀。

**更新與支援**　自動下載並安裝更新

<a name="history"></a>

## 04　找一場對局

開啟「歷史對局」，先選遊戲帳號，再輸入日期、地圖或艦名。展開日期，點左邊的 North。按「在主畫面顯示」可比較兩隊，按「戰後戰報」看本場。匯出 CSV 只匯出選取的對局，匯出篩選結果則涵蓋符合條件的場次。

![找一場對局](images/zh-tw-history.png)

<details>
<summary>歷史對局 · North</summary>

![歷史對局 · North](../gallery/zh-tw-filter.png)

</details>

<a name="chat"></a>

## 05　回看對局聊天

點「對局聊天」選擇重播檔。00:22 的 Captain_B 在隊伍頻道發言，00:26 的 Captain_A 則只回覆給分艦隊。時間從重播開始計算，只能查看錄製者當時收到的訊息。

![對局聊天](images/zh-tw-chat.png)

<a name="report"></a>

## 06　讀懂戰報

看 Captain_A 這列。大和造成 123,456 傷害，擊沉 2 艘、擊落 4 架，拿到 1,840 基礎經驗（BXP）。單場 PR 2,090 用來比較這場和同艦基準的表現。MC 是另一項以結算資料估算的貢獻分數。

![讀懂戰報](images/zh-tw-report.png)

> 「—」表示缺少能確認的資料，0 才是已知的零。要回看這場，從戰報選擇觀看回放。若找不到對應重播，先確認原始 .wowsreplay 檔還在，且遊戲版本相容。

<details>
<summary>戰後戰報 · 顯示詳細欄位</summary>

![戰後戰報 · 顯示詳細欄位](../gallery/zh-tw-score.png)

</details>

<a name="stats"></a>

## 07　查自己或其他玩家

打開「查水表」會先看到近期戰績。上方可選自己的帳號，也能輸入其他玩家的完整名稱、選對伺服器再按「查詢」。確認報表上的名稱後切換期間，或按「帳號總戰績」看生涯表現。

![查自己或其他玩家](images/zh-tw-recent.png)

> 圖中近 7 天打了 3 場，勝 2 場，勝率 66.67%，場均傷害 103,456。PR 旁若有 35/43，代表只用其中 35 場計算。私人戰績、缺少快照或重播未記錄結算，都可能使資料不完整。

<a name="tracker"></a>

## 08　追蹤常遇到的玩家

「玩家追蹤」會統計敵我雙方，排除自己。同一玩家每場只算一次。選期間、搜尋名稱、點選玩家，再按「追蹤」。星號代表已追蹤，勾選「只看已追蹤」可縮小清單。圖中的 Captain_B 共遇過 7 場。

![追蹤常遇到的玩家](images/zh-tw-tracker.png)

<a name="data"></a>

## 09　資料分享與更新

自動記錄預設開啟，會送出雙方玩家的伺服器與帳號 ID，以建立每日公開戰績快照。可在「設定 → 通用」關閉。手動查詢仍可使用。找不到對局時，先清除篩選，再確認帳號、遊戲路徑與重播檔。

 - 設定 → 更新與支援 → 檢查更新
 - 設定 → 更新與支援 → 圖文使用手冊
