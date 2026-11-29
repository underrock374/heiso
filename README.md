# HEISO(並走)単走版

> **English:** HEISO Solo records racing-game telemetry together with an OBS Studio recording, and plays back a run with the video and graphs side by side (currently Forza Horizon 6 and Assetto Corsa Rally on PC).
> The apps (`HeisoRecorder` and `HeisoPlayer`) support English. They follow the Windows display language by default; to choose it yourself, use Settings → Display → Language in the Player, and `Language` in `appsettings.json` for the Recorder.
> English documents (machine-translated; the screenshots show the Japanese version): [README.en.md](README.en.md), [Installation](docs/en/install.md), [Usage](docs/en/usage.md).

レースゲームのテレメトリーと録画を同時に記録し、1 本の走りを**動画とグラフを並べて**振り返る Windows アプリです。
今の対応ゲームは Forza Horizon 6(PC 版)と Assetto Corsa Rally(PC 版、0.5.0〜)です。

- 記録アプリ(`HeisoRecorder`): ゲームから届くテレメトリー(Data Out)の記録と、OBS Studio の録画を、PC やスマホのブラウザから同時に開始・停止する
- 再生アプリ(`HeisoPlayer`): 録画を再生しながら、同じ瞬間の速度・ペダル・操舵・ギア・スリップ・路面などをグラフに、走った場所をコース図に示す

![再生アプリで、動画とグラフ・コース図を並べて再生しているところ](docs/images/usage/demo-player.gif)

- Assetto Corsa Rally の録画・再生にも対応した(v0.5.0)

![再生アプリで、ACR のリプレイを再生](docs/images/usage/demo-acr.gif)

「単走版」は、自分の 1 本の走りを見るための版です。同じコースの 2 本の走りを並べて見比べる「並走」は、次の版から作ります。

## できること

**記録**
- テレメトリーの記録と OBS の録画を、ボタン 1 つで同時に始めて止める(スマホからも)
- 録画の画質を段階(最小〜高画質)で選ぶ。OBS のプロファイルを録画の間だけ切り替える
- 録画するシーンを選ぶ。OBS で別のシーンを選んだままでも、録画の間だけ切り替えてゲームを録画する
- 車の乗り換えとレースの開始・終了を自動で見つけ、車名・セッティング名・コース名を付ける
- Assetto Corsa Rally(0.5.0〜): ステージに入ると記録と録画を自動で始め、ステージを出ると止める。コース名・車名はゲームから付く

**再生**
- 動画の今の位置を、グラフのポインターとコース図の矢印で示す。グラフをクリックするとその瞬間へ飛ぶ
- 横軸を時間か距離で。リワインドでやり直した走りを除いて、最後まで走り切った 1 本として並べる
- スタート・接触・着地・ジャンプ・周回・路面から外れた所に印を付け、前後の印へ飛ぶ
- リワインド・チェックポイント逃しのやり直しと、フォトモード・メニューの一時停止を飛ばして再生する
- コース図は 2D と 3D(標高付き、後ろからの視点も)。路面の種類で色分けもできる
- スロー再生とコマ送り。映像とグラフが少しずれていたら、手で合わせて保存できる
- レースの後に録ったゲームのリプレイや、別に録った動画(Game Bar など)をレースに割り当て、切り替えて見る
- 性能モード(0.3.0〜): 回転数と変速の良し悪し(早い・適正・遅い)、パワーカーブ、摩擦円で、エンジンとタイヤを使い切れているかを見る
- 摩擦円(0.3.0〜): タイヤが出している力(横 G と前後 G)を 1 つの点で見る。スリップが限界を超えると色が変わる
- 荷重移動(0.4.0〜): サスペンションの縮みで、荷重が乗った側(前後・左右)を 1 つの点と 4 輪の棒で見る。G より遅れて動くので、ブレーキの抜き方や姿勢の揺れが分かる
- 計測モード(0.4.0〜): 同じ車の記録を合わせて、パワーカーブ・ギア比・ブレーキと旋回の限界を測る。足りないものと、それを測る次の 1 本を教える
- 記録の一覧(0.4.0〜): 日時・コース・車で記録を選ぶ。使い終わった記録は動画ごと `archive` へしまえる
- 動画の下のレースの帯と、動画編集ソフトのようなグラフの操作(ドラッグでずらす)(0.4.0〜)
- 動画の上に重ねる表示(0.5.0〜、試作): ペダル・舵角・摩擦円か荷重移動・速度とギア・コース図を動画の上に出す。リプレイではゲームの時計と距離も
- Assetto Corsa Rally の記録(0.5.0〜): 輪ごとの荷重からの荷重移動、摩擦円の 4 輪の小さい円、サイドブレーキの線。録画の中のリプレイも自動で探して割り当てる

