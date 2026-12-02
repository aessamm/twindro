using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Twindro;

public enum UpdateState { NotConfigured, StoreManaged, UpToDate, UpdateAvailable, Failed }

public enum FailReason { None, NoReleases, RateLimited, Network, Timeout, BadResponse, Http, Download, Verify, UntrustedUrl, Start }

public sealed record UpdateAsset(string Name, string Url, long Size, string? Sha256);

public sealed class UpdateResult
{
    public UpdateState Status { get; init; }
    public FailReason Reason { get; init; }
    public string Detail { get; init; } = "";
    public string Version { get; init; } = "";
    public string ReleaseName { get; init; } = "";
    public string Notes { get; init; } = "";
    public string PageUrl { get; init; } = "";
    public DateTimeOffset? Published { get; init; }
    public UpdateAsset? Installer { get; init; }

    public static UpdateResult Of(UpdateState s) => new() { Status = s };
    public static UpdateResult Fail(FailReason r, string detail = "") => new() { Status = UpdateState.Failed, Reason = r, Detail = detail };
}

public sealed record DownloadResult(bool Started, bool Cancelled, FailReason Reason, string Detail)
{
    public static DownloadResult Ok => new(true, false, FailReason.None, "");
    public static DownloadResult Cancel => new(false, true, FailReason.None, "");
    public static DownloadResult Fail(FailReason r, string detail = "") => new(false, false, r, detail);
}

/// <summary>Checks GitHub releases for a newer version and runs the installer. Nothing here throws.</summary>
public static class Updater
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    static string UserAgent => AppInfo.Name.Replace(" ", "") + "-updater";

    public static bool IsConfigured => AppInfo.RepoOwner.Length > 0 && AppInfo.RepoName.Length > 0;

    static bool? _store;
    /// <summary>True when running as an MSIX / Store package; Package.Current throws when unpackaged.</summary>
    public static bool IsStoreManaged => _store ??= DetectPackaged();

    static bool DetectPackaged()
    {
        try { return Windows.ApplicationModel.Package.Current.Id.FullName.Length > 0; }
        catch { return false; }
    }

    public static async Task<UpdateResult> CheckAsync()
    {
        try
        {
            if (!IsConfigured) return UpdateResult.Of(UpdateState.NotConfigured);
            if (IsStoreManaged) return UpdateResult.Of(UpdateState.StoreManaged);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var url = $"https://api.github.com/repos/{Uri.EscapeDataString(AppInfo.RepoOwner)}/{Uri.EscapeDataString(AppInfo.RepoName)}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.NotFound) return UpdateResult.Fail(FailReason.NoReleases);
            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429) return UpdateResult.Fail(FailReason.RateLimited);
            if (!resp.IsSuccessStatusCode) return UpdateResult.Fail(FailReason.Http, "HTTP " + (int)resp.StatusCode);

            await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return UpdateResult.Fail(FailReason.BadResponse);

            var tag = Str(root, "tag_name").Trim();
            if (tag.Length > 0 && (tag[0] == 'v' || tag[0] == 'V')) tag = tag[1..];
            var latest = ParseVersion(tag);
            var current = ParseVersion(AppInfo.Version);
            if (latest == null || current == null) return UpdateResult.Fail(FailReason.BadResponse);

            DateTimeOffset? published = null;
            if (DateTimeOffset.TryParse(Str(root, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var pd)) published = pd;

            var assets = new List<UpdateAsset>();
            if (root.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in arr.EnumerateArray())
                {
                    if (a.ValueKind != JsonValueKind.Object) continue;
                    long size = a.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var n) ? n : 0;
                    var digest = Str(a, "digest");
                    string? sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && digest.Length > 7 ? digest[7..].Trim() : null;
                    assets.Add(new UpdateAsset(Str(a, "name"), Str(a, "browser_download_url"), size, sha));
                }
            }

            return new UpdateResult
            {
                Status = latest > current ? UpdateState.UpdateAvailable : UpdateState.UpToDate,
                Version = latest.ToString(),
                ReleaseName = Str(root, "name"),
                Notes = Str(root, "body"),
                PageUrl = Str(root, "html_url"),
                Published = published,
                Installer = PickInstaller(assets),
            };
        }
        catch (OperationCanceledException) { return UpdateResult.Fail(FailReason.Timeout); }
        catch (HttpRequestException) { return UpdateResult.Fail(FailReason.Network); }
        catch (JsonException) { return UpdateResult.Fail(FailReason.BadResponse); }
        catch (Exception ex) { return UpdateResult.Fail(FailReason.Network, ex.Message); }
    }

    /// <summary>First .exe/.msi whose name contains "setup" or "install"; otherwise none.</summary>
    static UpdateAsset? PickInstaller(List<UpdateAsset> assets) => assets.FirstOrDefault(a =>
        a.Url.Length > 0
        && (a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        && (a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) || a.Name.Contains("install", StringComparison.OrdinalIgnoreCase)));

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static Version? ParseVersion(string s)
    {
        int cut = s.IndexOfAny(new[] { '-', '+' });
        if (cut >= 0) s = s[..cut];
        if (s.Length > 0 && !s.Contains('.')) s += ".0";
        if (!Version.TryParse(s, out var v)) return null;
        return new Version(Math.Max(v.Major, 0), Math.Max(v.Minor, 0), Math.Max(v.Build, 0)); // 1.0 == 1.0.0
    }

    static bool IsTrusted(Uri u) =>
        u.Scheme == Uri.UriSchemeHttps && (u.Host == "github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));

    public static async Task<DownloadResult> DownloadAndRunAsync(UpdateAsset asset, IProgress<double>? progress, CancellationToken ct)
    {
        string? dir = null;
        try
        {
            if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) || !IsTrusted(uri)) return DownloadResult.Fail(FailReason.UntrustedUrl);
            var fileName = Path.GetFileName(asset.Name ?? "");
            if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return DownloadResult.Fail(FailReason.Download);

            dir = Path.Combine(Path.GetTempPath(), AppInfo.Name.Replace(" ", "") + "-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, fileName);

            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "application/octet-stream");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) { TryDelete(dir); return DownloadResult.Fail(FailReason.Download, "HTTP " + (int)resp.StatusCode); }

            // The download may be redirected; the final address has to be trusted too.
            var finalUri = resp.RequestMessage?.RequestUri;
            if (finalUri == null || !IsTrusted(finalUri)) { TryDelete(dir); return DownloadResult.Fail(FailReason.UntrustedUrl); }

            long total = resp.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : -1);
            long received = 0;
            string hex;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                var buf = new byte[81920];
                int n;
                progress?.Report(total > 0 ? 0 : -1);
                while ((n = await src.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    hash.AppendData(buf, 0, n);
                    received += n;
                    if (total > 0) progress?.Report(Math.Min(1.0, (double)received / total));
                }
                hex = Convert.ToHexString(hash.GetHashAndReset());
            }

            if (total > 0 && received != total) { TryDelete(dir); return DownloadResult.Fail(FailReason.Download); }
            if (asset.Sha256 != null && !hex.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(dir);
                return DownloadResult.Fail(FailReason.Verify);
            }
            progress?.Report(1.0);

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = dir });
            }
            catch (Exception ex)
            {
                TryDelete(dir);
                return DownloadResult.Fail(FailReason.Start, ex.Message);
            }
            return DownloadResult.Ok;
        }
        catch (OperationCanceledException) { TryDelete(dir); return DownloadResult.Cancel; }
        catch (Exception ex) { TryDelete(dir); return DownloadResult.Fail(FailReason.Download, ex.Message); }
    }

    static void TryDelete(string? dir)
    {
        try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }
}
