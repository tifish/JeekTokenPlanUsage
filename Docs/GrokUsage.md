# Grok 用量获取

实现：[GrokUsageProvider.cs](../JeekTokenPlanUsage/GrokUsageProvider.cs)

## 数据来源

直接调用 Grok CLI 内置的 ACP stdio 服务（不再手工读取 `auth.json` token 或直连 HTTP 计费接口）：

```text
grok agent stdio
```

1. 发送 JSON-RPC `initialize`（`protocolVersion: 1`）并等待 `id: 1` 响应
2. 发送扩展方法 `_x.ai/billing` 并等待 `id: 2` 响应：
   ```json
   {"jsonrpc":"2.0","id":2,"method":"_x.ai/billing","params":{}}
   ```

响应结构（节选）：

```json
{
  "jsonrpc": "2.0",
  "id": 2,
  "result": {
    "config": {
      "creditUsagePercent": 23.0,
      "currentPeriod": {
        "type": "USAGE_PERIOD_TYPE_WEEKLY",
        "start": "2026-11-23T13:09:09.131537+00:00",
        "end": "2026-11-30T13:09:09.131537+00:00"
      },
      "billingPeriodStart": "2026-11-23T13:09:09.131537+00:00",
      "billingPeriodEnd": "2026-11-30T13:09:09.131537+00:00"
    },
    "subscription_tier": "SuperGrok Heavy"
  }
}
```

## 响应映射

- `config.currentPeriod` + `creditUsagePercent` → 主周期窗口（SuperGrok 统一计费为 `Weekly`，按月周期则为 `Monthly`，精确计算 `WindowDurationMinutes = end - start`）
- 若非统一计费响应中包含 `monthlyLimit` + `used`，同时解析为月度 credits 窗口
- CLI 自身负责凭据读取与刷新，代理设置通过环境变量透传给子进程

## CLI 发现与错误处理

- 查找顺序：`%USERPROFILE%\.grok\bin\grok.exe`、`%USERPROFILE%\.grok\bin\agent.exe` 及 `where.exe`
- 认证失败标记为 `UsageErrorKind.Auth`，提示 `grok login` 并监听 `~/.grok/auth.json` 签名变化自动恢复
- 错误时采用指数退避（封顶 1 小时），支持空闲/锁屏/全屏应用暂停
