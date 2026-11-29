namespace Fh6.Core;

/// <summary>
/// Assetto Corsa Rally の読み手(作業指示 012): 記録アプリの ACR の telemetry.csv.gz(docs/session-format.md の「Assetto Corsa Rally の記録」)を読み、共通の走りに直す。
/// 走りの区間・やり直し・周・一時停止・サイドブレーキの見分け方は docs/telemetry-field-notes.md のセクション 12(と AcrRunDetector)
/// </summary>
public sealed class AcrRun : GameRun
{
    public const string GameId = AcrLayout.GameId;

    private static readonly string[] W = RunColumns.Wheels;

    /// <summary>読む ACR の列</summary>
    public static readonly string[] Columns =
        new[]
        {
            TelemetryTable.RecvTime, "physics_packet", "graphics_packet", "gas", "brake", "steer_angle", "gear", "rpms", "speed_kmh",
            "acc_g_x", "acc_g_z", "local_angular_velocity_x", "local_angular_velocity_y", "local_angular_velocity_z", "heading",
            "current_time_sec", "distance_traveled", "car_x", "car_y", "car_z",
        }
        .Concat(W.Select(w => "slip_ratio_" + w))
        .Concat(W.Select(w => "slip_angle_" + w))
        .Concat(W.Select(w => "wheel_load_" + w))
        .Concat(W.Select(w => "wheel_angular_speed_" + w))
        .Concat(W.Select(w => "fx_" + w))
        .Concat(W.Select(w => "fy_" + w))
        .ToArray();

    private static readonly RunCapabilities Caps = new(
        LimitSlip: false, Suspension: false, Surface: false, Power: false, WheelLoad: true, TireForce: true, Handbrake: HandbrakeSource.Estimated);

    /// <summary>ACR の列のままの表(判定に使う)</summary>
    private readonly TelemetryTable _raw;
    private readonly AcrRunDetector.Result _found;

    private AcrRun(TelemetryTable raw) : this(raw, AcrRunDetector.Detect(raw)) { }

    private AcrRun(TelemetryTable raw, AcrRunDetector.Result found) : base(ToCommon(raw, found))
    {
        _raw = raw;
        _found = found;
    }

    public override string Game => GameId;
    public override RunCapabilities Capabilities => Caps;

    /// <summary>CSV を読む。足りない列があれば、その名前を missing に返して null</summary>
    public static AcrRun? Load(string csvPath, out string? missing)
    {
        var raw = TelemetryTable.Load(csvPath, Columns);
        missing = Columns.FirstOrDefault(c => !raw.Contains(c));
        return missing == null ? new AcrRun(raw) : null;
    }

    /// <summary>読み込み済みの ACR の表から作る(テスト用。足りない列があれば例外)</summary>
    public static AcrRun FromTable(TelemetryTable raw)
    {
        var missing = Columns.FirstOrDefault(c => !raw.Contains(c));
        if (missing != null) throw new ArgumentException($"ACR の列 {missing} がありません", nameof(raw));
        return new AcrRun(raw);
    }

