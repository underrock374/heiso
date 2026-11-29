namespace Fh6.Core;

/// <summary>
/// FH6 の読み手: telemetry.csv.gz(FH6 の列、docs/session-format.md)を読み、共通の走りに直す。
/// FH6 の判定(RaceSegments・StartDetector・LapDetector など)は FH6 の列のまま、ここから呼ぶ
/// </summary>
public sealed class Fh6Run : GameRun
{
    public const string GameId = "fh6";

    private static readonly string[] W = RunColumns.Wheels;

    /// <summary>読む FH6 の列</summary>
    public static readonly string[] Columns =
        new[]
        {
            TelemetryTable.RecvTime, "timestamp_ms", "is_race_on", "speed", "accel", "brake", "steer", "gear",
            "race_pos", "position_x", "position_y", "position_z", "acceleration_x", "acceleration_z",
            "angular_velocity_x", "angular_velocity_y", "angular_velocity_z",
            "lap_no", "cur_lap", "dist_traveled", "yaw", "current_engine_rpm", "power",
        }
        .Concat(W.Select(w => "norm_suspension_travel_" + w))
        .Concat(W.Select(w => "tire_combined_slip_" + w))
        .Concat(W.Select(w => "surface_rumble_" + w))
        .Concat(W.Select(w => "wheel_on_rumble_strip_" + w))
        .Concat(W.Select(w => "wheel_in_puddle_" + w))
        .Concat(W.Select(w => "tire_slip_ratio_" + w))
        .Concat(W.Select(w => "tire_slip_angle_" + w))
        .Union(RaceSample.Columns)
        .Union(RaceTimeline.Columns)
        .ToArray();

    private static readonly RunCapabilities Caps = new(
        LimitSlip: true, Suspension: true, Surface: true, Power: true, WheelLoad: false, TireForce: false,
        Handbrake: HandbrakeSource.None);   // FH6 は handbrake(0〜255)を出すが、画面にはまだ出していない(出すと FH6 の画面が変わる)

    /// <summary>FH6 の列のままの表(判定に使う)</summary>
    private readonly TelemetryTable _raw;

    private Fh6Run(TelemetryTable raw) : base(ToCommon(raw)) => _raw = raw;

    public override string Game => GameId;
    public override RunCapabilities Capabilities => Caps;
    public override bool CanExportPackage => true;
    public override ReplayStyle Replay => ReplayStyle.CleanTimeline;

    /// <summary>CSV を読む。足りない列があれば、その名前を missing に返して null</summary>
    public static Fh6Run? Load(string csvPath, out string? missing)
    {
        var raw = TelemetryTable.Load(csvPath, Columns);
        missing = Columns.FirstOrDefault(c => !raw.Contains(c));
        return missing == null ? new Fh6Run(raw) : null;
    }

    /// <summary>読み込み済みの FH6 の表から作る(テスト用。足りない列があれば例外)</summary>
    public static Fh6Run FromTable(TelemetryTable raw)
    {
        var missing = Columns.FirstOrDefault(c => !raw.Contains(c));
        if (missing != null) throw new ArgumentException($"FH6 の列 {missing} がありません", nameof(raw));
        return new Fh6Run(raw);
    }

