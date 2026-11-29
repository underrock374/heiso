using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Fh6.Core;
using Microsoft.Extensions.Logging.Abstractions;
using static Fh6.Recorder.AcrAutoRecordPolicy;

namespace Fh6.Recorder.Tests;

/// <summary>記録アプリで Assetto Corsa Rally を記録する(作業指示 011)。決まりの表と、偽の共有メモリでの記録の流れ</summary>
public sealed class AcrAutoRecordPolicyTests
{
    [Theory]
    // entered, enabled, running, runningAuto, nextIsAcr → 動き
    [InlineData(true, true, false, false, true, AutoAction.Start)]    // ステージに入った、記録していない → 始める
    [InlineData(true, true, true, false, true, AutoAction.None)]      // ステージの外でボタンで始めた記録がある → そのまま
    [InlineData(true, true, false, false, false, AutoAction.None)]    // 設定で FH6 に固定 → 始めない
    [InlineData(true, false, false, false, true, AutoAction.None)]    // 自動を切っている
    [InlineData(false, true, true, true, true, AutoAction.Stop)]      // 出た、自動で始めた記録 → 止める
    [InlineData(false, true, true, false, true, AutoAction.None)]     // 出た、ボタンで始めた記録 → 続ける
    [InlineData(false, true, false, false, true, AutoAction.None)]    // 出た、記録していない(ステージの中でボタンで止めた)
    public void ステージの出入りで始める_止める(bool entered, bool enabled, bool running, bool runningAuto, bool nextIsAcr, AutoAction expected) =>
        Assert.Equal(expected, Decide(entered, enabled, running, runningAuto, nextIsAcr));
}

[SupportedOSPlatform("windows")]
public sealed class AcrRecorderTests : IDisposable
{
    private readonly string _prefix = $@"Local\heiso_test_{Guid.NewGuid():N}_";
    private readonly MemoryMappedFile _physics, _graphics, _static;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "heiso-acr-rec-" + Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _tick = new();
    private readonly Task _ticker;
    private volatile int _gear = 3;
    /// <summary>AcrService が最後に渡した行(Sampled)の、ステージの時間とギア。やり直しの判定(CheckRestart)は同じ行で行う</summary>
    private (double RaceTime, int Gear) _lastRow = (double.NaN, -1);
    private readonly object _rowLock = new();

    public AcrRecorderTests()
    {
        _physics = MemoryMappedFile.CreateNew(_prefix + "physics", AcrLayout.PhysicsSize);
        _graphics = MemoryMappedFile.CreateNew(_prefix + "graphics", AcrLayout.GraphicsSize);
        _static = MemoryMappedFile.CreateNew(_prefix + "static", AcrLayout.StaticSize);
        Directory.CreateDirectory(_dir);
        // ゲームの代わりに、physics と graphics の PacketId を進め続ける
        _ticker = Task.Run(async () =>
        {
            using var p = _physics.CreateViewAccessor();
            using var g = _graphics.CreateViewAccessor();
            int id = 1;
            while (!_tick.IsCancellationRequested)
            {
                p.Write(0, id); p.Write(28, 120f); p.Write(4, 0.8f); p.Write(16, _gear);
                g.Write(0, id / 4);
                id++;
                try { await Task.Delay(3, _tick.Token); } catch (OperationCanceledException) { }
            }
        });
    }

