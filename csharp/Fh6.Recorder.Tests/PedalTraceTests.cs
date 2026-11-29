using Fh6.Core;

namespace Fh6.Recorder.Tests;

/// <summary>画面の「ペダル」に出す、ブレーキとアクセルの直近の値(PedalTrace)</summary>
public sealed class PedalTraceTests
{
    private const double T0 = 1_790_000_000;

    private static double[] Packet(bool on, double brake, double accel)
    {
        var v = new double[Fh6Packet.Fields.Length];
        v[Fh6Packet.IsRaceOn] = on ? 1 : 0;
        v[Fh6Packet.Brake] = on ? brake : 0;
        v[Fh6Packet.Accel] = on ? accel : 0;
        return v;
    }

    [Fact]
    public void 踏み込みを百分率にして_今の値も返す()
    {
        var p = new PedalTrace();
        p.Add(T0, Packet(true, 0, 255));
        p.Add(T0 + 0.1, Packet(true, 184, 0));

        var r = p.Read(0, T0 + 0.2);
        Assert.Equal(2, r.Last);
        Assert.Equal(PedalTrace.WindowSec, r.WindowSec);
        Assert.Equal([1L, 2L], r.Samples.Select(s => s.Seq));
        Assert.Equal(100, r.Samples[0].Accel);
        Assert.Equal(0, r.Samples[0].Brake);
        Assert.Equal(72.2, r.Samples[1].Brake);
        Assert.Equal(72.2, r.BrakeNow);
        Assert.Equal(0, r.AccelNow);
    }

    [Fact]
    public void 前回より後の行だけを返す()
    {
        var p = new PedalTrace();
        for (int i = 0; i < 5; i++) p.Add(T0 + i * 0.05, Packet(true, i, 0));

        var r = p.Read(3, T0 + 0.3);
        Assert.Equal([4L, 5L], r.Samples.Select(s => s.Seq));
        Assert.Empty(p.Read(5, T0 + 0.3).Samples);
    }

    [Fact]
    public void メニューの間は値が無く_線の切れ目になる()
    {
        var p = new PedalTrace();
        p.Add(T0, Packet(true, 255, 0));
        p.Add(T0 + 0.1, Packet(false, 0, 0));

        var r = p.Read(0, T0 + 0.2);
        Assert.Null(r.Samples[1].Brake);
        Assert.Null(r.Samples[1].Accel);
        Assert.Null(r.BrakeNow);
        Assert.Null(r.AccelNow);
    }

    [Fact]
    public void 受信が途切れたら今の値を出さない()
    {
        var p = new PedalTrace();
        p.Add(T0, Packet(true, 255, 0));
        Assert.Equal(100, p.Read(0, T0 + PedalTrace.StaleSec).BrakeNow);
        Assert.Null(p.Read(0, T0 + PedalTrace.StaleSec + 0.1).BrakeNow);
    }

    [Fact]
    public void グラフの長さより古い行は返さない()
    {
        var p = new PedalTrace();
        p.Add(T0, Packet(true, 10, 0));
        p.Add(T0 + 5, Packet(true, 20, 0));

        var r = p.Read(0, T0 + PedalTrace.WindowSec + 1);
        Assert.Equal([2L], r.Samples.Select(s => s.Seq));
    }

    [Fact]
    public void 起動し直した後の古い番号でも_持っている分を全部返す()
    {
        var p = new PedalTrace();
        p.Add(T0, Packet(true, 10, 0));
        var r = p.Read(500, T0 + 0.1);
        Assert.Equal([1L], r.Samples.Select(s => s.Seq));
    }

    [Fact]
    public void ためておける数を超えたら古いものから捨てる()
    {
        var p = new PedalTrace();
        for (int i = 0; i < 3000; i++) p.Add(T0 + i * 0.001, Packet(true, 0, 0));

        var r = p.Read(0, T0 + 3);
        Assert.Equal(3000, r.Last);
        Assert.Equal(2048, r.Samples.Count);
        Assert.Equal(3000 - 2048 + 1, r.Samples[0].Seq);
    }
}