    /// <summary>
    /// ACR の列 → 共通の列。向きは FH6 に揃える(2026-11-28 に実機の記録で確かめた。telemetry-field-notes のセクション 12):
    /// 座標は x の正負を反転(右手系 → 左手系)、旋回と横 G は正負を反転(+ = 右)、前後 G・操舵はそのまま
    /// </summary>
    private static TelemetryTable ToCommon(TelemetryTable t, AcrRunDetector.Result found)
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
            [RunColumns.Driving] = found.Driving.Select(b => b ? 1.0 : 0.0).ToArray(),
            [RunColumns.RaceTime] = t["current_time_sec"],
            [RunColumns.Speed] = Map("speed_kmh", v => v / 3.6),
            [RunColumns.Throttle] = t["gas"],
            [RunColumns.Brake] = t["brake"],
            [RunColumns.Steer] = t["steer_angle"],
            // ACR は 0 = 後退、1 = ニュートラル、2 = 1 速。共通は 0 = ニュートラル、1 = 1 速、後退は −1
            [RunColumns.Gear] = Map("gear", v => v - 1),
            [RunColumns.Rpm] = t["rpms"],
            [RunColumns.X] = Map("car_x", v => -v),
            [RunColumns.Y] = t["car_y"],
            [RunColumns.Z] = t["car_z"],
            // heading = atan2(−vx, vz)。x を反転した座標では atan2(vx', vz)(北から右回り。増えると右に曲がる)
            [RunColumns.Yaw] = t["heading"],
            [RunColumns.GLong] = t["acc_g_z"],
            [RunColumns.GLat] = Map("acc_g_x", v => -v),
            [RunColumns.PitchRate] = t["local_angular_velocity_x"],
            [RunColumns.YawRate] = Map("local_angular_velocity_y", v => -v),
            [RunColumns.RollRate] = t["local_angular_velocity_z"],
            [RunColumns.Handbrake] = found.Handbrake,
        };
        foreach (var w in W)
        {
            c[RunColumns.SlipRatio(w)] = t["slip_ratio_" + w];
            c[RunColumns.SlipAngle(w)] = t["slip_angle_" + w];
            c[RunColumns.WheelLoad(w)] = t["wheel_load_" + w];
            c[RunColumns.TireForceLong(w)] = t["fx_" + w];
            c[RunColumns.TireForceLat(w)] = t["fy_" + w];
        }
        return TelemetryTable.FromColumns(c, n);
    }

    public override List<RaceSegment> DetectRaces() => _found.Races.ToList();

    public override ReplayStyle Replay => ReplayStyle.RealTime;

    public override bool CanExportPackage => true;

    /// <summary>走りのあと画面が止まった時刻(recv_time)。リプレイはここで終わる(ゴールのあとのマーシャルの場面の終わり)</summary>
    public double? SceneEndRecvTime(RaceSegment race) => AcrRunDetector.SceneEnd(_raw, race.FinishIndex);

    public override RealTimeReplay? FindRealTimeReplay(string ffmpeg, string video, VideoTimeMap map, RaceSegment race, double? searchEndVideoSec,
                                                       IProgress<double>? progress, CancellationToken ct)
    {
        if (SceneEndRecvTime(race) is not double scene) return null;
        var recv = Table[RunColumns.Time];
        return AcrReplayDetector.Detect(ffmpeg, video, map.ToVideoSec(race.StartRecvTime), map.ToVideoSec(recv[race.FinishIndex]), map.ToVideoSec(scene),
            searchEndVideoSec, progress, ct);
    }

    public override RunDetections Detect(bool startsAtFirstRow)
    {
        var t = Table;
        var ts = t[RunColumns.Time].Select(r => r * 1000).ToArray();
        var on = t[RunColumns.Driving];
        var starts = _found.Races.Select(r => new StartEvent(r.StartIndex, StartKind.Race)).ToList();
        if (startsAtFirstRow && !starts.Any(x => x.Index < 60)) starts.Insert(0, new StartEvent(0, StartKind.Race));
        var airborne = _found.Airborne;
        var mps2 = 9.80665;
        var accX = t[RunColumns.GLat].Select(g => g * mps2).ToArray();
        var accZ = t[RunColumns.GLong].Select(g => g * mps2).ToArray();
        return new RunDetections(
            Starts: starts,
            Laps: new List<LapEvent>(),   // 周回のコースは 1 周を 1 走りにする(周の印は出さない)
            Contacts: ContactDetector.Detect(ts, on, t[RunColumns.Speed], accX, accZ, airborne),
            Jumps: AirDetector.Detect(ts, airborne, t[RunColumns.Speed], t[RunColumns.Y]),
            Airborne: airborne,
            Excursions: new List<SurfaceExcursion>());   // 路面の種類が出ない
    }

    public override (string? Course, string? Car, string? Setup) Names(IReadOnlyList<SessionEvent> events, double startRecvTime) =>
        AcrRaceNames.Of(events, startRecvTime);

    public override CarSignature? CarAt(int row) => null;   // 車は名前(static の CarModel)で分かる。車の組の番号は無い

    public override List<SkipRange> Skips(IEnumerable<RaceSegment> races) => AcrRunDetector.Skips(Table, races);

    public override RaceTimeline Timeline(RaceSegment race) => AcrRunDetector.Timeline(Table, race);

    public override GameRun Retimed(RaceTimeline timeline, double start)
    {
        var raw = timeline.VirtualTable(_raw, start);
        return new AcrRun(raw);
    }
}

/// <summary>ACR の走りのコース名・車名: その走りの始めの時点で最後の stage_entered の track(track_configuration があれば付ける)と car_model。後から直した race_edited を重ねる</summary>
public static class AcrRaceNames
{
    public static (string? Course, string? Car, string? Setup) Of(IReadOnlyList<SessionEvent> events, double startRecvTime)
    {
        string? course = null, car = null, setup = null;
        foreach (var e in events)
        {
            if (e.Data == null) continue;
            if (e.Type == AcrStageEvents.Entered && e.RecvTime <= startRecvTime + RaceNames.SameRowSec)
            {
                var track = Str(e.Data["track"]);
                var config = Str(e.Data["track_configuration"]);
                course = track == null ? null : config == null ? track : $"{track} {config}";
                car = Str(e.Data["car_model"]);
            }
        }
        // 再生アプリの「名前を付ける」で直したもの(FH6 と同じ race_edited)
        var (editedCar, editedSetup) = RaceNames.Car(events.Where(e => e.Type == "race_edited"), startRecvTime);
        var editedCourse = RaceNames.Course(events.Where(e => e.Type == "race_edited"), startRecvTime);
        return (editedCourse ?? course, editedCar ?? car, editedSetup ?? setup);
    }

    private static string? Str(System.Text.Json.Nodes.JsonNode? n) =>
        n is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
}
