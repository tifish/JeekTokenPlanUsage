using System.Linq;
using System.Text.Json.Nodes;

namespace JeekTokenPlanUsage;

/// Tool schemas for the unified JeekTokenPlanUsage MCP surface (identical in
/// Debug and Release builds, 100% Native AOT compatible).
internal static class AppMcpContract
{
    public static JsonArray BuildToolList() => new(
        new JsonNode?[]
        {
        Tool(
            "describe",
            "Overview of the running JeekTokenPlanUsage instance: version, pipe, open windows, storage, and log file.",
            new JsonObject()),
        Tool(
            "get_usage",
            "Return current Claude, Codex, Antigravity, and Grok plan usage from the tray app.",
            new JsonObject
            {
                ["provider"] = ProviderProp("Optional provider id. Omit it to return all providers."),
                ["refresh"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["default"] = false,
                    ["description"] = "When true, refresh usage before returning the snapshot.",
                },
            }),
        Tool(
            "refresh_usage",
            "Refresh one provider or all providers, then return the updated usage snapshot.",
            new JsonObject
            {
                ["provider"] = ProviderProp("Optional provider id. Omit it to refresh all providers."),
            }),
        Tool(
            "get_ui_state",
            "Return UI, settings and the latest operation status (poll its id until completed, postponed, cancelled or failed).",
            new JsonObject()),
        Tool(
            "ui_action",
            "Invoke a tray-menu-equivalent UI action for automation and testing.",
            new JsonObject
            {
                ["action"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray(
                        "refresh", "set_paused", "set_provider_enabled", "set_provider_icons",
                        "set_provider_order", "show_settings", "set_poll_interval", "set_language", "set_theme",
                        "set_threshold_notifications", "set_taskbar_widget", "set_startup",
                        "set_auto_update", "set_disable_mirror_download", "set_proxy", "set_storage",
                        "show_details", "hide_details", "toggle_details", "open_log", "check_update",
                        "show_about", "exit_app"),
                },
                ["provider"] = ProviderProp("Provider id for provider-specific actions."),
                ["paused"] = Prop("boolean", "Required by set_paused."),
                ["enabled"] = Prop(
                    "boolean",
                    "Required by set_provider_enabled, set_threshold_notifications, set_startup, set_auto_update, and set_disable_mirror_download."),
                ["visible"] = Prop("boolean", "Optional for set_taskbar_widget."),
                ["mode"] = Prop("string", "Settings page (general/providers/network for show_settings), theme (system/light/dark), proxy mode, or storage mode depending on the action."),
                ["icons"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Required by set_provider_icons. Specific tray icon ids for the provider; pass [] to hide all icons for that provider.",
                },
                ["providers"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Required by set_provider_order. Ordered list of provider ids.",
                },
                ["minutes"] = Prop("integer", "Required by set_poll_interval."),
                ["language"] = Prop(
                    "string", "Required by set_language. Use empty string to follow system UI language."),
                ["offset"] = Prop("integer", "Optional taskbar widget offset for set_taskbar_widget."),
                ["protocol"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("socks5", "http"),
                    ["description"] = "Optional custom proxy protocol for set_proxy.",
                },
                ["host"] = Prop("string", "Optional custom proxy host for set_proxy."),
                ["port"] = Prop("integer", "Optional custom proxy port for set_proxy."),
                ["customRoot"] = Prop(
                    "string",
                    "Required when set_storage mode is custom and no custom root is already saved."),
                ["allowUpdateLaunch"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["default"] = false,
                    ["description"] = "Deprecated compatibility field; check_update always prepares the package and asks the user in the GUI before installation.",
                },
            },
            required: ["action"]),
        Tool(
            "visual_tree",
            "Dump the Avalonia visual tree of an open window ('details', 'settings', 'about', or 'active').",
            new JsonObject
            {
                ["window"] = Prop("string", "Target window: 'details', 'settings', 'about', or 'active' (default 'active')."),
                ["max_depth"] = Prop("integer", "Maximum depth (default 12)."),
            }),
        Tool(
            "screenshot",
            "Render an open Avalonia window ('details', 'settings', 'about', or 'active') to PNG.",
            new JsonObject
            {
                ["window"] = Prop("string", "Target window: 'details', 'settings', 'about', or 'active' (default 'active')."),
                ["save_path"] = Prop("string", "Optional file path to also save the PNG image."),
            }),
        Tool(
            "read_logs",
            "Read the current app log tail.",
            new JsonObject
            {
                ["lines"] = Prop("integer", "Lines, 1-2000 (default 200)."),
                ["filter"] = Prop("string", "Case-insensitive filter."),
            }),
        Tool(
            "probe_update_manifest",
            "Check the configured update mirrors and report the selected source and version without downloading a package or installing.",
            new JsonObject()),
        Tool(
            "probe_cli_parsers",
            "Run built-in unit self-checks for Claude, Codex, Antigravity, Grok usage parsers and pace math.",
            new JsonObject()),
        Tool(
            "probe_cli_isolation",
            "Run built-in unit self-checks for neutral CLI working directory, empty MCP config, and fullscreen/away detection.",
            new JsonObject()),
        });

    private static JsonObject ProviderProp(string description) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray("claude", "codex", "antigravity", "grok"),
        ["description"] = description,
    };

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description,
    };

    private static JsonObject Tool(
        string name, string description, JsonObject properties, string[]? required = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false,
        };
        if (required is { Length: > 0 })
            schema["required"] = new JsonArray(required.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray());
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = schema,
        };
    }
}
