using System.Globalization;
using System.Text.Json;

namespace SignageVienBa.Core;

/// <summary>
/// How a temporary file plays. <see cref="Replace"/>: while its days last, the TV plays only the replace-files that
/// are open, and goes back to its normal files by itself afterwards. <see cref="Add"/>: it joins the normal rotation.
/// </summary>
public enum TempMode { Replace, Add }

public enum TempPhase { Waiting, Open, Ended }

/// <summary>
/// The days a file plays on a TV: from <see cref="From"/> (inclusive) to <see cref="To"/> (exclusive). The person
/// picks whole days; the building is in Vietnam, so a day starts and ends at +07:00 whatever zone this PC is set to.
/// <see cref="Purge"/>: the server deletes the file a while after it ends (temporary pictures need not be kept;
/// the original stays on the PC).
/// </summary>
public sealed record TempWindow(DateTimeOffset? From, DateTimeOffset? To, TempMode Mode, bool Purge = true)
{
    public static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    /// <summary>From the start of <paramref name="firstDay"/> to the end of <paramref name="lastDay"/>, both included.</summary>
    public static TempWindow Days(DateOnly firstDay, DateOnly lastDay, TempMode mode, bool purge = true) =>
        new(StartOfDay(firstDay), StartOfDay(lastDay.AddDays(1)), mode, purge);

    public static DateTimeOffset StartOfDay(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), VietnamOffset);

    public static DateOnly DayOf(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(VietnamOffset).DateTime);

    public DateOnly? FirstDay => From is { } f ? DayOf(f) : null;

    /// <summary>The last day it plays (<see cref="To"/> is the first instant after it).</summary>
    public DateOnly? LastDay => To is { } t ? DayOf(t.AddMilliseconds(-1)) : null;

    public TempPhase StateAt(DateTimeOffset now) =>
        From is { } f && now < f ? TempPhase.Waiting
        : To is { } t && now >= t ? TempPhase.Ended
        : TempPhase.Open;

    /// <summary>
    /// Why this window cannot be used (a sentence for the person), or null when it can. <paramref name="now"/> should be
    /// the server's clock: this PC's may be wrong, and the server is the one that refuses a window that is over.
    /// </summary>
    public string? Problem(DateTimeOffset now)
    {
        if (To is not { } to) return "Chọn ngày kết thúc.";
        if (From is { } from && to <= from) return "Ngày kết thúc phải từ ngày bắt đầu trở đi.";
        if (to <= now) return "Ngày kết thúc đã qua. Chọn ngày từ hôm nay trở đi.";
        return null;
    }

    /// <summary>The query string the Worker takes on /upload and /schedule.</summary>
    public string Query()
    {
        var parts = new List<string>();
        if (From is { } f) parts.Add("from=" + f.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        if (To is { } t) parts.Add("to=" + t.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        parts.Add("mode=" + (Mode == TempMode.Replace ? "replace" : "add"));
        if (Purge) parts.Add("purge=1");
        return string.Join('&', parts);
    }

    /// <summary>"24/12 – 26/12/2026", "24/12/2026" for a single day.</summary>
    public string DaysText
    {
        get
        {
            static string Full(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            static string Short(DateOnly d) => d.ToString("dd/MM", CultureInfo.InvariantCulture);
            return (FirstDay, LastDay) switch
            {
                (null, null) => "",
                (null, { } b) => "đến hết " + Full(b),
                ({ } a, null) => "từ " + Full(a),
                ({ } a, { } b) when a == b => Full(a),
                ({ } a, { } b) when a.Year == b.Year => $"{Short(a)} – {Full(b)}",
                ({ } a, { } b) => $"{Full(a)} – {Full(b)}",
            };
        }
    }

    /// <summary>The line under a file on the list, e.g. "Đang thay ảnh thường · 24/12 – 26/12/2026 · tự xóa sau đó".</summary>
    public string StatusText(DateTimeOffset now)
    {
        var what = StateAt(now) switch
        {
            TempPhase.Waiting => Mode == TempMode.Replace ? "Chờ đến ngày, sẽ thay ảnh thường" : "Chờ đến ngày, sẽ chiếu thêm",
            TempPhase.Open => Mode == TempMode.Replace ? "Đang thay ảnh thường" : "Đang chiếu thêm",
            _ => "Đã hết hạn",
        };
        var tail = Purge
            ? (StateAt(now) == TempPhase.Ended ? "sắp tự xóa" : "tự xóa sau đó")
            : "giữ lại";
        return $"{what} · {DaysText} · {tail}";
    }
}

/// <summary>
/// A TV's files with their time windows, as the server's /schedule.json reports them, and the rule for what the TV plays
/// at a given moment (the same rule the Worker applies to /manifest.json).
/// </summary>
public sealed class ScheduleInfo
{
    public ScheduleInfo(int workerVersion, DateTimeOffset serverNow, IReadOnlyList<string> files,
        IReadOnlyDictionary<string, TempWindow> windows)
    {
        WorkerVersion = workerVersion;
        ServerNow = serverNow;
        Files = files;
        Windows = windows;
    }

    public int WorkerVersion { get; }

    /// <summary>The server's clock when it answered.</summary>
    public DateTimeOffset ServerNow { get; }

    /// <summary>Every file of the TV in play order, including those not playing now.</summary>
    public IReadOnlyList<string> Files { get; }

    public IReadOnlyDictionary<string, TempWindow> Windows { get; }

    public TempWindow? WindowOf(string key) => Windows.TryGetValue(key, out var w) ? w : null;

    /// <summary>What the TV plays at <paramref name="now"/>, in order.</summary>
    public IReadOnlyList<string> PlayingAt(DateTimeOffset now)
    {
        var normal = new List<string>();
        var replacing = new List<string>();
        foreach (var key in Files)
        {
            if (WindowOf(key) is not { } w) normal.Add(key);
            else if (w.StateAt(now) != TempPhase.Open) continue;
            else if (w.Mode == TempMode.Replace) replacing.Add(key);
            else normal.Add(key);
        }
        return replacing.Count > 0 ? replacing : normal;
    }

    /// <summary>
    /// Is there a file that plays all the time, other than <paramref name="except"/>? Without one the TV shows nothing
    /// outside the days of the temporary files.
    /// </summary>
    public bool HasAlwaysPlayingFile(string? except = null) =>
        Files.Any(k => !Windows.ContainsKey(k) && !string.Equals(k, except, StringComparison.OrdinalIgnoreCase));

    public static ScheduleInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var files = root.GetProperty("files").EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList();
        var windows = new Dictionary<string, TempWindow>(StringComparer.Ordinal);
        foreach (var item in root.GetProperty("items").EnumerateObject())
        {
            var o = item.Value;
            windows[item.Name] = new TempWindow(
                Instant(o, "from"), Instant(o, "to"),
                o.TryGetProperty("mode", out var m) && m.GetString() == "add" ? TempMode.Add : TempMode.Replace,
                o.TryGetProperty("purge", out var p) && p.ValueKind == JsonValueKind.True);
        }
        return new ScheduleInfo(
            root.TryGetProperty("v", out var v) ? v.GetInt32() : 0,
            DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now").GetInt64()),
            files, windows);
    }

    private static DateTimeOffset? Instant(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeMilliseconds(e.GetInt64())
            : null;
}
