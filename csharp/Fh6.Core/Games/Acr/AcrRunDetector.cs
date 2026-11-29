namespace Fh6.Core;

/// <summary>
/// ACR の記録から、走りの行・走り(レース)の区間・空中・サイドブレーキ(推定)を見分ける(作業指示 012)。
/// 見分け方は docs/telemetry-field-notes.md のセクション 12。閾値はここにだけ書く
/// </summary>
public static class AcrRunDetector
{
    /// <summary>graphics の更新がこの秒数より古ければ、画面が止まっている(一時停止・結果の画面)</summary>
    public const double GraphicsStaleSec = 0.5;
    /// <summary>車が動いているのにステージの時間がこの秒数(走りの行だけで数えて)止まったら、ゴール</summary>
    public const double FinishFrozenSec = 1.0;
    /// <summary>ゴールとみなすときの、時間が止まった瞬間の速度の下限(km/h)。スタート前の待ちなどと分ける</summary>
    public const double FinishMinKmh = 3;
    /// <summary>ステージの時間が 0 に戻ったとき、この速度(km/h)より速ければ周の区切り(計時の線を越えた)、遅ければステージのやり直し</summary>
    public const double LapCrossMinKmh = 20;
    /// <summary>浮いた輪とみなす荷重(N)</summary>
    public const double AirborneLoadN = 1;
    // サイドブレーキ(推定): 速度がこれより速く、後輪の回転が前輪のこの割合より遅く、後輪のスリップ率がこれ以下(ロック)、ブレーキがこれ以下
    public const double HandbrakeMinKmh = 15, HandbrakeRearRatio = 0.3, HandbrakeSlipRatio = -0.9, HandbrakeMaxBrake = 0.4;

    /// <summary>やり直した走りとみなす、前の走りのスタートとの距離(m)。これより遠ければ別のステージ(中断して入り直した)</summary>
    public const double RestartSameStartM = 100;

    /// <summary>
    /// 走りの終わり方: time_stopped = ゴール(ステージの時間が止まった)、lap = 周の区切り、
    /// reset = ステージの時間が 0 に戻った(やり直しか、中断して別のステージ)、log_end = 記録の終わり
    /// </summary>
    public const string FinishedByTimeStopped = "time_stopped", FinishedByLap = "lap", FinishedByReset = "reset";

    public sealed record Result(bool[] Driving, bool[] Airborne, double[] Handbrake, IReadOnlyList<RaceSegment> Races);

    public static Result Detect(TelemetryTable t)
    {
        int n = t.RowCount;
        var recv = t[TelemetryTable.RecvTime];
        var gp = t["graphics_packet"];
        var gear = t["gear"]; var rpms = t["rpms"];
        var ct = t["current_time_sec"];
        var kmh = t["speed_kmh"];
        var brake = t["brake"];
        var load = RunColumns.Wheels.Select(w => t["wheel_load_" + w]).ToArray();
        var spin = RunColumns.Wheels.Select(w => t["wheel_angular_speed_" + w]).ToArray();
        var slipRl = t["slip_ratio_rl"]; var slipRr = t["slip_ratio_rr"];

        // 走りの行: physics に値があり(ギアか回転数が 0 でない。一時停止・リプレイ・メニューは全部 0)、graphics が更新されていて、ステージの時間がある
        var driving = new bool[n];
        double lastChange = double.NegativeInfinity, lastGp = double.NaN;
        for (int i = 0; i < n; i++)
        {
            if (gp[i] != lastGp) { lastGp = gp[i]; lastChange = recv[i]; }
            bool live = gear[i] != 0 || rpms[i] != 0;
            driving[i] = live && recv[i] - lastChange <= GraphicsStaleSec && double.IsFinite(ct[i]);
        }

        var airborne = new bool[n];
        var handbrake = new double[n];
        for (int i = 0; i < n; i++)
        {
            if (!driving[i]) { handbrake[i] = double.NaN; continue; }
            airborne[i] = load.All(l => l[i] < AirborneLoadN);
            double front = (Math.Abs(spin[0][i]) + Math.Abs(spin[1][i])) / 2, rear = (Math.Abs(spin[2][i]) + Math.Abs(spin[3][i])) / 2;
            bool locked = kmh[i] > HandbrakeMinKmh && rear < HandbrakeRearRatio * front && (slipRl[i] + slipRr[i]) / 2 <= HandbrakeSlipRatio
                          && brake[i] <= HandbrakeMaxBrake;
            handbrake[i] = locked ? 1 : 0;
        }

        return new Result(driving, airborne, handbrake, FindRaces(t, driving));
    }

