namespace Fh6.Core;

/// <summary>ゲームごとの判定(スタート・周・接触・ジャンプ・路面の逸脱)の結果。行番号は GameRun.Table の行</summary>
public sealed record RunDetections(
    List<StartEvent> Starts,
    List<LapEvent> Laps,
    List<ContactEvent> Contacts,
    List<AirEvent> Jumps,
    bool[] Airborne,
    List<SurfaceExcursion> Excursions);

/// <summary>
/// 実時間で流れるリプレイの見つけた位置(ReplayStyle.RealTime)。Zero・End はリプレイの区間の動画の秒、
/// Offset は「リプレイの動画の秒 − 走りの動画の秒」(リプレイの間ずっと同じ)。Method は VideoAltSync の method、Confidence は high / low、
/// Matches は検算で合った目印(ACR はリスポーンの暗転)の数
/// </summary>
public sealed record RealTimeReplay(double ZeroVideoSec, double EndVideoSec, double OffsetSec, string Method, string Confidence, int Matches);

/// <summary>ゲームのリプレイの作り</summary>
public enum ReplayStyle
{
    /// <summary>録画の中から探せない</summary>
    None,
    /// <summary>最後まで残った時間軸(RaceTimeline)だけを流し、ゴールで黒になる(FH6。ReplayDetector)</summary>
    CleanTimeline,
    /// <summary>走りを実時間で、やり直し・リスポーンも含めて流す。走りとのずれは 1 つの値(ACR。AcrReplayDetector)</summary>
    RealTime,
}

/// <summary>
/// 共通の走り(docs/spec.md「他ゲーム対応」、作業指示 010)。記録をゲームごとの読み手が読んで作る。
/// Table は共通の名前と単位の列(RunColumns)。レースの区間・スタート・周などの判定はゲームごとに異なるので、読み手が出す。
/// 再生アプリは、この型と RunColumns・RunCapabilities だけを使い、ゲームの値の名前を知らない
/// </summary>
public abstract class GameRun
{
    protected GameRun(TelemetryTable table) => Table = table;

    /// <summary>ゲームの識別子(session.json・package.json の game)</summary>
    public abstract string Game { get; }

    /// <summary>この取得元でできること</summary>
    public abstract RunCapabilities Capabilities { get; }

    /// <summary>配布パッケージに書き出せるか(FH6 と ACR。ACR は作業指示 015)</summary>
    public virtual bool CanExportPackage => false;

    /// <summary>配布パッケージの package.json の car に書く、レース開始の行の車の番号など(名前は Names から)。番号の無いゲームは全部 null</summary>
    public virtual PackageCar PackageCar(RaceSegment race) => new();

    /// <summary>配布パッケージの package.json の race.laps(走り終えた周の数)。既定は完走なら 1(1 走り = 1 周かステージ 1 本)</summary>
    public virtual int PackageLaps(RaceSegment race) => race.LikelyFinished ? 1 : 0;

    /// <summary>レースタイム(秒)。完走したときだけ、ゴールの行の共通の列 RaceTime。分からなければ null</summary>
    public double? RaceTimeSec(RaceSegment race)
    {
        if (!race.LikelyFinished || race.FinishIndex < 0 || race.FinishIndex >= RowCount) return null;
        double v = Table[RunColumns.RaceTime][race.FinishIndex];
        return double.IsFinite(v) ? Math.Round(v, 3) : null;
    }

    /// <summary>ゲームのリプレイの作り(録画の中からリプレイを探す方法が、ゲームごとに違う。ACR は作業指示 014)</summary>
    public virtual ReplayStyle Replay => ReplayStyle.None;

    /// <summary>録画の中からリプレイを自動で探せるか</summary>
    public bool CanFindReplay => Replay != ReplayStyle.None;

    /// <summary>
    /// リプレイが実時間で流れるゲーム(ReplayStyle.RealTime)で、録画の中からその走りのリプレイを探す。ffmpeg が要る。
    /// map は録画の動画の秒との対応、searchEndVideoSec は探す範囲の終わり(次の走りのスタートか録画の長さ。分からなければ null)。
    /// 見つからなければ null。中止されたら OperationCanceledException
    /// </summary>
    public virtual RealTimeReplay? FindRealTimeReplay(string ffmpeg, string video, VideoTimeMap map, RaceSegment race, double? searchEndVideoSec,
                                                      IProgress<double>? progress, CancellationToken ct) => null;

    /// <summary>共通の列(RunColumns)。行はゲームの記録の行と同じ並び</summary>
    public TelemetryTable Table { get; }

    public int RowCount => Table.RowCount;

    /// <summary>レースの区間の一覧</summary>
    public abstract List<RaceSegment> DetectRaces();

    /// <summary>スタート・周・接触・ジャンプ・路面の逸脱。startsAtFirstRow なら先頭の行をレースのスタートとして扱う(リプレイ)</summary>
    public abstract RunDetections Detect(bool startsAtFirstRow);

    /// <summary>
    /// 走り(レース)のコース名・車名・セッティング名を、session.json の出来事から付ける(分からなければ null)。
    /// どの出来事を見るかはゲームごとに違う(FH6 は race_start・car_detected など、ACR は stage_entered)
    /// </summary>
    public abstract (string? Course, string? Car, string? Setup) Names(IReadOnlyList<SessionEvent> events, double startRecvTime);

    /// <summary>行の車の組(車を見分けられない取得元・行なら null)</summary>
    public abstract CarSignature? CarAt(int row);

    /// <summary>再生で飛ばせる区間(やり直し・一時停止)</summary>
    public abstract List<SkipRange> Skips(IEnumerable<RaceSegment> races);

    /// <summary>レースの最終の時間軸(やり直しで捨てた走りを除き、レースの時計の順に並べた行)</summary>
    public abstract RaceTimeline Timeline(RaceSegment race);

    /// <summary>最終の時間軸の行だけを、連続した仮想の時刻(start から)に振り直した走り(リプレイの仮想セッション)</summary>
    public abstract GameRun Retimed(RaceTimeline timeline, double start);

    // ---- 性能モード(RunCapabilities.Power のときだけ。無ければ空) ----

    /// <summary>車ごとのパワーカーブとギア比(rows はレースの行を時刻の順に)</summary>
    public virtual List<(PowerProfile Profile, List<int> Rows)> PowerProfiles(IReadOnlyList<int> rows, double[] tsMs) => new();

    /// <summary>全開のシフトアップと、行ごとにリミッターに張り付いているか</summary>
    public virtual (List<ShiftEvent> Shifts, bool[] Bounce) Shifts(IReadOnlyList<int> rows, double[] tsMs, Func<int, PowerProfile?> profileOf) =>
        (new(), new bool[RowCount]);

    /// <summary>車のプロファイルの部分(計測モード)。作れない取得元なら null</summary>
    public virtual ProfilePart? ProfilePart(IReadOnlyList<int> rows, double[] tsMs, bool[] gExclude) => null;
}