**画面**
- 日本語と英語(Windows の表示言語に合わせるか、設定で選ぶ)
- 速度・距離・標高の単位を、km/h・m と mph・ft・mi から選ぶ

**共有**
- レースを 1 本選んで、動画・テレメトリー・情報をまとめた 1 つのファイル(`.heiso.zip`)に書き出す。受け取った人は再生アプリでそのまま開ける

## 動かすのに必要なもの

- Windows 11(x64)
- Forza Horizon 6(PC 版)か Assetto Corsa Rally(PC 版)
- OBS Studio 31 以降(32 で確かめています)
- .NET 10 のランタイム: ランタイム入りの zip なら要りません。ランタイムなしの zip では、.NET Desktop Runtime(再生アプリ)と ASP.NET Core Runtime(記録アプリ)。どちらも x64
- Microsoft Edge WebView2 ランタイム(Windows 11 には入っています)

## 入れ方と使い方

- 入れ方: [docs/install.md](docs/install.md)
- 使い方: [docs/usage.md](docs/usage.md)

ビルド済みの一式は、GitHub の Releases からダウンロードできます。ふつうは .NET のランタイム入りの `HEISO-<版>-win-x64.zip`(約 125MB、展開するだけで動く)を、.NET 10 を入れている人は軽い `HEISO-<版>-win-x64-light.zip`(約 17MB)を選んでください。

## ソースからビルドする

.NET 10 SDK(または Visual Studio 2026)で:

```
dotnet build csharp/HEISO.slnx
dotnet test csharp/HEISO.slnx
```

記録データ(`session.json`、`telemetry.csv.gz`)と配布パッケージの形式は [docs/session-format.md](docs/session-format.md) にあります。

## ライセンス

[MIT](LICENSE)。同梱している部品のライセンスは [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) にあります。

Forza Horizon は Microsoft Corporation の商標です。HEISO は Microsoft および Playground Games とは関係のない、非公式のツールです。
Assetto Corsa Rally の名前は、それぞれの権利者の商標です。HEISO は Assetto Corsa Rally の開発元・販売元とは関係のない、非公式のツールです。

## ゲームの映像・画像について / Game content

この README と文書の画像と、Forza Horizon 6 で録画した動画・その配布パッケージには、Forza Horizon 6 の映像が入ります。
Microsoft の「[Game Content Usage Rules](https://www.xbox.com/en-US/developers/rules)」(ゲームコンテンツの使用ルール)に従い、非営利で使ってください。
ゲームの BGM(市販の曲)など、Microsoft 以外が権利を持つものは、このルールの対象外です。

この README の Assetto Corsa Rally の画像と、Assetto Corsa Rally で録画した動画・その配布パッケージには、Assetto Corsa Rally の映像が入ります。共有するときは、ゲームの権利者の決まりに従ってください。

Forza Horizon 6 © Microsoft Corporation. HEISO was created under Microsoft's "[Game Content Usage Rules](https://www.xbox.com/en-US/developers/rules)" using assets from Forza Horizon 6, and it is not endorsed by or affiliated with Microsoft.
