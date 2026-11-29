using System.Text.Json.Serialization;

namespace Fh6.Recorder;

// 記録アプリの画面(wwwroot/recorder.js)とのやりとりの型。JSON のキーは、プロパティの名前の頭を小文字にしたもの。
// JS の型定義(Fh6.Recorder/api.d.ts)はこれから作る。変えたら、環境変数 HEISO_UPDATE_GOLDEN=1 を付けて
// dotnet test csharp/Fh6.Recorder.Tests を回すと書き直す(ApiTypesTests)

// ---------------------------------------------------------------- 画面 → C#(POST の本文)

public sealed record StartRequest(bool? Video, string? Label, string? Quality);
public sealed record QualityRequest(string? Preset);
public sealed record SceneRequest(string? Scene, string? Game);
public sealed record AcrAutoRequest(bool? Enabled);
public sealed record MarkerRequest(string? Label);
public sealed record CarRequest(string Id, string? Car, string? SetupChoice, string? SetupName, string? Note);
public sealed record CourseRequest(string Id, string? Choice, string? Name, string? Kind, string? Note);
public sealed record DismissRequest(string Id);
public sealed record LastRaceRequest(string? CourseChoice, string? CourseName, string? Kind, string? Car, string? SetupChoice, string? SetupName);

// ---------------------------------------------------------------- C# → 画面

/// <summary>うまくいかなかったときの答え(4xx)</summary>
public sealed record ApiError(string? Error);

/// <summary>/api/marker の答え: 打ったマーカーの数</summary>
public sealed record MarkerResult(int Count);

/// <summary>/api/pedals の答え: ブレーキとアクセルの踏み込み(画面の「ペダル」。PedalTrace)</summary>
public sealed record PedalTraceStatus(
    // 最後の行の番号。次はこれを since に付けて取りに来る
    long Last,
    // 記録アプリの今の時刻(epoch 秒)。グラフの右端
    double Now,
    // グラフに出す長さ(秒)
    double WindowSec,
    // 今の踏み込み(%)。1 秒より長く受信が無いときと、メニュー・ポーズ・ロードの間は null
    double? BrakeNow,
    double? AccelNow,
    // since より後の行(古い順。グラフの長さより古いものは除く)
    IReadOnlyList<PedalSample> Samples);

/// <summary>ペダルの 1 行。時刻は epoch 秒、踏み込みは %。メニュー・ポーズ・ロードの行は null(線の切れ目)</summary>
public sealed record PedalSample(long Seq, double Time, double? Brake, double? Accel);

/// <summary>/api/connect-info の答え: 画面を開いたのが PC 自身か、スマホから開くアドレスの候補</summary>
public sealed record ConnectInfo(bool IsLocal, IReadOnlyList<ConnectUrl> Urls);
public sealed record ConnectUrl(string Address, string Name, string Url);

/// <summary>/api/status の答え(操作の POST の多くも、これを返す)</summary>
public sealed record RecorderStatus(
    // idle / starting / running / stopping
    string State,
    string? Warning,
    LiveSnapshot Telemetry,
    ObsStatus Obs,
    SessionStatus? Session,
    LastSessionInfo? Last,
    RaceStatus? Race,
    QualityStatus Quality,
    SceneStatus? Scene,
    string OutputDir,
    // 今の速度を画面の単位で(appsettings の SpeedUnit。自動なら Windows の地域)。受信していなければ null。ACR のステージの中なら ACR の速度
    string? SpeedText,
    // Assetto Corsa Rally の取得元(FH6 に固定しているなら null)
    AcrLiveStatus? Acr,
    // ACR のステージに入ったら自動で記録を始めるか(設定 AcrAutoRecord。ACR が動いていなければ false)
    bool AcrAutoRecord);

public sealed record ObsStatus(bool Enabled, bool Connected, bool Recording, string? Version, string? Error);

/// <summary>Assetto Corsa Rally の取得元の状態(作業指示 011)</summary>
public sealed record AcrLiveStatus(
    // 共有メモリを読めていて、ゲームが動いている
    bool Available,
    // none(ゲームが動いていない)/ menu(ステージの外)/ stage(ステージの中)/ paused(ステージの中で画面が止まっている。一時停止・結果の画面)
    string State,
    // 記録の行の速さ(1 秒あたり。ステージの中だけ)と、ゲームの physics の更新の速さ
    double Hz,
    double PhysicsHz,
    string? Track,
    string? Car,
    double? SpeedKmh);

