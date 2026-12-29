using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Condor2Nmea.Core.Config;

namespace Condor2Nmea.Runtime.Updates;

/// <summary>A published release on GitHub.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Name, string Url, bool IsPrerelease);

/// <summary>
/// Asks GitHub once per start whether a newer release exists. Only a hint: nothing is downloaded or installed,
/// and without internet nothing happens.
/// </summary>
public static class UpdateChecker
{
    public const string ReleasesApi = "https://api.github.com/repos/flycloudbase/Condor2NMEA/releases?per_page=20";
    public const string ReleasesPage = "https://github.com/flycloudbase/Condor2NMEA/releases";

    /// <summary>Version of the running program (from the build, e.g. 0.2.0).</summary>
    public static Version CurrentVersion
    {
        get
        {
            var v = typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionText =>
        typeof(UpdateChecker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? CurrentVersion.ToString(3);

    /// <summary>"v0.2", "v0.2.1", "0.3" → Version with three parts; null for anything else.</summary>
    public static Version? ParseTag(string tag)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        var dash = t.IndexOfAny(new[] { '-', '+', ' ' });
        if (dash > 0)
            t = t[..dash];
        if (!Version.TryParse(t.Contains('.') ? t : t + ".0", out var v))
            return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Newest non-draft release from the GitHub API answer (pre-releases count: the app is in beta).</summary>
    public static ReleaseInfo? Newest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;
        ReleaseInfo? best = null;
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True)
                continue;
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (ParseTag(tag) is not { } v)
                continue;
            if (best is null || v > best.Version)
                best = new ReleaseInfo(v, tag,
                    r.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name ? name : tag,
                    r.TryGetProperty("html_url", out var u) ? u.GetString() ?? ReleasesPage : ReleasesPage,
                    r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True);
        }
        return best;
    }

    /// <summary>The newest release if it is newer than <paramref name="current"/>, otherwise null.</summary>
    public static ReleaseInfo? NewerThan(string json, Version current) => Newest(json) is { } r && r.Version > current ? r : null;

    /// <summary>Asks GitHub; null when up to date, offline or GitHub does not answer.</summary>
    public static async Task<ReleaseInfo?> CheckAsync(CancellationToken token = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Product.Name + "/" + CurrentVersion.ToString(3));
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var json = await http.GetStringAsync(ReleasesApi, token).ConfigureAwait(false);
            return NewerThan(json, CurrentVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }
}
