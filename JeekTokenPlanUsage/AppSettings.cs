using System.Text.Json;
using JeekTools;
using System.Text.Json.Serialization;

namespace JeekTokenPlanUsage;

/// Legacy icon display mode retained only for one-shot migration from older
/// settings.json files that stored a global None / Single / Double choice.
public enum IconDisplayMode
{
    None = 0,
    Single = 1,
    Double = 2,
}

/// Canonical icon slot identifiers for each provider's actual quota windows.
internal static class ProviderIconIds
{
    public const string Claude5h = "5h";
    public const string Claude7d = "7d";
    public const string Codex5h = "5h";
    public const string Codex7d = "7d";
    public const string CursorAuto = "auto";
    public const string CursorApi = "api";
    public const string AntigravityGemini5h = "gemini_5h";
    public const string AntigravityGemini7d = "gemini_7d";
    public const string AntigravityClaudeGpt5h = "claude_gpt_5h";
    public const string AntigravityClaudeGpt7d = "claude_gpt_7d";
    public const string Grok7d = "7d";

    public static readonly IReadOnlyList<string> AllProviders =
        new[] { "claude", "codex", "cursor", "antigravity", "grok" };

    private static readonly IReadOnlyList<string> ClaudeOptions = new[] { Claude5h, Claude7d };
    private static readonly IReadOnlyList<string> CodexOptions = new[] { Codex5h, Codex7d };
    private static readonly IReadOnlyList<string> CursorOptions = new[] { CursorAuto, CursorApi };
    private static readonly IReadOnlyList<string> AntigravityOptions = new[]
    {
        AntigravityGemini5h,
        AntigravityGemini7d,
        AntigravityClaudeGpt5h,
        AntigravityClaudeGpt7d,
    };
    private static readonly IReadOnlyList<string> GrokOptions = new[] { Grok7d };

    public static IReadOnlyList<string> OptionsFor(string provider) => provider switch
    {
        "claude" => ClaudeOptions,
        "codex" => CodexOptions,
        "cursor" => CursorOptions,
        "antigravity" => AntigravityOptions,
        "grok" => GrokOptions,
        _ => throw new ArgumentException($"Unknown provider: {provider}"),
    };

    public static List<string> DefaultsFor(string provider, IconDisplayMode mode = IconDisplayMode.Double)
    {
        IReadOnlyList<string> options = OptionsFor(provider);
        return mode switch
        {
            IconDisplayMode.None => new List<string>(),
            IconDisplayMode.Single => provider == "cursor"
                ? new List<string> { CursorApi }
                : new List<string> { options[0] },
            _ => new List<string>(options),
        };
    }

    /// Normalizes a raw icon-id list to canonical slot order with duplicates
    /// and unknown ids removed. Expands legacy Antigravity aggregate ids ("5h", "7d")
    /// to both model-group slots so upgraded settings keep all matching icons.
    public static List<string> Normalize(string provider, IEnumerable<string>? raw)
    {
        IReadOnlyList<string> allowed = OptionsFor(provider);
        var result = new List<string>(allowed.Count);
        if (raw is null)
            return result;

        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? item in raw)
        {
            string normalized = item?.Trim().ToLowerInvariant() ?? string.Empty;
            if (provider == "antigravity")
            {
                if (normalized == "5h")
                {
                    selected.Add(AntigravityGemini5h);
                    selected.Add(AntigravityClaudeGpt5h);
                    continue;
                }
                if (normalized == "7d")
                {
                    selected.Add(AntigravityGemini7d);
                    selected.Add(AntigravityClaudeGpt7d);
                    continue;
                }
            }

            if (allowed.Contains(normalized, StringComparer.Ordinal))
                selected.Add(normalized);
        }

