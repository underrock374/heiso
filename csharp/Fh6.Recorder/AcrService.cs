using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Fh6.Core;

namespace Fh6.Recorder;

/// <summary>
/// Assetto Corsa Rally の共有メモリを読む取得元(作業指示 011)。記録中かどうかに関係なく、ゲームが動いていれば読む。
/// ゲームを見つけたら、ステージにいる間は約 1ms ごとにページの更新を見て(生のバイト列は更新ごと)、約 10ms ごとに 1 行を渡す(Sampled)。
/// ステージの外では、1 秒ごとに共有メモリを開いて static だけを見て、すぐ閉じる(開いたままだと、ゲームを閉じても共有メモリが残り、気づけないため)。
/// 開けなければ、ゲームが止まった(閉じた)とみなす
/// </summary>
public sealed class AcrService : BackgroundService
{
    /// <summary>CSV の行の間隔(秒)。1 秒に 100 回(docs/session-format.md)</summary>
    public const double RowIntervalSec = 0.01;
    /// <summary>ステージの中で physics がこの秒数更新されなければ、いったん閉じて開き直す(ゲームが落ちたか確かめる)</summary>
    public const double StaleSec = 30;

    private readonly RecorderOptions _opt;
    private readonly ILogger<AcrService> _log;
    private readonly object _lock = new();

    private AcrSharedMemory? _memory;
    /// <summary>閉じた共有メモリで見た数の合計(開き直しをまたいで数えるため)</summary>
    private AcrCounters _closedCounters;
    /// <summary>ゲームが動いているか(共有メモリを開けたか)。ステージの外で閉じている間も true のまま</summary>
    private bool _available;
    private double _lastRaceTime = double.NaN;
    private AcrStaticInfo _stage = new("", "", "", 0);
    private double _nextRow;
    private double _hzWindowStart;
    private long _hzRows, _hzPhysics;
    private double _rowHz, _physicsHz;
    private float _speedKmh, _gas, _brake;
    private bool _graphicsFrozen;
    private int _lastGraphicsId = int.MinValue;
    private double _lastGraphicsChange;

    /// <summary>10ms ごとの 1 行(physics・graphics は最新のページ)。読み手のスレッドから呼ぶ</summary>
    public event Action<double, byte[], byte[]>? Sampled;
    /// <summary>更新されたページ(生のバイト列を書くため)。読み手のスレッドから呼ぶ</summary>
    public event Action<double, AcrPage, byte[]>? PageCopied;
    /// <summary>ステージに入った・出た(before → after)。読み手のスレッドから呼ぶ</summary>
    public event Action<double, AcrStaticInfo, AcrStaticInfo>? StageChanged;
    /// <summary>
    /// ステージの中で、走りが頭から始め直された(ステージのやり直し。ステージの時間が 0 に戻り、車が動ける状態)。
    /// リプレイ(physics が全部 0)では呼ばない。読み手のスレッドから呼ぶ
    /// </summary>
    public event Action<double, AcrStaticInfo>? RunRestarted;

    public AcrService(RecorderOptions opt, ILogger<AcrService> log)
    {
        _opt = opt;
        _log = log;
    }

    /// <summary>共有メモリを読めていて、ゲームが動いているか</summary>
    public bool Available { get { lock (_lock) return _available; } }

    /// <summary>今のステージ(ステージの外なら Track が空)</summary>
    public AcrStaticInfo Stage { get { lock (_lock) return _stage; } }

