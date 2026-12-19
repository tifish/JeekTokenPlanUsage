using System.Globalization;
using Jeek.Avalonia.Localization;

namespace JeekTokenPlanUsage.Resources;

/// <summary>
/// Strongly-typed localization facade backed by <see cref="Localizer"/> and <c>Data\Languages.tab</c>.
/// </summary>
internal static class Strings
{
    private static bool _initialized;

    public static void Initialize(string languageCode)
    {
        if (!_initialized)
        {
            var tabPath = Path.Combine(AppContext.BaseDirectory, "Data", "Languages.tab");
            Localizer.SetLocalizer(new TabLocalizer(tabPath)
            {
                FallbackLanguage = "en",
                SyncCurrentUICulture = true,
            });
            _initialized = true;
        }

        ApplyLanguage(languageCode);
    }

    public static void ApplyLanguage(string languageCode)
    {
        var target = string.IsNullOrWhiteSpace(languageCode)
            ? Program.SystemUiCulture.Name
            : languageCode.Trim();

        if (string.IsNullOrEmpty(target))
            target = "en";

        Localizer.Language = target;

        try
        {
            var culture = string.IsNullOrWhiteSpace(languageCode)
                ? Program.SystemUiCulture
                : CultureInfo.GetCultureInfo(languageCode);
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException) { }
    }