        foreach (string option in allowed)
        {
            if (selected.Contains(option))
                result.Add(option);
        }
        return result;
    }

    public static List<string> ParseStrict(string provider, IEnumerable<string> raw)
    {
        IReadOnlyList<string> allowed = OptionsFor(provider);
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? item in raw)
        {
            string normalized = item?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!allowed.Contains(normalized, StringComparer.Ordinal))
                throw new ArgumentException(
                    $"Unsupported icon '{item}' for provider '{provider}'. Allowed: {string.Join(", ", allowed)}.");
            selected.Add(normalized);
        }

        var result = new List<string>(allowed.Count);
        foreach (string option in allowed)
        {
            if (selected.Contains(option))
                result.Add(option);
        }
        return result;
    }

    /// Normalizes a persisted provider display order: keeps valid provider ids
    /// in the requested order (removing duplicates/unknowns) and appends any
    /// omitted known providers in canonical order.
    public static List<string> NormalizeProviderOrder(IEnumerable<string>? raw)
    {
        var result = new List<string>(AllProviders.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (raw is not null)
        {
            foreach (string? item in raw)
            {
                string normalized = item?.Trim().ToLowerInvariant() ?? string.Empty;
                if (AllProviders.Contains(normalized, StringComparer.Ordinal) && seen.Add(normalized))
                    result.Add(normalized);
            }
        }

        foreach (string provider in AllProviders)
        {
            if (seen.Add(provider))
                result.Add(provider);
        }
        return result;
    }

    /// Strict parser for MCP `set_provider_order`: rejects unknown or duplicate
    /// provider ids, then appends any omitted known providers in canonical order.
    public static List<string> ParseStrictProviderOrder(IEnumerable<string> raw)
    {
        var result = new List<string>(AllProviders.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? item in raw)
        {
            string normalized = item?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!AllProviders.Contains(normalized, StringComparer.Ordinal))
                throw new ArgumentException(
                    $"Unknown provider '{item}'. Allowed: {string.Join(", ", AllProviders)}.");
            if (!seen.Add(normalized))
                throw new ArgumentException($"Duplicate provider '{normalized}' in provider order.");
            result.Add(normalized);
        }

        foreach (string provider in AllProviders)
        {
            if (seen.Add(provider))
                result.Add(provider);
        }
        return result;
    }
}

/// How outbound HTTP traffic is routed.
///   System - follow the Windows system proxy (HttpClient.DefaultProxy); default.
///   Direct - ignore any proxy and connect straight out.
///   Custom - use the host/port/protocol configured below.
public enum ProxyMode
{
    System = 0,
    Direct = 1,
    Custom = 2,
}

/// Where roaming settings are stored. Machine-local settings always stay under
/// %LocalAppData%\JeekTokenPlanUsage\Config. Serialized names are part of the
/// on-disk settings format; maps to JeekTools.StorageLocation internally.
public enum SettingsStorageMode
{
    AppData = 0,
    Portable = 1,
    Custom = 2,
}

internal sealed class AppSettings
{
    private const string AppName = "JeekTokenPlanUsage";

    /// JeekTools path scheme: machine settings always live under
    /// %LocalAppData%\<App>\Config\settings.json; roaming settings live in the
    /// active storage location's Config dir; a Config folder next to the exe
    /// forces portable mode regardless of the saved mode.
    private static readonly SettingsStorage Storage = new(AppName);

    private string _roamingConfigDirectory = "";
    private string _roamingSettingsPath = "";
    private SettingsStorageMode _savedStorageMode = SettingsStorageMode.AppData;
    private MachineSettingsFile _machineBaseline = new();
    private RoamingSettingsFile _roamingBaseline = new();
    private bool _legacyIconModeNeedsMigration;

    public bool ShowClaude { get; set; } = true;
    public bool ShowCodex { get; set; } = true;
    public bool ShowCursor { get; set; } = true;
    public bool ShowAntigravity { get; set; } = true;
    public bool ShowGrok { get; set; } = true;

    /// Display order of providers in Settings, Details popup, Taskbar widget, and MCP output.
    public List<string> ProviderOrder { get; set; } = new(ProviderIconIds.AllProviders);

    /// Specific tray icon ids shown for each enabled provider.
    public List<string> ClaudeIcons { get; set; } = ProviderIconIds.DefaultsFor("claude");
    public List<string> CodexIcons { get; set; } = ProviderIconIds.DefaultsFor("codex");
    public List<string> CursorIcons { get; set; } = ProviderIconIds.DefaultsFor("cursor");
    public List<string> AntigravityIcons { get; set; } = ProviderIconIds.DefaultsFor("antigravity");
    public List<string> GrokIcons { get; set; } = ProviderIconIds.DefaultsFor("grok");

    /// Local runtime state: pausing one machine should not pause another
    /// machine when roaming settings are shared.
    public bool Paused { get; set; } = false;

