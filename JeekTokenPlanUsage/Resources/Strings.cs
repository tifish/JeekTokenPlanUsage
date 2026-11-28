using System.Globalization;
using System.Resources;

namespace JeekTokenPlanUsage.Resources;

/// Strongly-typed accessor over Strings.resx / Strings.{culture}.resx.
/// Lookups honor CultureInfo.CurrentUICulture, which is set in Program.Main
/// from AppSettings.Language (or left as the OS UI culture when unset).
internal static class Strings
{
    private static readonly ResourceManager Rm =
        new("JeekTokenPlanUsage.Resources.Strings", typeof(Strings).Assembly);

    private static string Get(string key) =>
        Rm.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    public static string Action_Move => Get(nameof(Action_Move));
    public static string Action_UseLocation => Get(nameof(Action_UseLocation));
    public static string Update_Ready => Get(nameof(Update_Ready));
    public static string Update_Install => Get(nameof(Update_Install));
    public static string Update_Later => Get(nameof(Update_Later));

    public static string Menu_Theme => Get(nameof(Menu_Theme));
    public static string Theme_System => Get(nameof(Theme_System));
    public static string Theme_Light => Get(nameof(Theme_Light));
    public static string Theme_Dark => Get(nameof(Theme_Dark));

    public static string Menu_Pause => Get(nameof(Menu_Pause));
    public static string Menu_RefreshNow => Get(nameof(Menu_RefreshNow));
    public static string Menu_RunAtStartup => Get(nameof(Menu_RunAtStartup));
    public static string Menu_Settings => Get(nameof(Menu_Settings));
    public static string Settings_Title => Get(nameof(Settings_Title));
    public static string Settings_TabGeneral => Get(nameof(Settings_TabGeneral));
    public static string Settings_TabProviders => Get(nameof(Settings_TabProviders));
    public static string Settings_TabNetwork => Get(nameof(Settings_TabNetwork));
    public static string Settings_GeneralDescription => Get(nameof(Settings_GeneralDescription));
    public static string Settings_NetworkSection => Get(nameof(Settings_NetworkSection));
    public static string Settings_NetworkDescription => Get(nameof(Settings_NetworkDescription));
    public static string Settings_StorageSection => Get(nameof(Settings_StorageSection));
    public static string Settings_StorageDescription => Get(nameof(Settings_StorageDescription));
    public static string Settings_DisableMirrorDownload => Get(nameof(Settings_DisableMirrorDownload));
    public static string Settings_ProxyMode => Get(nameof(Settings_ProxyMode));
    public static string Settings_StorageMode => Get(nameof(Settings_StorageMode));
    public static string Settings_StorageFolder => Get(nameof(Settings_StorageFolder));
    public static string Settings_StorageConfigPathLabel => Get(nameof(Settings_StorageConfigPathLabel));
    public static string Settings_Browse => Get(nameof(Settings_Browse));
    public static string Settings_ProxyHostRequired => Get(nameof(Settings_ProxyHostRequired));
    public static string Settings_CustomStorageRequired => Get(nameof(Settings_CustomStorageRequired));
    public static string DisplaySettings_Title => Get(nameof(DisplaySettings_Title));
    public static string DisplaySettings_Description => Get(nameof(DisplaySettings_Description));
    public static string DisplaySettings_ProviderColumn => Get(nameof(DisplaySettings_ProviderColumn));
    public static string DisplaySettings_IconsColumn => Get(nameof(DisplaySettings_IconsColumn));
    public static string DisplaySettings_HideAllIcons => Get(nameof(DisplaySettings_HideAllIcons));
    public static string DisplaySettings_ShowAllIcons => Get(nameof(DisplaySettings_ShowAllIcons));
    public static string DisplaySettings_Ok => Get(nameof(DisplaySettings_Ok));
    public static string DisplaySettings_Cancel => Get(nameof(DisplaySettings_Cancel));
    public static string IconLabel_Session => Get(nameof(IconLabel_Session));
    public static string IconLabel_Weekly => Get(nameof(IconLabel_Weekly));
    public static string IconLabel_CursorAuto => Get(nameof(IconLabel_CursorAuto));
    public static string IconLabel_CursorApi => Get(nameof(IconLabel_CursorApi));
    public static string IconLabel_Gemini5h => Get(nameof(IconLabel_Gemini5h));
    public static string IconLabel_GeminiWeekly => Get(nameof(IconLabel_GeminiWeekly));
    public static string IconLabel_ClaudeGpt5h => Get(nameof(IconLabel_ClaudeGpt5h));
    public static string IconLabel_ClaudeGptWeekly => Get(nameof(IconLabel_ClaudeGptWeekly));
    public static string Menu_RefreshInterval => Get(nameof(Menu_RefreshInterval));
    public static string Menu_Language => Get(nameof(Menu_Language));
    public static string Menu_LanguageAuto => Get(nameof(Menu_LanguageAuto));
    public static string Menu_EnableNotifications => Get(nameof(Menu_EnableNotifications));
    public static string Menu_ShowTaskbarWidget => Get(nameof(Menu_ShowTaskbarWidget));
    public static string Menu_StorageMode => Get(nameof(Menu_StorageMode));
    public static string Menu_StorageAppData => Get(nameof(Menu_StorageAppData));
    public static string Menu_StoragePortable => Get(nameof(Menu_StoragePortable));
    public static string Menu_StorageCustom => Get(nameof(Menu_StorageCustom));
    public static string Menu_StorageChooseCustom => Get(nameof(Menu_StorageChooseCustom));
    public static string Menu_OpenLog => Get(nameof(Menu_OpenLog));
    public static string Menu_CheckForUpdates => Get(nameof(Menu_CheckForUpdates));
    public static string Menu_AutoUpdate => Get(nameof(Menu_AutoUpdate));
    public static string Menu_About => Get(nameof(Menu_About));
    public static string Menu_Exit => Get(nameof(Menu_Exit));

