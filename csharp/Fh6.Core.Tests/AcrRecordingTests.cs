using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;
using Fh6.Core;

namespace Fh6.Core.Tests;

/// <summary>
/// ACR の記録(作業指示 011): 共有メモリの読み取り・CSV・生のバイト列・出来事。
/// 実機の ACR には触れない(テストごとに別の名前の頭で、偽の共有メモリを作る)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AcrRecordingTests : IDisposable
{
    private readonly string _prefix = $@"Local\heiso_test_{Guid.NewGuid():N}_";
    private readonly MemoryMappedFile _physics, _graphics, _static;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "heiso-acr-" + Guid.NewGuid().ToString("N"));

    public AcrRecordingTests()
    {
        _physics = MemoryMappedFile.CreateNew(_prefix + "physics", AcrLayout.PhysicsSize);
        _graphics = MemoryMappedFile.CreateNew(_prefix + "graphics", AcrLayout.GraphicsSize);
        _static = MemoryMappedFile.CreateNew(_prefix + "static", AcrLayout.StaticSize);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        _physics.Dispose(); _graphics.Dispose(); _static.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static void Put(MemoryMappedFile m, int offset, float v) { using var a = m.CreateViewAccessor(); a.Write(offset, v); }
    private static void Put(MemoryMappedFile m, int offset, int v) { using var a = m.CreateViewAccessor(); a.Write(offset, v); }
    private static void PutString(MemoryMappedFile m, int offset, string s, int chars = 33)
    {
        var b = new byte[chars * 2];
        Encoding.Unicode.GetBytes(s).CopyTo(b, 0);
        using var a = m.CreateViewAccessor();
        a.WriteArray(offset, b, 0, b.Length);
    }

    private void EnterStage()
    {
        PutString(_static, 134, "Wales Cwmbiga");
        PutString(_static, 68, "Peugeot 208 Rally4");
        Put(_static, 520, 12077.946f);
        PutString(_static, 200, "Taro");      // PlayerName
        PutString(_static, 266, "Yamada");    // PlayerSurname
        PutString(_static, 332, "ty");        // PlayerNick
    }

    [Fact]
    public void ゲームが動いていなければ開かない()
    {
        Assert.Null(AcrSharedMemory.TryOpen($@"Local\heiso_test_none_{Guid.NewGuid():N}_"));
    }

    [Fact]
    public void 読んだ値をCSVの列に書く()
    {
        Put(_physics, 0, 41);          // PacketId
        Put(_physics, 4, 0.75f);       // Gas
        Put(_physics, 16, 3);          // Gear(2 速)
        Put(_physics, 28, 98.5f);      // SpeedKmh
        Put(_physics, 72 + 12, 3100f); // WheelLoad の rr
        Put(_physics, 420 + 12 + 8, -1180.5f);   // TyreContactPoint の fr の z
        Put(_physics, 640, -0.98f);    // slipRatio の fl
        Put(_graphics, 0, 7);
        PutString(_graphics, 12, "04:14.621", 15);
        Put(_graphics, 156, 5000.25f); // DistanceTraveled
        Put(_graphics, 256, 653.4f); Put(_graphics, 260, 517f); Put(_graphics, 264, -1180f);   // CarCoordinates[0]

        using var mem = AcrSharedMemory.TryOpen(_prefix)!;
        mem.Poll(1000);
        using (var w = new AcrSessionWriter(_dir, saveRaw: false)) w.WriteRow(1000.25, mem.Physics, mem.Graphics);

        var t = TelemetryTable.Load(Path.Combine(_dir, SessionWriter.CsvName));
        Assert.Equal(AcrLayout.CsvHeader().Split(','), t.Columns);
        Assert.Equal(1000.25, t[TelemetryTable.RecvTime][0]);
        Assert.Equal(41, t["physics_packet"][0]);
        Assert.Equal(7, t["graphics_packet"][0]);
        Assert.Equal(0.75, t["gas"][0]);
        Assert.Equal(3, t["gear"][0]);
        Assert.Equal(98.5, t["speed_kmh"][0]);
        Assert.Equal(3100, t["wheel_load_rr"][0]);
        Assert.Equal(-1180.5, t["tyre_contact_point_fr_z"][0]);
        Assert.Equal(-0.98, t["slip_ratio_fl"][0], 6);
        Assert.Equal(254.621, t["current_time_sec"][0], 6);
        Assert.Equal(5000.25, t["distance_traveled"][0]);
        Assert.Equal((653.4, 517.0, -1180.0), (Math.Round(t["car_x"][0], 4), t["car_y"][0], t["car_z"][0]));
    }

    [Fact]
    public void メニューの間のステージの時間は空欄()
    {
        using var mem = AcrSharedMemory.TryOpen(_prefix)!;
        mem.Poll(1000);
        using (var w = new AcrSessionWriter(_dir, saveRaw: false)) w.WriteRow(1000, mem.Physics, mem.Graphics);
        Assert.True(double.IsNaN(TelemetryTable.Load(Path.Combine(_dir, SessionWriter.CsvName))["current_time_sec"][0]));
    }

    [Fact]
    public void ページはPacketIdが変わったときだけ写し_飛びを数える()
    {
        using var mem = AcrSharedMemory.TryOpen(_prefix)!;
        var seen = new List<AcrPage>();
        Put(_physics, 0, 1);
        mem.Poll(1000, (p, _) => seen.Add(p));
        mem.Poll(1000.01, (p, _) => seen.Add(p));    // 変わっていない
        Put(_physics, 0, 5);                          // 2・3・4 を取りこぼした
        mem.Poll(1000.02, (p, _) => seen.Add(p));
        Assert.Equal(2, mem.PhysicsUpdates);
        Assert.Equal(3, mem.PhysicsSkipped);
        Assert.Equal(2, seen.Count(p => p == AcrPage.Physics));
        Assert.Equal(1, seen.Count(p => p == AcrPage.Static));   // static は最初の 1 回(1 秒たっていない)
    }

    [Fact]
    public void ステージの出入りで出来事を作る()
    {
        using var mem = AcrSharedMemory.TryOpen(_prefix)!;
        mem.ReadStaticNow();
        Assert.False(mem.StaticInfo.InStage);

        EnterStage();
        var before = mem.StaticInfo;
        Assert.True(mem.Poll(1002));
        var entered = AcrStageEvents.Changed(1002, before, mem.StaticInfo).Single();
        Assert.Equal(AcrStageEvents.Entered, entered.Type);
        Assert.Equal("Wales Cwmbiga", (string?)entered.Data!["track"]);
        Assert.Equal("Peugeot 208 Rally4", (string?)entered.Data!["car_model"]);
        Assert.Equal(12077.946, (double)entered.Data!["track_spline_length"]!, 3);

        Assert.False(mem.Poll(1002.5));   // 1 秒たっていないので static は読まない
        Assert.False(mem.Poll(1003.5));   // 読んだが変わっていない

        PutString(_static, 134, "");
        before = mem.StaticInfo;
        Assert.True(mem.Poll(1005));
        var left = AcrStageEvents.Changed(1005, before, mem.StaticInfo).Single();
        Assert.Equal(AcrStageEvents.Left, left.Type);
        Assert.Equal("Wales Cwmbiga", (string?)left.Data!["track"]);
    }

    [Fact]
    public void 名前の欄は生のバイト列に書かない()
    {
        EnterStage();
        Put(_physics, 0, 1);
        Put(_graphics, 0, 1);
        using var mem = AcrSharedMemory.TryOpen(_prefix)!;
        using (var w = new AcrSessionWriter(_dir, saveRaw: true))
        {
            mem.Poll(1000, (p, b) => w.WritePage(1000, p, b));
            w.WriteRow(1000, mem.Physics, mem.Graphics);
        }

        // 生のバイト列を読む: "ACRRAW01" | (double | byte | ushort | bytes)…
        using var gz = new GZipStream(File.OpenRead(Path.Combine(_dir, SessionWriter.RawName)), CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        var raw = ms.ToArray();
        Assert.Equal(AcrSessionWriter.RawMagic, Encoding.ASCII.GetString(raw, 0, 8));
        var pages = new Dictionary<AcrPage, byte[]>();
        for (int o = 8; o < raw.Length;)
        {
            var page = (AcrPage)raw[o + 8];
            int len = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(o + 9));
            pages[page] = raw.AsSpan(o + 11, len).ToArray();
            o += 11 + len;
        }
        Assert.Equal(new[] { AcrPage.Physics, AcrPage.Graphics, AcrPage.Static }, pages.Keys.Order());
        Assert.Equal(AcrLayout.StaticSize, pages[AcrPage.Static].Length);
        Assert.All(pages[AcrPage.Static][AcrLayout.PlayerNamesOffset..AcrLayout.PlayerNamesEnd], b => Assert.Equal(0, b));
        Assert.Equal("Wales Cwmbiga", AcrLayout.ReadStatic(pages[AcrPage.Static]).Track);   // 名前の欄の外は残る
        // 名前は CSV にも無い
        var csv = ReadGz(Path.Combine(_dir, SessionWriter.CsvName));
        Assert.DoesNotContain("Taro", csv);
        Assert.DoesNotContain("Yamada", csv);
    }

    [Fact]
    public void 読んだ間隔をstatsに残す()
    {
        using var mem = AcrSharedMemory.TryOpen(_prefix)!;
        using var w = new AcrSessionWriter(_dir, saveRaw: false);
        for (int k = 0; k < 101; k++) w.WriteRow(1000 + k * 0.01, mem.Physics, mem.Graphics);
        w.WriteRow(1001.5, mem.Physics, mem.Graphics);   // 0.5 秒の飛び
        var s = w.GetStats(mem.Counters);
        Assert.Equal(102, s.RowsWritten);
        Assert.Equal(10, s.MedianIntervalMs, 1);
        Assert.Equal(1, s.IntervalJumps);
        Assert.Equal(1.5, s.DurationSec, 3);
        Assert.True(s.Extra!.ContainsKey("physics_updates"));
    }

    [Theory]
    [InlineData("04:14.621", 254.621)]
    [InlineData("00:00.000", 0)]
    [InlineData("125:01.500", 7501.5)]
    [InlineData("1:02:03.250", 3723.25)]
    public void ステージの時間の文字列を秒にする(string s, double sec) => Assert.Equal(sec, AcrLayout.ParseTime(s), 6);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("--:--.---")]
    public void 読めない時間は空(string s) => Assert.True(double.IsNaN(AcrLayout.ParseTime(s)));

    [Fact]
    public void 列の名前は重ならない()
    {
        var names = AcrLayout.Columns.Select(c => c.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(AcrLayout.Columns, c => Assert.True(c.Offset + 4 <= AcrLayout.SizeOf(c.Page) || c.Kind == 't'));
    }

    private static string ReadGz(string path)
    {
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var r = new StreamReader(gz);
        return r.ReadToEnd();
    }
}