    /// Base polling interval shared by all providers (minutes). Allowed:
    /// 1, 2, 3, 5, 10. Claude's poll may hit the messages-API fallback which
    /// costs real quota - 1 minute is available but burns quota fast; default
    /// is 5. Codex / Cursor / Grok endpoints are free, so they just inherit this.
    public int PollMinutes { get; set; } = 5;

    /// UI language override. Empty / null = follow system UI language, with
    /// English (the neutral resource) used for any culture without a satellite.
    /// Values match a resource culture name, e.g. "en", "zh-CN".
    public string Language { get; set; } = "";
    public string Theme { get; set; } = "system";

    /// Show a Windows toast when a usage window first crosses 80% or 95%.
    /// Each (window, threshold) only fires once per window cycle.
    public bool EnableThresholdNotifications { get; set; } = true;

    /// Local taskbar setting. Taskbar geometry and user layout are machine-bound.
    public bool ShowTaskbarWidget { get; set; } = false;

    /// Horizontal gap (device-independent px) between the widget's right edge
    /// and the tray notification area. Adjusted by dragging the widget.
    public int TaskbarWidgetOffset { get; set; } = 0;

    /// Legacy field retained only for one-shot migration from older
    /// settings.json files. New writes leave it at 0; see Load().
    public int ClaudePollMinutes { get; set; }

    /// Periodically check the GitHub `latest_release` artifact and, when newer
    /// than the local exe, silently relaunch into the updater script. Off-by-default
    /// auto-update would surprise users who installed manually, so the default
    /// is on - toggle from the tray menu to opt out.
    public bool AutoUpdate { get; set; } = true;

    /// Skip GitHub-mirror probing and download directly from github.com.
    /// Useful for users outside China where the mirrors are slower or
    /// occasionally unhealthy.
    public bool DisableMirrorDownload { get; set; } = false;

    /// How outbound HTTP requests are routed. Defaults to following the Windows
    /// system proxy so behavior matches a browser out of the box. See AppProxy,
    /// which reads these fields live so a tray-menu change applies immediately.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ProxyMode ProxyMode { get; set; } = ProxyMode.System;

    /// Custom-proxy protocol. "socks5" (default) or "http" (also covers the
    /// https CONNECT proxy). Only consulted when ProxyMode == Custom.
    public string ProxyProtocol { get; set; } = "socks5";

    /// Custom-proxy host. Defaults to localhost, the common case for a local
    /// Clash/V2Ray-style proxy. Only consulted when ProxyMode == Custom.
    public string ProxyHost { get; set; } = "127.0.0.1";

    /// Custom-proxy port. Only consulted when ProxyMode == Custom.
    public int ProxyPort { get; set; } = 7890;

    [JsonIgnore]
    public SettingsStorageMode StorageMode { get; private set; } = SettingsStorageMode.AppData;

    /// Custom storage root selected by the user. This path does not include the
    /// trailing Config segment; SettingsStorage.ResolveConfigRoot appends it.
    [JsonIgnore]
    public string CustomStorageRoot { get; private set; } = "";

    [JsonIgnore]
    public string RoamingConfigDirectory => _roamingConfigDirectory;

    [JsonIgnore]
    public string RoamingSettingsPath => _roamingSettingsPath;

    public static string PortableConfigPath => Storage.ProgramConfigDir;

    /// Machine settings used to live in local-settings.json before the move to
    /// the JeekTools SettingsStorage layout (settings.json in the same dir).
    private static string LegacyMachineSettingsPath =>
        Path.Combine(Storage.LocalConfigDir, "local-settings.json");

    /// Pre-split releases kept one flat settings.json directly under
    /// %AppData%\JeekTokenPlanUsage (no Config segment).
    private static string LegacySettingsPath =>
        Path.Combine(Storage.RoamingDir, "settings.json");

    private static StorageLocation ToLocation(SettingsStorageMode mode) => mode switch
    {
        SettingsStorageMode.Portable => StorageLocation.ProgramDirectory,
        SettingsStorageMode.Custom => StorageLocation.CustomDirectory,
        _ => StorageLocation.UserDirectory,
    };

    private static SettingsStorageMode FromLocation(StorageLocation location) => location switch
    {
        StorageLocation.ProgramDirectory => SettingsStorageMode.Portable,
        StorageLocation.CustomDirectory => SettingsStorageMode.Custom,
        _ => SettingsStorageMode.AppData,
    };

