using System.Globalization;
using System.Text;
using Fh6.Core;

namespace Fh6.Core.Tests;

/// <summary>ACR の読み手(作業指示 012): 合成の行で、走りの区間・一時停止・リプレイ・サイドブレーキ・向きの直し方を確かめる</summary>
public class AcrRunTests
{
    internal const double T0 = 1_795_000_000;

    /// <summary>合成の記録。行は 10ms ごと、graphics は 2 行に 1 回(50 回/秒)更新する</summary>
    internal sealed class Rec
    {
        private readonly List<Dictionary<string, double>> _rows = new();
        private double _ct;
        private int _gp;
        public double X, Z;

        /// <summary>sec 秒ぶんの行。clock = ステージの時間を進めるか、live = physics に値があるか、graphics = graphics が更新されるか</summary>
        public Rec Add(double sec, double kmh, bool clock = true, bool live = true, bool graphics = true, double? setClock = null,
                       Action<Dictionary<string, double>>? more = null)
        {
            if (setClock is double c) _ct = c;
            int n = (int)Math.Round(sec / 0.01);
            for (int k = 0; k < n; k++)
            {
                int i = _rows.Count;
                if (graphics && i % 2 == 0) { _gp++; if (clock) _ct = Math.Round(_ct + 0.02, 3); }
                X += kmh / 3.6 * 0.01;
                var r = new Dictionary<string, double>
                {
                    ["recv_time"] = T0 + i * 0.01, ["physics_packet"] = i * 3, ["graphics_packet"] = _gp,
                    ["gear"] = live ? 3 : 0, ["rpms"] = live ? 4000 : 0, ["speed_kmh"] = live ? kmh : 0,
                    ["current_time_sec"] = _ct, ["car_x"] = X, ["car_y"] = 500, ["car_z"] = Z,
                };
                foreach (var w in RunColumns.Wheels)
                {
                    r["wheel_load_" + w] = live ? 3000 : 0;
                    r["wheel_angular_speed_" + w] = live ? kmh / 3.6 / 0.32 : 0;
                }
                more?.Invoke(r);
                _rows.Add(r);
            }
            return this;
        }

        public int Count => _rows.Count;

        public AcrRun Run() => AcrRun.FromTable(TelemetryTable.Load(new StringReader(Csv()), AcrRun.Columns));

        /// <summary>記録アプリと同じ見出しの CSV(パッケージのテストで使う)</summary>
        public string Csv()
        {
            var header = AcrLayout.CsvHeader().Split(',');
            var sb = new StringBuilder(string.Join(",", header)).Append('\n');
            foreach (var r in _rows)
                sb.Append(string.Join(",", header.Select(h => r.TryGetValue(h, out var v) ? v.ToString(CultureInfo.InvariantCulture) : "0"))).Append('\n');
            return sb.ToString();
        }
    }

    [Fact]
    public void ステージはスタートからゴールまで_マーシャルの場面は入れない()
    {
        var r = new Rec()
            .Add(1, 0, clock: false)          // スタート前の待ち(00:00.000)
            .Add(10, 100)                      // 走る
            .Add(3, 60, clock: false);         // ゴールのあと(時間が止まり、車は動いている)
        var run = r.Run();
        var race = Assert.Single(run.DetectRaces());
        var ct = run.Table[RunColumns.RaceTime];
        Assert.Equal(0, ct[race.StartIndex]);
        Assert.Equal(10, ct[race.FinishIndex], 1);
        Assert.True(race.LikelyFinished);
        Assert.Equal(AcrRunDetector.FinishedByTimeStopped, race.FinishedBy);
        Assert.False(race.Restart);
        Assert.Equal(10, run.Timeline(race).DurationSec, 1);
    }

