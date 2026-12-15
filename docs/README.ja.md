# Water Quality｜World of Warships 戦績ビューア

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · **日本語** · [Русский](README.ru.md) · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

味方と敵の編成を見比べたり、リプレイから戦闘結果を振り返ったりできます。ほかのリプレイ解析ソフトは不要です。

⬇　**[Windows 版をダウンロード](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## 開幕の戦力チェックからリプレイまで

**初期設定** | **戦闘とリプレイ** | **プレイヤーの戦績**
:--- | :--- | :---
[ゲームと艦名の設定](#install) | [チーム](#teams) | [カルマ](#karma) · [★ クラン戦](#clan-battles)
[設定 → 一般](#settings) | [チーム比較](#compare) | [戦績検索](#stats)
[外観](#appearance) | [戦闘履歴](#history) | [通算戦績](#overall)
[サイドバーを隠す](#wide) | [戦闘チャット](#chat) | [プレイヤー追跡](#tracker)
[アップデート](#updates) | [戦闘レポート](#report) | [公開戦績の記録と保存先](#data)

> 対戦相手の確認から戦闘結果の振り返りまでを、架空のプレイヤーと戦績で紹介します。

<a name="teams"></a>

## 01　開幕時に相手の実力をつかむ

戦闘が始まったら「チーム」を開きます。左が味方、右が敵です。同じ艦種・Tier の相手を探し、行の色で通算 PR を確認してから、その艦での戦闘数と成績を見ます。画像はクリックで拡大できます。

[![チーム](screenshots/ja-jp/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/teams.png)

> 敵チームの Captain_P の通算勝率は 59.5%。一方、Yamato での勝率は 207 戦で 52.2% です。戦闘数が少ないと勝率は大きく変動します。「—」はデータ不足です。

<a name="karma"></a>

### チーム · カルマ

名前の横の数字は賛辞や通報を反映したカルマです。「—」は未取得で、履歴の水色の数字は現在のカルマです。

<a name="clan-battles"></a>

### ★ クラン戦

名前の横の金色の ★ は、サーバーで確認できる最新シーズンかその前のシーズンに、クラン戦に1回以上参加したことを示します。戦績が非公開の場合や取得できない場合も、星は表示されません。

初期設定はオンです。星の表示と照会を止めるには、次の項目をオフにしてください。

**設定 → 外観 → チームテーブル → 直近2シーズンのクラン戦参加者に★を表示**

金色の星はプレイヤー名の文字サイズに合わせて拡大・縮小します。下の同じ編成例で、味方の先頭にいる NorthBay の名前の左側を見比べてください。

**星を表示**

[![星を表示](screenshots/ja-jp/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/clan-stars-on.png)

**星を非表示**

[![星を非表示](screenshots/ja-jp/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/clan-stars-off.png)

[↑ 目次](#guide)

<a name="wide"></a>

### サイドバーを隠す

サイドバーを隠すと両チームの表示幅が広がります。左上の ☰ で元に戻せます。

[![サイドバーを隠す](screenshots/ja-jp/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/wide.png)

<a name="compare"></a>

### チーム比較

サイドバーで「チーム比較」を選びます。上のグラフは勝率順に並べたプレイヤー、下のグラフは勝率の分布です。右側で戦績を公開している人数を確認してから、平均値や中央値、艦種ごとの差を見比べましょう。

[![チーム比較](screenshots/ja-jp/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/compare.png)

[↑ 目次](#guide)

<a name="install"></a>

## 02　ゲームと艦名の設定

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. このファイルだけで動作します。.NET は同梱されています。右クリックして「すべて展開」を選びます。
2. `水質檢測器.exe` を起動します。設定 → 一般 で `WorldOfWarships.exe` のあるフォルダーとサーバーを選びます。
3. 表示言語を日本語のまま、艦名の言語だけ English にできます。略称をオンにすると Vittorio Veneto は V. Veneto と表示されます。プレビューを確認して「保存」を押します。

[![ゲームと艦名の設定](screenshots/ja-jp/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/settings.png)

[↑ 目次](#guide)

<a name="settings"></a>

## 03　設定 → 一般

**World of Warships の起動時に Water Quality を起動**

Windows にサインインした後、このウィンドウが閉じているときでも、バックグラウンドでゲームを検出します。

[![World of Warships の起動時に Water Quality を起動](screenshots/ja-jp/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/start.png)

<a name="appearance"></a>

**外観**　名前と戦績の文字サイズを個別に調整できます。

[![外観](screenshots/ja-jp/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/appearance.png)

**背景**　背景画像と透明度を変更できます。

**更新とサポート**　アップデートを自動的にダウンロードしてインストールする

[↑ 目次](#guide)

<a name="history"></a>

## 04　戦闘を探す

「戦闘履歴」でアカウントを選び、日付、マップ、艦名で検索します。日付を開き、左側の North を選択。「メイン画面に表示」で編成を、「戦闘結果」でその戦闘のスコアを確認できます。CSV は選択した戦闘と絞り込み結果を別々に出力できます。

[![戦闘を探す](screenshots/ja-jp/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/history.png)

`North` と入力すると、12 戦のうち該当する 2 戦が残ります。検索欄の横の × で絞り込みを解除します。

[![戦闘履歴 · North](screenshots/ja-jp/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/filter.png)

参加者名簿しかない戦闘はバックグラウンドで照会します。進捗は画面下部に表示され、次回起動時に続きから再開します。

> 履歴が見つからない場合は絞り込みを解除し、アカウントとゲームフォルダー、リプレイを確認してください。

[↑ 目次](#guide)

<a name="chat"></a>

## 05　チャットを振り返る

「戦闘チャット」からリプレイを選びます。00:22 の Captain_B はチーム宛て、00:26 の Captain_A は分艦隊宛てです。時刻はリプレイ開始からの経過時間で、録画したプレイヤーが受信した発言だけが表示されます。

[![戦闘チャット](screenshots/ja-jp/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/chat.png)

[↑ 目次](#guide)

<a name="report"></a>

## 06　スコアの見方

Yamato の Captain_A は与ダメージ 123,456、撃沈 2 隻、撃墜 4 機、基本 EXP（BXP）1,840。戦闘 PR の 2,090 は同じ艦艇の基準値と比べた評価です。MC は戦闘結果から推定した貢献度です。

[![戦闘結果 · 詳細コラム](screenshots/ja-jp/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/score.png)

> 「—」はデータ不足で、記録上のゼロは 0 と表示されます。ゲーム内で再生できないときは、元の .wowsreplay ファイルとゲームのバージョンを確認してください。

[↑ 目次](#guide)

<a name="stats"></a>

## 07　プレイヤーの戦績を調べる

「戦績検索」を開くと「直近の戦績」が表示されます。自分のアカウントを選ぶか、相手の正確な名前とサーバーを指定して「検索」を押します。名前を確認し、期間を変更するか「通算戦績」に切り替えます。

[![プレイヤーの戦績を調べる](screenshots/ja-jp/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/recent.png)

> 例では過去 7 日間に 3 戦 2 勝、平均ダメージは 103,456 です。PR の横の 35/43 は 43 戦中 35 戦で算出したという意味です。非公開の戦績や、過去の記録・リプレイの不足により空欄が生じます。

### 戦績の見方

BXP は基本 EXP です。「—」は確認できるデータがない項目です。後から取得した戦績は照会時点の公開値です。

<a name="overall"></a>

### 通算戦績

ソロと分艦隊の勝率は戦闘数と合わせて比べましょう。ドーナツグラフは艦種別、棒グラフは Tier 別の戦闘数を示します。

[![通算戦績](screenshots/ja-jp/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/overall.png)

[↑ 目次](#guide)

<a name="tracker"></a>

## 08　よく会うプレイヤーを追跡する

「プレイヤー追跡」は自分以外の敵味方を 1 戦につき 1 人 1 回数えます。期間を選び、名前を検索して行を選び「追跡する」を押します。星印の人だけに絞り込めます。例では Captain_B と 7 回同じ戦闘に参加しています。

[![よく会うプレイヤーを追跡する](screenshots/ja-jp/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/tracker.png)

[↑ 目次](#guide)

<a name="data"></a>

## 09　公開戦績の記録と保存先

自動記録は初期設定で有効です。2.4.27 以前からの更新時は、以前に無効にしていても一度だけ有効になります。**設定 → 一般** で無効にした後も、手動で検索できます。

両チームの各プレイヤーについて、サーバーとアカウント ID だけを送信し、Vortex の公開戦績を毎日記録します。名前、チーム分け、戦闘 ID、チャット、リプレイは送信しません。最終照会または登録から約 31 日間保存し、戦績の非公開を確認した時点で削除します。初回検索で見られる期間は記録済みの範囲に限られます。キャッシュ、履歴、簡易ログは Windows のローカルアプリデータに保存し、既存の PotatoAlert データベースは読み取り専用で開きます。

[↑ 目次](#guide)

<a name="updates"></a>

## アップデート

**設定 → 更新とサポート → アップデートをチェックする**

[![アップデート](screenshots/ja-jp/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ja-jp/updates.png)

起動時と 1 時間ごとに確認し、同じバージョンの通知は起動中に 1 回だけ表示します。**更新とサポート** で自動インストールを有効にすると、60 秒のカウントダウンが始まります。ゲームを操作中は一時停止します。中断したダウンロードは再開でき、サイズと SHA-256 を確認してから更新、再起動します。

[↑ 目次](#guide) · [ビルドと動作確認](#build)

<a name="build"></a>

## ビルドと動作確認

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

[↑ 目次](#guide)