    /// <summary>
    /// FH6 の列 → 共通の列。換算は、再生アプリが FH6 の列から直接作っていたときと同じ計算にする
    /// (画面へ渡す値が丸めの位置まで変わらないように。golden で確かめる)
    /// </summary>
    private static TelemetryTable ToCommon(TelemetryTable t)
    {
        int n = t.RowCount;
        double[] Map(string name, Func<double, double> f)
        {
            var src = t[name];
            var dst = new double[n];
            for (int i = 0; i < n; i++) dst[i] = f(src[i]);
            return dst;
        }
        var c = new Dictionary<string, double[]>
        {
            [RunColumns.Time] = t[TelemetryTable.RecvTime],
            [RunColumns.Driving] = t["is_race_on"],
            [RunColumns.RaceTime] = t["cur_race_time"],
            [RunColumns.Speed] = t["speed"],
            [RunColumns.Throttle] = Map("accel", v => v / 255),
            [RunColumns.Brake] = Map("brake", v => v / 255),
            [RunColumns.Steer] = Map("steer", v => v / 127),
            // 11 は変速の途中で、実際のギアではない(telemetry-field-notes「gear」)
            [RunColumns.Gear] = Map("gear", v => v == 11 ? double.NaN : v),
            [RunColumns.Rpm] = t["current_engine_rpm"],
            [RunColumns.Power] = t["power"],
            [RunColumns.X] = t["position_x"],
            [RunColumns.Y] = t["position_y"],
            [RunColumns.Z] = t["position_z"],
            [RunColumns.Yaw] = t["yaw"],
            // FH6 のデータ出力は車体の x = 右、z = 前(telemetry-field-notes「加速度の軸」)。m/s² → G
            [RunColumns.GLong] = Map("acceleration_z", v => v * (1 / 9.80665)),
            [RunColumns.GLat] = Map("acceleration_x", v => v * (1 / 9.80665)),
            [RunColumns.PitchRate] = t["angular_velocity_x"],
            [RunColumns.YawRate] = t["angular_velocity_y"],
            [RunColumns.RollRate] = t["angular_velocity_z"],
        };
        foreach (var w in W)
        {
            c[RunColumns.SlipRatio(w)] = t["tire_slip_ratio_" + w];
            c[RunColumns.SlipAngle(w)] = t["tire_slip_angle_" + w];
            c[RunColumns.LimitSlip(w)] = t["tire_combined_slip_" + w];
            c[RunColumns.Suspension(w)] = t["norm_suspension_travel_" + w];
            c[RunColumns.Surface(w)] = Map("surface_rumble_" + w, v => (double)(int)DerivedSeries.ClassifySurface(v));
            c[RunColumns.RumbleStrip(w)] = t["wheel_on_rumble_strip_" + w];
            c[RunColumns.Puddle(w)] = t["wheel_in_puddle_" + w];
        }
        return TelemetryTable.FromColumns(c, n);
    }

    public override List<RaceSegment> DetectRaces() => RaceSegmentDetector.Detect(_raw);

    public override RunDetections Detect(bool startsAtFirstRow)
    {
        var t = _raw;
        // 判定の時刻は受信時刻(ms)。timestamp_ms は 60fps 近くでは約 32ms 刻みで、同じ値が続くため
        var ts = TimesMs();
        var on = t["is_race_on"];
        var extended = AirDetector.AllWheelsExtended(on, t["norm_suspension_travel_fl"], t["norm_suspension_travel_fr"],
                                                     t["norm_suspension_travel_rl"], t["norm_suspension_travel_rr"]);
        var slip = Enumerable.Range(0, t.RowCount).Select(i => Math.Max(
            (t["tire_combined_slip_fl"][i] + t["tire_combined_slip_fr"][i]) / 2,
            (t["tire_combined_slip_rl"][i] + t["tire_combined_slip_rr"][i]) / 2)).ToArray();
        var starts = StartDetector.Detect(ts, on, t["speed"], t["race_pos"], t["position_x"], t["position_z"], t["dist_traveled"]);
        // リプレイは先頭の行(レースタイム 0)がスタート。前に停止区間が無いので、止まっていた時間が短いと見つからない
        if (startsAtFirstRow && !starts.Any(x => x.Kind == StartKind.Race && x.Index < 60))
            starts.Insert(0, new StartEvent(0, StartKind.Race));
        return new RunDetections(
            Starts: starts,
            Laps: LapDetector.Detect(ts, on, t["race_pos"], t["lap_no"], t["cur_lap"], t["dist_traveled"],
                                     t["position_x"], t["position_z"], t["yaw"], starts),
            Contacts: ContactDetector.Detect(ts, on, t["speed"], t["acceleration_x"], t["acceleration_z"], extended),
            Jumps: AirDetector.Detect(ts, extended, t["speed"], t["position_y"]),
            Airborne: extended,
            Excursions: SurfaceExcursionDetector.Detect(ts, on, t["speed"], extended,
                W.Select(w => t["surface_rumble_" + w]).ToArray(), W.Select(w => t["wheel_on_rumble_strip_" + w]).ToArray(), slip));
    }

