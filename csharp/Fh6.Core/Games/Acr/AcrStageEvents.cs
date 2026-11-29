using System.Text.Json.Nodes;

namespace Fh6.Core;

/// <summary>ACR の出来事(docs/session-format.md の「出来事(events[]、ACR)」)。ステージに入った・出たを、static の Track の変化から作る</summary>
public static class AcrStageEvents
{
    public const string Entered = "stage_entered", Left = "stage_left";

    /// <summary>static の値が before → after に変わったときの出来事(入った・出た。変わらなければ空)。コースや車が入れ替わったときは、出た → 入ったの 2 つ</summary>
    public static IEnumerable<SessionEvent> Changed(double recvTime, AcrStaticInfo before, AcrStaticInfo after)
    {
        bool sameStage = before.InStage && after.InStage && before.Track == after.Track && before.CarModel == after.CarModel
                         && before.TrackConfiguration == after.TrackConfiguration;
        if (sameStage) yield break;
        if (before.InStage) yield return LeftEvent(recvTime, before);
        if (after.InStage) yield return EnteredEvent(recvTime, after);
    }

    public static SessionEvent EnteredEvent(double recvTime, AcrStaticInfo s) => new()
    {
        RecvTime = recvTime,
        Type = Entered,
        Detail = $"{s.Track} / {s.CarModel}",
        Data = new JsonObject
        {
            ["track"] = s.Track,
            ["track_configuration"] = s.TrackConfiguration,
            ["car_model"] = s.CarModel,
            ["track_spline_length"] = Math.Round(s.TrackSplineLength, 3),
        },
    };

    public static SessionEvent LeftEvent(double recvTime, AcrStaticInfo s) => new()
    {
        RecvTime = recvTime,
        Type = Left,
        Detail = s.Track,
        Data = new JsonObject { ["track"] = s.Track },
    };
}