    public static string Action_Move => Localizer.Get(LocKeys.Action_Move);
    public static string Action_UseLocation => Localizer.Get(LocKeys.Action_UseLocation);
    public static string Update_Ready => Localizer.Get(LocKeys.Update_Ready);
    public static string Update_Install => Localizer.Get(LocKeys.Update_Install);
    public static string Update_Later => Localizer.Get(LocKeys.Update_Later);
    public static string Menu_Theme => Localizer.Get(LocKeys.Menu_Theme);
    public static string Theme_System => Localizer.Get(LocKeys.Theme_System);
    public static string Theme_Light => Localizer.Get(LocKeys.Theme_Light);
    public static string Theme_Dark => Localizer.Get(LocKeys.Theme_Dark);
    public static string Menu_Pause => Localizer.Get(LocKeys.Menu_Pause);
    public static string Menu_RefreshNow => Localizer.Get(LocKeys.Menu_RefreshNow);
    public static string Menu_RunAtStartup => Localizer.Get(LocKeys.Menu_RunAtStartup);
    public static string Menu_Settings => Localizer.Get(LocKeys.Menu_Settings);
    public static string Settings_Title => Localizer.Get(LocKeys.Settings_Title);
    public static string Settings_TabGeneral => Localizer.Get(LocKeys.Settings_TabGeneral);
    public static string Settings_TabProviders => Localizer.Get(LocKeys.Settings_TabProviders);
    public static string Settings_TabNetwork => Localizer.Get(LocKeys.Settings_TabNetwork);
    public static string Settings_GeneralDescription => Localizer.Get(LocKeys.Settings_GeneralDescription);
    public static string Settings_NetworkSection => Localizer.Get(LocKeys.Settings_NetworkSection);
    public static string Settings_NetworkDescription => Localizer.Get(LocKeys.Settings_NetworkDescription);
    public static string Settings_StorageSection => Localizer.Get(LocKeys.Settings_StorageSection);
    public static string Settings_StorageDescription => Localizer.Get(LocKeys.Settings_StorageDescription);
    public static string Settings_DisableMirrorDownload => Localizer.Get(LocKeys.Settings_DisableMirrorDownload);
    public static string Settings_ProxyMode => Localizer.Get(LocKeys.Settings_ProxyMode);
    public static string Settings_StorageMode => Localizer.Get(LocKeys.Settings_StorageMode);
    public static string Settings_StorageFolder => Localizer.Get(LocKeys.Settings_StorageFolder);
    public static string Settings_StorageConfigPathLabel => Localizer.Get(LocKeys.Settings_StorageConfigPathLabel);
    public static string Settings_Browse => Localizer.Get(LocKeys.Settings_Browse);
    public static string Settings_ProxyHostRequired => Localizer.Get(LocKeys.Settings_ProxyHostRequired);
    public static string Settings_CustomStorageRequired => Localizer.Get(LocKeys.Settings_CustomStorageRequired);
    public static string DisplaySettings_Title => Localizer.Get(LocKeys.DisplaySettings_Title);
    public static string DisplaySettings_Description => Localizer.Get(LocKeys.DisplaySettings_Description);
    public static string DisplaySettings_ProviderColumn => Localizer.Get(LocKeys.DisplaySettings_ProviderColumn);
    public static string DisplaySettings_IconsColumn => Localizer.Get(LocKeys.DisplaySettings_IconsColumn);
    public static string DisplaySettings_HideAllIcons => Localizer.Get(LocKeys.DisplaySettings_HideAllIcons);
    public static string DisplaySettings_ShowAllIcons => Localizer.Get(LocKeys.DisplaySettings_ShowAllIcons);
    public static string DisplaySettings_Ok => Localizer.Get(LocKeys.DisplaySettings_Ok);
    public static string DisplaySettings_Cancel => Localizer.Get(LocKeys.DisplaySettings_Cancel);
    public static string IconLabel_Session => Localizer.Get(LocKeys.IconLabel_Session);
    public static string IconLabel_Weekly => Localizer.Get(LocKeys.IconLabel_Weekly);
    public static string IconLabel_Gemini5h => Localizer.Get(LocKeys.IconLabel_Gemini5h);
    public static string IconLabel_GeminiWeekly => Localizer.Get(LocKeys.IconLabel_GeminiWeekly);
    public static string IconLabel_ClaudeGpt5h => Localizer.Get(LocKeys.IconLabel_ClaudeGpt5h);
    public static string IconLabel_ClaudeGptWeekly => Localizer.Get(LocKeys.IconLabel_ClaudeGptWeekly);
    public static string Menu_RefreshInterval => Localizer.Get(LocKeys.Menu_RefreshInterval);
    public static string Menu_Language => Localizer.Get(LocKeys.Menu_Language);
    public static string Menu_LanguageAuto => Localizer.Get(LocKeys.Menu_LanguageAuto);
    public static string Menu_EnableNotifications => Localizer.Get(LocKeys.Menu_EnableNotifications);
    public static string Menu_ShowTaskbarWidget => Localizer.Get(LocKeys.Menu_ShowTaskbarWidget);
    public static string Menu_StorageMode => Localizer.Get(LocKeys.Menu_StorageMode);
    public static string Menu_StorageAppData => Localizer.Get(LocKeys.Menu_StorageAppData);
    public static string Menu_StoragePortable => Localizer.Get(LocKeys.Menu_StoragePortable);
    public static string Menu_StorageCustom => Localizer.Get(LocKeys.Menu_StorageCustom);
    public static string Menu_StorageChooseCustom => Localizer.Get(LocKeys.Menu_StorageChooseCustom);
    public static string Menu_OpenLog => Localizer.Get(LocKeys.Menu_OpenLog);
    public static string Menu_CheckForUpdates => Localizer.Get(LocKeys.Menu_CheckForUpdates);
    public static string Menu_AutoUpdate => Localizer.Get(LocKeys.Menu_AutoUpdate);
    public static string Menu_About => Localizer.Get(LocKeys.Menu_About);
    public static string Menu_Exit => Localizer.Get(LocKeys.Menu_Exit);
    public static string Menu_Proxy => Localizer.Get(LocKeys.Menu_Proxy);
    public static string Menu_ProxySystem => Localizer.Get(LocKeys.Menu_ProxySystem);
    public static string Menu_ProxyDirect => Localizer.Get(LocKeys.Menu_ProxyDirect);
    public static string Menu_ProxyCustom => Localizer.Get(LocKeys.Menu_ProxyCustom);
    public static string Menu_ProxyCustomSettings => Localizer.Get(LocKeys.Menu_ProxyCustomSettings);
    public static string Proxy_DialogTitle => Localizer.Get(LocKeys.Proxy_DialogTitle);
    public static string Proxy_Protocol => Localizer.Get(LocKeys.Proxy_Protocol);
    public static string Proxy_Host => Localizer.Get(LocKeys.Proxy_Host);
    public static string Proxy_Port => Localizer.Get(LocKeys.Proxy_Port);
    public static string Proxy_Cancel => Localizer.Get(LocKeys.Proxy_Cancel);
    public static string Storage_SelectCustomFolder => Localizer.Get(LocKeys.Storage_SelectCustomFolder);
    public static string Storage_SwitchFailedFormat => Localizer.Get(LocKeys.Storage_SwitchFailedFormat);
    public static string Storage_MoveConfigTitle => Localizer.Get(LocKeys.Storage_MoveConfigTitle);
    public static string Storage_MoveConfigFormat => Localizer.Get(LocKeys.Storage_MoveConfigFormat);
    public static string Storage_PortableMustMove => Localizer.Get(LocKeys.Storage_PortableMustMove);
    public static string About_VersionFormat => Localizer.Get(LocKeys.About_VersionFormat);
    public static string About_DevBuild => Localizer.Get(LocKeys.About_DevBuild);
    public static string About_ProjectLink => Localizer.Get(LocKeys.About_ProjectLink);
    public static string Update_FoundTitle => Localizer.Get(LocKeys.Update_FoundTitle);
    public static string Update_FoundBodyFormat => Localizer.Get(LocKeys.Update_FoundBodyFormat);
    public static string Update_NoneTitle => Localizer.Get(LocKeys.Update_NoneTitle);
    public static string Update_NoneBody => Localizer.Get(LocKeys.Update_NoneBody);
    public static string Update_CheckFailed => Localizer.Get(LocKeys.Update_CheckFailed);
    public static string Update_FailedFormat => Localizer.Get(LocKeys.Update_FailedFormat);
    public static string Notify_Title => Localizer.Get(LocKeys.Notify_Title);
    public static string Notify_BodyFormat => Localizer.Get(LocKeys.Notify_BodyFormat);
    public static string Tray_Loading => Localizer.Get(LocKeys.Tray_Loading);
    public static string Tray_PausedSuffix => Localizer.Get(LocKeys.Tray_PausedSuffix);
    public static string Tray_NoData => Localizer.Get(LocKeys.Tray_NoData);
    public static string Tray_ResetFormat => Localizer.Get(LocKeys.Tray_ResetFormat);
    public static string Tray_WeeklyLabel => Localizer.Get(LocKeys.Tray_WeeklyLabel);
    public static string Interval_MinutesFormat => Localizer.Get(LocKeys.Interval_MinutesFormat);
    public static string Interval_HoursFormat => Localizer.Get(LocKeys.Interval_HoursFormat);
    public static string Error_FetchUsage => Localizer.Get(LocKeys.Error_FetchUsage);
    public static string Error_NetworkFormat => Localizer.Get(LocKeys.Error_NetworkFormat);
    public static string Error_ParseFormat => Localizer.Get(LocKeys.Error_ParseFormat);
    public static string Error_RateLimit429 => Localizer.Get(LocKeys.Error_RateLimit429);
    public static string Claude_ReadCredFailed => Localizer.Get(LocKeys.Claude_ReadCredFailed);
    public static string Claude_TokenInvalid => Localizer.Get(LocKeys.Claude_TokenInvalid);
    public static string Claude_TokenInvalidFormat => Localizer.Get(LocKeys.Claude_TokenInvalidFormat);
    public static string Claude_AuthRequiredTitle => Localizer.Get(LocKeys.Claude_AuthRequiredTitle);
    public static string Claude_AuthRequiredBody => Localizer.Get(LocKeys.Claude_AuthRequiredBody);
    public static string Claude_CredNotFound => Localizer.Get(LocKeys.Claude_CredNotFound);
    public static string Claude_CredMissingToken => Localizer.Get(LocKeys.Claude_CredMissingToken);
    public static string Claude_ReadCredFailedFormat => Localizer.Get(LocKeys.Claude_ReadCredFailedFormat);
    public static string Claude_MessagesNoHeaderFormat => Localizer.Get(LocKeys.Claude_MessagesNoHeaderFormat);
    public static string Claude_MessagesFallbackFailed => Localizer.Get(LocKeys.Claude_MessagesFallbackFailed);
    public static string Codex_CurlNotFound => Localizer.Get(LocKeys.Codex_CurlNotFound);
    public static string Codex_ReadCredFailed => Localizer.Get(LocKeys.Codex_ReadCredFailed);
    public static string Codex_CurlFailedFormat => Localizer.Get(LocKeys.Codex_CurlFailedFormat);
    public static string Codex_TokenInvalid => Localizer.Get(LocKeys.Codex_TokenInvalid);
    public static string Codex_ReadAuthFailedFormat => Localizer.Get(LocKeys.Codex_ReadAuthFailedFormat);
    public static string Codex_AuthRequiredTitle => Localizer.Get(LocKeys.Codex_AuthRequiredTitle);
    public static string Codex_AuthRequiredBody => Localizer.Get(LocKeys.Codex_AuthRequiredBody);
    public static string Codex_ResponseMissingRateLimit => Localizer.Get(LocKeys.Codex_ResponseMissingRateLimit);
    public static string Codex_AuthNotFound => Localizer.Get(LocKeys.Codex_AuthNotFound);
    public static string Codex_AuthMissingToken => Localizer.Get(LocKeys.Codex_AuthMissingToken);
    public static string Grok_ReadCredFailed => Localizer.Get(LocKeys.Grok_ReadCredFailed);
    public static string Grok_TokenInvalid => Localizer.Get(LocKeys.Grok_TokenInvalid);
    public static string Grok_ReadAuthFailedFormat => Localizer.Get(LocKeys.Grok_ReadAuthFailedFormat);
    public static string Grok_AuthRequiredTitle => Localizer.Get(LocKeys.Grok_AuthRequiredTitle);
    public static string Grok_AuthRequiredBody => Localizer.Get(LocKeys.Grok_AuthRequiredBody);
    public static string Grok_ResponseMissingConfig => Localizer.Get(LocKeys.Grok_ResponseMissingConfig);
    public static string Grok_AuthNotFound => Localizer.Get(LocKeys.Grok_AuthNotFound);
    public static string Grok_AuthMissingToken => Localizer.Get(LocKeys.Grok_AuthMissingToken);
    public static string Cli_StartFailedFormat => Localizer.Get(LocKeys.Cli_StartFailedFormat);
    public static string Cli_TimeoutFormat => Localizer.Get(LocKeys.Cli_TimeoutFormat);
    public static string Cli_FailedFormat => Localizer.Get(LocKeys.Cli_FailedFormat);
    public static string Claude_CliNotFound => Localizer.Get(LocKeys.Claude_CliNotFound);
    public static string Claude_LimitsUnavailable => Localizer.Get(LocKeys.Claude_LimitsUnavailable);
    public static string Codex_CliNotFound => Localizer.Get(LocKeys.Codex_CliNotFound);
    public static string Grok_CliNotFound => Localizer.Get(LocKeys.Grok_CliNotFound);
    public static string Antigravity_CliNotFound => Localizer.Get(LocKeys.Antigravity_CliNotFound);
    public static string Antigravity_AuthRequired => Localizer.Get(LocKeys.Antigravity_AuthRequired);
    public static string Antigravity_AuthRequiredTitle => Localizer.Get(LocKeys.Antigravity_AuthRequiredTitle);
    public static string Antigravity_AuthRequiredBody => Localizer.Get(LocKeys.Antigravity_AuthRequiredBody);
    public static string Antigravity_ParseEmpty => Localizer.Get(LocKeys.Antigravity_ParseEmpty);
    public static string Window_Session => Localizer.Get(LocKeys.Window_Session);
    public static string Window_Weekly => Localizer.Get(LocKeys.Window_Weekly);
    public static string Window_Monthly => Localizer.Get(LocKeys.Window_Monthly);
    public static string Window_MonthlySpend => Localizer.Get(LocKeys.Window_MonthlySpend);
    public static string Window_MonthlyCreditLimit => Localizer.Get(LocKeys.Window_MonthlyCreditLimit);
    public static string Panel_Left => Localizer.Get(LocKeys.Panel_Left);
    public static string Panel_ResetsNow => Localizer.Get(LocKeys.Panel_ResetsNow);
    public static string Panel_TooltipLeftWithPace => Localizer.Get(LocKeys.Panel_TooltipLeftWithPace);
    public static string Panel_TooltipLeftOnly => Localizer.Get(LocKeys.Panel_TooltipLeftOnly);
    public static string Panel_TooltipEvenPaceHint => Localizer.Get(LocKeys.Panel_TooltipEvenPaceHint);
    public static string Panel_TooltipResets => Localizer.Get(LocKeys.Panel_TooltipResets);
    public static string Panel_PaceAhead => Localizer.Get(LocKeys.Panel_PaceAhead);
    public static string Panel_PaceOn => Localizer.Get(LocKeys.Panel_PaceOn);
    public static string Panel_PaceUnder => Localizer.Get(LocKeys.Panel_PaceUnder);
}
