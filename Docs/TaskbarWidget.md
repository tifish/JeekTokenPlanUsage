# 任务栏组件实现

实现：[TaskbarWidget.cs](../JeekTokenPlanUsage/TaskbarWidget.cs)，使用方：[TrayApplicationContext.cs](../JeekTokenPlanUsage/TrayApplicationContext.cs)。可在设置窗口的「在任务栏显示组件 / Show widget on taskbar」复选框开关，默认关闭。

参考 [CodeZeno/Claude-Code-Usage-Monitor](https://github.com/CodeZeno/Claude-Code-Usage-Monitor)：在任务栏上（时钟/托盘左侧）显示每个 provider 两个时间窗口的进度条 + 百分比 + 重置剩余时间。每格形如 `CL 5h ▓░ 24%   3h`（剩余时间只显示最大单位以省空间）。剩余时间用 1 秒定时器在分钟变化时重绘以保持实时（见 [`OnTick`](../JeekTokenPlanUsage/TaskbarWidget.cs)）。

组件内所有文字（窗口标签、百分比、剩余时间、错误占位）都使用对应 provider 的主色，便于快速区分 Claude / Codex / Antigravity / Grok。

## 为什么不用 Windows AppBar

AppBar（`SHAppBarMessage` + `ABM_NEW/SETPOS`）会在屏幕某条边上**预留一整条**空间，对一个小组件来说太占地方，而且与本就是 AppBar 的任务栏会互相挤位置。参考项目和本实现都不用 AppBar，而是把窗口**嵌进任务栏本体**。

## 关键设计

### 嵌入任务栏（`SetParent` 进 `Shell_TrayWnd`）

[TaskbarWidget.cs `EnsureEmbedded`](../JeekTokenPlanUsage/TaskbarWidget.cs)：

- 找到任务栏窗口 `Shell_TrayWnd`，把我们的窗口样式从 `WS_POPUP` 改成 `WS_CHILD | WS_CLIPSIBLINGS`，再 `SetParent` 成它的子窗口。
- 这样组件随任务栏一起行为：全屏时隐藏、自动隐藏时跟着滑出、z-order 正确。
- 跨进程 `SetParent`（任务栏属于 explorer.exe）是允许的；窗口消息仍在我们自己的线程上处理。

### 相对托盘区定位

[`Position`](../JeekTokenPlanUsage/TaskbarWidget.cs)：取任务栏矩形，再用 `FindWindowEx` 找到 `TrayNotifyWnd`（托盘通知区）的左边界，把组件放在它左侧，留一个可拖动调整的 `offset` 间距。嵌入时坐标相对父窗口（任务栏），回退模式下用屏幕坐标。

一个 1 秒的 `Timer` 周期性重定位，跟随任务栏移动 / 托盘宽度变化（拖动期间跳过，避免和用户抢）。

### 分层窗口渲染（`UpdateLayeredWindow`）

窗口由 `NativeMessageWindow` 创建并带 `WS_EX_LAYERED`，从不走 `WM_PAINT`（零 WinForms / `System.Drawing` 依赖）。每次刷新在 [`Render`](../JeekTokenPlanUsage/TaskbarWidget.cs) 中用 **SkiaSharp**（`SKBitmap` / `SKCanvas`，`SKColorType.Bgra8888` + `SKAlphaType.Premul`）绘制内容，再由 [`PresentBitmap`](../JeekTokenPlanUsage/TaskbarWidget.cs) 通过 `Buffer.MemoryCopy` 拷进自建的 32bpp `CreateDIBSection` 并调用 `UpdateLayeredWindow(ULW_ALPHA)` 推送到窗口。背景填不透明的实色（贴近任务栏底色：深 `#202020` / 浅 `#F3F3F3`）。`pptDst` 传 `null`，位置由 `MoveWindow` 单独控制。

配色跟随**系统（Windows）任务栏主题**而非应用主题：任务栏底色由注册表 `…\Themes\Personalize\SystemUsesLightTheme` 决定，可能与应用主题（`AppsUseLightTheme`）不同，因此通过 [SystemTheme.TaskbarDark](../JeekTokenPlanUsage/SystemTheme.cs) 单独读取，而不沿用应用的 `SystemTheme.IsDarkTheme`。

主题 / DPI 切换**即时响应**：[TrayApplicationContext](../JeekTokenPlanUsage/TrayApplicationContext.cs) 里的 `SystemChangeListener`（基于 `NativeMessageWindow` 的顶层隐藏窗口）监听系统广播 `WM_SETTINGCHANGE("ImmersiveColorSet")` / `WM_THEMECHANGED` / `WM_DISPLAYCHANGE` / `WM_DPICHANGED`，收到后立刻通知组件重绘（组件是任务栏的子窗口、可能收不到广播，必须由顶层窗口代收）。每秒的 `OnTick` 再检测任务栏高度和主题作为兜底。

### 拖动调整位置

`WS_EX_NOACTIVATE` 子窗口仍能收到鼠标消息。左键按下 `SetCapture`，移动超过阈值才算拖动并实时更新 `offset` 重定位；松开时若发生过拖动就持久化 `offset`，否则当作左键点击（弹出详情）。右键收到 `WM_RBUTTONUP` / `WM_CONTEXTMENU` 后读取光标位置回调打开共享的 Avalonia [TrayContextMenu](../JeekTokenPlanUsage/TrayContextMenu.cs)（弹出后由 `WindowActivation.BringToForeground` 获取前台）。

### Explorer 重启重嵌

[`HandleMessage`](../JeekTokenPlanUsage/TaskbarWidget.cs) 监听 `TaskbarCreated` 广播，explorer 崩溃重启后重置 `_embedded = false` 并调用 `RefreshVisual()` 重新嵌入和重绘。

### 回退：顶层置顶窗口

找不到 `Shell_TrayWnd` 时不嵌入，改为 `WS_EX_TOPMOST` 顶层窗口贴在托盘区原位（[`EnsureEmbedded`](../JeekTokenPlanUsage/TaskbarWidget.cs)）。

## 与托盘图标的关系

组件与托盘图标相互独立，可同时开启，也可在设置窗口中隐藏全部托盘图标只留组件。数据来源同一套 provider 快照，由 [TrayApplicationContext.UpdateWidget](../JeekTokenPlanUsage/TrayApplicationContext.cs) 在每次刷新后推送。
