namespace Fh6.Core;

/// <summary>
/// 記録のゲームに合う読み手を選んで、共通の走りを作る(docs/spec.md「他ゲーム対応」)。
/// 再生アプリはここだけを呼び、ゲームごとの読み手を名指ししない
/// </summary>
public static class GameRuns
{
    /// <summary>
    /// テレメトリーの CSV を読む。game は session.json・package.json の game(無ければ FH6)。
    /// 読めない(足りない列がある)ときは null を返し、missing にその列の名前を返す
    /// </summary>
    public static GameRun? Load(string csvPath, string? game, out string? missing)
    {
        switch (game ?? Fh6Run.GameId)
        {
            case Fh6Run.GameId:
                return Fh6Run.Load(csvPath, out missing);
            case AcrRun.GameId:
                return AcrRun.Load(csvPath, out missing);
            default:
                throw new NotSupportedException(Strings.T("このゲームの記録は開けません: {game}", ("game", game)));
        }
    }
}