    /// Where the roaming Config directory would live under the given mode.
    /// Used by the storage menu to show the target path before switching.
    public string PreviewConfigRoot(SettingsStorageMode mode, string? customRoot = null) =>
        Storage.ResolveConfigRoot(
            ToLocation(mode),
            string.IsNullOrWhiteSpace(customRoot) ? CustomStorageRoot : customRoot.Trim());

    public bool IsProviderEnabled(string provider) => provider switch
    {
        "claude" => ShowClaude,
        "codex" => ShowCodex,
        "cursor" => ShowCursor,
        "antigravity" => ShowAntigravity,
        "grok" => ShowGrok,
        _ => throw new ArgumentException($"Unknown provider: {provider}"),
    };

    public void SetProviderEnabled(string provider, bool enabled)
    {
        switch (provider)
        {
            case "claude": ShowClaude = enabled; break;
            case "codex": ShowCodex = enabled; break;
            case "cursor": ShowCursor = enabled; break;
            case "antigravity": ShowAntigravity = enabled; break;
            case "grok": ShowGrok = enabled; break;
            default: throw new ArgumentException($"Unknown provider: {provider}");
        }
    }

    public IReadOnlyList<string> GetProviderIcons(string provider) => provider switch
    {
        "claude" => ClaudeIcons,
        "codex" => CodexIcons,
        "cursor" => CursorIcons,
        "antigravity" => AntigravityIcons,
        "grok" => GrokIcons,
        _ => throw new ArgumentException($"Unknown provider: {provider}"),
    };

    public void SetProviderIcons(string provider, IEnumerable<string>? icons)
    {
        List<string> normalized = ProviderIconIds.Normalize(provider, icons);
        switch (provider)
        {
            case "claude": ClaudeIcons = normalized; break;
            case "codex": CodexIcons = normalized; break;
            case "cursor": CursorIcons = normalized; break;
            case "antigravity": AntigravityIcons = normalized; break;
            case "grok": GrokIcons = normalized; break;
            default: throw new ArgumentException($"Unknown provider: {provider}");
        }
    }

    public IReadOnlyList<string> GetEffectiveProviderIcons(string provider) =>
        IsProviderEnabled(provider)
            ? GetProviderIcons(provider)
            : Array.Empty<string>();

    /// Build the proxy URI from the custom fields, or null when they don't form
    /// a usable proxy (empty host / out-of-range port) so the caller falls back
    /// to a direct connection rather than throwing.
    public Uri? BuildCustomProxyUri()
    {
        if (string.IsNullOrWhiteSpace(ProxyHost) || ProxyPort is <= 0 or > 65535)
            return null;
        string scheme = ProxyProtocol?.Trim().ToLowerInvariant() switch
        {
            "socks5" or "socks" => "socks5",
            _ => "http",
        };
        return Uri.TryCreate($"{scheme}://{ProxyHost.Trim()}:{ProxyPort}", UriKind.Absolute, out Uri? uri)
            ? uri
            : null;
    }

    [JsonIgnore]
    public bool RunAtStartup
    {
        get => StartupRegistration.Enabled;
        set => StartupRegistration.Enabled = value;
    }

    /// Side-effect-free read of just the Language field, used at startup before
    /// any WinForms code (and before any provider credential probing in Load).
    /// Returns "" when the file is missing or unreadable - caller treats empty
    /// as "follow system UI culture".
    public static string PeekLanguage()
    {
        MachineSettingsFile machine = LoadMachineSettings();
        string settingsPath = Storage.ResolveSettingsPath(
            ResolveEffectiveLocation(machine), machine.CustomStorageRoot);
        return PeekLanguageFromPath(settingsPath)
            ?? PeekLanguageFromPath(LegacySettingsPath)
            ?? "";
    }

    internal static string NormalizeTheme(string? theme) => theme?.ToLowerInvariant() switch
    {
        "light" => "light", "dark" => "dark", _ => "system",
    };

    public static string PeekTheme()
    {
        MachineSettingsFile machine = LoadMachineSettings();
        string path = Storage.ResolveSettingsPath(ResolveEffectiveLocation(machine), machine.CustomStorageRoot);
        return JsonSettingsFile.TryLoad(path, out RoamingSettingsFile roaming)
            ? NormalizeTheme(roaming.Theme) : "system";
    }

