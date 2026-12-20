using SagerNet;

namespace SFW.Profiles;

public sealed record Profile(
    string Id, string Name, string? RemoteUrl = null, bool AutoUpdate = false,
    int IntervalMinutes = 60, long? LastUpdated = null)
{
    public bool IsRemote => RemoteUrl is not null;
    public bool CanRefresh => !string.IsNullOrEmpty(RemoteUrl);
    public bool HasLastUpdated => IsRemote && CanRefresh && LastUpdated is not null;

    internal static int UpdateInterval(int minutes) => minutes > 0 ? Math.Max(15, minutes) : 60;

    public string TypeLabel => IsRemote ? L.Get("Remote") : L.Get("Local");
    public string LastUpdatedText => LastUpdated is { } updated ? FormatRelativeTime(updated) : "";
    public string Glyph => IsRemote ? AppIcons.Globe : AppIcons.Document;
    public string ContentAction => IsRemote ? L.Get("ViewContent") : L.Get("EditContent");

    public static string FormatRelativeTime(long unixMilliseconds)
    {
        var elapsed = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds);
        if (elapsed.TotalSeconds < 60) return L.Get("JustNow");
        if (elapsed.TotalMinutes < 60)
        {
            var minutes = (int)elapsed.TotalMinutes;
            return minutes == 1 ? L.Get("MinuteAgo") : L.Format("MinutesAgo", minutes);
        }
        if (elapsed.TotalHours < 24)
        {
            var hours = (int)elapsed.TotalHours;
            return hours == 1 ? L.Get("HourAgo") : L.Format("HoursAgo", hours);
        }
        if (elapsed.TotalDays < 30)
        {
            var days = (int)elapsed.TotalDays;
            return days == 1 ? L.Get("DayAgo") : L.Format("DaysAgo", days);
        }
        if (elapsed.TotalDays < 365)
        {
            var months = Math.Max(1, (int)(elapsed.TotalDays / 30));
            return months == 1 ? L.Get("MonthAgo") : L.Format("MonthsAgo", months);
        }
        var years = Math.Max(1, (int)(elapsed.TotalDays / 365));
        return years == 1 ? L.Get("YearAgo") : L.Format("YearsAgo", years);
    }

    internal static (Profile, string) Decode(byte[] bytes, string fileName)
    {
        var data = Libbox.DecodeProfileContent(bytes);
        var name = string.IsNullOrWhiteSpace(data.Name) ? fileName : data.Name;
        var profile = new Profile(Guid.NewGuid().ToString(), name);
        if (data.Type == Libbox.ProfileTypeRemote)
        {
            var updated = data.LastUpdated switch
            {
                <= 0 => (long?)null,
                < 100_000_000_000 => DateTimeOffset.FromUnixTimeSeconds(data.LastUpdated).ToUnixTimeMilliseconds(),
                _ => DateTimeOffset.FromUnixTimeMilliseconds(data.LastUpdated).ToUnixTimeMilliseconds(),
            };
            profile = profile with
            {
                RemoteUrl = data.RemotePath,
                AutoUpdate = data.AutoUpdate,
                IntervalMinutes = UpdateInterval(data.AutoUpdateInterval),
                LastUpdated = updated,
            };
        }
        return (profile, data.Config);
    }

    internal byte[] Encode(string config) => Libbox.EncodeProfileContent(new ProfileContent(
        Name: Name,
        Type: IsRemote ? Libbox.ProfileTypeRemote : Libbox.ProfileTypeLocal,
        Config: config,
        RemotePath: RemoteUrl ?? "",
        AutoUpdate: IsRemote && AutoUpdate,
        AutoUpdateInterval: IsRemote ? IntervalMinutes : 0,
        LastUpdated: IsRemote ? LastUpdated ?? 0 : 0));
}
