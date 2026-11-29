using System.Diagnostics;
using System.Globalization;

namespace Fh6.Core;

/// <summary>
/// ACR の記録の動画の後半に入っているリプレイの位置を、自動で見つける(作業指示 014)。ffmpeg が要る。
///
/// ACR のリプレイは走りを実時間で、リスポーン・リセットも含めて流すので、走りとのずれは 1 つの値になる(FH6 の ReplayDetector と違う)。
/// 1. 右下の「Loading」を、ゴールのあとを 1 秒に LoadingFps コマで拾う。Loading と Loading の間を候補にする。
///    ゲームの画面が動画いっぱいに映っている前提(ACR 用の OBS のシーン。それより前の、画面が左上に寄った録画は相手にしない。2026-11-29 にユーザーと決めた)
/// 2. 候補の終わり = 走りの画面が止まった時刻(GameRun.SceneEndRecvTime)として、ずれを決める。リプレイが走りのスタートを含む最初の候補を選ぶ
/// 3. 走りとリプレイの短い暗転(リスポーン)の終わりを、ずれ ±BlackMatchSec で突き合わせる。合えば確度「高」、合わなければ「低」。
///    ずれはどちらも Loading の出始めで決めた値のまま。リスポーンの暗転は、リプレイの方が長い(走りは 1〜4 コマ、リプレイは 7〜8 コマで、早く暗くなり始める)ので、
///    暗転の始まりで合わせると 0.1 秒ほど早すぎる(2026-11-29、174925 で利用者が 8 コマ後ろへ直した値と、Loading の出始めのずれが 1 ms で一致)
///
/// Loading の位置と閾値は、実記録(2026-11-28 の 132422、11-29 の 184100・220353)で決めた暫定値。docs/telemetry-field-notes.md のセクション 12
/// </summary>
public static class AcrReplayDetector
{
    /// <summary>Loading を拾うコマの数(1 秒あたり)と、終わりを詰めるときのコマの数(録画の 60 fps のコマ単位)</summary>
    public const int LoadingFps = 4, FineFps = 60;
    /// <summary>切り出した Loading の場所の大きさ(px)。左の IconW px がアイコン、TextX px から右が文字</summary>
    public const int CellW = 160, CellH = 40, IconW = 32, TextX = 40;
    /// <summary>白とみなす明るさ(0〜255)</summary>
    public const int WhiteLevel = 200;
    /// <summary>Loading とみなす白の割合: アイコンは IconMin〜IconMax、文字は TextMin〜TextMax(雪などで全体が白いときは外す)</summary>
    /// (実記録の Loading はアイコン 0.19、文字 0.11〜0.12。雪の路面の影でアイコンが 0.5〜0.6 になるものを外す。2026-11-29、180437)
    public const double IconMin = 0.10, IconMax = 0.35, TextMin = 0.06, TextMax = 0.25;
    /// <summary>
    /// 中間の明るさ(MidLevel〜WhiteLevel)の点の割合の上限。Loading は暗くした背景に白い文字で、中間の明るさがほとんど無い(実記録で 0.03〜0.06)。
    /// 雪のステージの路面は、白の割合が Loading と同じくらいになるが、中間の明るさが 0.57〜0.71 ある(2026-11-29、20261129_180437#ACR)
    /// </summary>
    public const int MidLevel = 150;
    public const double MidMax = 0.2;
    /// <summary>これより短い Loading は候補の区切りにしない(実記録の Loading は 1 秒以上。1/4 秒の 1 コマだけ拾ったものは雪の路面など)</summary>
    public const double MinLoadingSec = 0.5;
    /// <summary>この秒数以下の Loading の切れ目はつなぐ</summary>
    public const double LoadingGapSec = 0.5;
    /// <summary>リプレイの候補の最短の長さ(秒)。結果の画面(約 3 秒)と、BACK で止めた 2 回目のリプレイを外す</summary>
    public const double MinReplaySec = 10;
    /// <summary>暗転の終わりの突き合わせの幅(秒)。実記録では Loading で決めたずれと 0.02〜0.04 秒の差</summary>
    public const double BlackMatchSec = 0.15;
    /// <summary>暗転の検出(ffmpeg の blackdetect。短いリスポーンの暗転も拾う)</summary>
    public const double BlackMinSec = 0.03, BlackPictureThreshold = 0.9, BlackPixelThreshold = 0.12;
    /// <summary>
    /// Loading の場所を切り出す ffmpeg の crop。動画の大きさに比例して、1280x720 で x 1080〜1240、y 640〜680(1920x1080 なら x 1620〜1860、y 960〜1020)
    /// </summary>
    public const string LoadingCrop = "crop=iw/8:ih/18:iw*27/32:ih*8/9";

