# Water Quality · 画像付きガイド

[English](en-us.md) · [繁體中文](zh-tw.md) · [简体中文](zh-cn.md) · [日本語](ja-jp.md) · [한국어](ko-kr.md) · [Русский](ru-ru.md) · [Deutsch](de-de.md) · [Français](fr-fr.md) · [Português](pt-br.md) · [Español](es-es.md)

**[← Water Quality｜World of Warships 戦績ビューア](../README.ja.md)**　·　⬇ [water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

[ゲームと艦名の設定](#install) | [開幕時に相手の実力をつかむ](#teams) | [設定 → 一般](#settings)
:--- | :--- | :---
[戦闘を探す](#history) | [チャットを振り返る](#chat) | [スコアの見方](#report)
[プレイヤーの戦績を調べる](#stats) | [よく会うプレイヤーを追跡する](#tracker) | [データ共有と更新](#data)

> 対戦相手の確認から戦闘結果の振り返りまでを、架空のプレイヤーと戦績で紹介します。

<a name="install"></a>

## 01　ゲームと艦名の設定

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. このファイルだけで動作します。.NET は同梱されています。右クリックして「すべて展開」を選びます。
2. Windows x64 版をフォルダーごと展開し、水質檢測器.exe を起動します。設定 → 一般 で WorldOfWarships.exe のあるフォルダーとサーバーを選びます。
3. 表示言語を日本語のまま、艦名の言語だけ English にできます。略称をオンにすると Vittorio Veneto は V. Veneto と表示されます。プレビューを確認して「保存」を押します。

![ゲームと艦名の設定](images/ja-jp-settings.png)

<a name="teams"></a>

## 02　開幕時に相手の実力をつかむ

戦闘が始まったら「チーム」を開きます。左が味方、右が敵です。同じ艦種・Tier の相手を探し、行の色で通算 PR を確認してから、その艦での戦闘数と成績を見ます。画像はクリックで拡大できます。

![チーム](images/ja-jp-teams.png)

> 敵の先頭にいる Captain_P の通算勝率は 59.5%。一方、Yamato での勝率は 207 戦で 52.2% です。戦闘数が少ないと勝率は大きく変動します。「—」はデータ不足です。

![敵 · Captain_P](images/ja-jp-enemy.png)

### チーム · カルマ

名前の横の数字は賛辞や通報を反映したカルマです。「—」は未取得で、履歴の水色の数字は現在のカルマです。

<details>
<summary>チーム · カルマ</summary>

![チーム · カルマ](../gallery/ja-jp-karma.png)

</details>

### チーム比較

「チーム」で両チームの通算戦績と艦艇別戦績を比較します。行の背景色は通算 PR を示します。サイドバーから艦種別の比較やチャット履歴も確認できます。

![チーム比較](../gallery/ja-jp-compare.png)

<a name="settings"></a>

## 03　設定 → 一般

**World of Warships の起動時に Water Quality を起動**

Windows にサインインした後、このウィンドウが閉じているときでも、バックグラウンドでゲームを検出します。

![World of Warships の起動時に Water Quality を起動](../gallery/ja-jp-start.png)

**外観**　名前と戦績の文字サイズを個別に調整できます。

<details>
<summary>外観</summary>

![外観](../gallery/ja-jp-appearance.png)

</details>

**背景**　背景画像と透明度を変更できます。

**更新とサポート**　アップデートを自動的にダウンロードしてインストールする

<a name="history"></a>

## 04　戦闘を探す

「戦闘履歴」でアカウントを選び、日付、マップ、艦名で検索します。日付を開き、左側の North を選択。「メイン画面に表示」で編成を、「戦闘結果」でその戦闘のスコアを確認できます。CSV は選択した戦闘と絞り込み結果を別々に出力できます。

![戦闘を探す](images/ja-jp-history.png)

<details>
<summary>戦闘履歴 · North</summary>

![戦闘履歴 · North](../gallery/ja-jp-filter.png)

</details>

<a name="chat"></a>

## 05　チャットを振り返る

「戦闘チャット」からリプレイを選びます。00:22 の Captain_B はチーム宛て、00:26 の Captain_A は分艦隊宛てです。時刻はリプレイ開始からの経過時間で、録画したプレイヤーが受信した発言だけが表示されます。

![戦闘チャット](images/ja-jp-chat.png)

<a name="report"></a>

## 06　スコアの見方

Yamato の Captain_A は与ダメージ 123,456、撃沈 2 隻、撃墜 4 機、基本 EXP（BXP）1,840。戦闘 PR の 2,090 は同じ艦艇の基準値と比べた評価です。MC は戦闘結果から推定した貢献度です。

![スコアの見方](images/ja-jp-report.png)

> 「—」はデータ不足で、記録上のゼロは 0 と表示されます。ゲーム内で再生できないときは、元の .wowsreplay ファイルとゲームのバージョンを確認してください。

<details>
<summary>戦闘結果 · 詳細コラム</summary>

![戦闘結果 · 詳細コラム](../gallery/ja-jp-score.png)

</details>

<a name="stats"></a>

## 07　プレイヤーの戦績を調べる

「戦績検索」を開くと「直近の戦績」が表示されます。自分のアカウントを選ぶか、相手の正確な名前とサーバーを指定して「検索」を押します。名前を確認し、期間を変更するか「通算戦績」に切り替えます。

![プレイヤーの戦績を調べる](images/ja-jp-recent.png)

> 例では過去 7 日間に 3 戦 2 勝、平均ダメージは 103,456 です。PR の横の 35/43 は 43 戦中 35 戦で算出したという意味です。非公開の戦績や、過去の記録・リプレイの不足により空欄が生じます。

<a name="tracker"></a>

## 08　よく会うプレイヤーを追跡する

「プレイヤー追跡」は自分以外の敵味方を 1 戦につき 1 人 1 回数えます。期間を選び、名前を検索して行を選び「追跡する」を押します。星印の人だけに絞り込めます。例では Captain_B と 7 回同じ戦闘に参加しています。

![よく会うプレイヤーを追跡する](images/ja-jp-tracker.png)

<a name="data"></a>

## 09　データ共有と更新

初期設定では公開戦績を毎日記録するため、両チームのサーバーとアカウント ID を送信します。「設定 → 一般」で自動記録をオフにしても手動検索は使えます。履歴が見つからない場合は絞り込みを解除し、アカウントとゲームフォルダー、リプレイを確認してください。

 - 設定 → 更新とサポート → アップデートをチェックする
 - 設定 → 更新とサポート → 画像付きガイド