    /// <summary>走り(レース)の区間。ステージはスタート〜ゴール、やり直しで新しい走り、周回のコースは 1 周を 1 走り</summary>
    private static List<RaceSegment> FindRaces(TelemetryTable t, bool[] driving)
    {
        var recv = t[TelemetryTable.RecvTime];
        var ct = t["current_time_sec"];
        var kmh = t["speed_kmh"];
        var x = t["car_x"]; var z = t["car_z"]; var heading = t["heading"];
        var races = new List<RaceSegment>();
        var restartStarts = new HashSet<int>();   // やり直しで始めた走りの始めの行

        bool inRun = false, restartNext = false;
        int start = -1, lastIncrease = -1, prev = -1;
        double frozen = 0;

        void Close(bool finished, string finishedBy, string endReason)
        {
            int end = lastIncrease >= start ? lastIncrease : start;
            races.Add(new RaceSegment
            {
                StartIndex = start, EndIndex = end, FinishIndex = end,
                StartRecvTime = recv[start], EndRecvTime = recv[end],
                Restart = restartStarts.Contains(start),
                EndReason = endReason, EndSpeedKmh = Math.Round(kmh[end], 1),
                LikelyFinished = finished, FinishedBy = finishedBy,
                StartX = -x[start], StartZ = z[start], StartYaw = heading[start],
            });
            inRun = false;
        }

        void Start(int row, bool afterReset)
        {
            // やり直し: 時間が 0 に戻ったあと、前の走りと同じスタートの位置から始めた(遠ければ、中断して別のステージに入った)
            bool restart = afterReset && races.Count > 0
                && Math.Sqrt(Math.Pow(x[row] - x[races[^1].StartIndex], 2) + Math.Pow(z[row] - z[races[^1].StartIndex], 2)) < RestartSameStartM;
            start = row; lastIncrease = row; frozen = 0; inRun = true;
            if (restart) restartStarts.Add(row);
        }

        for (int i = 0; i < t.RowCount; i++)
        {
            if (!driving[i]) continue;
            double c = ct[i];
            bool continuous = prev >= 0 && prev == i - 1;   // 前の行も走りの行(一時停止を挟んでいない)
            if (prev >= 0)
            {
                double pc = ct[prev];
                if (!inRun)
                {
                    // スタート: ステージの時間が 0 から進み出した。始めは 0 だった最後の行
                    if (pc == 0 && c > 0) { Start(prev, restartNext); restartNext = false; lastIncrease = i; }
                }
                else if (c < pc - 0.5)
                {
                    // ステージの時間が 0 に戻った: 速ければ周の区切り(1 周を 1 走り)、遅ければやり直し
                    if (kmh[i] > LapCrossMinKmh)
                    {
                        Close(true, FinishedByLap, "next_start");
                        Start(i, afterReset: false);
                    }
                    else
                    {
                        Close(false, FinishedByReset, "next_start");
                        restartNext = true;
                    }
                }
                else if (c > pc)
                {
                    lastIncrease = i; frozen = 0;
                }
                else if (continuous)
                {
                    // 時間が止まっている(走りの行だけで数える。一時停止の間は数えない)
                    frozen += recv[i] - recv[prev];
                    if (frozen >= FinishFrozenSec && kmh[lastIncrease] > FinishMinKmh)
                    {
                        Close(true, FinishedByTimeStopped, "race_end");
                        restartNext = false;
                    }
                }
            }
            prev = i;
        }
        if (inRun) Close(false, "log_end", "log_end");
        return races;
    }

