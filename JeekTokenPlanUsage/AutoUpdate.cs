using System.Reflection;
using JeekTools.Update;

namespace JeekTokenPlanUsage;

public enum UpdateCheckOutcome
{
    Available,
    UpToDate,
    Failed,
}

/// Unified auto-update wrapper over JeekTools.Update.AppUpdateClient:
/// single-integer Git commit count version (0 = dev), fixed CNB + GitHub `latest` channel,
/// and EXE `--apply-update` self-replacement.
public static class AutoUpdate
{
    public const string RepoUrl = "https://github.com/tifish/JeekTokenPlanUsage";
    public const string GitHubRepo = "tifish/JeekTokenPlanUsage";
    public const string CnbRepo = "tifish-dev/JeekTokenPlanUsage";
    public const string ReleaseTag = "latest";
    public const string ManifestFileName = "latest.json";
    public const string PackageFileName = "JeekTokenPlanUsage-win-x64.zip";

    private static readonly string[] PreservedDirectories = ["config/", "logs/"];

    private static readonly bool IsDebugBuild =
#if DEBUG
        true;
#else
        false;
#endif

    public static string UpdateRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JeekTokenPlanUsage",
        "Update");

    public static string PreferredSourceCachePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JeekTokenPlanUsage",
        "update-source.json");

    private static readonly IReadOnlyList<UpdateSource> DefaultSources = UpdateSources.ForGitHubAndCnb(
        githubRepo: GitHubRepo,
        cnbRepo: CnbRepo,
        releaseTag: ReleaseTag,
        manifestFileName: ManifestFileName,
        packageFileName: PackageFileName);

    public static int LocalBuild { get; } = UpdateVersion.ReadEntryAssemblyMajor();

    private static readonly AppUpdateClient Client = new(new UpdateOptions
    {
        Sources = DefaultSources,
        AppExeName = "JeekTokenPlanUsage.exe",
        StagingRoot = UpdateRoot,
        PreferredSourceCachePath = PreferredSourceCachePath,
        UserAgent = $"JeekTokenPlanUsage/{LocalBuild}",
        ManifestTimeout = TimeSpan.FromSeconds(8),
        ManifestRetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)],
        Disabled = IsDebugBuild,
    });

    private static UpdateCheckResult? _lastCheck;

    internal static Task<(ReleaseManifest Manifest, UpdateSource Source)> ProbeManifestAsync() =>
        Client.FetchManifestAsync();

    public static int LocalCommitCount => LocalBuild;
    public static int RemoteCommitCount { get; private set; }
    public static string FailureReason { get; private set; } = "";
    public static DateTimeOffset? BuildTime { get; } = UpdateVersion.ReadBuildTime(Assembly.GetEntryAssembly());
    public static string? BuildTimeText { get; } = UpdateVersion.FormatBuildTime(BuildTime);
    public static string DisplayVersion { get; } = UpdateVersion.FormatVersionDisplay(LocalBuild, BuildTime);
    public static bool IsDevBuild => UpdateVersion.IsDevVersion(LocalBuild);

    public static bool IsUpdatePayloadFile(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        foreach (var prefix in PreservedDirectories)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    public static void CleanUp() => Client.CleanUp(AppContext.BaseDirectory);

    public static async Task<UpdateCheckOutcome> HasUpdateAsync(CancellationToken cancellationToken = default)
    {
        FailureReason = "";
        if (IsDebugBuild)
            return UpdateCheckOutcome.UpToDate;

        try
        {
            var result = await Client.CheckAsync(allowDevCheck: false, cancellationToken).ConfigureAwait(false);
            _lastCheck = result;
            if (result is null)
            {
                RemoteCommitCount = LocalBuild;
                return UpdateCheckOutcome.UpToDate;
            }

            RemoteCommitCount = result.Manifest.Version;
            return UpdateCheckOutcome.Available;
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            return UpdateCheckOutcome.Failed;
        }
    }

    public static async Task<string?> DownloadAsync(bool disableMirror, CancellationToken cancellationToken = default)
    {
        FailureReason = "";
        if (_lastCheck is not { } check)
        {
            FailureReason = "No update check result available.";
            return null;
        }

        try
        {
            if (disableMirror)
            {
                var githubOnly = check.Sources
                    .Where(s => string.Equals(s.Name, UpdateSources.GitHubName, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (githubOnly.Length > 0)
                    check = check with { Sources = githubOnly };
            }

            var (stagedExe, _) = await Client.DownloadAndStageAsync(check, progress: null, cancellationToken).ConfigureAwait(false);
            return stagedExe;
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            return null;
        }
    }

    public static bool LaunchInstall(string stagedExePath)
    {
        if (IsDebugBuild)
        {
            FailureReason = "Auto-update install is disabled in Debug builds.";
            return false;
        }

        try
        {
            if (!SelfUpdateApplier.IsDirectoryWritable(AppContext.BaseDirectory))
            {
                FailureReason = $"Program directory is not writable: {AppContext.BaseDirectory}";
                return false;
            }

            Client.LaunchApplyUpdate(stagedExePath, AppContext.BaseDirectory);
            return true;
        }
        catch (Exception ex)
        {
            FailureReason = ex.Message;
            return false;
        }
    }
}
