# 托盘图标实现

实现：[TrayIcon.cs](../JeekTokenPlanUsage/TrayIcon.cs)、[TrayContextMenu.cs](../JeekTokenPlanUsage/TrayContextMenu.cs)、[NativeMessageWindow.cs](../JeekTokenPlanUsage/NativeMessageWindow.cs)，使用方：[TrayApplicationContext.cs](../JeekTokenPlanUsage/TrayApplicationContext.cs)

## 为什么直接走 `Shell_NotifyIconW` P/Invoke

本程序最多会在系统托盘里同时显示 10 个图标（1 个 anchor，或各 provider 的实际额度图标：Claude 2 + Codex 2 + Antigravity 4 + Grok 1），且工程已完全迁移到 Avalonia + Native AOT（零 WinForms / `System.Drawing` 依赖）。

在 Windows 11 多托盘图标场景下，不带 `NIF_GUID` 的传统托盘图标会导致**拖动重排（drag-to-reorder）失效甚至错乱**：

- Shell 持久化图标位置时默认使用 `(可执行文件路径 + 在数据结构里的位置索引)` 作为 key；同一进程注册多个图标时无法稳定区分。
- 解决方案是通过 P/Invoke 直接调用 `Shell_NotifyIconW` 并为每个图标传入 `NIF_GUID + guidItem`，让每个图标拥有独立、稳定、跨进程重启不变的身份标识。

## 关键设计

### 用量阈值通知

每个 provider 的各用量窗口通过 `WindowThresholdState` 分别记录通知状态，同一周期内 80% 和 95% 各提醒一次；达到 100% 后不再提醒。重置时间可能带有小数秒或在备用接口间存在精度差异，因此以首次已知的重置时间为基准，只有后续重置时间向后推进超过 1 分钟才重新启用通知。1 分钟内的抖动、时间临时缺失、较早的旧时间戳以及用量回落都不会清空记录。状态只保存在内存，重启程序会重新提醒。

### 每个图标一个固定 GUID

[TrayApplicationContext.cs:73-82](../JeekTokenPlanUsage/TrayApplicationContext.cs#L73-L82) 集中声明了 10 个硬编码 GUID（Anchor 1 + Claude 2 + Codex 2 + Antigravity 4 + Grok 1）。一旦发布就**不能再改**——改了之后老用户托盘里的图标位置和“始终显示”设置会全部丢失，因为 Shell 把这些状态绑在 GUID 上。

Debug 构建通过 `AppInstance.TrayGuid` 使用可执行目录派生的独立 GUID 和单实例互斥锁，以便与已安装版本及其他工作区并行运行；Release 的 GUID 和互斥锁保持不变。

### `TaskbarCreated` 重注册

Explorer 崩溃重启或注销重登后，原先注册的图标全部失效。Shell 会向所有顶层窗口广播 `TaskbarCreated` 消息，`TrayIcon.HandleMessage` 监听后重置 `_added` 并重新 `NIM_ADD`（[TrayIcon.cs:275-282](../JeekTokenPlanUsage/TrayIcon.cs#L275-L282)）。

### `NIM_ADD` 失败时的恢复路径

如果 GUID 仍被旧的、已死掉的进程实例占用（例如崩溃后没走 `Dispose`），`NIM_ADD` 会失败。此时先用同一 GUID 发一次 `NIM_DELETE` 强制释放，再重试 `NIM_ADD`（[TrayIcon.cs:204-219](../JeekTokenPlanUsage/TrayIcon.cs#L204-L219)）。这是微软文档给出的标准恢复方式。

### Version 4 回调协议

注册时调用 `NIM_SETVERSION` 切到 `NOTIFYICON_VERSION_4`（[TrayIcon.cs:223-225](../JeekTokenPlanUsage/TrayIcon.cs#L223-L225)）。区别于老协议：

- 鼠标/键盘事件类型放在 `lParam` 的低 16 位（不是 `wParam`）。
- 提供 `WM_CONTEXTMENU`，键盘触发的菜单（Shift+F10 / 菜单键）也能正常工作。

### 右键菜单与 `SetForegroundWindow`

右键菜单由无边框 Avalonia 弹出窗口 [TrayContextMenu](../JeekTokenPlanUsage/TrayContextMenu.cs) 实现（适配 Fluent 深/浅色主题，失焦或按 `Esc` 隐藏）。托盘图标触发右键前仍先对隐藏消息窗口调用 `SetForegroundWindow` 再回调 `TrayContextMenu.ShowAt`（[TrayIcon.cs:287-293](../JeekTokenPlanUsage/TrayIcon.cs#L287-L293)），弹出后经 `WindowActivation.BringToForeground` 获取前台焦点，避免点击菜单外部时菜单无法自动收起。

## 隐藏消息窗口

P/Invoke 版的 `Shell_NotifyIconW` 需要一个 `HWND` 来接收回调。我们通过 AOT 安全的轻量 Win32 封装 [NativeMessageWindow](../JeekTokenPlanUsage/NativeMessageWindow.cs)（单进程仅注册一次窗口类并共享静态 `WndProc` 委托）创建不可见窗口，只用来接收 `WM_TRAYMESSAGE` 和 `WM_TASKBARCREATED`。
