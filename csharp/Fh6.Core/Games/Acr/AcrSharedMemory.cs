using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace Fh6.Core;

/// <summary>共有メモリの更新を見た数(更新・取りこぼし・読み直し)。開き直しをまたいで足し、記録の始めと終わりの差で記録 1 つ分にする</summary>
public readonly record struct AcrCounters(long PhysicsUpdates, long GraphicsUpdates, long PhysicsSkipped, long TornReads)
{
    public static AcrCounters operator +(AcrCounters a, AcrCounters b) =>
        new(a.PhysicsUpdates + b.PhysicsUpdates, a.GraphicsUpdates + b.GraphicsUpdates, a.PhysicsSkipped + b.PhysicsSkipped, a.TornReads + b.TornReads);

    public static AcrCounters operator -(AcrCounters a, AcrCounters b) =>
        new(a.PhysicsUpdates - b.PhysicsUpdates, a.GraphicsUpdates - b.GraphicsUpdates, a.PhysicsSkipped - b.PhysicsSkipped, a.TornReads - b.TornReads);
}

/// <summary>
/// Assetto Corsa Rally の共有メモリ(physics・graphics・static)を読む。名前付きの共有メモリは Windows だけ。
/// Poll を呼ぶたびに、更新されたページだけを写す(書き換えの途中を読んだら読み直す)。スレッド安全ではない(1 つのスレッドから呼ぶ)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AcrSharedMemory : IDisposable
{
    /// <summary>static を読み直す間隔(秒)。コース・車が変わるのは、ステージに出入りするときだけ</summary>
    public const double StaticIntervalSec = 1.0;

    private readonly Page _physics, _graphics, _static;
    private double _lastStaticRead = double.NegativeInfinity;
    private bool _staticSeen;

    /// <summary>最新のページ(Poll で書き換わる)</summary>
    public byte[] Physics { get; } = new byte[AcrLayout.PhysicsSize];
    public byte[] Graphics { get; } = new byte[AcrLayout.GraphicsSize];
    public byte[] Static { get; } = new byte[AcrLayout.StaticSize];

    /// <summary>最新の static の値(Poll で読み直す)</summary>
    public AcrStaticInfo StaticInfo { get; private set; } = new("", "", "", 0);

    public long PhysicsUpdates { get; private set; }
    public long GraphicsUpdates { get; private set; }
    /// <summary>physics の PacketId の飛びの合計(取りこぼし)</summary>
    public long PhysicsSkipped { get; private set; }
    /// <summary>書き換えの途中を読んで読み直した回数</summary>
    public long TornReads { get; private set; }

    /// <summary>この共有メモリを開いてからの数</summary>
    public AcrCounters Counters => new(PhysicsUpdates, GraphicsUpdates, PhysicsSkipped, TornReads);

    public string Prefix { get; }

    private AcrSharedMemory(string prefix, Page physics, Page graphics, Page stat)
    {
        Prefix = prefix;
        _physics = physics; _graphics = graphics; _static = stat;
    }

    /// <summary>共有メモリを開く。ゲームが作っていなければ(起動していなければ)null</summary>
    public static AcrSharedMemory? TryOpen(string prefix = AcrLayout.DefaultPrefix)
    {
        var p = Page.TryOpen(prefix + AcrLayout.NameOf(AcrPage.Physics), AcrLayout.PhysicsSize);
        var g = Page.TryOpen(prefix + AcrLayout.NameOf(AcrPage.Graphics), AcrLayout.GraphicsSize);
        var s = Page.TryOpen(prefix + AcrLayout.NameOf(AcrPage.Static), AcrLayout.StaticSize);
        if (p != null && g != null && s != null) return new AcrSharedMemory(prefix, p, g, s);
        p?.Dispose(); g?.Dispose(); s?.Dispose();
        return null;
    }

    /// <summary>
    /// 更新されたページを写す。onPage には写したページ(physics・graphics は更新ごと、static は中身が変わったとき)を渡す(生のバイト列を書くため)。
    /// static の値が変わったら(ステージに入った・出たなど)true
    /// </summary>
    public bool Poll(double now, Action<AcrPage, byte[]>? onPage = null)
    {
        if (_physics.ReadIfNew(Physics, out int pid, out int skipped, out bool torn))
        {
            PhysicsUpdates++;
            PhysicsSkipped += skipped;
            if (torn) TornReads++;
            onPage?.Invoke(AcrPage.Physics, Physics);
        }
        if (_graphics.ReadIfNew(Graphics, out _, out _, out torn))
        {
            GraphicsUpdates++;
            if (torn) TornReads++;
            onPage?.Invoke(AcrPage.Graphics, Graphics);
        }
        if (now - _lastStaticRead < StaticIntervalSec) return false;
        _lastStaticRead = now;
        return ReadStaticNow(onPage);
    }

    /// <summary>static をすぐに読み直す(記録の始めに)。値が変わったら true</summary>
    public bool ReadStaticNow(Action<AcrPage, byte[]>? onPage = null)
    {
        var before = (byte[])Static.Clone();
        _static.ReadAll(Static);
        AcrLayout.BlankPlayerNames(Static);   // 名前の欄は持たない
        // 生のバイト列には、最初の 1 回と、中身が変わったときだけ渡す
        if (!_staticSeen || !before.AsSpan().SequenceEqual(Static)) onPage?.Invoke(AcrPage.Static, Static);
        _staticSeen = true;
        var info = AcrLayout.ReadStatic(Static);
        bool changed = info != StaticInfo;
        StaticInfo = info;
        return changed;
    }

    public void Dispose()
    {
        _physics.Dispose(); _graphics.Dispose(); _static.Dispose();
    }

    /// <summary>共有メモリの 1 ページ</summary>
    private sealed class Page : IDisposable
    {
        private readonly MemoryMappedFile _mmf;
        private readonly MemoryMappedViewAccessor _view;
        private readonly int _size;
        private int? _lastId;

        private Page(MemoryMappedFile mmf, MemoryMappedViewAccessor view, int size)
        {
            _mmf = mmf; _view = view; _size = size;
        }

        public static Page? TryOpen(string name, int size)
        {
            try
            {
                var mmf = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                return new Page(mmf, view, (int)Math.Min(size, view.Capacity));
            }
            catch (FileNotFoundException) { return null; }
        }

        public void ReadAll(byte[] buf) => _view.ReadArray(0, buf, 0, Math.Min(buf.Length, _size));

        /// <summary>先頭の PacketId が前と違えば写す。写している間にゲームが書き換えたら(前後の PacketId が違えば)写し直す</summary>
        public bool ReadIfNew(byte[] buf, out int id, out int skipped, out bool torn)
        {
            torn = false;
            skipped = 0;
            id = _view.ReadInt32(0);
            if (id == _lastId) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ReadAll(buf);
                int after = _view.ReadInt32(0);
                id = BinaryPrimitives.ReadInt32LittleEndian(buf);
                if (after == id) break;
                torn = true;
            }
            if (_lastId is int last && id > last + 1) skipped = id - last - 1;
            _lastId = id;
            return true;
        }

        public void Dispose()
        {
            _view.Dispose(); _mmf.Dispose();
        }
    }
}
