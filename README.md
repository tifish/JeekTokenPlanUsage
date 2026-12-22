# JeekTokenPlanUsage

English | [简体中文](README.zh.md)

A lightweight **Windows tray & taskbar monitor for AI subscription plan usage**: reuses the local credentials of the CLI and IDE tools you already signed into — no extra login — and renders live usage percentages right in the system tray and an optional taskbar widget.

**Download**: [Windows Installer (install.cmd)](https://github.com/tifish/JeekTokenPlanUsage/releases/download/latest/install.cmd) | [Windows Portable (zip)](https://github.com/tifish/JeekTokenPlanUsage/releases/download/latest/JeekTokenPlanUsage-win-x64.zip)

## Key Features

### Multi-Provider AI Quota Tracking (Zero Extra Login)
- **Claude** (Claude Code) — 5-hour and weekly usage windows
- **Codex** (OpenAI) — 5-hour and weekly usage windows
- **Antigravity** (Gemini / Claude & GPT) — grouped 5-hour, weekly, and monthly quota windows via `agy usage --json` with automatic fallback
- **Grok** (xAI) — CLI billing windows

### At-a-Glance Tray Icons, Taskbar Widget & Smart Alerts
- **Per-Provider Tray Icons & Details Popup**: Crisp percentage icons with hover tooltips, full window breakdown and reset countdowns in a popup, plus an optional docked taskbar widget.
- **Threshold Notifications & Polite Polling**: Toast alerts at 80% / 95% usage; pauses polling while idle, locked, or running fullscreen apps, backs off exponentially on errors, and auto-resumes when local auth files update.

### Proxy Control, Portable AOT & Built-in MCP
- **Network & Layout Flexibility**: System, direct, or custom proxy modes; light/dark themes; English / 简体中文; portable or roaming config storage.
- **Native MCP Server**: Ships with `JeekTokenPlanUsageMcp.exe` over Windows named pipes so AI agents can inspect live plan usage — see [bin/MCP.md](bin/MCP.md).
- **Self-Contained Native AOT**: No .NET installation required, zero registry writes, Startup folder shortcut toggleable from the tray menu, and dual-mirror (CNB/GitHub) auto-updates.

## Building from Source

Requires the .NET 10 SDK. Run `Run.cmd` for Debug builds or `Build.cmd` for Release packaging. Provider docs live in [Docs/](Docs/).

License: [Apache-2.0](LICENSE)