    /// <summary>
    /// リプレイを探す(AcrRun.FindRealTimeReplay から)。動画の秒は、録画の動画の秒(VideoTimeMap.ToVideoSec)。startVideoSec = 走りのスタート、finishVideoSec = ゴール、
    /// sceneEndVideoSec = 走りの画面が止まった時刻、searchEndVideoSec = 探す範囲の終わり(次の走りのスタートか、録画の長さ。分からなければ null = 録画の終わりまで)。
    /// 見つからなければ null。progress は 0〜1。中止されたら OperationCanceledException
    /// </summary>
    public static RealTimeReplay? Detect(string ffmpeg, string video, double startVideoSec, double finishVideoSec, double sceneEndVideoSec,
                                 double? searchEndVideoSec, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        // 1. Loading
        double from = finishVideoSec;
        double? len = searchEndVideoSec is double end ? end - from : null;
        var frames = ScanLoading(ffmpeg, video, from, len, LoadingFps, p => progress?.Report(p * 0.5), ct);
        var loadings = MergeHits(frames, 1.0 / LoadingFps);

        // 2. 候補
        if (PickCandidate(loadings, startVideoSec, finishVideoSec, sceneEndVideoSec) is not { } cand) { progress?.Report(1); return null; }
        var (a, b, _) = cand;
        // 終わり(Loading の出始め)をコマの単位に詰める
        var fine = ScanLoading(ffmpeg, video, b - 1, 1.5, FineFps, _ => { }, ct);
        if (fine.FirstOrDefault(f => f.Hit) is { Hit: true } first) b = first.Time;
        double offset = b - sceneEndVideoSec;
        progress?.Report(0.55);

        // 3. 暗転の突き合わせ(走りのスタート〜リプレイの終わりを 1 回で)
        double b0 = Math.Max(0, startVideoSec - 1), b1 = b + 0.5;
        var (_, blackErr) = ReplayDetector.Run(ffmpeg, string.Join(' ',
            "-hide_banner -nostats -v info -progress pipe:1",
            $"-ss {F(b0)} -i \"{video}\" -t {F(b1 - b0)}",
            $"-map 0:v:0 -an -sn -dn -vf \"scale=320:180,blackdetect=d={F(BlackMinSec)}:pic_th={F(BlackPictureThreshold)}:pix_th={F(BlackPixelThreshold)}\" -f null -"),
            b1 - b0, p => progress?.Report(0.55 + p * 0.45), ct);
        var blacks = ReplayDetector.ParseBlackDetect(blackErr).Select(x => x.End + b0).ToList();
        var live = blacks.Where(x => x >= startVideoSec - 1 && x <= sceneEndVideoSec).ToList();
        var replay = blacks.Where(x => x >= a && x < b).ToList();
        int matches = MatchBlacks(live, replay, offset);
        progress?.Report(1);
        return Decide(a, b, offset, matches);
    }

    /// <summary>候補と暗転の突き合わせから結果を決める(テストできるように分けた)</summary>
    public static RealTimeReplay Decide(double zero, double end, double offset, int matches)
    {
        bool high = matches > 0;
        return new RealTimeReplay(Math.Round(zero, 3), Math.Round(end, 3), Math.Round(offset, 3),
            high ? VideoAltSync.MethodAutoLoadingBlack : VideoAltSync.MethodAutoLoading, high ? "high" : "low", matches);
    }

    /// <summary>切り出した 1 コマ(CellW x CellH の明るさ)が Loading か。アイコンと文字の白の割合で見る</summary>
    public static bool IsLoading(ReadOnlySpan<byte> cell)
    {
        if (cell.Length < CellW * CellH) return false;
        int icon = 0, text = 0, mid = 0;
        for (int y = 0; y < CellH; y++)
        {
            for (int x = 0; x < IconW; x++) if (cell[y * CellW + x] > WhiteLevel) icon++;
            for (int x = TextX; x < CellW; x++) if (cell[y * CellW + x] > WhiteLevel) text++;
        }
        for (int i = 0; i < CellW * CellH; i++) if (cell[i] >= MidLevel && cell[i] <= WhiteLevel) mid++;
        double fi = (double)icon / (IconW * CellH), ft = (double)text / ((CellW - TextX) * CellH);
        return fi >= IconMin && fi <= IconMax && ft >= TextMin && ft <= TextMax && (double)mid / (CellW * CellH) <= MidMax;
    }

