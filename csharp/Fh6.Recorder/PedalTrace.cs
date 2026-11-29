using Fh6.Core;

namespace Fh6.Recorder;

/// <summary>
/// ブレーキとアクセルの踏み込みの直近の数秒(画面の「ペダル」。docs/spec.md の「ペダルの表示」)。
/// 記録中かどうか、レース中かどうかに関係なく、受信したパケットを全部ためる。記録には使わない
/// </summary>
public sealed class PedalTrace
{
    /// <summary>グラフに出す長さ(秒)</summary>
    public const double WindowSec = 8;

    /// <summary>これより長く受信が無ければ、今の値を出さない(秒)</summary>
    public const double StaleSec = 1;

    /// <summary>ためておく行の数。240 Hz で 8 秒を超える分</summary>
    private const int Capacity = 2048;

    private readonly object _lock = new();
    private readonly Sample[] _ring = new Sample[Capacity];
    /// <summary>最後に足した行の番号(1 から。まだ無ければ 0)</summary>
    private long _last;

    private readonly record struct Sample(double Time, double? Brake, double? Accel);

    public PedalTrace(TelemetryService telemetry, AcrService? acr = null)
    {
        telemetry.PacketReceived += (recv, _, values) =>
        {
            if (values != null) Add(recv, values);
        };
        // ACR はステージの中で 10ms ごと。一時停止・結果の画面は値の無い行(線の切れ目)
        if (acr != null)
            acr.Sampled += (recv, _, _) =>
            {
                var p = acr.Pedals();
                AddRatio(recv, p?.Brake, p?.Gas);
            };
    }

    /// <summary>テスト用: 受信とつながない</summary>
    public PedalTrace() { }

    /// <summary>受信したパケット 1 つを足す。メニュー・ポーズ・ロード(is_race_on == 0。全フィールドが 0)の行は、値の無い行(線の切れ目)にする</summary>
    public void Add(double recv, double[] values)
    {
        bool on = values[Fh6Packet.IsRaceOn] != 0;
        var s = new Sample(recv, on ? Percent(values[Fh6Packet.Brake]) : null, on ? Percent(values[Fh6Packet.Accel]) : null);
        lock (_lock)
        {
            _last++;
            _ring[_last % Capacity] = s;
        }
    }

    /// <summary>踏み込みが 0〜1 のゲーム(ACR)の 1 行を足す。値が null なら線の切れ目</summary>
    public void AddRatio(double recv, double? brake, double? accel)
    {
        static double? P(double? v) => v is double x ? Math.Round(Math.Clamp(x, 0, 1) * 100, 1) : null;
        var s = new Sample(recv, P(brake), P(accel));
        lock (_lock)
        {
            _last++;
            _ring[_last % Capacity] = s;
        }
    }

    /// <summary>
    /// since より後の行と、今の値を返す。since が 0・古すぎる・先にある(アプリを起動し直した)なら、
    /// グラフの長さの分を全部返す。now は epoch 秒(Clock.Now)
    /// </summary>
    public PedalTraceStatus Read(long since, double now)
    {
        lock (_lock)
        {
            long first = Math.Max(1, _last - Capacity + 1);
            if (since > _last) since = 0;
            long from = Math.Max(first, since + 1);

            var samples = new List<PedalSample>();
            for (long n = from; n <= _last; n++)
            {
                var s = _ring[n % Capacity];
                if (s.Time < now - WindowSec) continue;
                samples.Add(new PedalSample(n, s.Time, s.Brake, s.Accel));
            }

            double? brakeNow = null, accelNow = null;
            if (_last > 0)
            {
                var latest = _ring[_last % Capacity];
                if (now - latest.Time <= StaleSec)
                {
                    brakeNow = latest.Brake;
                    accelNow = latest.Accel;
                }
            }
            return new PedalTraceStatus(_last, now, WindowSec, brakeNow, accelNow, samples);
        }
    }

    /// <summary>ペダルの値(0〜255)を %(0〜100、小数 1 桁)に</summary>
    private static double Percent(double raw) => Math.Round(Math.Clamp(raw, 0, 255) * 100 / 255, 1);
}
