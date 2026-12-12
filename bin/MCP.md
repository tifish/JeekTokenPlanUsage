# JeekTokenPlanUsage MCP Interface

The app exposes MCP over a Windows named pipe, not a TCP port: nothing to
allocate, no firewall prompts, and access control comes from the pipe ACL
(current user + SYSTEM only). `JeekTokenPlanUsageMcp.exe` in this directory is
the build copy. On startup a background thread installs it to
`%LocalAppData%\JeekTokenPlanUsage\Mcp`. Agents launch that stable copy; it forwards
JSON-RPC to the running app's pipe.

## Client Configuration

```json
{
    "mcpServers": {
        "jeek-token-plan-usage": {
            "type": "stdio",
            "command": "C:\\Users\\<user>\\AppData\\Local\\JeekTokenPlanUsage\\Mcp\\JeekTokenPlanUsageMcp.exe"
        }
    }
}
```

With a relative path, wrap it in `cmd /c` (Windows resolves relative
executables against the parent's directory, not the configured cwd):

```json
{
    "mcpServers": {
        "jtpu-debug": {
            "type": "stdio",
            "command": "cmd",
            "args": ["/c", ".\\JeekTokenPlanUsageDebugMcp.cmd"],
            "cwd": "."
        }
    }
}
```

Adapter options:

| Option | Meaning |
|---|---|
| `--surface product\|debug` | Which endpoint to reach. Default `product`. |
| `--pipe <name>` | Explicit pipe name override. |
| `--instance <id>` | Explicit instance id override. |
| `--app <path>` | Path to `JeekTokenPlanUsage.exe` for instance routing and auto-launch. |
| `--launch` / `--no-launch` | Auto-start the app on a tool call. Default: on for `product`, off for `debug`. |

The Debug launcher passes this worktree executable via `--app`; its directory
determines the instance pipe. Debug never falls back to another instance.
Product auto-launch defaults to `%LocalAppData%\Programs\JeekTokenPlanUsage`. It answers `initialize`/`ping` locally
while the app is closed (the session stays usable) and reconnects on its own
after an app restart.

## Unified Surface

Both Debug and Release builds expose the same AOT-safe MCP surface over `JeekTokenPlanUsage.Mcp` (bare pipe name in Release; suffixed with a 12-hex hash of the executable directory in Debug so parallel worktrees stay isolated). `--surface` is accepted for backwards compatibility and ignored.

## Tools

- `describe` — running instance overview (version, pipe, PID, theme, open windows, log file).
- `get_usage` / `refresh_usage` — cached or refreshed usage snapshots for Claude, Codex, Antigravity, and Grok.
- `get_ui_state` / `ui_action` — UI state inspection and tray-menu-equivalent automation actions.
- `visual_tree` / `screenshot` — Avalonia visual tree dump and PNG rendering of `details`, `settings`, `about`, `confirmation`, or `active` windows.
- `read_logs` — tail of the rolling log file.
- `probe_update_manifest` — fetch only the release manifest using the app proxy and retry policy. Reports the selected source and version or sanitized failures. Works in Debug without staging or installing.
- `probe_cli_parsers` / `probe_cli_isolation` — built-in AOT-safe self-checks for CLI usage parsers, pace math, and process isolation.

### `get_usage`

Returns the current cached usage snapshot.

```json
{ "provider": "claude | codex | antigravity | grok", "refresh": false }
```

Both arguments are optional. Omit `provider` to return all providers.

### `refresh_usage`

Refreshes one provider (optional `provider`) or all providers, then returns
the updated snapshot.

### `get_ui_state`

Returns the current tray UI and settings state: `detailsVisible`, `settingsVisible`,
`anchorVisible`, `logPath`, `settings` (including per-provider `providerIcons`), `allowedValues`
(including `providerIconOptions`), and the latest `operation`
(id, action, status, message). Poll the operation until completed, cancelled, postponed or failed.
`awaiting_user` means the active GUI confirmation needs the user; tools cannot approve it.

### `ui_action`

Invokes a tray-menu-equivalent action on the UI thread.

| action | Required or useful arguments |
|---|---|
| `refresh` | optional `provider` |
| `set_paused` | `paused` |
| `set_provider_enabled` | `provider`, `enabled` |
| `set_provider_icons` | `provider`, `icons`: array of provider icon ids (see `allowedValues.providerIconOptions`, or `[]` to hide all icons for that provider) |
| `set_provider_order` | `providers`: ordered array of provider ids (omitted providers are appended in default order) |
| `show_settings` | optional `mode`: `general`, `providers`, or `network` (opens the unified Settings dialog) |
| `set_poll_interval` | `minutes`: `1`, `2`, `3`, `5`, `10` |
| `set_theme` | `mode`: `system`, `light`, `dark` |
| `set_language` | `language`: `""`, `zh-CN`, `en` |
| `set_threshold_notifications` | `enabled` |
| `set_taskbar_widget` | optional `visible`, optional `offset` |
| `set_startup` | `enabled` |
| `set_auto_update` | `enabled` |
| `set_disable_mirror_download` | `enabled` |
| `set_proxy` | `mode`: `direct`, `system`, `custom`; optional `protocol`, `host`, `port` |
| `set_storage` | `mode`: `appData`, `portable`, `custom`; optional `customRoot` |
| `show_details` / `hide_details` / `toggle_details` | none |
| `open_log` | none |
| `check_update` | prepare the update, then request GUI confirmation |
| `show_about` | none |
| `exit_app` | none |

`check_update` always requires GUI confirmation. The legacy `allowUpdateLaunch`
argument is ignored and cannot authorize installation.

## Response Shape

Product tool results include `structuredContent`:

```json
{
  "generatedAt": "2026-06-29T00:00:00.0000000+00:00",
  "paused": false,
  "providers": [
    {
      "id": "claude",
      "name": "Claude",
      "enabled": true,
      "error": null,
      "windows": [
        { "id": "five_hour", "label": "5h", "utilization": 12.3, "resetsAt": "2026-06-29T05:00:00.0000000+00:00" }
      ]
    }
  ]
}
```

The MCP interface does not expose access tokens, credential file contents, or
raw provider responses.

Storage changes and update checks return `status` and `operationId` immediately.
The legacy `allowUpdateLaunch` field is ignored; it never bypasses GUI confirmation.
