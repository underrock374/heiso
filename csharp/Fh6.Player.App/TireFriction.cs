namespace Fh6.Player;

/// <summary>
/// タイヤごとの摩擦円(作業指示 013): 輪ごとの「使った摩擦」(WheelLoads.TireUse の大きさ)の円と、前輪・後輪の円に対する %。
/// 円は、選んでいる行(レース)の中で、その輪の使った摩擦の上位 2%(車全体の摩擦円と同じ考え。路面の種類が無いので、輪ごとに 1 つ)
/// </summary>
public static class TireFriction
{
    /// <summary>これを超える使った摩擦は、着地・接触のはね上がり。円にも % にも使わない</summary>
    public const double SaneUse = 3;

    public sealed record Result(double?[] Rings, double?[] Front, double?[] Rear);

    /// <summary>円を超え終わってからも、超えた印を残す時間(秒)。一瞬だけ超えたのを目で捉えられるように</summary>
    public const double OverHoldSec = 0.3;

    /// <summary>
    /// 摩擦円の図の小さい円に描く値: 輪ごとの力と荷重を、前後 sec 秒でならす(車全体の点と同じ幅。浮いている行はまたがない)。
    /// 「超えた」= ならした力 > ならした荷重 × その輪の上限。超え終わってから OverHoldSec の間は印を残す
    /// </summary>
    public static TireView View(TireSeries tire, double[] t, double?[] rings, double sec)
    {
        int n = t.Length;
        var wheels = new[] { tire.Fl, tire.Fr, tire.Rl, tire.Rr };
        var smoothed = new TireWheel[4];
        var over = new int?[n];
        for (int k = 0; k < 4; k++)
        {
            var w = wheels[k];
            var has = new bool[n];
            double[] vx = new double[n], vy = new double[n], vl = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (w.X[i] is not { } x || w.Y[i] is not { } y || w.L[i] is not { } l) continue;
                has[i] = true; vx[i] = x; vy[i] = y; vl[i] = l;
            }
            var (sx, sy) = sec > 0 ? FrictionDynamic.Smooth(t, vx, vy, has, sec) : (w.X, w.Y);
            var (sl, _) = sec > 0 ? FrictionDynamic.Smooth(t, vl, vl, has, sec) : (w.L, w.L);
            static double?[] R(double?[] a) => a.Select(v => v is { } d ? Math.Round(d) : (double?)null).ToArray();
            smoothed[k] = new TireWheel(R(sx), R(sy), R(sl));

            double lastOver = double.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                bool now = rings[k] is { } r && r > 0 && sx[i] is { } x && sy[i] is { } y && sl[i] is { } l && Math.Sqrt(x * x + y * y) > r * l;
                if (now) lastOver = t[i];
                if (sx[i] == null) continue;   // 浮いている・走りでない行は印も無し
                over[i] = (over[i] ?? 0) | (t[i] - lastOver <= OverHoldSec ? 1 << k : 0);
            }
        }
        return new TireView(smoothed[0], smoothed[1], smoothed[2], smoothed[3], over);
    }

    /// <summary>タイヤの値が無ければ(FH6)null。speed は km/h、rows は選んでいる行</summary>
    public static Result? Build(TireSeries? tire, IReadOnlyList<double?> speed, IReadOnlyList<int> rows, bool[] excluded)
    {
        if (tire == null) return null;
        int n = speed.Count;
        var wheels = new[] { tire.Fl, tire.Fr, tire.Rl, tire.Rr };
        // 使った摩擦 = 力 ÷ 荷重
        double? Mag(TireWheel w, int i) => w.X[i] is { } x && w.Y[i] is { } y && w.L[i] is { } l && l > 0 ? Math.Sqrt(x * x + y * y) / l : null;

        var rings = new double?[4];
        for (int k = 0; k < 4; k++)
        {
            var list = new List<double>();
            foreach (int i in rows)
            {
                if (excluded[i] || speed[i] is not { } kmh || kmh < FrictionDynamic.MinKmh) continue;
                if (Mag(wheels[k], i) is { } m && m <= SaneUse) list.Add(m);
            }
            rings[k] = list.Count >= FrictionDynamic.RingMinRows ? FrictionDynamic.Percentile(list, FrictionDynamic.RingPercentile) : null;
        }

        // 前輪(後輪)の 2 輪の「使った摩擦 ÷ その輪の円」の平均(%、小数 1 桁)。片方しか無ければその輪だけ
        double?[] Axle(int a, int b)
        {
            var outp = new double?[n];
            for (int i = 0; i < outp.Length; i++)
            {
                double sum = 0;
                int count = 0;
                foreach (int k in new[] { a, b })
                    if (Mag(wheels[k], i) is { } m && m <= SaneUse && rings[k] is { } r && r > 0) { sum += m / r; count++; }
                if (count > 0) outp[i] = Math.Round(sum / count * 100, 1);
            }
            return outp;
        }
        return new Result(rings, Axle(0, 1), Axle(2, 3));
    }
}