    /// <summary>
    /// 起動してから共有メモリの更新を見た数(開き直しをまたいで足したもの)。記録の stats は、記録の始めと終わりの差。
    /// ステージを出ると、記録を止める前に共有メモリを閉じるので、閉じたものの数も残しておく(2026-11-28 の実機の記録で、stats に入っていなかった)
    /// </summary>
    public AcrCounters Counters
    {
        get
        {
            lock (_lock)
                return _memory != null && OperatingSystem.IsWindows() ? _closedCounters + _memory.Counters : _closedCounters;
        }
    }

    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.Factory.StartNew(() => Run(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Run(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;            // 名前付きの共有メモリは Windows だけ
        if (_opt.Game == RecorderOptions.GameFh6) return;   // FH6 に固定しているなら読まない
        var clock = Stopwatch.StartNew();
        double baseEpoch = Clock.Now();
        double Now() => baseEpoch + clock.Elapsed.TotalSeconds;
        timeBeginPeriod(1);   // Sleep(1) を 1ms に(既定は約 15.6ms で、10ms ごとの行に足りない)
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var mem = AcrSharedMemory.TryOpen(_opt.AcrSharedMemoryPrefix);
                if (mem == null)
                {
                    // 開けない = ゲームが動いていない(閉じた)
                    if (Available)
                    {
                        var before = Stage;
                        lock (_lock) { _available = false; _stage = new("", "", "", 0); _rowHz = _physicsHz = 0; }
                        if (before.InStage) StageChanged?.Invoke(Now(), before, Stage);
                        _log.LogInformation("ACR が止まりました(共有メモリがありません)");
                    }
                    ct.WaitHandle.WaitOne(2000);
                    continue;
                }
                if (!Available) _log.LogInformation("ACR を見つけました({Prefix})", _opt.AcrSharedMemoryPrefix);
                lock (_lock) { _available = true; _memory = mem; }
                bool inStage = false;
                try { inStage = Loop(mem, Now, ct); }
                catch (Exception ex) { _log.LogWarning(ex, "ACR の共有メモリを読めませんでした"); }
                finally
                {
                    lock (_lock)
                    {
                        _closedCounters += mem.Counters;
                        _memory = null;
                    }
                    mem.Dispose();
                }
                // ステージの外: 閉じて 1 秒待ってから開き直す(ゲームを閉じたら、次は開けない)
                if (!inStage) ct.WaitHandle.WaitOne(1000);
            }
        }
        finally { timeEndPeriod(1); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool Loop(AcrSharedMemory mem, Func<double> now, CancellationToken ct)
    {
        mem.ReadStaticNow();
        SetStage(now(), mem.StaticInfo);
        if (!Stage.InStage) return false;   // ステージの外: すぐ閉じる
        double lastPhysics = now();
        _hzWindowStart = now();
        _lastRaceTime = double.NaN;
        while (!ct.IsCancellationRequested)
        {
            double t = now();
            long physicsBefore = mem.PhysicsUpdates;
            bool staticChanged = mem.Poll(t, (page, bytes) => PageCopied?.Invoke(t, page, bytes));
            if (mem.PhysicsUpdates != physicsBefore) { lastPhysics = t; _hzPhysics += mem.PhysicsUpdates - physicsBefore; }
            if (staticChanged) SetStage(t, mem.StaticInfo);
            if (!Stage.InStage) return false;              // ステージを出た
            if (t - lastPhysics > StaleSec) return true;   // ステージの中で長く止まった: 開き直して、ゲームが動いているか確かめる

            if (t >= _nextRow)
            {
                _nextRow = Math.Max(_nextRow + RowIntervalSec, t - RowIntervalSec);   // 遅れても、追いつくために続けて書かない
                _hzRows++;
                UpdateLive(t, mem);
                Sampled?.Invoke(t, mem.Physics, mem.Graphics);
                CheckRestart(t, mem);
            }
            if (t - _hzWindowStart >= 1)
            {
                lock (_lock)
                {
                    _rowHz = _hzRows / (t - _hzWindowStart);
                    _physicsHz = _hzPhysics / (t - _hzWindowStart);
                }
                _hzRows = _hzPhysics = 0;
                _hzWindowStart = t;
            }
            Thread.Sleep(1);
        }
        return true;
    }

    /// <summary>
    /// ステージのやり直しを見つける: ステージの時間が 1 秒より先から 0 に戻り、physics に値がある(ギアか回転数が 0 でない)。
    /// リプレイの間はステージの時間が 0 に戻ることがあるが、physics が全部 0 なので外れる(docs/telemetry-field-notes.md のセクション 12)
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void CheckRestart(double t, AcrSharedMemory mem)
    {
        double rt = AcrLayout.CurrentTimeSec(mem.Graphics);
        bool live = BinaryPrimitives.ReadInt32LittleEndian(mem.Physics.AsSpan(16)) != 0 || BinaryPrimitives.ReadInt32LittleEndian(mem.Physics.AsSpan(20)) != 0;
        if (live && rt == 0 && _lastRaceTime > 1) RunRestarted?.Invoke(t, Stage);
        if (double.IsFinite(rt) && (live || rt > 0)) _lastRaceTime = rt;
    }

    private void SetStage(double t, AcrStaticInfo info)
    {
        AcrStaticInfo before;
        lock (_lock) { before = _stage; _stage = info; }
        if (before != info && (before.InStage || info.InStage))
        {
            _log.LogInformation("ACR: {What} {Track} / {Car}", info.InStage ? "ステージに入りました" : "ステージを出ました",
                info.InStage ? info.Track : before.Track, info.InStage ? info.CarModel : before.CarModel);
            StageChanged?.Invoke(t, before, info);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void UpdateLive(double t, AcrSharedMemory mem)
    {
        int gid = BinaryPrimitives.ReadInt32LittleEndian(mem.Graphics);
        if (gid != _lastGraphicsId) { _lastGraphicsId = gid; _lastGraphicsChange = t; }
        lock (_lock)
        {
            _speedKmh = BinaryPrimitives.ReadSingleLittleEndian(mem.Physics.AsSpan(28));
            _gas = BinaryPrimitives.ReadSingleLittleEndian(mem.Physics.AsSpan(4));
            _brake = BinaryPrimitives.ReadSingleLittleEndian(mem.Physics.AsSpan(8));
            _graphicsFrozen = t - _lastGraphicsChange > 0.5;
        }
    }

    /// <summary>画面に出す今の状態</summary>
    public AcrLiveStatus Snapshot()
    {
        lock (_lock)
        {
            if (!_available) return new AcrLiveStatus(Available: false, State: "none", Hz: 0, PhysicsHz: 0, Track: null, Car: null, SpeedKmh: null);
            string state = !_stage.InStage ? "menu" : _graphicsFrozen ? "paused" : "stage";
            return new AcrLiveStatus(
                Available: true, State: state, Hz: Math.Round(_rowHz, 1), PhysicsHz: Math.Round(_physicsHz, 1),
                Track: _stage.InStage ? _stage.Track : null, Car: _stage.InStage ? _stage.CarModel : null,
                SpeedKmh: state == "stage" ? Math.Round(_speedKmh, 0) : null);
        }
    }

    /// <summary>今のペダル(0〜1)。ステージの外・一時停止なら null</summary>
    public (double Brake, double Gas)? Pedals()
    {
        lock (_lock) return _available && _stage.InStage && !_graphicsFrozen ? (_brake, _gas) : null;
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
}
