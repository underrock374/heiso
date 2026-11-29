using System.Text.RegularExpressions;

namespace Fh6.Architecture.Tests;

/// <summary>
/// ゲームごとのコード(docs/architecture.md の「ゲームごとのコード」、作業指示 010):
/// 再生アプリ(Fh6.Player.App)は、共通の走り(RunColumns・RunCapabilities・GameRun)だけを使い、ゲームの値の名前と、ゲームごとの読み手・判定を名指ししない
/// </summary>
public partial class GameSourceRuleTests
{
    private static IEnumerable<string> PlayerApp => SourceTree.Files("Fh6.Player.App", ".cs");

    // FH6 の読み手と、FH6 の列の意味を前提にした判定。呼ぶのは Fh6.Core/Games/Fh6/ の読み手だけ
    [GeneratedRegex(@"\b(?:Fh6Run|Fh6Packet|RaceSample|RaceTracker|RaceSegmentDetector|RaceSkips|ProfilePartBuilder|StartDetector|LapDetector|ContactDetector|AirDetector|SurfaceExcursionDetector)\b|\bRaceTimeline\.Build\b|\bPowerAnalysis\.(?:Profiles|Upshifts|LimiterBounce|TimeAtLimiterMs)\b")]
    private static partial Regex Fh6Detectors();

    [GeneratedRegex(@"Add4?\(""([a-z_0-9]+)""")]
    private static partial Regex Fh6FieldDef();

    [GeneratedRegex(@"""([a-z_0-9]+)""")]
    private static partial Regex StringLiteral();

    // 読む所の文字列。JSON に書くキー(["car_ordinal"] = …。session.json の出来事など、記録データの形式)は列の読み出しではないので除く
    [GeneratedRegex(@"""([a-z_0-9]+)""(?!\]\s*=(?!=))")]
    private static partial Regex ReadLiteral();

    /// <summary>FH6 にしかない列の名前(Fh6Packet の列のうち、共通の走りの名前と同じでないもの)</summary>
    private static HashSet<string> Fh6OnlyNames()
    {
        string[] wheels = ["fl", "fr", "rl", "rr"];
        var packet = SourceTree.ReadCode("Fh6.Core/Fh6Packet.cs");
        var fh6 = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Fh6FieldDef().Matches(packet))
        {
            var name = m.Groups[1].Value;
            if (m.Value.StartsWith("Add4", StringComparison.Ordinal)) foreach (var w in wheels) fh6.Add(name + "_" + w);
            else fh6.Add(name);
        }
        // 共通の名前: RunColumns.cs の文字列(輪ごとの名前の頭は、輪の名前を付けて)
        var common = new HashSet<string>(StringComparer.Ordinal) { "recv_time" };
        foreach (Match m in StringLiteral().Matches(SourceTree.ReadCode("Fh6.Core/Games/RunColumns.cs")))
        {
            var s = m.Groups[1].Value;
            if (s.EndsWith('_')) foreach (var w in wheels) common.Add(s + w);
            else common.Add(s);
        }
        Assert.True(fh6.Count > 80, "Fh6Packet.cs から列の名前を読めませんでした");
        fh6.ExceptWith(common);
        return fh6;
    }

    [Fact]
    public void 再生アプリはFH6の列の名前を書かない()
    {
        var names = Fh6OnlyNames();
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in PlayerApp)
        {
            int n = ReadLiteral().Matches(SourceTree.ReadCode(f)).Count(m => names.Contains(m.Groups[1].Value));
            if (n > 0) found[f] = n;
        }
        Ratchet.Check("ゲームごとのコード: 再生アプリは共通の走りの名前(RunColumns)を使う。FH6 の列の名前は Fh6.Core/Games/Fh6/ の読み手だけ", new Dictionary<string, int>(), found);
    }

    [Fact]
    public void 再生アプリはFH6の読み手と判定を名指ししない() =>
        Ratchet.Check("ゲームごとのコード: 再生アプリは GameRuns と GameRun を通す。FH6 の読み手と判定は Fh6.Core/Games/Fh6/ から呼ぶ",
            new Dictionary<string, int>(), Ratchet.Count(PlayerApp, Fh6Detectors()));
}
