# Grok 用量获取

实现：[GrokUsageProvider.cs](../JeekTokenPlanUsage/GrokUsageProvider.cs)

## 数据来源

1. **主路径（Grok CLI 2.x）**：直接调用 `grok usage --json`，获取当前订阅计划的周期用量 JSON：

```json
{
  "status": "ok",
  "plan": "Ultra",
  "period": "weekly",
  "usedPercent": 0.82,
  "resetsAt": "2026-12-11T07:25:49Z",
  "payAsYouGo": {
    "mode": "unlimited",
    "usedCents": 0
  },
  "partialFailure": null
}
```

2. **回退路径（旧版 Grok CLI）**：仅当 `usage --json` 子命令不受支持时，回退到内置 ACP stdio 服务：

```text
grok agent stdio
```

- 发送 JSON-RPC `initialize`（`protocolVersion: 1`）并等待 `id: 1` 响应
- 发送扩展方法 `_x.ai/billing` 并等待 `id: 2` 响应

## 响应映射

- `grok usage --json`：`period` + `usedPercent` + `resetsAt` → 主周期窗口（`weekly` 为 `Weekly`，`monthly` 为 `Monthly`）；当 `payAsYouGo` 包含正数 `limitCents` 时额外解析月度超额窗口
- `_x.ai/billing` 回退：`config.currentPeriod` + `creditUsagePercent` → 主周期窗口；若包含 `monthlyLimit` + `used` 同时解析月度 credits 窗口
- CLI 自身负责凭据读取与刷新，代理设置通过环境变量透传给子进程

## CLI 发现与错误处理

- 查找顺序：`%USERPROFILE%\.grok\bin\grok.exe`、`%USERPROFILE%\.grok\bin\agent.exe` 及 `where.exe`
- 认证失败标记为 `UsageErrorKind.Auth`，提示 `grok login` 并监听 `~/.grok/auth.json` 签名变化自动恢复
- 错误时采用指数退避（封顶 1 小时），支持空闲/锁屏/全屏应用暂停