    [Fact]
    public void 画面が止まった時刻はゴールのあとマーシャルの場面の終わり_リプレイの終わりに当たる()
    {
        var r = new Rec()
            .Add(1, 0, clock: false)
            .Add(10, 100)                                  // 走る(ゴールは 11 秒)
            .Add(4, 30, clock: false)                      // マーシャルの場面(graphics は動く)
            .Add(0.5, 0, clock: false, live: false, graphics: false)   // 結果の画面へ(短い止まりは続きとみなさない手前)
            .Add(1, 0, clock: false)                       // また動く
            .Add(5, 0, clock: false, live: false, graphics: false);    // リプレイ(graphics が止まる)
        var run = r.Run();
        var race = Assert.Single(run.DetectRaces());
        Assert.Equal(1, run.Replay == ReplayStyle.RealTime ? 1 : 0);
        double t0 = run.Table[RunColumns.Time][0];
        // 最後に graphics が更新されたのは 1 + 10 + 4 + 0.5 + 1 秒の少し前(2 行に 1 回の更新)
        Assert.Equal(16.48, run.SceneEndRecvTime(race)!.Value - t0, 2);
    }

    [Fact]
    public void 同じスタートからのやり直しは別の走りで_遠い所からなら別のステージ()
    {
        var r = new Rec().Add(1, 0, clock: false).Add(5, 100);
        r.X = 0;                                                // スタートに戻る
        r.Add(1, 0, clock: false, setClock: 0).Add(5, 100);     // やり直し
        r.X = 3000;                                             // 中断して、遠い所の別のステージ
        r.Add(1, 0, clock: false, setClock: 0).Add(5, 100).Add(2, 50, clock: false);
        var races = r.Run().DetectRaces();
        Assert.Equal(3, races.Count);
        Assert.Equal(AcrRunDetector.FinishedByReset, races[0].FinishedBy);
        Assert.False(races[0].LikelyFinished);
        Assert.True(races[1].Restart);
        Assert.False(races[2].Restart);
        Assert.True(races[2].LikelyFinished);
    }

    [Fact]
    public void 周回のコースは1周を1走り()
    {
        var r = new Rec().Add(1, 60, clock: false)    // 走り出しから計時の線まで(00:00.000 のまま動く)
            .Add(6, 80).Add(6, 80, setClock: 0).Add(3, 80, setClock: 0);
        var races = r.Run().DetectRaces();
        Assert.Equal(3, races.Count);
        Assert.All(races.Take(2), x => Assert.Equal(AcrRunDetector.FinishedByLap, x.FinishedBy));
        Assert.All(races.Take(2), x => Assert.True(x.LikelyFinished));
        Assert.Equal("log_end", races[2].FinishedBy);
    }

    [Fact]
    public void 一時停止と途中のリプレイは走りの行にせず_スキップ区間にする()
    {
        var r = new Rec().Add(1, 0, clock: false).Add(5, 100)
            .Add(2, 0, clock: false, live: false, graphics: false)             // 一時停止(graphics が止まり、physics は 0)
            .Add(3, 0, clock: false, live: false, setClock: 0)                  // リプレイ(physics は 0、graphics は動き、時間は 0)
            .Add(5, 100, setClock: 5)                                           // 戻って続き
            .Add(2, 50, clock: false);
        var run = r.Run();
        var race = Assert.Single(run.DetectRaces());   // リプレイの時間の 0 で、やり直しにしない
        Assert.True(race.LikelyFinished);
        var skip = Assert.Single(run.Skips(new[] { race }));
        Assert.Equal("pause", skip.Kind);
        Assert.Equal(5, skip.ToRecvTime - skip.FromRecvTime, 1);
        Assert.Equal(10, run.Timeline(race).DurationSec, 1);
    }

