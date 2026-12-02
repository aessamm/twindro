using System.Reflection;

namespace Twindro;

/// <summary>
/// Everything that identifies the app, in ONE place. Fill in the developer / repository fields when the app is
/// published: the About page and the updater read them, and an empty value simply hides the matching UI.
/// (static readonly rather than const so empty values do not trigger "unreachable code" warnings.)
/// </summary>
public static class AppInfo
{
    /// <summary>Display name: window title, title bar, About page, updater User-Agent.</summary>
    public static readonly string Name = "Twindro";

    public static readonly string Developer = "Ahmed Essam Elhabiby";
    public static readonly string Website = "";

    /// <summary>GitHub owner and repository that publish the releases, e.g. "someone" and "my-app".</summary>
    public static readonly string RepoOwner = "aessamm";
    public static readonly string RepoName = "twindro";

    /// <summary>major.minor.patch, from the assembly's informational version (set by &lt;Version&gt; in the csproj).</summary>
    public static string Version { get; } = ReadVersion();

    static bool HasRepo => RepoOwner.Length > 0 && RepoName.Length > 0;
    public static string RepoUrl => HasRepo ? $"https://github.com/{RepoOwner}/{RepoName}" : "";
    public static string IssuesUrl => HasRepo ? RepoUrl + "/issues" : "";
    public static string ReleasesUrl => HasRepo ? RepoUrl + "/releases" : "";

    static string ReadVersion()
    {
        try
        {
            var asm = typeof(AppInfo).Assembly;
            var raw = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? asm.GetName().Version?.ToString() ?? "1.0.0";
            int cut = raw.IndexOfAny(new[] { '+', '-' });
            if (cut >= 0) raw = raw[..cut];
            if (System.Version.TryParse(raw, out var v))
                return $"{Math.Max(v.Major, 0)}.{Math.Max(v.Minor, 0)}.{Math.Max(v.Build, 0)}";
        }
        catch { }
        return "1.0.0";
    }
}
