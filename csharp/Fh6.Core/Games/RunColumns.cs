namespace Fh6.Core;

/// <summary>
/// 共通の走り(GameRun.Table)の列の名前。単位と向きはゲームによらない(docs/spec.md「他ゲーム対応」、作業指示 010)。
/// ゲームの値からこの形に直すのは、ゲームごとの読み手(Games/ の下)だけが行う。
/// 取得元に無い値の列は表に入らない(Contains で確かめる。できることは RunCapabilities)
/// </summary>
public static class RunColumns
{
    /// <summary>受信した PC の時刻(epoch 秒)。動画との同期はすべてこの時計</summary>
    public const string Time = TelemetryTable.RecvTime;
    /// <summary>走りの行か(1 / 0)。メニュー・ロード・一時停止・リプレイの間は 0</summary>
    public const string Driving = "driving";
    /// <summary>ゲームのレースの時計(秒)。ペナルティは入らない</summary>
    public const string RaceTime = "race_time";

    /// <summary>速度(m/s)</summary>
    public const string Speed = "speed";
    /// <summary>アクセル・ブレーキ(0〜1)</summary>
    public const string Throttle = "throttle", Brake = "brake";
    /// <summary>操舵(−1〜1。負 = 左)</summary>
    public const string Steer = "steer";
    /// <summary>ギア(0 = 停止・ニュートラル、1〜 = 前進。変速の途中は NaN)</summary>
    public const string Gear = "gear";
    /// <summary>エンジンの回転数(rpm)</summary>
    public const string Rpm = "rpm";
    /// <summary>出力(W)。RunCapabilities.Power のときだけ</summary>
    public const string Power = "power";
    /// <summary>サイドブレーキ(0〜1)。RunCapabilities.Handbrake が None でないときだけ(Estimated なら推定の 0 / 1)</summary>
    public const string Handbrake = "handbrake";

    /// <summary>位置(m)。左手系、y が上(FH6 に揃える。右手系のゲームは読み手が直す)</summary>
    public const string X = "x", Y = "y", Z = "z";
    /// <summary>向き(ラジアン)</summary>
    public const string Yaw = "yaw";
    /// <summary>車体の向きの加速度(G)。前後は + = 加速、横は + = 右</summary>
    public const string GLong = "g_long", GLat = "g_lat";
    /// <summary>車体の角速度(rad/s)。旋回は + = 右</summary>
    public const string PitchRate = "pitch_rate", YawRate = "yaw_rate", RollRate = "roll_rate";

    /// <summary>輪の並び(左前・右前・左後・右後)</summary>
    public static readonly string[] Wheels = { "fl", "fr", "rl", "rr" };

    /// <summary>輪ごとのスリップ率</summary>
    public static string SlipRatio(string w) => "slip_ratio_" + w;
    /// <summary>輪ごとの滑り角(ラジアン)</summary>
    public static string SlipAngle(string w) => "slip_angle_" + w;
    /// <summary>輪ごとの、限界に対するスリップ(1 = 限界)。RunCapabilities.LimitSlip のときだけ</summary>
    public static string LimitSlip(string w) => "limit_slip_" + w;
    /// <summary>輪ごとのサスペンションの縮み(0 = 伸び切り、1 = 縮み切り)。RunCapabilities.Suspension のときだけ</summary>
    public static string Suspension(string w) => "susp_" + w;
    /// <summary>輪ごとの路面の分類(SurfaceKind の数)。RunCapabilities.Surface のときだけ</summary>
    public static string Surface(string w) => "surface_" + w;
    /// <summary>輪ごとに縁石に乗っているか(1 / 0)。RunCapabilities.Surface のときだけ</summary>
    public static string RumbleStrip(string w) => "rumble_strip_" + w;
    /// <summary>輪ごとに水たまりに入っているか(1 / 0)。RunCapabilities.Surface のときだけ</summary>
    public static string Puddle(string w) => "puddle_" + w;
    /// <summary>輪ごとの荷重(N)。RunCapabilities.WheelLoad のときだけ</summary>
    public static string WheelLoad(string w) => "wheel_load_" + w;
    /// <summary>輪ごとのタイヤの前後・横の力(N)。RunCapabilities.TireForce のときだけ</summary>
    public static string TireForceLong(string w) => "tire_fx_" + w;
    public static string TireForceLat(string w) => "tire_fy_" + w;
}

/// <summary>サイドブレーキの値の出どころ</summary>
public enum HandbrakeSource
{
    /// <summary>無い(列を作らない)</summary>
    None,
    /// <summary>ゲームが出す入力の値</summary>
    Input,
    /// <summary>ほかの値からの推定(ACR は後輪のロック。0 / 1)</summary>
    Estimated,
}

/// <summary>取得元ごとの「できること」。画面はこれを見て、出す図と系列を切り替える</summary>
public sealed record RunCapabilities(
    bool LimitSlip,
    bool Suspension,
    bool Surface,
    bool Power,
    bool WheelLoad,
    bool TireForce,
    HandbrakeSource Handbrake);
