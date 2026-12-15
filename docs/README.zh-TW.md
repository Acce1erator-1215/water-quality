# 水質檢測器

[English](../README.md) · **繁體中文** · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

《戰艦世界》開局後，直接對照兩隊玩家的帳號與單艦戰績。打完再從歷史對局查戰報、回看聊天，或看看自己最近常開的艦船表現如何。

⬇　**[下載 Windows 版](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## 開局看對手，戰後查回放

**第一次使用** | **對局與回放** | **玩家戰績**
:--- | :--- | :---
[安裝與語言](#install) | [隊伍戰績](#teams) | [業力](#karma) · [★ 公會戰](#clan-battles)
[設定 → 通用](#settings) | [兩隊比較](#compare) | [查水表](#stats)
[外觀](#appearance) | [歷史對局](#history) | [帳號總戰績](#overall)
[隱藏側欄](#wide) | [對局聊天](#chat) | [玩家追蹤](#tracker)
[自動更新與發行](#updates) | [本場戰報](#report) | [公開戰績與本機資料](#data)

> 從第一場對局開始。下圖使用示範帳號與模擬戰績，實際數字會依你的重播和可查到的公開紀錄而異。

<a name="teams"></a>

## 01　開局先看對手實力

進入一場遊戲時，開啟「隊伍戰績」。左邊是我方，右邊是敵方。先找出與你同艦種、同階的對手，從整列底色看生涯 PR，再看他使用這艘船的場數與表現。點圖可放大。

[![隊伍戰績](screenshots/zh-tw/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/teams.png)

> 以右側的 Captain_P 為例，帳號勝率是 59.5%，但開大和的 207 場中，單艦勝率是 52.2%。比較時要一起看場數，場數少時，幾場勝敗就能讓數字大幅變動。「—」代表資料不足。

<a name="karma"></a>

### 隊伍戰績 · 業力

玩家名稱右側的小數字是業力，反映遊戲內的稱讚與檢舉。「—」表示查不到，0 表示已知為零。歷史對局補查的青色數字是目前業力。

<a name="clan-battles"></a>

### ★ 公會戰

玩家名稱旁的金色 ★ 代表該玩家在伺服器提供的最新一季或前一季，至少打過一場公會戰。戰績隱藏或查不到資料時也不會顯示星號。

這項功能預設開啟。若想隱藏星號並停止這項查詢，請關閉以下選項。

**設定 → 外觀 → 戰績表格 → 以 ★ 標示近兩季打過公會戰的玩家**

金色星號會跟著玩家名稱的字級一起縮放。下方是同一份示範名單，可對照我方第一列 NorthBay 的名字左側。

**開啟公會戰星號**

[![開啟公會戰星號](screenshots/zh-tw/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/clan-stars-on.png)

**關閉公會戰星號**

[![關閉公會戰星號](screenshots/zh-tw/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/clan-stars-off.png)

[↑ 目錄](#guide)

<a name="wide"></a>

### 隱藏側欄

選「隱藏側欄」可把寬度留給兩隊資料。按左上角 ☰ 就能展開側欄。

[![隱藏側欄](screenshots/zh-tw/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/wide.png)

<a name="compare"></a>

### 兩隊比較

從側欄切到「兩隊比較」。上方折線圖把玩家依勝率排序，下方曲線呈現勝率分布。右側先確認有幾位玩家公開戰績，再看平均值、中位數和各艦種的差距。

[![兩隊比較](screenshots/zh-tw/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/compare.png)

[↑ 目錄](#guide)

<a name="install"></a>

## 02　安裝與語言

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. 下載上方的 ZIP，裡面已包含 .NET。右鍵選「全部解壓縮」，保留整個資料夾。
2. 執行 `水質檢測器.exe`。開啟「設定 → 通用」，選取含 `WorldOfWarships.exe` 的資料夾，確認伺服器。
3. 「艦名語言」選繁體中文就會顯示「大和」和「米諾陶」。想保留繁中介面和英文艦名，將艦名語言改為 English。開啟簡稱後，Vittorio Veneto 會顯示為 V. Veneto。確認預覽後按「儲存」。

[![安裝與語言](screenshots/zh-tw/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/settings.png)

[↑ 目錄](#guide)

<a name="settings"></a>

## 03　設定 → 通用

**開啟《戰艦世界》時自動啟動水質檢測器**

登入 Windows 後在背景偵測遊戲。關閉水質檢測器後，仍可在下一次開啟遊戲時自動啟動。

[![開啟《戰艦世界》時自動啟動水質檢測器](screenshots/zh-tw/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/start.png)

<a name="appearance"></a>

**外觀**　玩家名稱和數據可以分開調整字級。

[![外觀](screenshots/zh-tw/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/appearance.png)

**背景**　選擇背景圖片並調整透明度，讓表格更容易閱讀。

[**更新與支援**](#updates)　可在這裡選擇是否自動下載並安裝更新。

[↑ 目錄](#guide)

<a name="history"></a>

## 04　找一場對局

開啟「歷史對局」，先選遊戲帳號，再輸入日期、地圖或艦名。展開日期，點左邊的 North。按「在主畫面顯示」可比較兩隊，按「戰後戰報」看本場。匯出 CSV 只匯出選取的對局，匯出篩選結果則涵蓋符合條件的場次。

[![找一場對局](screenshots/zh-tw/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/history.png)

輸入 `North` 後，左側 12 場只剩 2 場符合條件。按搜尋框旁的 × 可還原清單。

[![歷史對局 · North](screenshots/zh-tw/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/filter.png)

程式會讀取本機重播，背景補查只有名單的場次，並在視窗底部顯示進度。關閉程式後，下次啟動會從上次的進度繼續。

「目前戰績（補查）」是查詢當時可公開取得的數字。隱藏資料、找不到帳號或來源未回傳的欄位會以短橫線顯示。若本機有 PotatoAlert 歷史資料庫，程式會以唯讀模式載入。快取、歷史及已縮減內容的日誌存放於 Windows 本機應用程式資料目錄。

> 找不到對局時，先清除篩選，再確認帳號、遊戲路徑與重播檔。

[↑ 目錄](#guide)

<a name="chat"></a>

## 05　回看對局聊天

點「對局聊天」選擇重播檔。00:22 的 Captain_B 在隊伍頻道發言，00:26 的 Captain_A 則只回覆給分艦隊。時間從重播開始計算，只能查看錄製者當時收到的訊息。

[![對局聊天](screenshots/zh-tw/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/chat.png)

[↑ 目錄](#guide)

<a name="report"></a>

## 06　讀懂戰報

看 Captain_A 這列。大和造成 123,456 傷害，擊沉 2 艘、擊落 4 架，拿到 1,840 基礎經驗（BXP）。單場 PR 2,090 用來比較這場和同艦基準的表現。MC 是另一項以結算資料估算的貢獻分數。

[![戰後戰報 · 顯示詳細欄位](screenshots/zh-tw/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/score.png)

> 「—」表示缺少能確認的資料，0 才是已知的零。要回看這場，從戰報選擇觀看回放。若找不到對應重播，先確認原始 .wowsreplay 檔還在，且遊戲版本相容。

[↑ 目錄](#guide)

<a name="stats"></a>

## 07　查自己或其他玩家

打開「查水表」會先看到近期戰績。上方可選自己的帳號，也能輸入其他玩家的完整名稱、選對伺服器再按「查詢」。確認報表上的名稱後切換期間，或按「帳號總戰績」看生涯表現。

[![查自己或其他玩家](screenshots/zh-tw/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/recent.png)

> 圖中近 7 天打了 3 場，勝 2 場，勝率 66.67%，場均傷害 103,456。PR 旁若有 35/43，代表只用其中 35 場計算。私人戰績、缺少快照或重播未記錄結算，都可能使資料不完整。

<a name="overall"></a>

### 帳號總戰績

先看單排和分艦隊的場數與勝率，再用圓環圖找出最常玩的艦種。下方長條圖按階級統計場數。

[![帳號總戰績](screenshots/zh-tw/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/overall.png)

[↑ 目錄](#guide)

<a name="tracker"></a>

## 08　追蹤常遇到的玩家

「玩家追蹤」會統計敵我雙方，排除自己。同一玩家每場只算一次。選期間、搜尋名稱、點選玩家，再按「追蹤」。星號代表已追蹤，勾選「只看已追蹤」可縮小清單。圖中的 Captain_B 共遇過 7 場。

[![追蹤常遇到的玩家](screenshots/zh-tw/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/tracker.png)

[↑ 目錄](#guide)

<a name="data"></a>

## 09　公開戰績與本機資料

「設定 → 通用 → 自動記錄對局玩家的公開戰績」預設開啟。從 2.4.27 或更早版本升級會自動開啟一次，包含先前已關閉的設定。升級後可隨時關閉，後續啟動會保留選擇。

啟用後，程式會在背景逐一送出雙方玩家的伺服器和公開帳號 ID，讓共用戰績服務每日向 Vortex 取得公開累計值。這項功能不會傳送玩家姓名、隊伍、對局編號、聊天或重播檔。

停用後停止自動建檔，手動使用「查水表」仍可查詢。紀錄自最後一次查詢或建檔起保留約 31 天，確認戰績已隱藏後清除。首次查詢可取得的期間取決於已有的紀錄。

繁中介面使用 Noto Sans TC 或 Windows 提供的繁中字型。艦名可跟隨介面或獨立指定十種語言，支援全名和簡稱。繁中直接顯示中文慣用譯名。簡中使用國際服譯名。

艦名資料取自《戰艦世界》客戶端的 global.mo，並與 [Wargaming Vortex](https://vortex.worldofwarships.asia/api/encyclopedia/en/vehicles/) 對照。更新方式見 [艦名產生工具](../WaterQuality/Resources/build_ship_names.py)。

[↑ 目錄](#guide)

<a name="updates"></a>

## 自動更新與發行

**設定 → 更新與支援 → 檢查更新**

[![自動更新與發行](screenshots/zh-tw/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/zh-tw/updates.png)

啟動時和每隔一小時檢查版本。同一次啟動中，同一版本只通知一次。可選「立即更新」或「稍後再說」。開啟「設定 → 更新與支援 → 自動下載並安裝更新」時，程式在主視窗位於前景時倒數 60 秒後安裝，切到遊戲時暫停倒數。關閉自動安裝仍會收到通知。

下載視窗顯示速度、百分比與檔案大小。大型更新下載偏慢時，程式可在伺服器支援的情況下改用三個連線同時下載。下載中斷時，程式會嘗試接續下載，再驗證檔案大小及 SHA-256，確認後安裝並重新開啟。舊輕量版使用者請手動下載新版，解壓縮到新資料夾後啟動。

維護者推送 `v2.2.0` 這類版本標籤後，GitHub Actions 會編譯、跑回歸測試，並將Windows 版、原始碼和更新清單發行到 Releases。程式優先讀取公開版號與更新清單，支援舊發行檔時才使用 GitHub REST API。

[↑ 目錄](#guide) · [從原始碼編譯](#build)

<a name="build"></a>

## 從原始碼編譯

完整建置需要 Windows x64、.NET 10 SDK、PowerShell 7、Rust stable（x86_64-pc-windows-msvc）及 MSVC C++ 建置工具。請從原始碼根目錄執行下列指令。正式發行包已附上重播核心，玩家不需要安裝 Rust。

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Rust 負責串流解密、解壓縮與結算欄位擷取。計分、淨收入、歷史資料庫和畫面由 C# 處理。缺少 DLL 或遇到不支援的格式會交回 C# 解析。打包腳本會測試並核對兩個版本的 DLL 雜湊。

使用本機重播驗證時，請將路徑換成遊戲根目錄。第一項量測預熱後的完整解析與重掃成本。第二項略過戰報快取並交替兩套解析器的先後順序，比對結算與 Recent，合計 C# 和 Rust 的配置量。第三項會唯讀比對已有戰報，請將 649 改為預期對得上的戰報筆數。

~~~powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
~~~

ReplayCore/schedule.py 可重建遊戲重播格式使用的固定 Blowfish 查找表。一般建置直接使用已提交的表格，測試時會與 RustCrypto 逐區塊比對。

專案預設使用 Vortex 取得公開戰績。若選用 Wargaming Public API，可用環境變數 `WATER_QUALITY_WG_APP_ID` 設定自己的 application ID。沒有設定時會使用 Vortex。

[↑ 目錄](#guide)
