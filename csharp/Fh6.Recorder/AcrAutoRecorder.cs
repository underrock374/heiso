using Fh6.Core;

namespace Fh6.Recorder;

/// <summary>
/// ACR のステージの出入りで記録を始める・止める決まり(docs/spec.md の「他ゲーム対応」、作業指示 011 の「決めたこと」)。
/// 出入りと、ステージのやり直し(次の走り)の「変わり目」だけで決める。ステージの中で利用者がボタンで止めたら、その走りの間は始め直さず、
/// 次の走り(やり直しか、次のステージ)でまた始める(2026-11-28、実機の確認を受けて)
/// </summary>
public static class AcrAutoRecordPolicy
{
    public enum AutoAction { None, Start, Stop }

    /// <param name="entered">ステージに入った・やり直した(次の走りが始まる)なら true、出たら false</param>
    /// <param name="enabled">設定 AcrAutoRecord</param>
    /// <param name="running">記録中か(始めている途中・止めている途中も含む)</param>
    /// <param name="runningAuto">記録中の記録が、ステージに入って自動で始めたものか</param>
    /// <param name="nextGameIsAcr">次の記録のゲームが ACR か(設定 Game が fh6 なら false)</param>
    public static AutoAction Decide(bool entered, bool enabled, bool running, bool runningAuto, bool nextGameIsAcr)
    {
        if (!enabled) return AutoAction.None;
        // 入った: 記録していなければ始める(ステージの外でボタンで始めた記録は、そのまま続ける)
        if (entered) return !running && nextGameIsAcr ? AutoAction.Start : AutoAction.None;
        // 出た: 自動で始めた記録だけ止める(ボタンで始めた記録は、ボタンで止めるまで続ける)
        return running && runningAuto ? AutoAction.Stop : AutoAction.None;
    }
}

/// <summary>
/// ACR のステージで自動で記録するか(画面のスイッチ。保存先フォルダの .recorder_prefs.json に覚える。無ければ設定 AcrAutoRecord)。
/// ボタンで記録を止めても、このスイッチは変わらない(次の走りは、また自動で始める)
/// </summary>
public sealed class AcrAutoSetting(RecorderOptions opt)
{
    private string PrefsPath => Path.Combine(opt.ResolveOutputDir(), RecorderFiles.PrefsName);

    public bool Enabled => RecorderFiles.Read<RecorderPrefs>(PrefsPath)?.AcrAutoRecord ?? opt.AcrAutoRecord;

    public void Set(bool enabled)
    {
        var prefs = RecorderFiles.Read<RecorderPrefs>(PrefsPath) ?? new RecorderPrefs();
        prefs.AcrAutoRecord = enabled;
        RecorderFiles.Write(PrefsPath, prefs);
    }
}

/// <summary>
/// ACR のステージの出入りと、ステージのやり直しを見て、AcrAutoRecordPolicy のとおりに記録を始める・止める。
/// ステージのやり直しは「ステージに入った」と同じに扱う(ボタンで止めたあとでも、次の走りは自動で記録する)
/// </summary>
public sealed class AcrAutoRecorder
{
    private readonly AcrAutoSetting _setting;
    private readonly RecorderOptions _opt;
    private readonly SessionController _controller;
    private readonly ILogger<AcrAutoRecorder> _log;

    public AcrAutoRecorder(RecorderOptions opt, AcrAutoSetting setting, AcrService acr, SessionController controller, ILogger<AcrAutoRecorder> log)
    {
        _opt = opt;
        _setting = setting;
        _controller = controller;
        _log = log;
        acr.StageChanged += OnStageChanged;
        acr.RunRestarted += (_, stage) => Handle(true, $"{stage.Track} / {stage.CarModel}(やり直し)");
    }

    private void OnStageChanged(double recv, AcrStaticInfo before, AcrStaticInfo after)
    {
        // コースや車が入れ替わったときは、出た → 入ったの順に扱う
        foreach (var ev in AcrStageEvents.Changed(recv, before, after))
            Handle(ev.Type == AcrStageEvents.Entered, ev.Detail);
    }

    private void Handle(bool entered, string? what)
    {
        var (running, auto, _) = _controller.Current;
        bool busy = _controller.IsActive;
        var action = AcrAutoRecordPolicy.Decide(entered, _setting.Enabled, running || busy, auto,
                                                _controller.NextGame() == AcrLayout.GameId);
        if (action == AcrAutoRecordPolicy.AutoAction.None) return;
        // 共有メモリを読むスレッドを止めないように、別のスレッドで
        _ = Task.Run(async () =>
        {
            var (ok, error) = action == AcrAutoRecordPolicy.AutoAction.Start
                ? await _controller.StartAsync(video: _opt.Obs.Enabled, label: null, auto: true)
                : await _controller.StopAsync();
            if (ok) _log.LogInformation("ACR: {What}ので記録を自動で{Action}({Stage})", entered ? "ステージに入った" : "ステージを出た",
                                        action == AcrAutoRecordPolicy.AutoAction.Start ? "始めました" : "止めました", what);
            else _log.LogWarning("ACR: 記録を自動で{Action}られませんでした: {Error}", action == AcrAutoRecordPolicy.AutoAction.Start ? "始め" : "止め", error);
        });
    }
}
