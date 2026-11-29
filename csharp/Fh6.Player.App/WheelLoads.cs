using Fh6.Core;

namespace Fh6.Player;

/// <summary>
/// 輪ごとの荷重とタイヤの力から作る値(作業指示 013。RunCapabilities.WheelLoad・TireForce のとき。今は ACR)。
/// 荷重は「静止時の 1 輪の荷重の 2 倍 = 1」の 0〜1 に直し、サスペンションの縮み(0〜1)と同じ所に入れる。
/// そうすると、今の荷重移動の図・4 輪の棒・基準の作り方(FrictionDynamic・FrictionStatic)が、そのまま荷重で動く
/// (0.5 = 静止時、1 = 2 倍の荷重、0 = 浮いている。荷重が乗るほど棒が短くなるのも、縮みと同じ)
/// </summary>
public static class WheelLoads
{
    /// <summary>静止時の荷重を求めるのに使う行: この速度(km/h)以上で、4 輪とも接地している</summary>
    public const double StaticMinKmh = 30;
    /// <summary>接地しているとみなす荷重(N)。これ未満の輪はタイヤの力を出さない(浮いている)</summary>
    public const double GroundedN = 500;
    /// <summary>静止時の荷重を求めるのに要る行数</summary>
    public const int MinRows = 100;

    /// <summary>
    /// 静止時(平均)の 1 輪の荷重(N): 走りの行のうち、速度が StaticMinKmh 以上で 4 輪とも接地している行の、4 輪の合計の中央値 ÷ 4。
    /// 荷重は前後・左右に移るだけで合計はほぼ車の重さなので、中央値で静止時に近い値になる。行が足りなければ null
    /// </summary>
    public static double? StaticWheelN(TelemetryTable t)
    {
        var on = t[RunColumns.Driving];
        var speed = t[RunColumns.Speed];
        var load = RunColumns.Wheels.Select(w => t[RunColumns.WheelLoad(w)]).ToArray();
        var totals = new List<double>();
        for (int i = 0; i < t.RowCount; i++)
        {
            if (on[i] != 1 || !(speed[i] * 3.6 >= StaticMinKmh)) continue;
            if (load.Any(l => !(l[i] >= GroundedN))) continue;
            totals.Add(load.Sum(l => l[i]));
        }
        if (totals.Count < MinRows) return null;
        totals.Sort();
        return totals[totals.Count / 2] / 4;
    }

    /// <summary>荷重(N)→ 0〜1(静止時の 2 倍 = 1)</summary>
    public static double Normalized(double loadN, double staticWheelN) => Math.Clamp(loadN / (2 * staticWheelN), 0, 1);

    /// <summary>
    /// タイヤの力の向きと大きさ(N): 横 = −fy(+ = 右)、縦 = fx(+ = 加速)。
    /// 2026-11-28 の実機の記録で、fx は前後 G と同じ向き(相関 0.87〜0.89)、fy は横 G と逆向き(−0.80〜−0.86)。浮いている輪は NaN
    /// </summary>
    public static (double X, double Y) TireForce(double fx, double fy, double loadN) =>
        loadN >= GroundedN && double.IsFinite(fx) && double.IsFinite(fy) ? (-fy, fx) : (double.NaN, double.NaN);
}
