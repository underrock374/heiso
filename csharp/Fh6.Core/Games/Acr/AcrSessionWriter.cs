using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Fh6.Core;

/// <summary>
/// Assetto Corsa Rally の telemetry.csv.gz(読んだ 1 回 = 1 行)と telemetry.raw.gz(更新されたページ)を書く(docs/session-format.md の「Assetto Corsa Rally の記録」)。
/// 名前の欄は、渡される static のページで既に 0 になっている(AcrSharedMemory)。スレッド安全ではない(呼び出し側で 1 つのスレッドから)
/// </summary>
public sealed class AcrSessionWriter : IDisposable
{
    public const string RawMagic = "ACRRAW01";

    private readonly StreamWriter _csv;
    private readonly BinaryWriter? _raw;
    private readonly StringBuilder _sb = new(4096);
    private readonly List<float> _intervalsMs = new(1 << 16);
    private double? _firstRecv, _lastRecv;

    public long RowsWritten { get; private set; }

    public AcrSessionWriter(string folder, bool saveRaw)
    {
        var csvStream = new GZipStream(File.Create(Path.Combine(folder, SessionWriter.CsvName)), CompressionLevel.Fastest);
        _csv = new StreamWriter(csvStream, new UTF8Encoding(false), 1 << 16) { NewLine = "\n" };
        _csv.WriteLine(AcrLayout.CsvHeader());
        if (saveRaw)
        {
            var rawStream = new GZipStream(File.Create(Path.Combine(folder, SessionWriter.RawName)), CompressionLevel.Fastest);
            _raw = new BinaryWriter(rawStream);
            _raw.Write(Encoding.ASCII.GetBytes(RawMagic));
        }
    }

    /// <summary>CSV に 1 行(physics・graphics はそのときの最新のページ)</summary>
    public void WriteRow(double recvTime, ReadOnlySpan<byte> physics, ReadOnlySpan<byte> graphics)
    {
        if (_lastRecv is double prev && recvTime > prev) _intervalsMs.Add((float)((recvTime - prev) * 1000));
        _firstRecv ??= recvTime;
        _lastRecv = recvTime;
        _sb.Clear();
        AcrLayout.AppendCsvRow(_sb, recvTime, physics, graphics);
        _csv.WriteLine(_sb);
        RowsWritten++;
    }

    /// <summary>更新されたページを生のバイト列に書く(saveRaw のときだけ)</summary>
    public void WritePage(double recvTime, AcrPage page, ReadOnlySpan<byte> data)
    {
        if (_raw == null) return;
        _raw.Write(recvTime);
        _raw.Write((byte)page);
        _raw.Write((ushort)data.Length);
        _raw.Write(data);
    }

    /// <summary>session.json の stats。読んだ間隔と、この記録の間の共有メモリの更新の数(counters が null なら書かない)</summary>
    public WriterStats GetStats(AcrCounters? counters)
    {
        double duration = _firstRecv is double a && _lastRecv is double b ? b - a : 0;
        float median = 0, max = 0;
        int jumps = 0;
        if (_intervalsMs.Count > 0)
        {
            var sorted = _intervalsMs.ToArray();
            Array.Sort(sorted);
            median = sorted[sorted.Length / 2];
            max = sorted[^1];
            jumps = sorted.Count(x => x > 100);
        }
        var stats = new WriterStats
        {
            PacketsReceived = RowsWritten,
            RowsWritten = RowsWritten,
            EffectiveHz = duration > 0 ? Math.Round((RowsWritten - 1) / duration, 3) : 0,
            MedianIntervalMs = median,
            IntervalJumps = jumps,
            MaxIntervalMs = max,
            DurationSec = Math.Round(duration, 3),
        };
        if (counters is AcrCounters c)
        {
            stats.Extra = new()
            {
                ["physics_updates"] = JsonSerializer.SerializeToElement(c.PhysicsUpdates),
                ["graphics_updates"] = JsonSerializer.SerializeToElement(c.GraphicsUpdates),
                ["physics_skipped_packets"] = JsonSerializer.SerializeToElement(c.PhysicsSkipped),
                ["torn_reads"] = JsonSerializer.SerializeToElement(c.TornReads),
            };
        }
        return stats;
    }

    public void Dispose()
    {
        _csv.Dispose();
        _raw?.Dispose();
    }
}
