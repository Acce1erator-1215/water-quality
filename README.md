# 水質檢測器

**繁體中文** · [English](docs/README.en.md) · [简体中文](docs/README.zh-CN.md) · [日本語](docs/README.ja.md) · [Русский](docs/README.ru.md) · [Français](docs/README.fr.md) · [Deutsch](docs/README.de.md) · [한국어](docs/README.ko.md) · [Português (Brasil)](docs/README.pt-BR.md) · [Español](docs/README.es.md)

水質檢測器可以比較《戰艦世界》雙方隊伍、查看單場戰報，或查詢玩家近期與生涯戰績。

⬇　**[下載 Windows 版](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[圖文使用手冊](docs/manual/zh-tw.md)**

![隊伍戰績](docs/manual/images/zh-tw-teams.png)

[安裝與語言](docs/manual/zh-tw.md#install)　 · 　[開局先看對手實力](docs/manual/zh-tw.md#teams)　 · 　[找一場對局](docs/manual/zh-tw.md#history)　 · 　[讀懂戰報](docs/manual/zh-tw.md#report)　 · 　[查自己或其他玩家](docs/manual/zh-tw.md#stats)

---

## Windows 使用方式

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> 只下載這個檔案，已內含 .NET。右鍵選「全部解壓縮」，保留整個資料夾。

1. 將 Windows x64 壓縮檔完整解壓縮，執行資料夾內的「水質檢測器.exe」。
2. 在「設定 → 通用」選擇《戰艦世界》的安裝資料夾及伺服器。可在同一頁切換介面語言，艦名語言另行設定。
3. 程式會讀取本機重播，背景補查只有名單的場次，並在視窗底部顯示進度。每場存檔後可關閉程式，下次會接續。
4. 在「歷史對局」選取場次，可以查看兩隊資料，也可切換到主畫面或匯出 CSV。

「目前戰績（補查）」是查詢當時可公開取得的數字。隱藏資料、找不到帳號或來源未回傳的欄位會以短橫線顯示。若本機有 PotatoAlert 歷史資料庫，程式會以唯讀模式載入。快取、歷史及已縮減內容的日誌存放於 Windows 本機應用程式資料目錄。

**業力**　玩家名稱右側的小數字是業力，反映遊戲內的稱讚與檢舉。「—」表示查不到，0 表示已知為零。歷史對局補查的青色數字是目前業力。

**設定 → 通用**　開啟《戰艦世界》時自動啟動水質檢測器

登入 Windows 後在背景偵測遊戲。關閉水質檢測器後，仍可在下一次開啟遊戲時自動啟動。

---

## 公開戰績與本機資料

「設定 → 通用 → 自動記錄對局玩家的公開戰績」預設開啟。從 2.4.27 或更早版本升級會自動開啟一次，包含先前已關閉的設定。升級後可隨時關閉，後續啟動會保留選擇。啟用後，程式會在背景逐一送出雙方玩家的伺服器和公開帳號 ID，讓共用戰績服務每日向 Vortex 取得公開累計值。這項功能不會傳送玩家姓名、隊伍、對局編號、聊天或重播檔。停用後停止自動建檔，手動使用「查水表」仍可查詢。紀錄自最後一次查詢或建檔起保留約 31 天，確認戰績已隱藏後清除。首次查詢可取得的期間取決於已有的紀錄。

繁中介面使用 Noto Sans TC 或 Windows 提供的繁中字型。艦名可跟隨介面或獨立指定十種語言，支援全名和簡稱。繁中直接顯示中文慣用譯名。簡中使用國際服譯名。

艦名資料取自《戰艦世界》客戶端的 global.mo，並與 [Wargaming Vortex](https://vortex.worldofwarships.asia/api/encyclopedia/en/vehicles/) 對照。更新方式見 [艦名產生工具](WaterQuality/Resources/build_ship_names.py)。


## 自動更新與發行

啟動時和每隔一小時檢查版本。同一次啟動中，同一版本只通知一次。可選「立即更新」或「稍後再說」。開啟「設定 → 更新與支援 → 自動下載並安裝更新」時，程式在主視窗位於前景時倒數 60 秒後安裝，切到遊戲時暫停倒數。關閉自動安裝仍會收到通知。下載視窗顯示速度、百分比與檔案大小。大型更新下載偏慢時，程式可在伺服器支援的情況下改用三個連線同時下載。下載中斷時，程式會嘗試接續下載，再驗證檔案大小及 SHA-256，確認後安裝並重新開啟。舊輕量版使用者請手動下載新版，解壓縮到新資料夾後啟動。

維護者推送 `v2.2.0` 這類版本標籤後，GitHub Actions 會編譯、跑回歸測試，並將Windows 版、原始碼和更新清單發行到 Releases。程式優先讀取公開版號與更新清單，支援舊發行檔時才使用 GitHub REST API。

<details>
<summary><strong>從原始碼編譯</strong></summary>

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

</details>
