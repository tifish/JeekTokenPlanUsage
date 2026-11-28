# Cursor 用量获取

实现：[CursorUsageProvider.cs](../JeekTokenPlanUsage/CursorUsageProvider.cs)

## 说明

`cursor-agent` CLI 目前未提供无头用量查询子命令，与 T3 Code（`packages/provider-cursor/src/server/usageLimits.ts`）一致，本应用通过本地 CLI/IDE 凭据调用 Cursor 官方 Connect RPC 接口获取当前计费周期用量。

## 凭据来源优先级

1. 环境变量 `CURSOR_AUTH_TOKEN`
2. Cursor CLI 配置文件 `%USERPROFILE%\.cursor\cli-config.json`（`authInfo`）
3. Cursor IDE SQLite 数据库 `%APPDATA%\Cursor\User\globalStorage\state.vscdb`（`cursorAuth/accessToken`）

## 数据来源

### 1. Connect RPC（主路径，单次请求）

```text
POST https://api2.cursor.sh/aiserver.v1.DashboardService/GetCurrentPeriodUsage
Authorization: Bearer <token>
connect-protocol-version: 1
x-cursor-client-type: cli
```

响应同时包含 `billingCycleStart`、`billingCycleEnd` 与 `planUsage`（`autoPercentUsed`、`apiPercentUsed`、`totalPercentUsed`），可直接算出准确的计费周期总时长（`WindowDurationMinutes`）用于 T3 Code 均速刻度线。

### 2. Dashboard Cookie 回退路径

当 Connect RPC 不可用且凭据为含 `sub` 的 JWT 时，自动回退到 `https://cursor.com/api/dashboard/get-current-period-usage` + `https://cursor.com/api/usage?user=<userId>`。

## 响应映射

- `autoPercentUsed` → `Cursor Models`（主图标 `Auto`）
- `apiPercentUsed` → `Other Models`（次图标 `API`）
- `totalPercentUsed` → 当无细分池时显示为 `Overall`
