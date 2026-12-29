using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace zip.Services;

public static class UpdateCheck
{
    public const string ReleasesPage = "https://github.com/counterfeited/zip/releases/latest";
    private const string Api = "https://api.github.com/repos/counterfeited/zip/releases/latest";

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    public static Version? ParseTag(string? tag) => Version.TryParse((tag ?? "").TrimStart('v', 'V'), out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;

    // The newest released version if it's newer than this one, otherwise null.
    public static async Task<Version?> FindNewerAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("zip-update-check");
        using var doc = JsonDocument.Parse(await http.GetStringAsync(Api));
        var latest = ParseTag(doc.RootElement.GetProperty("tag_name").GetString());
        return latest > Current ? latest : null;
    }
}