    /// <summary>コマごとの Loading の有無 → Loading の区間(始め = 最初のコマ、終わり = 最後のコマ + 1 コマ)。LoadingGapSec 以下の切れ目はつなぐ</summary>
    public static List<(double Start, double End)> MergeHits(IReadOnlyList<(double Time, bool Hit)> frames, double step)
    {
        var list = new List<(double Start, double End)>();
        foreach (var (t, hit) in frames)
        {
            if (!hit) continue;
            if (list.Count > 0 && t - list[^1].End <= LoadingGapSec + 1e-9) list[^1] = (list[^1].Start, t + step);
            else list.Add((t, t + step));
        }
        return list;
    }

    /// <summary>
    /// リプレイの候補: Loading と Loading の間(MinReplaySec 以上、ゴールより後)。終わり b = 走りの画面が止まった時刻として、ずれ = b − sceneEnd。
    /// 頭 a がずれを引いて走りのスタートより前に当たる(リプレイが走りをまるごと含む)最初のもの。無ければ null
    /// </summary>
    public static (double Zero, double End, double Offset)? PickCandidate(
        IReadOnlyList<(double Start, double End)> loadings, double startVideoSec, double finishVideoSec, double sceneEndVideoSec)
    {
        loadings = loadings.Where(l => l.End - l.Start >= MinLoadingSec).ToList();
        for (int k = 0; k + 1 < loadings.Count; k++)
        {
            double a = loadings[k].End, b = loadings[k + 1].Start;
            if (b - a < MinReplaySec || a < finishVideoSec) continue;
            double offset = b - sceneEndVideoSec;
            if (offset <= 0 || a - offset > startVideoSec) continue;
            return (a, b, offset);
        }
        return null;
    }

    /// <summary>
    /// 走りの暗転の終わり(動画の秒)とリプレイの暗転の終わりを、ずれ offset ± BlackMatchSec で突き合わせ、合ったリプレイの暗転の数を返す
    /// </summary>
    public static int MatchBlacks(IReadOnlyList<double> live, IReadOnlyList<double> replay, double offset)
        => replay.Count(r => live.Any(l => Math.Abs(r - l - offset) <= BlackMatchSec));

    /// <summary>動画の from 秒から len 秒(null なら終わりまで)を、1 秒に fps コマで切り出し、コマごとに Loading かを見る</summary>
    private static List<(double Time, bool Hit)> ScanLoading(string ffmpeg, string video, double from, double? len, int fps,
                                                             Action<double> progress, CancellationToken ct)
    {
        var args = string.Join(' ',
            "-hide_banner -nostats -v error",
            $"-ss {F(from)} -i \"{video}\"", len is double l ? $"-t {F(l)}" : "",
            $"-map 0:v:0 -an -sn -dn -vf \"fps={fps},{LoadingCrop},scale={CellW}:{CellH},format=gray\" -f rawvideo -");
        var psi = new ProcessStartInfo(ffmpeg, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(Strings.T("ffmpeg を起動できませんでした"));
        var err = new System.Text.StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        using var reg = ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch { } });

        var frames = new List<(double, bool)>();
        var buf = new byte[CellW * CellH];
        var stream = p.StandardOutput.BaseStream;
        while (true)
        {
            int got = 0;
            while (got < buf.Length)
            {
                int r = stream.Read(buf, got, buf.Length - got);
                if (r <= 0) break;
                got += r;
            }
            if (got < buf.Length) break;
            double t = from + (double)frames.Count / fps;
            frames.Add((t, IsLoading(buf)));
            if (len is double total && total > 0 && frames.Count % fps == 0) progress(Math.Clamp((t - from) / total, 0, 1));
        }
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0)
        {
            string errText;
            lock (err) errText = err.ToString();
            var tail = string.Join(" / ", errText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));
            throw new InvalidOperationException(Strings.T("ffmpeg が失敗しました(終了コード {code}): {detail}", ("code", p.ExitCode), ("detail", tail)));
        }
        progress(1);
        return frames;
    }

    private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

}
