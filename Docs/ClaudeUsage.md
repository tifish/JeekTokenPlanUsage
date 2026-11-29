# Claude 用量获取

实现：[ClaudeUsageProvider.cs](../JeekTokenPlanUsage/ClaudeUsageProvider.cs)

## 数据来源

直接调用本机 Claude CLI 的无头 stdio 控制协议（与 Claude Agent SDK / T3 Code 相同），不直接读取或解密凭据文件，也不发送任何对话消息（**零 token 消耗**）：

```text
claude --output-format stream-json --input-format stream-json --verbose --print --permission-prompt-tool stdio --strict-mcp-config --mcp-config <empty-mcp.json> --no-session-persistence
```

（子进程在独立的空临时目录 `%TEMP%\JeekTokenPlanUsage\cli-probe` 下以 `CreateNoWindow = true` 运行，且通过 `--strict-mcp-config` 禁用所有用户/项目 MCP 服务器，避免后台轮询拉起额外子进程。）

1. 向 stdin 发送 `initialize` 控制请求并等待对应 `control_response`：
   ```json
   {"type":"control_request","request_id":"init_1","request":{"subtype":"initialize"}}
   ```
2. 向 stdin 发送 `get_usage` 控制请求（`skip_behaviors: true` 以跳过本地 transcript 扫描）：
   ```json
   {"type":"control_request","request_id":"usage_1","request":{"subtype":"get_usage","skip_behaviors":true}}
   ```
3. 解析 `control_response.response.response.rate_limits` 中的窗口：
   - `five_hour` → `Session`（5h，300 分钟）
   - `seven_day` → `Weekly`（7d，10080 分钟）
   - `model_scoped` → `Weekly · <display_name>`（若存在）
   - `spend` / `extra_usage` → `Monthly spend`（若启用）

## CLI 发现顺序

1. Windows：`%USERPROFILE%\.local\bin\claude.exe`、`%APPDATA%\npm\claude.cmd`、`%LOCALAPPDATA%\Programs\claude\claude.exe` 及 `where.exe`
2. WSL 回退：若 Windows 未安装，枚举运行中的 WSL 发行版（`wsl.exe -l -q --running`），使用第一个安装有 `claude` 的发行版执行同样的 stdio 控制协议

代理设置通过 `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` 环境变量自动传递给子进程。

## 错误处理与轮询

- 认证相关错误返回 `UsageErrorKind.Auth`，暂停真实轮询并监听 `~/.claude/.credentials.json`（及运行中 WSL）签名变化，重新登录后自动恢复
- 支持空闲/锁屏/全屏应用暂停、重置时间对齐、活跃加速与指数退避（封顶 1 小时）