    public static AppSettings Load()
    {
        MachineSettingsFile machine = LoadMachineSettings();
        StorageLocation effectiveLocation = ResolveEffectiveLocation(machine);
        string roamingSettingsPath = Storage.ResolveSettingsPath(effectiveLocation, machine.CustomStorageRoot);
        string roamingConfigDirectory = Path.GetDirectoryName(roamingSettingsPath)!;

        bool machineFileMissing = !File.Exists(Storage.MachineSettingsPath);
        bool shouldSave = machineFileMissing;

        bool loadedRoaming = JsonSettingsFile.TryLoad(roamingSettingsPath, out RoamingSettingsFile roaming);
        bool loadedFromLegacy = false;
        if (!loadedRoaming)
        {
            loadedFromLegacy = JsonSettingsFile.TryLoad(LegacySettingsPath, out RoamingSettingsFile legacyRoaming)
                && File.Exists(LegacySettingsPath);
            if (loadedFromLegacy)
                roaming = legacyRoaming;
            shouldSave = true;
        }

        if (!loadedRoaming && !loadedFromLegacy)
        {
            roaming = new RoamingSettingsFile
            {
                ShowClaude = ClaudeUsageProvider.HasLocalCredentials(),
                ShowCodex = CodexUsageProvider.HasLocalCredentials(),
                ShowCursor = CursorUsageProvider.HasLocalCredentials(),
                ShowAntigravity = AntigravityUsageProvider.HasLocalCredentials(),
                ShowGrok = GrokUsageProvider.HasLocalCredentials(),
            };
        }

        // The legacy flat file carried machine-bound fields too; adopt them the
        // first time the split machine file is created.
        if (machineFileMissing && loadedFromLegacy
            && !File.Exists(LegacyMachineSettingsPath)
            && JsonSettingsFile.TryLoad(LegacySettingsPath, out MachineSettingsFile legacyMachine))
        {
            legacyMachine.StorageMode = machine.StorageMode;
            legacyMachine.CustomStorageRoot = machine.CustomStorageRoot;
            machine = legacyMachine;
        }

        var settings = new AppSettings();
        settings.ApplyRoamingSettings(roaming);
        settings.ApplyMachineSettings(machine);
        settings.SetStorage(machine, FromLocation(effectiveLocation), roamingConfigDirectory, roamingSettingsPath);
        settings._machineBaseline = JsonSettingsFile.Clone(machine);
        settings._roamingBaseline = JsonSettingsFile.Clone(roaming);
        shouldSave |= settings.NormalizeLegacyFields();
        if (shouldSave)
            settings.Save();

        // Once the new-layout machine file exists the legacy one is dead weight.
        if (machineFileMissing && File.Exists(Storage.MachineSettingsPath))
            try { File.Delete(LegacyMachineSettingsPath); } catch { }

        return settings;
    }

    public bool ReloadRoamingFromDisk()
    {
        // A roaming-file event must not reload or overwrite unrelated machine state.
        if (!JsonSettingsFile.TryLoad(_roamingSettingsPath, out RoamingSettingsFile roaming)
            && File.Exists(_roamingSettingsPath))
        {
            Log.Warn("Settings reload skipped: roaming settings are unreadable or invalid.");
            return false;
        }
        NormalizeRoamingFile(roaming);
        bool changed = JsonSettingsFile.Serialize(roaming) != JsonSettingsFile.Serialize(RoamingSettingsFile.From(this));
        _roamingBaseline = JsonSettingsFile.Clone(roaming);
        if (changed)
        {
            ApplyRoamingSettings(roaming);
            NormalizeLegacyFields();
        }
        return changed;
    }

