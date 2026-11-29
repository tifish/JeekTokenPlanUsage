# Codex 用量获取

实现：[CodexUsageProvider.cs](../JeekTokenPlanUsage/CodexUsageProvider.cs)

## 数据来源

直接调用 Codex CLI 内置的 `app-server` stdio JSON-RPC 接口（与 T3 Code 相同），不再手动解析 `auth.json` 或调用 `curl.exe`：

```text
codex app-server --stdio -c features.plugins=false
```

（子进程在独立的空临时目录 `%TEMP%\JeekTokenPlanUsage\cli-probe` 下以 `CreateNoWindow = true` 运行，并通过 `-c features.plugins=false` 禁用插件同步，避免每次轮询后台拉起 `git.exe`。）

1. 发送 `initialize` 请求并等待 `id: 1` 响应
2. 发送 `initialized` 通知
3. 发送 `account/rateLimits/read` 请求并等待 `id: 2` 响应：
   ```json
   {"jsonrpc":"2.0","id":2,"method":"account/rateLimits/read","params":{}}
   ```

## 响应映射

优先读取 `result.rateLimitsByLimitId.codex`，否则回退到 `result.rateLimits`：

- `primary` / `secondary`：根据 `windowDurationMins`（若缺省，Free/Go 计划按月/周，其他按 5h/周）映射为 `Session` / `Weekly` / `Monthly`
- `individualLimit`：映射为 `Monthly credit limit`（`usedPercent = 100 - remainingPercent`）
- 所有窗口保存在 `UsageSnapshot.Windows`，供 T3 Code 风格详情弹窗与 MCP 展示；`FiveHour` / `Weekly` 槽位供托盘图标与任务栏组件使用

## CLI 发现与错误处理

- 查找顺序：`%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe`、`%APPDATA%\npm\codex.cmd` 及 `where.exe`
- 代理设置通过环境变量传递给 `codex` 子进程
- JSON-RPC 返回认证错误（如 `codex account authentication required`）时标记 `UsageErrorKind.Auth`，提示登录并监听 `auth.json` 签名变化自动恢复
- 错误时按指数退避重试（封顶 1 小时），支持空闲/锁屏/全屏应用暂停
