using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Fh6.Core;

/// <summary>共有メモリのページ(telemetry.raw.gz の番号と同じ)</summary>
public enum AcrPage : byte { Physics = 0, Graphics = 1, Static = 2 }

/// <summary>
/// Assetto Corsa Rally の共有メモリの配置(ACC と同じ形。SimHub 9.13.8 の型から書き出し、2026-11-28 に実物で確かめた)と、
/// 記録する列(docs/session-format.md の「Assetto Corsa Rally の記録」)。オフセットはここにだけ書く
/// </summary>
public static class AcrLayout
{
    /// <summary>session.json の game</summary>
    public const string GameId = "acr";

    public const int PhysicsSize = 800, GraphicsSize = 1588, StaticSize = 820;

    /// <summary>共有メモリの名前の頭(既定)。ページの名前は頭 + physics / graphics / static</summary>
    public const string DefaultPrefix = @"Local\acpmf_";

    public static int SizeOf(AcrPage page) => page switch
    {
        AcrPage.Physics => PhysicsSize,
        AcrPage.Graphics => GraphicsSize,
        _ => StaticSize,
    };

    public static string NameOf(AcrPage page) => page switch
    {
        AcrPage.Physics => "physics",
        AcrPage.Graphics => "graphics",
        _ => "static",
    };

    // ---- static(文字は UTF-16、長さは文字数) ----
    private const int CarModelOffset = 68, TrackOffset = 134, TrackSplineLengthOffset = 520, TrackConfigurationOffset = 524, NameLength = 33;

    /// <summary>利用者の名前の欄(PlayerName・PlayerSurname・PlayerNick)。記録に書かない(生のバイト列では 0 で埋める)</summary>
    public const int PlayerNamesOffset = 200, PlayerNamesEnd = 398;

    /// <summary>static のうち、記録に使う値</summary>
    public static AcrStaticInfo ReadStatic(ReadOnlySpan<byte> s) => new(
        Track: ReadString(s, TrackOffset, NameLength),
        TrackConfiguration: ReadString(s, TrackConfigurationOffset, NameLength),
        CarModel: ReadString(s, CarModelOffset, NameLength),
        TrackSplineLength: BinaryPrimitives.ReadSingleLittleEndian(s[TrackSplineLengthOffset..]));

    /// <summary>static の名前の欄を 0 で埋める(書き出す前に)</summary>
    public static void BlankPlayerNames(Span<byte> s) => s[PlayerNamesOffset..Math.Min(PlayerNamesEnd, s.Length)].Clear();

    // ---- graphics ----
    private const int CurrentTimeOffset = 12, CurrentTimeLength = 15;

    /// <summary>graphics の CurrentTime(mm:ss.fff)を秒に。空・読めなければ NaN</summary>
    public static double CurrentTimeSec(ReadOnlySpan<byte> g) => ParseTime(ReadString(g, CurrentTimeOffset, CurrentTimeLength));

    /// <summary>"mm:ss.fff"(分が 2 桁を超えても、"h:mm:ss.fff" でも)を秒に。読めなければ NaN</summary>
    public static double ParseTime(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return double.NaN;
        double total = 0;
        foreach (var part in s.Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return double.NaN;
            total = total * 60 + v;
        }
        return total;
    }

    public static string ReadString(ReadOnlySpan<byte> b, int offset, int chars)
    {
        var s = Encoding.Unicode.GetString(b.Slice(offset, chars * 2));
        int z = s.IndexOf('\0');
        return (z >= 0 ? s[..z] : s).Trim();
    }

    // ---- 記録する列 ----

    /// <summary>列の値の取り方: i = int32、f = float、t = 文字列の時間(秒に直す)</summary>
    public sealed record Column(string Name, AcrPage Page, int Offset, char Kind);

    private static readonly string[] Wheels = { "fl", "fr", "rl", "rr" };
    private static readonly string[] Axes = { "x", "y", "z" };

    /// <summary>telemetry.csv.gz の列(recv_time の後ろ)。順は docs/session-format.md の表のとおり</summary>
    public static readonly Column[] Columns = BuildColumns();

    private static Column[] BuildColumns()
    {
        var c = new List<Column>();
        void P(string name, int offset, char kind = 'f') => c.Add(new(name, AcrPage.Physics, offset, kind));
        void P3(string name, int offset) { for (int k = 0; k < 3; k++) P($"{name}_{Axes[k]}", offset + k * 4); }
        void P4(string name, int offset) { for (int k = 0; k < 4; k++) P($"{name}_{Wheels[k]}", offset + k * 4); }

        c.Add(new("physics_packet", AcrPage.Physics, 0, 'i'));
        c.Add(new("graphics_packet", AcrPage.Graphics, 0, 'i'));
        P("gas", 4); P("brake", 8); P("clutch", 364);
        P("gear", 16, 'i'); P("rpms", 20, 'i');
        P("steer_angle", 24); P("speed_kmh", 28);
        P3("velocity", 32);
        P3("acc_g", 44);
        P4("wheel_slip", 56);
        P4("wheel_load", 72);
        P4("wheel_angular_speed", 104);
        P4("suspension_travel", 184);
        P("heading", 208); P("pitch", 212); P("roll", 216);
        P("abs", 252);
        P3("local_angular_velocity", 296);
        for (int w = 0; w < 4; w++)
            for (int k = 0; k < 3; k++) P($"tyre_contact_point_{Wheels[w]}_{Axes[k]}", 420 + w * 12 + k * 4);
        P3("local_velocity", 568);
        P4("mz", 592); P4("fx", 608); P4("fy", 624);
        P4("slip_ratio", 640); P4("slip_angle", 656);

        c.Add(new("current_time_sec", AcrPage.Graphics, CurrentTimeOffset, 't'));
        c.Add(new("distance_traveled", AcrPage.Graphics, 156, 'f'));
        for (int k = 0; k < 3; k++) c.Add(new($"car_{Axes[k]}", AcrPage.Graphics, 256 + k * 4, 'f'));
        return c.ToArray();
    }

    public static string CsvHeader() => TelemetryTable.RecvTime + "," + string.Join(",", Columns.Select(c => c.Name));

    /// <summary>CSV の 1 行(physics・graphics はそのときの最新のページ)</summary>
    public static void AppendCsvRow(StringBuilder sb, double recvTime, ReadOnlySpan<byte> physics, ReadOnlySpan<byte> graphics)
    {
        var inv = CultureInfo.InvariantCulture;
        sb.Append(recvTime.ToString("F6", inv));
        foreach (var col in Columns)
        {
            sb.Append(',');
            var page = col.Page == AcrPage.Physics ? physics : graphics;
            switch (col.Kind)
            {
                case 'i':
                    sb.Append(BinaryPrimitives.ReadInt32LittleEndian(page[col.Offset..]).ToString(inv));
                    break;
                case 't':
                    double t = ParseTime(ReadString(page, col.Offset, CurrentTimeLength));
                    if (double.IsFinite(t)) sb.Append(Math.Round(t, 3).ToString(inv));
                    break;
                default:
                    float v = BinaryPrimitives.ReadSingleLittleEndian(page[col.Offset..]);
                    if (float.IsFinite(v)) sb.Append(v.ToString(inv));   // NaN/∞ は空欄(FH6 と同じ)
                    break;
            }
        }
    }
}

/// <summary>static のうち記録に使う値。Track が空ならステージ・コースにいない</summary>
public sealed record AcrStaticInfo(string Track, string TrackConfiguration, string CarModel, float TrackSplineLength)
{
    public bool InStage => Track.Length > 0;
}
