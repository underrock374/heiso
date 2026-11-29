using System.Globalization;
using System.Text;
using Fh6.Core;
using Row = System.Collections.Generic.Dictionary<string, double>;

namespace Fh6.Core.Tests;

/// <summary>FH6 の読み手: FH6 の列 → 共通の走り(作業指示 010)</summary>
public class Fh6RunTests
{
    /// <summary>FH6 の全列の CSV を作る(値を指定しない列は 0)</summary>
    private static TelemetryTable Table(params Row[] rows)
    {
        var names = new[] { TelemetryTable.RecvTime }.Concat(Fh6Packet.Fields.Select(f => f.Name)).ToArray();
        var sb = new StringBuilder(string.Join(",", names)).Append('\n');
        for (int r = 0; r < rows.Length; r++)
        {
            var v = names.Select(n => rows[r].TryGetValue(n, out var x) ? x
                : n == TelemetryTable.RecvTime ? 1000 + r * 0.033 : 0);
            sb.Append(string.Join(",", v.Select(x => x.ToString(CultureInfo.InvariantCulture)))).Append('\n');
        }
        return TelemetryTable.Load(new StringReader(sb.ToString()));
    }

    [Fact]
    public void 単位と向きを共通の形に直す()
    {
        var run = Fh6Run.FromTable(Table(new Row
        {
            ["is_race_on"] = 1, ["speed"] = 30, ["accel"] = 255, ["brake"] = 51, ["steer"] = -127, ["gear"] = 3,
            ["current_engine_rpm"] = 6500, ["power"] = 150000, ["position_x"] = 10, ["position_y"] = 20, ["position_z"] = 30, ["yaw"] = 1.5,
            ["acceleration_z"] = 9.80665, ["acceleration_x"] = -4.903325, ["angular_velocity_y"] = 0.4, ["cur_race_time"] = 12.5,
            ["tire_combined_slip_fl"] = 1.2, ["norm_suspension_travel_rr"] = 0.7, ["tire_slip_angle_fr"] = 0.3, ["tire_slip_ratio_rl"] = 0.1,
            ["surface_rumble_fl"] = 0.12, ["wheel_on_rumble_strip_fr"] = 1, ["wheel_in_puddle_rl"] = 1,
        }));
        var t = run.Table;
        Assert.Equal("fh6", run.Game);
        Assert.Equal(1, t[RunColumns.Driving][0]);
        Assert.Equal(30, t[RunColumns.Speed][0]);                 // m/s のまま
        Assert.Equal(1, t[RunColumns.Throttle][0], 12);            // 0〜255 → 0〜1
        Assert.Equal(0.2, t[RunColumns.Brake][0], 12);
        Assert.Equal(-1, t[RunColumns.Steer][0], 12);              // −127〜127 → −1〜1
        Assert.Equal(3, t[RunColumns.Gear][0]);
        Assert.Equal(6500, t[RunColumns.Rpm][0]);
        Assert.Equal(150000, t[RunColumns.Power][0]);
        Assert.Equal((10.0, 20.0, 30.0), (t[RunColumns.X][0], t[RunColumns.Y][0], t[RunColumns.Z][0]));   // FH6 は左手系のまま
        Assert.Equal(1, t[RunColumns.GLong][0], 12);               // m/s² → G
        Assert.Equal(-0.5, t[RunColumns.GLat][0], 12);
        Assert.Equal(0.4, t[RunColumns.YawRate][0]);
        Assert.Equal(12.5, t[RunColumns.RaceTime][0]);
        Assert.Equal(1.2, t[RunColumns.LimitSlip("fl")][0]);
        Assert.Equal(0.7, t[RunColumns.Suspension("rr")][0]);
        Assert.Equal(0.3, t[RunColumns.SlipAngle("fr")][0]);
        Assert.Equal(0.1, t[RunColumns.SlipRatio("rl")][0]);
        Assert.Equal((double)(int)SurfaceKind.Dirt, t[RunColumns.Surface("fl")][0]);
        Assert.Equal(1, t[RunColumns.RumbleStrip("fr")][0]);
        Assert.Equal(1, t[RunColumns.Puddle("rl")][0]);
    }

    [Fact]
    public void 変速の途中のギアは空にする()
    {
        var run = Fh6Run.FromTable(Table(new Row { ["gear"] = 11 }, new Row { ["gear"] = 0 }));
        Assert.True(double.IsNaN(run.Table[RunColumns.Gear][0]));   // 11 = 変速の途中
        Assert.Equal(0, run.Table[RunColumns.Gear][1]);              // 0 = 停止・ニュートラル相当
    }

    [Fact]
    public void FH6でできることの印()
    {
        var c = Fh6Run.FromTable(Table(new Row())).Capabilities;
        Assert.True(c.LimitSlip && c.Suspension && c.Surface && c.Power);
        Assert.False(c.WheelLoad || c.TireForce);
    }

    [Fact]
    public void 共通の走りに無いFH6の列は表に入れない()
    {
        var t = Fh6Run.FromTable(Table(new Row())).Table;
        Assert.False(t.Contains("is_race_on"));
        Assert.False(t.Contains("accel"));
        Assert.False(t.Contains("tire_combined_slip_fl"));
    }

    [Fact]
    public void 足りない列があれば読めない()
    {
        var raw = TelemetryTable.Load(new StringReader("recv_time,speed\n1,2\n"));
        Assert.Throws<ArgumentException>(() => Fh6Run.FromTable(raw));
    }

    [Fact]
    public void 知らないゲームの記録は開かない()
    {
        Assert.Throws<NotSupportedException>(() => GameRuns.Load("x.csv.gz", "unknown", out _));
    }

    [Fact]
    public void リプレイの仮想の走りは選んだ行だけで時刻を振り直す()
    {
        var run = Fh6Run.FromTable(Table(
            new Row { ["is_race_on"] = 1, ["race_pos"] = 1, ["cur_race_time"] = 0, ["speed"] = 1 },
            new Row { ["is_race_on"] = 1, ["race_pos"] = 1, ["cur_race_time"] = 0.5, ["speed"] = 2 },
            new Row { ["is_race_on"] = 1, ["race_pos"] = 1, ["cur_race_time"] = 1.0, ["speed"] = 3 }));
        var seg = new RaceSegment { StartIndex = 0, EndIndex = 2, FinishIndex = 2 };
        var tl = run.Timeline(seg);
        var v = run.Retimed(tl, 5000);
        Assert.Equal(3, v.RowCount);
        Assert.Equal(new[] { 5000, 5000.5, 5001 }, v.Table[RunColumns.Time]);
        Assert.Equal(new double[] { 1, 2, 3 }, v.Table[RunColumns.Speed]);
    }
}