    private double[] TimesMs() => _raw[TelemetryTable.RecvTime].Select(r => r * 1000).ToArray();

    public override CarSignature? CarAt(int row) => RaceSample.FromTable(_raw, row).Car;

    public override (string? Course, string? Car, string? Setup) Names(IReadOnlyList<SessionEvent> events, double startRecvTime)
    {
        var (car, setup) = RaceNames.Car(events, startRecvTime);
        return (RaceNames.Course(events, startRecvTime), car, setup);
    }

    public override List<SkipRange> Skips(IEnumerable<RaceSegment> races) => RaceSkips.Find(_raw, races);

    public override PackageCar PackageCar(RaceSegment race)
    {
        int? Int(string col) => _raw.Contains(col) && double.IsFinite(_raw[col][race.StartIndex]) ? (int)_raw[col][race.StartIndex] : null;
        return new PackageCar
        {
            Ordinal = Int("car_ordinal"), ClassRaw = Int("car_class"), Pi = Int("car_pi"),
            DrivetrainRaw = Int("drivetrain"), Cylinders = Int("num_cylinders"),
        };
    }

    /// <summary>
    /// 走り終えた周の数。レース中の lap_no(終えた周の数)の一番大きい値。
    /// 完走で、ゴールで周回数が増えなかったとき(周回レースの最後の周や、周回数が 0 のままのイベント)は、最後の周の分を 1 足す
    /// </summary>
    public override int PackageLaps(RaceSegment race)
    {
        var lap = _raw["lap_no"];
        var on = _raw["is_race_on"];
        var pos = _raw["race_pos"];
        double max = 0;
        for (int i = race.StartIndex; i <= race.EndIndex; i++)
            if (on[i] == 1 && pos[i] >= 1 && double.IsFinite(lap[i])) max = Math.Max(max, lap[i]);
        return (int)max + (race.LikelyFinished && race.FinishedBy != "lap" ? 1 : 0);
    }

    public override RaceTimeline Timeline(RaceSegment race) => RaceTimeline.Build(_raw, race);

    public override GameRun Retimed(RaceTimeline timeline, double start) => new Fh6Run(timeline.VirtualTable(_raw, start));

    public override List<(PowerProfile Profile, List<int> Rows)> PowerProfiles(IReadOnlyList<int> rows, double[] tsMs) =>
        PowerAnalysis.Profiles(rows, i => ((int)_raw["car_ordinal"][i], (int)_raw["car_pi"][i]), tsMs,
            _raw["current_engine_rpm"], _raw["power"], _raw["accel"], _raw["gear"], _raw["speed"], W.Select(w => _raw["tire_slip_ratio_" + w]).ToArray());

    public override (List<ShiftEvent> Shifts, bool[] Bounce) Shifts(IReadOnlyList<int> rows, double[] tsMs, Func<int, PowerProfile?> profileOf)
    {
        var t = _raw;
        var shifts = PowerAnalysis.Upshifts(rows, tsMs, t["gear"], t["current_engine_rpm"], t["accel"], t["power"],
            (i, g, rpm) => profileOf(i) is { } p ? p.Gain(g, rpm) : null);
        // リミッターに張り付いている行と、変速の前に張り付いていた時間
        var bounce = PowerAnalysis.LimiterBounce(rows, t.RowCount, tsMs, t["gear"], t["current_engine_rpm"], t["accel"], t["power"],
            i => profileOf(i)?.LimiterRpm);
        shifts = shifts.Select(s => s with { LimiterMs = PowerAnalysis.TimeAtLimiterMs(rows, s.Index, tsMs, t["gear"], bounce) }).ToList();
        return (shifts, bounce);
    }

    public override ProfilePart? ProfilePart(IReadOnlyList<int> rows, double[] tsMs, bool[] gExclude) =>
        ProfilePartBuilder.Build(_raw, rows, tsMs, gExclude);
}
