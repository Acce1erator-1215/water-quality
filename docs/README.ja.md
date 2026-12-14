# Water Quality｜World of Warships 戦績ビューア

[繁體中文](../README.md) · [English](README.en.md) · [简体中文](README.zh-CN.md) · **日本語** · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

味方と敵の編成を見比べたり、リプレイから戦闘結果を振り返ったりできます。ほかのリプレイ解析ソフトは不要です。

⬇　**[Windows 版をダウンロード](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[画像付きガイド](manual/ja-jp.md)**

![チーム](manual/images/ja-jp-teams.png)

[ゲームと艦名の設定](manual/ja-jp.md#install)　 · 　[開幕時に相手の実力をつかむ](manual/ja-jp.md#teams)　 · 　[戦闘を探す](manual/ja-jp.md#history)　 · 　[スコアの見方](manual/ja-jp.md#report)　 · 　[プレイヤーの戦績を調べる](manual/ja-jp.md#stats)

---

## 導入手順

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> このファイルだけで動作します。.NET は同梱されています。右クリックして「すべて展開」を選びます。

1. ZIP をフォルダーごと展開し、`水質檢測器.exe` を起動します。
2. **設定 → 一般** で `WorldOfWarships.exe` があるフォルダーとサーバー、表示言語を選びます。艦名の言語は個別に設定できます。
3. **戦闘履歴** から戦闘を選ぶと、両チームの戦績を確認したり、CSV に書き出したりできます。参加者名簿しかない戦闘はバックグラウンドで照会します。進捗は画面下部に表示され、次回起動時に続きから再開します。

**カルマ**　名前の横の数字は賛辞や通報を反映したカルマです。「—」は未取得で、履歴の水色の数字は現在のカルマです。

**設定 → 一般**　World of Warships の起動時に Water Quality を起動

Windows にサインインした後、このウィンドウが閉じているときでも、バックグラウンドでゲームを検出します。

---

## 戦績の見方

**戦績検索** で「直近の戦績」と「通算戦績」を切り替えます。BXP は基本 EXP です。PR の横に 35/43 とあれば、43 戦のうち 35 戦が算出対象です。「—」は確認できるデータがない項目です。後から取得した戦績は照会時点の公開値です。

## 公開戦績の記録と保存先

自動記録は初期設定で有効です。2.4.27 以前からの更新時は、以前に無効にしていても一度だけ有効になります。**設定 → 一般** で無効にした後も、手動で検索できます。

両チームの各プレイヤーについて、サーバーとアカウント ID だけを送信し、Vortex の公開戦績を毎日記録します。名前、チーム分け、戦闘 ID、チャット、リプレイは送信しません。最終照会または登録から約 31 日間保存し、戦績の非公開を確認した時点で削除します。初回検索で見られる期間は記録済みの範囲に限られます。キャッシュ、履歴、簡易ログは Windows のローカルアプリデータに保存し、既存の PotatoAlert データベースは読み取り専用で開きます。

## アップデート

起動時と 1 時間ごとに確認し、同じバージョンの通知は起動中に 1 回だけ表示します。**更新とサポート** で自動インストールを有効にすると、60 秒のカウントダウンが始まります。ゲームを操作中は一時停止します。中断したダウンロードは再開でき、サイズと SHA-256 を確認してから更新、再起動します。

<details>
<summary><strong>ビルドと動作確認</strong></summary>

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust でリプレイをストリーム処理し、C# で評価値の計算、履歴管理、画面表示、代替解析を行います。配布版にはネイティブライブラリが同梱されています。WG Public API を使う場合は `WATER_QUALITY_WG_APP_ID` を設定してください。未設定時は Vortex を使用します。

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

ゲームのパスと照合予定の戦闘結果数（例では 649）を変更してください。順にウォームアップ後の計測、キャッシュを介さない C# と Rust の照合、保存済みの戦闘結果の読み取り専用チェックを行います。

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

</details>
