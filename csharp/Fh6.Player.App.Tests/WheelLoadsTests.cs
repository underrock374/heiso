using System.Globalization;
using System.Text;
using Fh6.Core;

namespace Fh6.Player.App.Tests;

/// <summary>輪ごとの荷重とタイヤの力(作業指示 013。ACR)</summary>
public class WheelLoadsTests
{
    [Fact]
    public void 荷重は静止時の2倍を1にして_0から1に収める()
    {
        Assert.Equal(0.5, WheelLoads.Normalized(3000, 3000));
        Assert.Equal(1, WheelLoads.Normalized(9000, 3000));    // 2 倍を超えたら 1
        Assert.Equal(0, WheelLoads.Normalized(-10, 3000));
        Assert.Equal(0.25, WheelLoads.Normalized(1500, 3000));
    }

    [Fact]
    public void タイヤの力は横が右で正_縦が加速で正()
    {
        // fx は前後 G と同じ向き、fy は横 G と逆向き(2026-11-28 の実機の記録)
        var (x, y) = WheelLoads.TireForce(fx: 1500, fy: -2400, loadN: 3000);
        Assert.Equal(2400, x);    // 右へ
        Assert.Equal(1500, y);    // 加速
        Assert.True(double.IsNaN(WheelLoads.TireForce(100, 100, 200).X));   // 浮いている輪は出さない
    }

    [Fact]
    public void 静止時の荷重は走りの行の4輪の合計の中央値()
    {
        var names = new[] { RunColumns.Time, RunColumns.Driving, RunColumns.Speed }.Concat(RunColumns.Wheels.Select(RunColumns.WheelLoad)).ToArray();
        var sb = new StringBuilder(string.Join(",", names)).Append('\n');
        void Row(double t, double on, double mps, double fl, double fr, double rl, double rr) =>
            sb.Append(string.Join(",", new[] { t, on, mps, fl, fr, rl, rr }.Select(v => v.ToString(CultureInfo.InvariantCulture)))).Append('\n');
        for (int i = 0; i < 200; i++) Row(i * 0.01, 1, 20, 3000 + (i % 2 == 0 ? 800 : -800), 3000 - (i % 2 == 0 ? 800 : -800), 3000, 3000);   // 荷重は左右に移るが合計は 12000
        Row(2.0, 1, 2, 9000, 9000, 9000, 9000);    // 遅い(数えない)
        Row(2.1, 0, 20, 9000, 9000, 9000, 9000);   // 走りの行でない(数えない)
        Row(2.2, 1, 20, 0, 9000, 9000, 9000);      // 浮いた輪がある(数えない)
        var t = TelemetryTable.Load(new StringReader(sb.ToString()));
        Assert.Equal(3000, WheelLoads.StaticWheelN(t)!.Value, 6);
    }

    [Fact]
    public void タイヤごとの円は上位2パーセントで_前輪と後輪の摩擦は円に対する割合()
    {
        int n = 1000;
        double?[] Fill(Func<int, double?> f) => Enumerable.Range(0, n).Select(f).ToArray();
        // 前輪は 0〜0.9、後輪は 0〜0.45 まで使う(後輪の円は前輪の半分)。力は荷重 4000N に対する N
        var front = new TireWheel(Fill(i => 0.0), Fill(i => 4000 * 0.9 * i / (n - 1)), Fill(_ => 4000.0));
        var rear = new TireWheel(Fill(i => 0.0), Fill(i => 4000 * 0.45 * i / (n - 1)), Fill(_ => 4000.0));
        var tire = new TireSeries(front, front, rear, rear);
        var speed = Fill(_ => 80.0);
        var rows = Enumerable.Range(0, n).ToArray();
        var r = TireFriction.Build(tire, speed, rows, new bool[n])!;
        Assert.Equal(0.9 * 0.98, r.Rings[0]!.Value, 2);
        Assert.Equal(0.45 * 0.98, r.Rings[2]!.Value, 2);
        Assert.Equal(r.Front[n - 1], r.Rear[n - 1]);            // どちらも円の約 102%(同じ割合で使っている)
        Assert.Equal(102, r.Front[n - 1]!.Value, 0);
        Assert.Null(TireFriction.Build(null, speed, rows, new bool[n]));   // FH6(タイヤの力が無い)
    }

    [Fact]
    public void 小さい円の値はならし_超えた印は少しの間残す()
    {
        // 10ms ごと。荷重 4000N、上限 0.9 → 出せる力 3600N。0.50〜0.55 秒だけ 5000N(超える)、ほかは 1000N と 2000N を交互(震え)
        int n = 200;
        var t = Enumerable.Range(0, n).Select(i => i * 0.01).ToArray();
        double?[] Fill(Func<int, double?> f) => Enumerable.Range(0, n).Select(f).ToArray();
        var w = new TireWheel(Fill(_ => 0.0), Fill(i => i >= 50 && i < 55 ? 5000.0 : i % 2 == 0 ? 1000.0 : 2000.0), Fill(_ => 4000.0));
        var tire = new TireSeries(w, w, w, w);
        var rings = new double?[] { 0.9, 0.9, 0.9, 0.9 };

        var raw = TireFriction.View(tire, t, rings, sec: 0);
        Assert.Equal(15, raw.Over[52]);                                   // 超えている(4 輪とも)
        Assert.Equal(15, raw.Over[54 + 25]);                              // 超え終わって 0.25 秒後も残る
        Assert.Equal(0, raw.Over[54 + 35]);                               // 0.35 秒後は消える
        Assert.Equal(0, raw.Over[10]);

        var smooth = TireFriction.View(tire, t, rings, sec: 0.1);
        Assert.Equal(1500, smooth.Fl.Y[20]!.Value, 0);                   // 震えがならされる(1000 と 2000 の真ん中)
        Assert.Equal(4000, smooth.Fl.L[20]);
    }
}