    /// <summary>走りのあと、graphics がこの秒数より長く止まったら、ステージの画面が終わった(結果の画面・リプレイ・メニューへ移った)</summary>
    public const double SceneEndStallSec = 2.0;

    /// <summary>
    /// 行 from(ゴールの行)より後で、graphics が SceneEndStallSec より長く止まる手前の、最後に graphics が更新された時刻(作業指示 014)。
    /// ACR のリプレイはここで終わる(2026-11-28 の 132422、11-29 に 184100 で確かめた)。止まらずに記録が終われば最後に更新された時刻、行が無ければ null
    /// </summary>
    public static double? SceneEnd(TelemetryTable t, int from)
    {
        if (from < 0 || from >= t.RowCount) return null;
        var recv = t[TelemetryTable.RecvTime];
        var gp = t["graphics_packet"];
        double lastGp = gp[from], lastChange = recv[from];
        for (int i = from + 1; i < t.RowCount; i++)
        {
            if (gp[i] != lastGp) { lastGp = gp[i]; lastChange = recv[i]; continue; }
            if (recv[i] - lastChange > SceneEndStallSec) return lastChange;
        }
        return lastChange;
    }

    /// <summary>走りの中の、走りの行でない間(一時停止・リプレイ・結果の画面)。kind は pause</summary>
    public static List<SkipRange> Skips(TelemetryTable common, IEnumerable<RaceSegment> races)
    {
        var recv = common[RunColumns.Time];
        var on = common[RunColumns.Driving];
        var list = new List<SkipRange>();
        foreach (var s in races)
        {
            int last = -1;
            for (int i = s.StartIndex; i <= s.EndIndex && i < common.RowCount; i++)
            {
                if (on[i] != 1) continue;
                if (last >= 0 && i > last + 1 && recv[i] - recv[last] >= RaceSkips.MinSec)
                    list.Add(new SkipRange(recv[last], recv[i], "pause"));
                last = i;
            }
        }
        return list;
    }

    /// <summary>
    /// 最終の時間軸: 走りの中の走りの行を、ステージの時間の順に。ステージの時間は graphics の更新ごと(約 45〜80 回/秒)にしか変わらないので、
    /// 変わった行どうしの間は受信時刻で割り振る(行ごとに時間が増えるように。リプレイの仮想の時刻を作るため)
    /// </summary>
    public static RaceTimeline Timeline(TelemetryTable common, RaceSegment race)
    {
        var recv = common[RunColumns.Time];
        var on = common[RunColumns.Driving];
        var ct = common[RunColumns.RaceTime];
        var rows = new List<int>();
        for (int i = race.StartIndex; i <= race.FinishIndex && i < common.RowCount; i++)
            if (on[i] == 1 && double.IsFinite(ct[i]) && (rows.Count == 0 || ct[i] >= ct[rows[^1]])) rows.Add(i);
        var time = new double[rows.Count];
        int a = 0;
        for (int k = 1; k <= rows.Count; k++)
        {
            if (k < rows.Count && ct[rows[k]] == ct[rows[a]]) continue;
            // rows[a .. k-1] は同じステージの時間。次に変わった行(k)までを受信時刻で割り振る
            double t0 = ct[rows[a]];
            double t1 = k < rows.Count ? ct[rows[k]] : t0 + (recv[rows[k - 1]] - recv[rows[a]]);
            double r0 = recv[rows[a]], r1 = k < rows.Count ? recv[rows[k]] : recv[rows[k - 1]];
            for (int j = a; j < k; j++)
                time[j] = r1 > r0 ? t0 + (t1 - t0) * (recv[rows[j]] - r0) / (r1 - r0) : t0;
            a = k;
        }
        return RaceTimeline.FromRows(rows, time);
    }
}