    public static string Menu_Proxy => Get(nameof(Menu_Proxy));
    public static string Menu_ProxySystem => Get(nameof(Menu_ProxySystem));
    public static string Menu_ProxyDirect => Get(nameof(Menu_ProxyDirect));
    public static string Menu_ProxyCustom => Get(nameof(Menu_ProxyCustom));
    public static string Menu_ProxyCustomSettings => Get(nameof(Menu_ProxyCustomSettings));

    public static string Proxy_DialogTitle => Get(nameof(Proxy_DialogTitle));
    public static string Proxy_Protocol => Get(nameof(Proxy_Protocol));
    public static string Proxy_Host => Get(nameof(Proxy_Host));
    public static string Proxy_Port => Get(nameof(Proxy_Port));
    public static string Proxy_Cancel => Get(nameof(Proxy_Cancel));

    public static string Storage_SelectCustomFolder => Get(nameof(Storage_SelectCustomFolder));
    public static string Storage_SwitchFailedFormat => Get(nameof(Storage_SwitchFailedFormat));
    public static string Storage_MoveConfigTitle => Get(nameof(Storage_MoveConfigTitle));
    public static string Storage_MoveConfigFormat => Get(nameof(Storage_MoveConfigFormat));
    public static string Storage_PortableMustMove => Get(nameof(Storage_PortableMustMove));

    public static string About_VersionFormat => Get(nameof(About_VersionFormat));
    public static string About_DevBuild => Get(nameof(About_DevBuild));
    public static string About_ProjectLink => Get(nameof(About_ProjectLink));

    public static string Update_FoundTitle => Get(nameof(Update_FoundTitle));
    public static string Update_FoundBodyFormat => Get(nameof(Update_FoundBodyFormat));
    public static string Update_NoneTitle => Get(nameof(Update_NoneTitle));
    public static string Update_NoneBody => Get(nameof(Update_NoneBody));
    public static string Update_FailedFormat => Get(nameof(Update_FailedFormat));

    public static string Notify_Title => Get(nameof(Notify_Title));
    public static string Notify_BodyFormat => Get(nameof(Notify_BodyFormat));

    public static string Tray_Loading => Get(nameof(Tray_Loading));
    public static string Tray_PausedSuffix => Get(nameof(Tray_PausedSuffix));
    public static string Tray_NoData => Get(nameof(Tray_NoData));
    public static string Tray_ResetFormat => Get(nameof(Tray_ResetFormat));
    public static string Tray_WeeklyLabel => Get(nameof(Tray_WeeklyLabel));

    public static string Interval_MinutesFormat => Get(nameof(Interval_MinutesFormat));
    public static string Interval_HoursFormat => Get(nameof(Interval_HoursFormat));

    public static string Error_FetchUsage => Get(nameof(Error_FetchUsage));
    public static string Error_NetworkFormat => Get(nameof(Error_NetworkFormat));
    public static string Error_ParseFormat => Get(nameof(Error_ParseFormat));
    public static string Error_RateLimit429 => Get(nameof(Error_RateLimit429));

    public static string Claude_ReadCredFailed => Get(nameof(Claude_ReadCredFailed));
    public static string Claude_TokenInvalid => Get(nameof(Claude_TokenInvalid));
    public static string Claude_TokenInvalidFormat => Get(nameof(Claude_TokenInvalidFormat));
    public static string Claude_AuthRequiredTitle => Get(nameof(Claude_AuthRequiredTitle));
    public static string Claude_AuthRequiredBody => Get(nameof(Claude_AuthRequiredBody));
    public static string Claude_CredNotFound => Get(nameof(Claude_CredNotFound));
    public static string Claude_CredMissingToken => Get(nameof(Claude_CredMissingToken));
    public static string Claude_ReadCredFailedFormat => Get(nameof(Claude_ReadCredFailedFormat));
    public static string Claude_MessagesNoHeaderFormat => Get(nameof(Claude_MessagesNoHeaderFormat));
    public static string Claude_MessagesFallbackFailed => Get(nameof(Claude_MessagesFallbackFailed));

