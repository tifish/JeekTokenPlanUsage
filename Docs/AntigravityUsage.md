# Antigravity 用量获取

实现：[AntigravityUsageProvider.cs](../JeekTokenPlanUsage/AntigravityUsageProvider.cs)

## 数据来源

### 1. `agy usage` 子命令（主路径）

优先调用 Antigravity CLI 的专用配额查询子命令与 JSON 输出：

```text
agy usage --json
```

- 异步逐行监听 `stderr`：若检测到登录提示（如 `Please sign in to view account usage` / `Authentication required` / `accounts.google.com/o/oauth2`），立即终止子进程并返回 `UsageErrorKind.Auth`，不阻塞等待也不回退
- 解析 JSON 输出：优先读取 `command.data.groups[].buckets[]`（同时兼容 `data.groups[].buckets[]` / `groups[]` / `buckets[]`，提取精确 `remaining_fraction`、`window`、`reset_time`，并将未触达配额的哨兵时间 `1970-01-01T00:00:00Z` 视为无重置倒计时）；若未命中结构化字段再回退解析 `response` 文本

### 2. 无头打印模式回退（旧版 CLI 兼容）

当 `agy usage --json` 因非认证错误失败（例如旧版本 CLI 尚未提供 `usage` 子命令）时，自动回退到无头打印与 JSON 输出模式：

```text
agy -p /usage --output-format json
```

复用同一套流式认证检测与 JSON 解析逻辑。

### 3. ConPTY 交互回退（兜底）

仅当上述两种 JSON 模式均因非认证错误失败时，自动回退到隐藏 Windows ConPTY（[ConPtySession.cs](../JeekTokenPlanUsage/ConPtySession.cs)，`140 x 80`）启动 `agy` 并发送 `/usage\r`，通过 `VtScreenBuffer` 还原并解析 `Models & Quota` 面板（超长时自动 `PgDn` 合并）。

## 解析与窗口映射

- 分组标题映射（如 `GEMINI MODELS` → `Gemini`、`CLAUDE AND GPT MODELS` → `Claude & GPT`）
- 窗口映射：`5h`（300 分钟）、`Weekly`（10080 分钟）、`Monthly`（43200 分钟）
- 将剩余比例/百分比统一换算为 `usedPercent = 100 - remaining`
- 所有分组窗口写入 `UsageSnapshot.Windows`（使用与界面语言无关的规范 ID：`gemini_5h`、`gemini_weekly`、`claude_and_gpt_5h`、`claude_and_gpt_weekly`），供详情弹窗、4 个独立托盘图标、任务栏组件与 MCP 完整展示

## 认证与轮询

- 代理设置通过环境变量传递给 `agy` 子进程，并强制注入 `AGY_CLI_DISABLE_AUTO_UPDATE=true` 禁止后台轮询拉起 `agy --bg-updater`（避免触发 `agy --version` 在默认终端为 Windows Terminal 时闪现命令行窗口）
- 认证暂停期间监听 `~/.gemini/antigravity-cli` 与 `~/.gemini/antigravity` 目录签名变化，登录后自动恢复轮询
- 错误时采用指数退避（封顶 1 小时），支持空闲/锁屏/全屏应用暂停与手动立即刷新
