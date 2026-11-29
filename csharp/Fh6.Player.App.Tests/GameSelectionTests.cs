using Fh6.Core;

namespace Fh6.Player.App.Tests;

/// <summary>記録のゲーム(session.json の game)で読み手を選ぶ(作業指示 010・011)</summary>
public sealed class GameSelectionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "heiso-game-" + Guid.NewGuid().ToString("N"), "20261128_120000");

    public GameSelectionTests() => SyntheticSession.Write(_folder);

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_folder)!, true); } catch (IOException) { }
    }

    [Fact]
    public void gameの無い今までの記録はFH6として開く()
    {
        var s = LoadedSession.Load(_folder);
        Assert.Equal("fh6", s.Run.Game);
    }

    [Fact]
    public void まだ読めないゲームの記録は理由を出して開かない()
    {
        var meta = SessionMeta.Load(_folder);
        meta.Game = "unknown_game";
        meta.Save(_folder);
        var ex = Assert.Throws<UserFacingException>(() => LoadedSession.Load(_folder));
        Assert.Contains("unknown_game", ex.Message);
    }
}