    public static string Codex_CurlNotFound => Get(nameof(Codex_CurlNotFound));
    public static string Codex_ReadCredFailed => Get(nameof(Codex_ReadCredFailed));
    public static string Codex_CurlFailedFormat => Get(nameof(Codex_CurlFailedFormat));
    public static string Codex_TokenInvalid => Get(nameof(Codex_TokenInvalid));
    public static string Codex_ReadAuthFailedFormat => Get(nameof(Codex_ReadAuthFailedFormat));
    public static string Codex_AuthRequiredTitle => Get(nameof(Codex_AuthRequiredTitle));
    public static string Codex_AuthRequiredBody => Get(nameof(Codex_AuthRequiredBody));
    public static string Codex_ResponseMissingRateLimit => Get(nameof(Codex_ResponseMissingRateLimit));
    public static string Codex_AuthNotFound => Get(nameof(Codex_AuthNotFound));
    public static string Codex_AuthMissingToken => Get(nameof(Codex_AuthMissingToken));

    public static string Cursor_ReadCredFailed => Get(nameof(Cursor_ReadCredFailed));
    public static string Cursor_TokenInvalid => Get(nameof(Cursor_TokenInvalid));
    public static string Cursor_ResponseMissingPlan => Get(nameof(Cursor_ResponseMissingPlan));
    public static string Cursor_DbNotFound => Get(nameof(Cursor_DbNotFound));
    public static string Cursor_CredEmpty => Get(nameof(Cursor_CredEmpty));
    public static string Cursor_ReadCredFailedFormat => Get(nameof(Cursor_ReadCredFailedFormat));

    public static string Grok_ReadCredFailed => Get(nameof(Grok_ReadCredFailed));
    public static string Grok_TokenInvalid => Get(nameof(Grok_TokenInvalid));
    public static string Grok_ReadAuthFailedFormat => Get(nameof(Grok_ReadAuthFailedFormat));
    public static string Grok_AuthRequiredTitle => Get(nameof(Grok_AuthRequiredTitle));
    public static string Grok_AuthRequiredBody => Get(nameof(Grok_AuthRequiredBody));
    public static string Grok_ResponseMissingConfig => Get(nameof(Grok_ResponseMissingConfig));
    public static string Grok_AuthNotFound => Get(nameof(Grok_AuthNotFound));
    public static string Grok_AuthMissingToken => Get(nameof(Grok_AuthMissingToken));

    public static string Jwt_Invalid => Get(nameof(Jwt_Invalid));
    public static string Jwt_MissingSub => Get(nameof(Jwt_MissingSub));
    public static string Jwt_EmptySub => Get(nameof(Jwt_EmptySub));
    public static string Jwt_ParseFailedFormat => Get(nameof(Jwt_ParseFailedFormat));

    public static string Cli_StartFailedFormat => Get(nameof(Cli_StartFailedFormat));
    public static string Cli_TimeoutFormat => Get(nameof(Cli_TimeoutFormat));
    public static string Cli_FailedFormat => Get(nameof(Cli_FailedFormat));

    public static string Claude_CliNotFound => Get(nameof(Claude_CliNotFound));
    public static string Claude_LimitsUnavailable => Get(nameof(Claude_LimitsUnavailable));
    public static string Codex_CliNotFound => Get(nameof(Codex_CliNotFound));
    public static string Grok_CliNotFound => Get(nameof(Grok_CliNotFound));

    public static string Antigravity_CliNotFound => Get(nameof(Antigravity_CliNotFound));
    public static string Antigravity_AuthRequired => Get(nameof(Antigravity_AuthRequired));
    public static string Antigravity_AuthRequiredTitle => Get(nameof(Antigravity_AuthRequiredTitle));
    public static string Antigravity_AuthRequiredBody => Get(nameof(Antigravity_AuthRequiredBody));
    public static string Antigravity_ParseEmpty => Get(nameof(Antigravity_ParseEmpty));

    public static string Window_Session => Get(nameof(Window_Session));
    public static string Window_Weekly => Get(nameof(Window_Weekly));
    public static string Window_Monthly => Get(nameof(Window_Monthly));
    public static string Window_MonthlySpend => Get(nameof(Window_MonthlySpend));
    public static string Window_MonthlyCreditLimit => Get(nameof(Window_MonthlyCreditLimit));
    public static string Cursor_WindowAuto => Get(nameof(Cursor_WindowAuto));
    public static string Cursor_WindowApi => Get(nameof(Cursor_WindowApi));
    public static string Cursor_WindowOverall => Get(nameof(Cursor_WindowOverall));

    public static string Panel_Left => Get(nameof(Panel_Left));
    public static string Panel_ResetsNow => Get(nameof(Panel_ResetsNow));
    public static string Panel_TooltipLeftWithPace => Get(nameof(Panel_TooltipLeftWithPace));
    public static string Panel_TooltipLeftOnly => Get(nameof(Panel_TooltipLeftOnly));
    public static string Panel_TooltipEvenPaceHint => Get(nameof(Panel_TooltipEvenPaceHint));
    public static string Panel_TooltipResets => Get(nameof(Panel_TooltipResets));
    public static string Panel_PaceAhead => Get(nameof(Panel_PaceAhead));
    public static string Panel_PaceOn => Get(nameof(Panel_PaceOn));
    public static string Panel_PaceUnder => Get(nameof(Panel_PaceUnder));
}