    public void Dispose()
    {
        _tick.Cancel();
        _ticker.Wait();
        _physics.Dispose(); _graphics.Dispose(); _static.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>ステージの時間(graphics の CurrentTime)と、physics のギア(0 ならリプレイのように physics が全部 0)</summary>
    private void SetRun(string time, int gear)
    {
        using var g = _graphics.CreateViewAccessor();
        var b = new byte[30];
        Encoding.Unicode.GetBytes(time).CopyTo(b, 0);
        g.WriteArray(12, b, 0, b.Length);
        _gear = gear;
    }

    /// <summary>AcrService が、その値の行を読むまで待つ</summary>
    private Task UntilRow(double raceTime, int gear) => Until(() => { lock (_rowLock) return _lastRow.Equals((raceTime, gear)); });

    /// <summary>
    /// ステージの中で、ステージの時間とギアを変え、AcrService がその行を読むまで待つ(固定の待ちだと、負荷が高いと 1 行も読まれないことがある)。
    /// ギアを先に変えて読まれるのを待ってから時間を変える(時間とギアが別々に読まれ、「時間は 0、ギアはまだ前の値」の行でやり直しと見られないように)
    /// </summary>
    private async Task SetRunSeen(string time, int gear)
    {
        (double RaceTime, int Gear) last;
        lock (_rowLock) last = _lastRow;
        if (last.Gear != gear)
        {
            _gear = gear;
            await UntilRow(last.RaceTime, gear);
        }
        SetRun(time, gear);
        await UntilRow(AcrLayout.ParseTime(time), gear);
    }

    private void SetStage(string track, string car = "Hyundai i20N Rally2")
    {
        using var a = _static.CreateViewAccessor();
        void S(int offset, string s) { var b = new byte[66]; Encoding.Unicode.GetBytes(s).CopyTo(b, 0); a.WriteArray(offset, b, 0, b.Length); }
        S(134, track);
        S(68, track.Length > 0 ? car : "");
        S(200, track.Length > 0 ? "Taro" : "");   // PlayerName(記録に書かない)
    }

    private sealed record Rig(RecorderOptions Opt, AcrService Acr, SessionController Controller, AcrAutoRecorder Auto, CancellationTokenSource Cts);

    private async Task<Rig> StartRig(bool autoRecord = true)
    {
        var opt = new RecorderOptions
        {
            OutputDir = _dir, SaveRawPackets = false, Obs = new ObsOptions { Enabled = false },
            AcrSharedMemoryPrefix = _prefix, AcrAutoRecord = autoRecord,
        };
        var acr = new AcrService(opt, NullLogger<AcrService>.Instance);
        acr.Sampled += (_, physics, graphics) =>
        {
            var row = (AcrLayout.CurrentTimeSec(graphics), System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(physics.AsSpan(16)));
            lock (_rowLock) _lastRow = row;
        };
        var telemetry = new TelemetryService(opt, NullLogger<TelemetryService>.Instance);   // 受信は始めない
        var obs = new ObsClient(opt, NullLogger<ObsClient>.Instance);
        var quality = new ObsQualityService(obs, opt, NullLogger<ObsQualityService>.Instance);
        var controller = new SessionController(opt, telemetry, obs, quality, NullLogger<SessionController>.Instance, acr: acr);
        var auto = new AcrAutoRecorder(opt, new AcrAutoSetting(opt), acr, controller, NullLogger<AcrAutoRecorder>.Instance);
        var cts = new CancellationTokenSource();
        await acr.StartAsync(cts.Token);
        await Until(() => acr.Available);
        return new Rig(opt, acr, controller, auto, cts);
    }

    private static async Task Until(Func<bool> ok, double sec = 10)
    {
        var end = DateTime.UtcNow.AddSeconds(sec);
        while (!ok())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException();
            await Task.Delay(20);
        }
    }

    private static async Task Stop(Rig r)
    {
        r.Cts.Cancel();
        await r.Acr.StopAsync(CancellationToken.None);
    }

    private string OnlyFolder() => Directory.GetDirectories(_dir).Single();