    [Fact]
    public void サイドブレーキは後輪のロックから推定する()
    {
        void Lock(Dictionary<string, double> x)
        {
            x["wheel_angular_speed_rl"] = 0; x["wheel_angular_speed_rr"] = 0;
            x["slip_ratio_rl"] = -1; x["slip_ratio_rr"] = -1; x["brake"] = 0.1;
        }
        void FootBrake(Dictionary<string, double> x)
        {
            x["wheel_angular_speed_rl"] = 0; x["wheel_angular_speed_rr"] = 0;
            x["slip_ratio_rl"] = -1; x["slip_ratio_rr"] = -1; x["brake"] = 0.9;   // 足ブレーキを強く踏んでいる
        }
        var r = new Rec().Add(1, 60).Add(0.5, 60, more: Lock).Add(0.5, 60).Add(0.5, 60, more: FootBrake).Add(0.5, 10, more: Lock);
        var hb = r.Run().Table[RunColumns.Handbrake];
        Assert.Equal(50, hb.Skip(100).Take(50).Count(v => v == 1));   // ロックの 0.5 秒
        Assert.Equal(0, hb.Skip(150).Take(50).Sum());
        Assert.Equal(0, hb.Skip(200).Take(50).Sum());                 // 足ブレーキ
        Assert.Equal(0, hb.Skip(250).Take(50).Sum());                 // 遅い
        Assert.Equal(HandbrakeSource.Estimated, r.Run().Capabilities.Handbrake);
    }

    [Fact]
    public void 向きはFH6に揃える()
    {
        var r = new Rec().Add(0.1, 50, more: x =>
        {
            x["car_x"] = 10; x["acc_g_x"] = 0.5; x["acc_g_z"] = -0.8; x["local_angular_velocity_y"] = 0.3;
            x["steer_angle"] = 0.25; x["gear"] = 2; x["gas"] = 0.7;
        });
        var t = r.Run().Table;
        Assert.Equal(-10, t[RunColumns.X][5]);          // x の正負を反転(右手系 → 左手系)
        Assert.Equal(-0.5, t[RunColumns.GLat][5]);      // 横 G は + = 右
        Assert.Equal(-0.8, t[RunColumns.GLong][5], 6);  // 前後 G はそのまま
        Assert.Equal(-0.3, t[RunColumns.YawRate][5], 6);   // 旋回は + = 右
        Assert.Equal(0.25, t[RunColumns.Steer][5]);
        Assert.Equal(1, t[RunColumns.Gear][5]);         // 2 = 1 速
        Assert.Equal(0.7, t[RunColumns.Throttle][5], 6);
        Assert.Equal(50 / 3.6, t[RunColumns.Speed][5], 6);
    }

    [Fact]
    public void 最終の時間軸は行ごとに時間が増える()
    {
        // ステージの時間は graphics の更新(2 行に 1 回)でしか変わらないが、仮想の時刻は行ごとに増えること
        var r = new Rec().Add(1, 0, clock: false).Add(4, 100).Add(2, 50, clock: false);
        var run = r.Run();
        var tl = run.Timeline(run.DetectRaces()[0]);
        for (int k = 1; k < tl.RaceTime.Count; k++) Assert.True(tl.RaceTime[k] > tl.RaceTime[k - 1], $"{k}: {tl.RaceTime[k - 1]} → {tl.RaceTime[k]}");
        var v = run.Retimed(tl, 5000);
        Assert.Equal(tl.Rows.Count, v.RowCount);
        Assert.Equal(AcrRun.GameId, v.Game);
    }

    [Fact]
    public void コース名と車名はステージに入った出来事から付ける()
    {
        var events = new List<SessionEvent>
        {
            AcrStageEvents.EnteredEvent(T0 - 10, new AcrStaticInfo("Wales Afon Bidno", "", "Hyundai i20N Rally2", 5599.8f)),
            AcrStageEvents.LeftEvent(T0 + 100, new AcrStaticInfo("Wales Afon Bidno", "", "Hyundai i20N Rally2", 5599.8f)),
            AcrStageEvents.EnteredEvent(T0 + 110, new AcrStaticInfo("Livigno Circuit", "Main", "Peugeot 208 Rally4", 126.9f)),
        };
        Assert.Equal(("Wales Afon Bidno", "Hyundai i20N Rally2", (string?)null), AcrRaceNames.Of(events, T0 + 5));
        Assert.Equal(("Livigno Circuit Main", "Peugeot 208 Rally4", (string?)null), AcrRaceNames.Of(events, T0 + 200));
    }
}
