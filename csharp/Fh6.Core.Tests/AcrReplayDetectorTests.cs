using Fh6.Core;

namespace Fh6.Core.Tests;

/// <summary>ACR のリプレイを探す処理(作業指示 014)。値は実記録 20261128_184100#ACR と 220353#ACR から</summary>
public class AcrReplayDetectorTests
{
    private static byte[] Cell(double icon, double text, byte background = 40)
    {
        var c = new byte[AcrReplayDetector.CellW * AcrReplayDetector.CellH];
        Array.Fill(c, background);
        int w = AcrReplayDetector.CellW, h = AcrReplayDetector.CellH;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < AcrReplayDetector.IconW; x++) if ((x + y * AcrReplayDetector.IconW) < icon * AcrReplayDetector.IconW * h) c[y * w + x] = 250;
            int tw = w - AcrReplayDetector.TextX;
            for (int x = AcrReplayDetector.TextX; x < w; x++) if ((x - AcrReplayDetector.TextX + y * tw) < text * tw * h) c[y * w + x] = 250;
        }
        return c;
    }

    [Fact]
    public void アイコンと文字の白の割合でLoadingを見分け_雪の路面や黒い画面は外す()
    {
        Assert.True(AcrReplayDetector.IsLoading(Cell(0.19, 0.12)));   // 実記録の Loading
        Assert.False(AcrReplayDetector.IsLoading(Cell(0, 0)));         // 走っている画面
        Assert.False(AcrReplayDetector.IsLoading(Cell(0.19, 0)));      // アイコンだけ
        Assert.False(AcrReplayDetector.IsLoading(Cell(1, 1, 250)));    // 雪で全体が白い
        Assert.True(AcrReplayDetector.IsLoading(Cell(0.19, 0.12, 120)));   // 雪のステージの Loading(背景は暗くなる。180437)
        Assert.False(AcrReplayDetector.IsLoading(Cell(0.19, 0.12, 190)));  // 雪の路面: 白の割合は Loading と同じでも、ほかが中間の明るさ(180437)
        Assert.False(AcrReplayDetector.IsLoading(Cell(0.59, 0.04, 130)));  // 雪の路面の影(180437 の 1887.5 秒)
    }

    [Fact]
    public void Loadingのコマは短い切れ目をつないで区間にする()
    {
        double step = 0.25;
        var frames = new List<(double, bool)>();
        for (int i = 0; i < 24; i++)
        {
            double t = i * step;
            frames.Add((t, t is >= 1.0 and < 1.5 || t is >= 1.75 and < 2.0 || t is >= 5.0 and < 5.25));
        }
        var l = AcrReplayDetector.MergeHits(frames, step);
        Assert.Equal(2, l.Count);
        Assert.Equal((1.0, 2.0), l[0]);    // 0.25 秒の切れ目はつなぐ
        Assert.Equal((5.0, 5.25), l[1]);
    }

    // 184100: ステージに入る / 結果の画面へ / リプレイへ / リプレイの終わり / BACK / ステージを出る
    private static readonly (double, double)[] Loadings184100 =
        [(0, 3), (308.75, 312.75), (317.25, 318.25), (608.5, 611), (613, 614.75), (619.25, 620.25)];

    [Fact]
    public void Loadingの間でリプレイが走りをまるごと含む最初の候補を選ぶ()
    {
        // 結果の画面(4.5 秒)と 2 回目のリプレイ(2 秒)は短いので外れる
        var c = AcrReplayDetector.PickCandidate(Loadings184100, startVideoSec: 39.96, finishVideoSec: 290.24, sceneEndVideoSec: 303.36);
        Assert.NotNull(c);
        Assert.Equal(318.25, c.Value.Zero);
        Assert.Equal(608.5, c.Value.End);
        Assert.Equal(305.14, c.Value.Offset, 2);

        // 220353(Livigno): 最後はサービスパークのメニュー。終わりを画面が止まった時刻に合わせると、頭が走りのスタートより後になる
        var livigno = new[] { (0.0, 4.0), (494.0, 499.0), (519.5, 520.25) };
        Assert.Null(AcrReplayDetector.PickCandidate(livigno, startVideoSec: 432.11, finishVideoSec: 488.90, sceneEndVideoSec: 494.09));
        // 180437(雪): リプレイの途中で 1/4 秒だけ拾った Loading は区切りにしない
        var snow = new[] { (1049.25, 1053.5), (1057.5, 1058.5), (1887.5, 1887.75), (2088.5, 2090.25), (2091.0, 2092.75) };
        var s = AcrReplayDetector.PickCandidate(snow, startVideoSec: 41.35, finishVideoSec: 1027.67, sceneEndVideoSec: 1043.73);
        Assert.NotNull(s);
        Assert.Equal((1058.5, 2088.5), (s.Value.Zero, s.Value.End));
        // リプレイの前の Loading しか無い(リプレイの途中で録画が終わった)
        Assert.Null(AcrReplayDetector.PickCandidate([(0, 3), (308.75, 312.75)], 39.96, 290.24, 303.36));
    }

    [Fact]
    public void 走りとリプレイのリスポーンの暗転の終わりが合えば確度を高にし_ずれはLoadingのまま()
    {
        // 184100: 走りの暗転 120.100〜120.167 秒(4 コマ)が、リプレイでは 425.083〜425.217 秒(8 コマ)。終わりどうしの差 305.05 は、Loading のずれ 305.07 に近い
        Assert.Equal(1, AcrReplayDetector.MatchBlacks([11.983, 120.167], [425.217], offset: 305.07));
        // 174925: 走り 375.230〜375.246(1 コマ)、リプレイ 796.463〜796.580(7 コマ)。利用者が合わせたずれは 421.366
        Assert.Equal(1, AcrReplayDetector.MatchBlacks([375.246], [796.580], offset: 421.367));
        // 始まりどうしで合わせると 0.13 秒ずれる(前の作りの誤り)。終わりで見るので、ずれから離れた暗転は組まない
        Assert.Equal(0, AcrReplayDetector.MatchBlacks([120.167], [430.0], 305.07));

        var high = AcrReplayDetector.Decide(318.25, 608.43, 305.07, 1);
        Assert.Equal(VideoAltSync.MethodAutoLoadingBlack, high.Method);
        Assert.Equal("high", high.Confidence);
        Assert.Equal(305.07, high.OffsetSec);
        var low = AcrReplayDetector.Decide(318.25, 608.43, 305.07, 0);
        Assert.Equal(VideoAltSync.MethodAutoLoading, low.Method);
        Assert.Equal("low", low.Confidence);
        Assert.Equal(305.07, low.OffsetSec);
    }
}