    /// Switches the roaming storage mode. When moveFiles is true the whole
    /// Config directory is moved (same-volume rename, cross-volume copy
    /// fallback) via SettingsStorage.MoveConfigRoot; leaving portable mode
    /// always moves, because a Config dir next to the exe would force portable
    /// mode again on next start. Throws on failure - callers surface the error.
    public void SwitchStorageMode(SettingsStorageMode mode, string? customRoot = null, bool moveFiles = true)
    {
        if (mode == SettingsStorageMode.Custom)
        {
            string root = string.IsNullOrWhiteSpace(customRoot) ? CustomStorageRoot : customRoot;
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException("A custom settings folder is required.");
            customRoot = root.Trim();
        }

        string oldRoamingConfigDirectory = _roamingConfigDirectory;
        bool leavingPortable = StorageMode == SettingsStorageMode.Portable
            && mode != SettingsStorageMode.Portable;

        string effectiveCustomRoot = mode == SettingsStorageMode.Custom ? customRoot! : CustomStorageRoot;
        string newRoamingConfigDirectory = Storage.ResolveConfigRoot(ToLocation(mode), effectiveCustomRoot);
        string newRoamingSettingsPath = Storage.ResolveSettingsPath(ToLocation(mode), effectiveCustomRoot);

        RoamingSettingsFile? destinationSettings = null;
        if (!moveFiles && !leavingPortable)
        {
            if (!JsonSettingsFile.TryLoad(newRoamingSettingsPath, out RoamingSettingsFile destination)
                && File.Exists(newRoamingSettingsPath))
                throw new IOException("Destination settings are unreadable or invalid.");
            destinationSettings = destination;
        }

        if (!SamePath(oldRoamingConfigDirectory, newRoamingConfigDirectory)
            && (moveFiles || leavingPortable))
        {
            SettingsStorage.MoveConfigRoot(oldRoamingConfigDirectory, newRoamingConfigDirectory);
        }
        else
        {
            // Portable mode is detected by the directory's existence, so it must
            // exist even when the user chose to leave old files behind.
            Directory.CreateDirectory(newRoamingConfigDirectory);
        }

        _savedStorageMode = mode;
        StorageMode = mode;
        if (mode == SettingsStorageMode.Custom)
            CustomStorageRoot = customRoot!;
        _roamingConfigDirectory = newRoamingConfigDirectory;
        _roamingSettingsPath = newRoamingSettingsPath;
        if (!moveFiles && !leavingPortable)
        {
            // Use the destination's settings without copying the previous preferences over it.
            NormalizeRoamingFile(destinationSettings!);
            ApplyRoamingSettings(destinationSettings!);
            _roamingBaseline = JsonSettingsFile.Clone(destinationSettings!);
            if (!SaveMachine()) throw new IOException("Could not save the storage location.");
        }
        else if (!Save()) throw new IOException("Could not save settings after migration.");
    }

    private bool SaveMachine()
    {
        bool saved = JsonSettingsFile.TryMergeAndWrite(Storage.MachineSettingsPath, _machineBaseline,
            CaptureMachineSettings(), static _ => { }, false, out MachineSettingsFile merged);
        if (saved) _machineBaseline = merged;
        return saved;
    }

    public bool Save()
    {
        bool machineSaved = SaveMachine();
        bool roamingSaved = JsonSettingsFile.TryMergeAndWrite(_roamingSettingsPath, _roamingBaseline,
            RoamingSettingsFile.From(this), NormalizeRoamingFile, !File.Exists(_roamingSettingsPath), out RoamingSettingsFile merged);
        if (roamingSaved) _roamingBaseline = merged;
        if (!machineSaved || !roamingSaved) Log.Warn("Could not persist all settings files.");
        return machineSaved && roamingSaved;
    }