/// <summary>記録中のセッション</summary>
public sealed record SessionStatus(
    string Name, string Folder, string? Label, double ElapsedSec, long Rows, long Packets, int Markers,
    bool VideoRequested, bool VideoActive, string? Quality, bool QualityApplied,
    // 記録しているゲーム(fh6 / acr)と、ACR のステージに入って自動で始めた記録か
    string Game, bool Auto);

/// <summary>録画の画質の段階</summary>
public sealed record QualityStatus(string Selected, IReadOnlyList<QualityPresetStatus> Presets);
public sealed record QualityPresetStatus(
    string Id, string Name, int Height, int Fps, int MbPerMin, string? Note,
    // OBS にあるプロファイル(日本語・英語どちらの名前でも)。無ければ今の言語で作る名前
    string Profile,
    // OBS にプロファイルがあるか(OBS 未接続で分からなければ null)
    bool? Ready);

/// <summary>録画するシーン</summary>
public sealed record SceneStatus(
    // どのゲームのシーンか(fh6 / acr。記録中ならその記録のゲーム、そうでなければ次の記録のゲーム)
    string Game,
    string? Selected,
    // OBS で今選んでいる(プログラムの)シーン。未接続なら null
    string? Current,
    // OBS の上からの順。未接続なら null
    IReadOnlyList<string>? Scenes);

// ---------------------------------------------------------------- レースの見張り(RaceWatcher)

public sealed record RaceStatus(
    RaceCar? Car,
    CourseRef? Course,
    bool InRace,
    IReadOnlyList<RacePrompt> Prompts,
    KnownNames Known,
    // コースの種類 → 今の言語の名前
    Dictionary<string, string> Kinds,
    LastRaceStatus? LastRace,
    IReadOnlyList<RecentLine> Recent,
    string? RegistryWarning);

/// <summary>今の車両</summary>
public sealed record RaceCar(int Ordinal, string Cls, int Pi, string Drive, int Cyl, string? Name, string? Setup, bool Confirmed);

public sealed record CourseRef(string Id, string Name, string? Kind);

/// <summary>車両の見分け(クラス・PI・駆動・気筒)</summary>
public sealed record CarSig(int Ordinal, string Cls, int Pi, string Drive, int Cyl);

/// <summary>確認のカード。type で中身が決まる</summary>
[JsonDerivedType(typeof(CarPromptStatus))]
[JsonDerivedType(typeof(CoursePromptStatus))]
[JsonDerivedType(typeof(UnknownPromptStatus))]
public abstract record RacePrompt;

/// <summary>車両の確認(type = "car")</summary>
public sealed record CarPromptStatus(
    string Id, string Type, string Created, CarSig Sig,
    // 前の車両から変わったもの(今の言語の名前)
    IReadOnlyList<string> Changed,
    // 記録を始めたときの車両(変わったのではない)
    bool AtStart,
    // 車名は今の登録から引く(同じ車種の別のカードで名前を入れたら、残りのカードにも出る)
    string? KnownName,
    IReadOnlyList<SetupOption> Setups,
    string? GuessSetup) : RacePrompt;

/// <summary>コースの確認(type = "course")</summary>
public sealed record CoursePromptStatus(string Id, string Type, string Created, StartPoint Start) : RacePrompt;

public sealed record UnknownPromptStatus(string Id, string Type, string Created) : RacePrompt;

public sealed record SetupOption(string Id, string Name, int Variant);
public sealed record StartPoint(double X, double Z, double Yaw);

/// <summary>登録済みの車名とコース(入力の候補)</summary>
public sealed record KnownNames(IReadOnlyList<string> Cars, IReadOnlyList<KnownCourse> Courses);
public sealed record KnownCourse(string Id, string Name, string? Kind, int Seen);

/// <summary>直前のレース(後から直せる)</summary>
public sealed record LastRaceStatus(string StartedAt, bool Ended, string? Recorded, CourseRef? Course, LastRaceCar? Car);
public sealed record LastRaceCar(
    int Ordinal, string Cls, int Pi, string Drive, int Cyl, string? Name, string? SetupId, string? Setup,
    IReadOnlyList<SetupRef> Setups);
public sealed record SetupRef(string Id, string Name);

/// <summary>最近の出来事(新しい順)</summary>
public sealed record RecentLine(string At, string Text);
