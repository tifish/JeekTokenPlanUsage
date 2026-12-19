# AGENTS.md

## Project Conventions

- **Build & launch**: Use Debug builds (`Run.cmd` or `dotnet build` without `-c Release`) for feature testing; root `Build.cmd` is the Release Native AOT publish script (outputs to `publish\`). Launch the Debug executable on the user's interactive desktop via `windows-mcp` (detached via `explorer.exe` so agent/server restarts do not terminate it).
- **Unified MCP**: Register test/product tools in both `AppMcpServer` and `AppMcpContract` on the single AOT-safe pipe (`JeekTokenPlanUsage.Mcp`, instance-scoped in Debug). Drive this worktree via root `JeekTokenPlanUsageDebugMcp.cmd` (`--app <this worktree\bin\JeekTokenPlanUsage.exe>`). See [bin/MCP.md](bin/MCP.md) for tool usage.
- **Runtime files**: Keep and version-control runtime files directly under `bin\` rather than copying them from source directories.

## 参考

实现说明见 [Docs/](Docs/)：

- [Claude 用量获取](Docs/ClaudeUsage.md)
- [Codex 用量获取](Docs/CodexUsage.md)
- [Antigravity 用量获取](Docs/AntigravityUsage.md)
- [Grok 用量获取](Docs/GrokUsage.md)
- [托盘图标实现](Docs/TrayIcon.md)
- [任务栏组件实现](Docs/TaskbarWidget.md)
