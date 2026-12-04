# 水質檢測器

水質檢測器是 ApeRadar 的繁體中文衍生版本，用來瀏覽《戰艦世界》的隊伍戰績與對戰歷史。

## Windows 使用方式

Windows x64 執行包附有執行環境，解壓縮後即可使用。

1. 將 Windows x64 壓縮檔完整解壓縮，執行資料夾內的「水質檢測器.exe」。
2. 在「設定 → 通用」選擇《戰艦世界》的安裝資料夾及伺服器。
3. 程式會讀取本機重播，背景補查只有名單的場次，並在視窗底部顯示進度。每場存檔後可關閉程式，下次會接續。
4. 在「對戰歷史」選取場次，可以查看兩隊資料，也可切換到主畫面或匯出 CSV。

「目前戰績（補查）」是查詢當時可公開取得的數字。隱藏資料、找不到帳號或來源未回傳的欄位會以短橫線顯示。若本機有 PotatoAlert 歷史資料庫，程式會以唯讀模式載入。快取與歷史存放在 Windows 的本機應用程式資料目錄下。

## 從原始碼編譯

使用 Windows x64 與 .NET 10 SDK。從解壓縮的原始碼資料夾執行：

```powershell
dotnet publish .\ApeRadar\ApeRadar.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -o .\publish
```

專案預設使用 Vortex 取得公開戰績。若選用 Wargaming Public API，可用環境變數 `WATER_QUALITY_WG_APP_ID` 設定自己的 application ID。沒有設定時會使用 Vortex。

繁中介面使用 Noto Sans TC 或 Windows 提供的繁中字型。公版的艦名以原始艦名資料及 Windows 繁體轉換顯示。

## 授權

程式沿用 ApeRadar 的 MIT 授權。原作者為 zylalx1，原始站點為 <https://lxdev.org/aperadar/>。第三方元件的授權與原作者通知請參閱 `ThirdParty`。
