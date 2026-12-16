using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace RTXCS2Tuner;

internal sealed record AppPreferences(bool AutoCheckUpdates = true);

internal sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message);

internal static class UpdateService
{
    public const string ReleasesApiUrl = "https://api.github.com/repos/shaiuxx/RTX-CS2-Tuner/releases?per_page=10";
    public const string ReleasesPageUrl = "https://github.com/shaiuxx/RTX-CS2-Tuner/releases";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"RTX-CS2-Tuner/{GetCurrentVersionString()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersionString()
    {
        var asm = Assembly.GetExecutingAssembly();
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            string cleaned = plus > 0 ? info[..plus] : info;
            return cleaned.Trim().TrimStart('v', 'V');
        }

        Version? ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "0.2.0";
    }

    public static string GetPreferencesFilePath()
    {
        return Path.Combine(ProfileService.GetAppDataDirectory(), "settings.json");
    }

    public static bool LoadAutoCheckUpdates()
    {
        try
        {
            string path = GetPreferencesFilePath();
            if (!File.Exists(path)) return true;
            string json = File.ReadAllText(path);
            var prefs = JsonSerializer.Deserialize<AppPreferences>(json);
            return prefs?.AutoCheckUpdates ?? true;
        }
        catch
        {
            return true;
        }
    }

    public static void SaveAutoCheckUpdates(bool enabled)
    {
        try
        {
            string path = GetPreferencesFilePath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new AppPreferences(enabled), JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
        }
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string currentStr = GetCurrentVersionString();
        SemVer current = ParseSemVer(currentStr);

        try
        {
            using var response = await Http.GetAsync(ReleasesApiUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false,
                    false,
                    currentStr,
                    currentStr,
                    ReleasesPageUrl,
                    $"Update check failed (HTTP {(int)response.StatusCode}).");
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new UpdateCheckResult(
                    false,
                    false,
                    currentStr,
                    currentStr,
                    ReleasesPageUrl,
                    "Unexpected GitHub Releases response.");
            }

            SemVer? bestVer = null;
            string bestTag = "";
            string bestUrl = ReleasesPageUrl;

            foreach (JsonElement rel in doc.RootElement.EnumerateArray())
            {
                if (rel.TryGetProperty("draft", out JsonElement draftProp) && draftProp.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                string tag = rel.TryGetProperty("tag_name", out JsonElement tagProp) ? tagProp.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(tag)) continue;

                SemVer parsed = ParseSemVer(tag);
                if (!parsed.Valid) continue;

                if (bestVer is null || parsed.CompareTo(bestVer.Value) > 0)
                {
                    bestVer = parsed;
                    bestTag = tag.Trim().TrimStart('v', 'V');
                    string rawUrl = rel.TryGetProperty("html_url", out JsonElement urlProp) ? urlProp.GetString() ?? "" : "";
                    bestUrl = IsSafeReleaseUrl(rawUrl) ? rawUrl : ReleasesPageUrl;
                }
            }

            if (bestVer is null)
            {
                return new UpdateCheckResult(
                    true,
                    false,
                    currentStr,
                    currentStr,
                    ReleasesPageUrl,
                    $"Up to date (v{currentStr}). No published releases found on GitHub yet.");
            }

            bool hasNewer = bestVer.Value.CompareTo(current) > 0;
            string msg = hasNewer
                ? $"Update available: v{bestTag} (current v{currentStr})."
                : $"Up to date (v{currentStr}, latest GitHub release v{bestTag}).";

            return new UpdateCheckResult(true, hasNewer, currentStr, bestTag, bestUrl, msg);
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult(false, false, currentStr, currentStr, ReleasesPageUrl, "Update check timed out.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, currentStr, currentStr, ReleasesPageUrl, $"Update check failed: {ex.Message}");
        }
    }

    public static bool OpenReleasePage(string url)
    {
        string target = IsSafeReleaseUrl(url) ? url : ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSafeReleaseUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/shaiuxx/RTX-CS2-Tuner", StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct SemVer(bool Valid, int Major, int Minor, int Patch, bool IsPreRelease, string PreLabel) : IComparable<SemVer>
    {
        public int CompareTo(SemVer other)
        {
            int c = Major.CompareTo(other.Major);
            if (c != 0) return c;
            c = Minor.CompareTo(other.Minor);
            if (c != 0) return c;
            c = Patch.CompareTo(other.Patch);
            if (c != 0) return c;
            if (IsPreRelease != other.IsPreRelease)
            {
                return IsPreRelease ? -1 : 1;
            }
            return ComparePreRelease(PreLabel, other.PreLabel);
        }
    }

    private static int ComparePreRelease(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return 0;
        string[] pa = a.Split(['.', '-'], StringSplitOptions.RemoveEmptyEntries);
        string[] pb = b.Split(['.', '-'], StringSplitOptions.RemoveEmptyEntries);
        int len = Math.Min(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            bool na = int.TryParse(pa[i], out int ia);
            bool nb = int.TryParse(pb[i], out int ib);
            int cmp = na && nb
                ? ia.CompareTo(ib)
                : na != nb
                    ? (na ? -1 : 1)
                    : string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
        }
        return pa.Length.CompareTo(pb.Length);
    }

    private static SemVer ParseSemVer(string raw)
    {
        string s = (raw ?? "").Trim().TrimStart('v', 'V');
        if (s.Length == 0) return default;

        string core = s;
        string pre = "";
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            core = s[..dash];
            pre = s[(dash + 1)..];
        }

        string[] parts = core.Split('.');
        if (parts.Length < 2) return default;
        if (!int.TryParse(parts[0], out int maj)) return default;
        if (!int.TryParse(parts[1], out int min)) return default;
        int pat = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;

        return new SemVer(true, maj, min, pat, pre.Length > 0, pre);
    }
}
