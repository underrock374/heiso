using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Fh6.Core;

namespace Fh6.Core.Tests;

/// <summary>ACR の記録を配布パッケージに書き出す(作業指示 015)。合成の ACR の記録と、テスト用の MP4</summary>
public sealed class AcrPackageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("heiso-acr-package-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private const double Zero = AcrRunTests.T0 - 2;   // 動画の 0 秒の recv_time(記録の 2 秒前)

    /// <summary>
    /// 偽の ACR の記録: 待ち 1 秒、走り 10 秒(ゴール)、ゴールのあと 3 秒。動画は 20 秒。
    /// ステージに入った出来事にコース名と車名がある
    /// </summary>
    private string MakeSession()
    {
        var folder = Path.Combine(_root, "20261129_120000#ACR");
        Directory.CreateDirectory(folder);
        TestMp4.Write(Path.Combine(folder, "rec.mp4"), 20);
        var csv = new AcrRunTests.Rec()
            .Add(1, 0, clock: false)
            .Add(10, 100)
            .Add(3, 60, clock: false)
            .Csv();
        using (var gz = new GZipStream(File.Create(Path.Combine(folder, "telemetry.csv.gz")), CompressionLevel.Fastest))
            gz.Write(Encoding.UTF8.GetBytes(csv));

        var meta = new SessionMeta
        {
            Game = AcrRun.GameId,
            Complete = true,
            Files = new SessionFiles { Video = "rec.mp4" },
            Video = new VideoInfo
            {
                StartedEventRecvTime = Zero, VideoZeroRecvTime = Zero, VideoZeroMethod = "started_event", FileFps = 30, FileDurationSec = 20,
            },
            Events =
            {
                new SessionEvent
                {
                    RecvTime = AcrRunTests.T0, Type = AcrStageEvents.Entered,
                    Data = new JsonObject { ["track"] = "テストのステージ", ["track_configuration"] = "", ["car_model"] = "テストの車", ["track_spline_length"] = 1000 },
                },
            },
            Stats = new WriterStats(),
        };
        meta.Save(folder);
        return folder;
    }

    private static RaceSegment Race(string folder)
    {
        var run = GameRuns.Load(Path.Combine(folder, "telemetry.csv.gz"), AcrRun.GameId, out _)!;
        return Assert.Single(run.DetectRaces());
    }

    [Fact]
    public void ACRの記録を書き出すと_gameはacrで_車の番号は無く_完走の時間と周の数が入る()
    {
        var folder = MakeSession();
        var race = Race(folder);
        var dest = Path.Combine(_root, "out.heiso.zip");

        var r = PackageWriter.Write(folder, race.StartRecvTime, dest);

        var info = r.Info;
        Assert.Equal(AcrRun.GameId, info.Game);
        Assert.Equal("テストのステージ", info.Course.Name);
        Assert.Equal("テストの車", info.Car.Name);
        Assert.Null(info.Car.Ordinal);
        Assert.Null(info.Car.Pi);
        Assert.True(info.Race.Finished);
        Assert.Equal(1, info.Race.Laps);
        Assert.Equal(10, info.Race.RaceTimeSec!.Value, 1);
        Assert.Equal((PackageWriter.CaptureLive, (bool?)null, "started_event"), (info.Capture, info.TelemetryRetimed, info.Video.SyncMethod));

        // 展開すると ACR の読み手で読め、同じレースが同じ時刻で見つかる。テレメトリーの見出しは元のまま
        var dir = PackageReader.Extract(dest, Path.Combine(_root, "cache"));
        var loaded = PackageInfo.TryLoad(dir)!;
        Assert.Equal(AcrRun.GameId, loaded.Game);
        var csv = Path.Combine(dir, PackageWriter.TelemetryName);
        using (var reader = new StreamReader(new GZipStream(File.OpenRead(csv), CompressionMode.Decompress)))
            Assert.Equal(AcrLayout.CsvHeader(), reader.ReadLine());
        var run = GameRuns.Load(csv, loaded.Game, out _)!;
        var again = Assert.Single(run.DetectRaces());
        Assert.Equal(race.StartRecvTime, again.StartRecvTime, 6);
        Assert.Equal(info.Race.StartRecvTime, again.StartRecvTime, 6);
    }

    [Fact]
    public void ACRのリプレイは映像がリプレイでも_テレメトリーは振り直さない()
    {
        var folder = MakeSession();
        var race = Race(folder);
        var dest = Path.Combine(_root, "replay.heiso.zip");
        // ACR のリプレイ: kind replay、content live、ずれ 1 つ(スタート ↔ 動画の 4 秒)
        var alt = new VideoAlt
        {
            Kind = VideoAlt.KindReplay, Content = VideoAlt.ContentLive, Path = Path.Combine(folder, "rec.mp4"), RaceStartRecvTime = race.StartRecvTime,
            File = new VideoAltFile { Fps = 30, DurationSec = 20 },
        };
        alt.Sync.Points.Add(new ManualSyncPoint { RecvTime = race.StartRecvTime, VideoSec = 4.0 });
        var source = PackageSource.FromAlt(alt, alt.Path!);
        Assert.True(source.ReplayVideo);
        Assert.False(source.IsReplay);

        var r = PackageWriter.Write(folder, race.StartRecvTime, dest, source: source);

        Assert.Equal((PackageWriter.CaptureReplay, (bool?)null, "manual"), (r.Info.Capture, r.Info.TelemetryRetimed, r.Info.Video.SyncMethod));
        Assert.Equal(race.StartRecvTime, r.Info.Race.StartRecvTime, 6);   // 元の時刻のまま
    }
}