    [Fact]
    public async Task ステージに入ると自動で記録を始め_出ると止める()
    {
        var r = await StartRig();
        Assert.Equal(AcrLayout.GameId, r.Controller.NextGame());
        Assert.False(r.Controller.Current.Running);

        SetStage("Wales Afon Bidno");
        await Until(() => r.Controller.Current.Running);
        Assert.True(r.Controller.Current.Auto);
        Assert.Equal(AcrLayout.GameId, r.Controller.Current.Game);
        var st = r.Controller.GetStatus();
        Assert.Equal("stage", st.Acr!.State);
        Assert.Equal("Wales Afon Bidno", st.Acr.Track);
        Assert.True(st.Session!.Auto);
        await Task.Delay(400);

        SetStage("");
        await Until(() => !r.Controller.IsActive);
        await Stop(r);

        var folder = OnlyFolder();
        Assert.EndsWith("#ACR", Path.GetFileName(folder));
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, SessionMeta.FileName)))!;
        Assert.Equal("acr", (string?)json["game"]);
        Assert.True((bool)json["complete"]!);
        // ステージを出ると記録を止める前に共有メモリを閉じるが、更新の数は stats に残る(2026-11-28 の実機の記録で抜けていた)
        var stats = json["stats"]!;
        Assert.True((long)stats["physics_updates"]! > 50, stats.ToJsonString());
        Assert.True((long)stats["graphics_updates"]! > 10, stats.ToJsonString());
        Assert.NotNull(stats["physics_skipped_packets"]);
        Assert.NotNull(stats["torn_reads"]);
        var types = json["events"]!.AsArray().Select(e => (string)e!["type"]!).ToList();
        Assert.Equal(1, types.Count(x => x == AcrStageEvents.Entered));
        Assert.Contains(AcrStageEvents.Left, types);
        var entered = json["events"]!.AsArray().First(e => (string)e!["type"]! == AcrStageEvents.Entered)!;
        Assert.Equal("Wales Afon Bidno", (string?)entered["data"]!["track"]);
        // 10ms ごと: 0.4 秒で 20 行以上(テストの PC の負荷で揺れるので緩く)
        var t = TelemetryTable.Load(Path.Combine(folder, SessionWriter.CsvName));
        Assert.True(t.RowCount >= 20, $"行 {t.RowCount}");
        Assert.Equal(120, t["speed_kmh"][t.RowCount / 2]);
        Assert.DoesNotContain("Taro", File.ReadAllText(Path.Combine(folder, SessionMeta.FileName)));
        Assert.False(File.Exists(Path.Combine(folder, SessionWriter.RawName)));   // 生のバイト列は既定で書かない
    }

    [Fact]
    public async Task ステージの中でボタンで止めたら_その走りの間は始め直さず_やり直したら自動で始める()
    {
        var r = await StartRig();
        SetRun("00:00.000", 3);
        SetStage("Alsace Descente");
        await Until(() => r.Controller.Current.Running);
        await SetRunSeen("01:23.456", 3);
        Assert.True((await r.Controller.StopAsync()).Ok);
        await Task.Delay(1500);   // 止めたあと、同じ走りの間は始め直さない
        Assert.False(r.Controller.IsActive);

        // リプレイ(physics が全部 0)でステージの時間が 0 に戻っても始めない
        await SetRunSeen("00:00.000", 0);
        await Task.Delay(500);   // 始めるなら、別のスレッドで始めるので少し待つ
        Assert.False(r.Controller.IsActive);
        await SetRunSeen("00:10.000", 0);

        // ステージのやり直し(時間が 0 に戻り、physics に値がある): 次の走りなので自動で始める
        await SetRunSeen("00:05.000", 3);
        SetRun("00:00.000", 3);
        await Until(() => r.Controller.Current.Running);
        Assert.True(r.Controller.Current.Auto);
        Assert.True((await r.Controller.StopAsync()).Ok);
        await Stop(r);
    }

    [Fact]
    public async Task 画面のスイッチで自動を切ると始めず_ボタンで止めてもスイッチは変わらない()
    {
        var r = await StartRig();
        var setting = new AcrAutoSetting(r.Opt);
        Assert.True(setting.Enabled);
        setting.Set(false);
        Assert.False(r.Controller.GetStatus().AcrAutoRecord);
        SetStage("Wales Cwmbiga");
        await Until(() => r.Acr.Stage.InStage);
        await Task.Delay(500);   // 始めるなら、別のスレッドで始めるので少し待つ
        Assert.False(r.Controller.IsActive);
        setting.Set(true);
        SetStage("");
        await Until(() => !r.Acr.Stage.InStage);
        SetStage("Wales Cwmbiga");
        await Until(() => r.Controller.Current.Running);
        Assert.True((await r.Controller.StopAsync()).Ok);
        Assert.True(setting.Enabled);   // ボタンで止めてもスイッチはオンのまま
        await Stop(r);
    }

    [Fact]
    public async Task ステージの外では共有メモリを開いたままにせず_ゲームが止まったと何度も言わない()
    {
        var r = await StartRig();
        await Task.Delay(3500);
        Assert.True(r.Acr.Available);   // ステージの外(メニュー)で physics が止まっていても、動いているまま
        Assert.Equal("menu", r.Controller.GetStatus().Acr!.State);
        await Stop(r);
    }

    [Fact]
    public async Task ステージの外でボタンで始めた記録は_ステージを出ても止めない()
    {
        var r = await StartRig();
        Assert.True((await r.Controller.StartAsync(video: false, label: "練習")).Ok);
        Assert.False(r.Controller.Current.Auto);
        SetStage("Livigno Circuit");
        await Until(() => r.Acr.Stage.InStage);
        SetStage("");
        await Until(() => !r.Acr.Stage.InStage);
        await Task.Delay(500);   // 止めるなら、別のスレッドで止めるので少し待つ
        Assert.True(r.Controller.Current.Running);   // 自動では止めない
        Assert.True((await r.Controller.StopAsync()).Ok);
        await Stop(r);

        var folder = OnlyFolder();
        Assert.EndsWith("#ACR_練習", Path.GetFileName(folder));   // 1 つの記録のまま
        var types = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, SessionMeta.FileName)))!["events"]!.AsArray()
            .Select(e => (string)e!["type"]!).ToList();
        Assert.Contains(AcrStageEvents.Entered, types);
        Assert.Contains(AcrStageEvents.Left, types);
    }

    [Fact]
    public async Task 自動を切っていれば始めない()
    {
        var r = await StartRig(autoRecord: false);
        SetStage("Wales Cwmbiga");
        await Until(() => r.Acr.Stage.InStage);
        await Task.Delay(500);   // 始めるなら、別のスレッドで始めるので少し待つ
        Assert.False(r.Controller.IsActive);
        Assert.False(r.Controller.GetStatus().AcrAutoRecord);
        await Stop(r);
    }

    [Fact]
    public async Task 生のバイト列を選べば_ページを名前の欄を消して書く()
    {
        var r = await StartRig(autoRecord: false);
        r.Opt.SaveAcrRawPages = true;
        SetStage("Wales Cwmbiga");
        await Until(() => r.Acr.Stage.InStage);
        Assert.True((await r.Controller.StartAsync(video: false, label: null)).Ok);
        await Task.Delay(300);
        Assert.True((await r.Controller.StopAsync()).Ok);
        await Stop(r);

        var raw = Path.Combine(OnlyFolder(), SessionWriter.RawName);
        Assert.True(File.Exists(raw));
        using var gz = new System.IO.Compression.GZipStream(File.OpenRead(raw), System.IO.Compression.CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        var bytes = ms.ToArray();
        Assert.Equal(AcrSessionWriter.RawMagic, Encoding.ASCII.GetString(bytes, 0, 8));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes("Taro")));
    }
}
