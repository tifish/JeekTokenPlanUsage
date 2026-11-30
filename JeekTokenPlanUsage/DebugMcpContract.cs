using System.Text.Json.Nodes;

namespace JeekTokenPlanUsage;

/// Tool schemas for the debug MCP surface: the McpHost standard tools over the
/// object graph plus log reading. Every tool registered on the host must also
/// appear here, or clients cannot see it.
internal static class DebugMcpContract
{
    public static JsonArray BuildToolList() =>
    [
        Tool("probe_startup_shortcut", "Create, inspect and remove an isolated startup shortcut without changing the user's startup entries.", new JsonObject()),
        Tool("probe_adapter_installation", "Test first install, replacement with an open file, stale backup cleanup and timestamps in an isolated directory.", new JsonObject()),
        Tool("probe_cli_parsers", "Verify Claude, Codex, Cursor, Antigravity (headless JSON and ConPTY), and Grok CLI parsers plus T3 Code pace calculations using synthetic payloads.", new JsonObject()),
        Tool("probe_cli_isolation", "Verify hidden CLI launch isolation (neutral working directory, empty strict MCP config for Claude, disabled plugin sync for Codex) and fullscreen-app pause classification.", new JsonObject()),
        Tool(
            "probe_details_panel",
            "Render an isolated T3 Code-style DetailsForm with synthetic multi-provider usage cards and optionally save PNG screenshots for visual inspection.",
            new JsonObject
            {
                ["saveScreenshots"] = Prop("boolean", "When true, saves rendered dark and light PNGs under TEMP and returns their paths."),
            }),
        Tool(
            "probe_settings_dialog",
            "Verify legacy IconMode migration, isolated SettingsForm interactions across all pages (General, Providers & icons, Network & storage), validation, and dark/light rendering without modifying live settings.",
            new JsonObject
            {
                ["saveScreenshots"] = Prop("boolean", "When true, saves rendered dark and light PNGs for each settings page under TEMP and returns their paths."),
            }),
        Tool(
            "probe_window_activation",
            "Verify multi-monitor dialog placement, off-screen/minimized recovery, and foreground Z-order activation for SettingsForm.",
            new JsonObject()),
        Tool(
            "probe_dependencies",
            "Verify managed/native SQLite loading and a parameterized Unicode read/write in a private in-memory database; returns versions and roundTrip. No credentials or live databases are accessed.",
            new JsonObject()),
        Tool(
            "probe_threshold_notifications",
            "Evaluate a sequence for one isolated usage window using the tray notification policy. No real notifications or live state changes.",
            new JsonObject
            {
                ["samples"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["utilization"] = Prop("number", "Usage percentage."),
                            ["resetsAt"] = new JsonObject
                            {
                                ["type"] = new JsonArray("string", "null"),
                                ["description"] = "ISO 8601 reset time; omit or null for unknown.",
                            },
                            ["enabled"] = Prop("boolean", "Whether notifications are enabled, default true."),
                        },
                        ["required"] = new JsonArray("utilization"),
                    },
                },
            },
            required: ["samples"]),
        Tool(
            "describe",
            "Describe this debug server: object-graph roots, pipe name, and version.",
            new JsonObject()),
        Tool(
            "get_value",
            "Read a value from the live object graph. Paths start at a root, e.g. Context._settings.PollMinutes.",
            new JsonObject
            {
                ["path"] = PathProp(),
                ["depth"] = Prop("integer", "How deep to expand objects (0-5, default 1)."),
            },
            required: ["path"]),
        Tool(
            "set_value",
            "Write a property, field, or list element on the live object graph.",
            new JsonObject
            {
                ["path"] = PathProp(),
                ["value"] = new JsonObject
                {
                    ["description"] = "New value as JSON; {\"$path\": \"...\"} passes a live object reference.",
                },
            },
            required: ["path"]),
        Tool(
            "invoke",
            "Call a method or ICommand on the live object graph. Tasks are awaited up to 60 seconds.",
            new JsonObject
            {
                ["path"] = PathProp(),
                ["args"] = Prop("array", "Positional arguments as JSON values."),
                ["depth"] = Prop("integer", "How deep to expand the result (0-5, default 1)."),
            },
            required: ["path"]),
        Tool(
            "list_members",
            "List the public properties, fields, and methods of the object at a path.",
            new JsonObject
            {
                ["path"] = PathProp(),
            },
            required: ["path"]),
        Tool(
            "read_logs",
            "Read the tail of the app's current log file.",
            new JsonObject
            {
                ["lines"] = Prop("integer", "How many lines to return (1-2000, default 200)."),
                ["filter"] = Prop("string", "Case-insensitive substring filter."),
            }),
    ];

    private static JsonObject PathProp() =>
        Prop("string", "Object path starting at a root: Context. Segments: .Member, [0], [\"key\"], #Name.");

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
        };
        if (required is { Length: > 0 })
            schema["required"] = new JsonArray(required.Select(JsonNode (r) => r).ToArray());
        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = schema,
        };
    }
}