    private static string? PeekLanguageFromPath(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty(nameof(Language), out var el)
                && el.ValueKind == JsonValueKind.String
                ? el.GetString() ?? ""
                : "";
        }
        catch
        {
            return "";
        }
    }

    private static MachineSettingsFile LoadMachineSettings()
    {
        if (!JsonSettingsFile.TryLoad(Storage.MachineSettingsPath, out MachineSettingsFile machine)
            && JsonSettingsFile.TryLoad(LegacyMachineSettingsPath, out MachineSettingsFile legacy))
            machine = legacy;

        if (machine.StorageMode == SettingsStorageMode.Custom
            && string.IsNullOrWhiteSpace(machine.CustomStorageRoot))
            machine.StorageMode = SettingsStorageMode.AppData;
        return machine;
    }

    private static StorageLocation ResolveEffectiveLocation(MachineSettingsFile machine) =>
        Storage.ResolveEffectiveLocation(ToLocation(machine.StorageMode));

    private void ApplyRoamingSettings(RoamingSettingsFile roaming)
    {
        ShowClaude = roaming.ShowClaude;
        ShowCodex = roaming.ShowCodex;
        ShowCursor = roaming.ShowCursor;
        ShowAntigravity = roaming.ShowAntigravity;
        ShowGrok = roaming.ShowGrok;
        ProviderOrder = ProviderIconIds.NormalizeProviderOrder(roaming.ProviderOrder);

        IconDisplayMode fallbackMode = roaming.IconMode ?? IconDisplayMode.Double;
        List<string> claudeIcons = ResolveIcons("claude", roaming.ClaudeIcons, fallbackMode);
        List<string> codexIcons = ResolveIcons("codex", roaming.CodexIcons, fallbackMode);
        List<string> cursorIcons = ResolveIcons("cursor", roaming.CursorIcons, fallbackMode);
        List<string> antigravityIcons = ResolveIcons("antigravity", roaming.AntigravityIcons, fallbackMode);
        List<string> grokIcons = ResolveIcons("grok", roaming.GrokIcons, fallbackMode);

        _legacyIconModeNeedsMigration = roaming.IconMode.HasValue
            || IconListChanged(roaming.ClaudeIcons, claudeIcons)
            || IconListChanged(roaming.CodexIcons, codexIcons)
            || IconListChanged(roaming.CursorIcons, cursorIcons)
            || IconListChanged(roaming.AntigravityIcons, antigravityIcons)
            || IconListChanged(roaming.GrokIcons, grokIcons);

        ClaudeIcons = claudeIcons;
        CodexIcons = codexIcons;
        CursorIcons = cursorIcons;
        AntigravityIcons = antigravityIcons;
        GrokIcons = grokIcons;

        PollMinutes = roaming.PollMinutes;
        Language = roaming.Language;
        Theme = NormalizeTheme(roaming.Theme);
        EnableThresholdNotifications = roaming.EnableThresholdNotifications;
        ClaudePollMinutes = roaming.ClaudePollMinutes;
        AutoUpdate = roaming.AutoUpdate;
        DisableMirrorDownload = roaming.DisableMirrorDownload;
    }

    private static bool IconListChanged(List<string>? configured, List<string> normalized) =>
        configured is null || !configured.SequenceEqual(normalized, StringComparer.Ordinal);

    private static List<string> ResolveIcons(string provider, List<string>? configured, IconDisplayMode fallbackMode) =>
        configured is null
            ? ProviderIconIds.DefaultsFor(provider, fallbackMode)
            : ProviderIconIds.Normalize(provider, configured);

    private static void NormalizeRoamingFile(RoamingSettingsFile roaming)
    {
        roaming.ProviderOrder = ProviderIconIds.NormalizeProviderOrder(roaming.ProviderOrder);
        IconDisplayMode fallbackMode = roaming.IconMode ?? IconDisplayMode.Double;
        roaming.ClaudeIcons = ResolveIcons("claude", roaming.ClaudeIcons, fallbackMode);
        roaming.CodexIcons = ResolveIcons("codex", roaming.CodexIcons, fallbackMode);
        roaming.CursorIcons = ResolveIcons("cursor", roaming.CursorIcons, fallbackMode);
        roaming.AntigravityIcons = ResolveIcons("antigravity", roaming.AntigravityIcons, fallbackMode);
        roaming.GrokIcons = ResolveIcons("grok", roaming.GrokIcons, fallbackMode);
        roaming.IconMode = null;
    }

    private void ApplyMachineSettings(MachineSettingsFile machine)
    {
        Paused = machine.Paused;
        ShowTaskbarWidget = machine.ShowTaskbarWidget;
        TaskbarWidgetOffset = machine.TaskbarWidgetOffset;
        ProxyMode = machine.ProxyMode;
        ProxyProtocol = string.IsNullOrWhiteSpace(machine.ProxyProtocol) ? "socks5" : machine.ProxyProtocol;
        ProxyHost = string.IsNullOrWhiteSpace(machine.ProxyHost) ? "127.0.0.1" : machine.ProxyHost;
        ProxyPort = machine.ProxyPort is > 0 and <= 65535 ? machine.ProxyPort : 7890;
    }

    private MachineSettingsFile CaptureMachineSettings() => new()
    {
        StorageMode = _savedStorageMode,
        CustomStorageRoot = CustomStorageRoot,
        Paused = Paused,
        ShowTaskbarWidget = ShowTaskbarWidget,
        TaskbarWidgetOffset = TaskbarWidgetOffset,
        ProxyMode = ProxyMode,
        ProxyProtocol = ProxyProtocol,
        ProxyHost = ProxyHost,
        ProxyPort = ProxyPort,
    };

    private void SetStorage(
        MachineSettingsFile machine,
        SettingsStorageMode effectiveMode,
        string roamingConfigDirectory,
        string roamingSettingsPath)
    {
        _savedStorageMode = machine.StorageMode;
        StorageMode = effectiveMode;
        CustomStorageRoot = machine.CustomStorageRoot ?? "";
        _roamingConfigDirectory = roamingConfigDirectory;
        _roamingSettingsPath = roamingSettingsPath;
    }

    private bool NormalizeLegacyFields()
    {
        bool changed = false;
        if (PollMinutes == 0)
        {
            PollMinutes = ClaudePollMinutes > 0 ? ClaudePollMinutes : 5;
            changed = true;
        }
        if (ClaudePollMinutes != 0)
        {
            ClaudePollMinutes = 0;
            changed = true;
        }
        if (_legacyIconModeNeedsMigration)
        {
            _legacyIconModeNeedsMigration = false;
            changed = true;
        }
        return changed;
    }

    private static bool SamePath(string left, string right)
    {
        string Normalize(string path) =>
            Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
    }

    /// Parses a roaming settings JSON payload into an isolated AppSettings instance
    /// (with legacy IconMode migration applied) for Debug MCP verification.
    internal static AppSettings FromRoamingJsonForProbe(string json)
    {
        RoamingSettingsFile roaming = JsonSerializer.Deserialize<RoamingSettingsFile>(
            json, JsonSettingsFile.JsonOptions) ?? new RoamingSettingsFile();
        var settings = new AppSettings();
        settings.ApplyRoamingSettings(roaming);
        settings.NormalizeLegacyFields();
        return settings;
    }

    private sealed class MachineSettingsFile
    {
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public SettingsStorageMode StorageMode { get; set; } = SettingsStorageMode.AppData;
        public string CustomStorageRoot { get; set; } = "";
        public bool Paused { get; set; } = false;
        public bool ShowTaskbarWidget { get; set; } = false;
        public int TaskbarWidgetOffset { get; set; } = 0;

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public ProxyMode ProxyMode { get; set; } = ProxyMode.System;
        public string ProxyProtocol { get; set; } = "socks5";
        public string ProxyHost { get; set; } = "127.0.0.1";
        public int ProxyPort { get; set; } = 7890;
    }

    private sealed class RoamingSettingsFile
    {
        public bool ShowClaude { get; set; } = true;
        public bool ShowCodex { get; set; } = true;
        public bool ShowCursor { get; set; } = true;
        public bool ShowAntigravity { get; set; } = true;
        public bool ShowGrok { get; set; } = true;
        public List<string>? ProviderOrder { get; set; }

        public List<string>? ClaudeIcons { get; set; }
        public List<string>? CodexIcons { get; set; }
        public List<string>? CursorIcons { get; set; }
        public List<string>? AntigravityIcons { get; set; }
        public List<string>? GrokIcons { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IconDisplayMode? IconMode { get; set; }
        public int PollMinutes { get; set; } = 5;
        public string Language { get; set; } = "";
        public string Theme { get; set; } = "system";
        public bool EnableThresholdNotifications { get; set; } = true;
        public int ClaudePollMinutes { get; set; }
        public bool AutoUpdate { get; set; } = true;
        public bool DisableMirrorDownload { get; set; } = false;

        public static RoamingSettingsFile From(AppSettings settings) => new()
        {
            ShowClaude = settings.ShowClaude,
            ShowCodex = settings.ShowCodex,
            ShowCursor = settings.ShowCursor,
            ShowAntigravity = settings.ShowAntigravity,
            ShowGrok = settings.ShowGrok,
            ProviderOrder = ProviderIconIds.NormalizeProviderOrder(settings.ProviderOrder),
            ClaudeIcons = ProviderIconIds.Normalize("claude", settings.ClaudeIcons),
            CodexIcons = ProviderIconIds.Normalize("codex", settings.CodexIcons),
            CursorIcons = ProviderIconIds.Normalize("cursor", settings.CursorIcons),
            AntigravityIcons = ProviderIconIds.Normalize("antigravity", settings.AntigravityIcons),
            GrokIcons = ProviderIconIds.Normalize("grok", settings.GrokIcons),
            IconMode = null,
            PollMinutes = settings.PollMinutes,
            Language = settings.Language,
            Theme = settings.Theme,
            EnableThresholdNotifications = settings.EnableThresholdNotifications,
            ClaudePollMinutes = 0,
            AutoUpdate = settings.AutoUpdate,
            DisableMirrorDownload = settings.DisableMirrorDownload,
        };
    }
}
