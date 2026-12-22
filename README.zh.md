# JeekTokenPlanUsage

[English](README.md) | 简体中文

轻量常驻的 **Windows AI 订阅配额监控托盘工具**：直接复用本机已登录的 CLI / IDE 凭据（无需额外登录），把各家 AI 订阅套餐的实时用量百分比直接画在系统托盘图标和任务栏组件里，一眼掌握余量与重置倒计时。

**下载**：[Windows 一键安装 (install.cmd)](https://cnb.cool/tifish-dev/JeekTokenPlanUsage/-/releases/download/latest/install.cmd) | [Windows 便携版 (zip)](https://cnb.cool/tifish-dev/JeekTokenPlanUsage/-/releases/download/latest/JeekTokenPlanUsage-win-x64.zip)

## 核心特色

### 一站式监控主流 AI 订阅套餐
- **免二次登录，直接读取本机工具状态**：
  - **Claude**（Claude Code）— 5 小时与每周配额窗口
  - **Codex**（OpenAI）— 5 小时与每周配额窗口
  - **Antigravity**（Gemini / Claude & GPT）— 5 小时、每周与每月分组配额窗口（自动解析 `agy usage --json` 并具备旧版 CLI / ConPTY 回退）
  - **Grok**（xAI）— CLI 计费窗口

### 托盘直显、任务栏组件与阈值预警
- **低干扰实时可视化**：按平台渲染清晰的百分比托盘图标与悬停提示，点击展开完整详情与重置时间；支持可选的任务栏小组件常驻显示。
- **用量阈值通知与智能节制**：达到 80% / 95% 阈值自动弹出提醒；支持锁屏、空闲与全屏应用时暂停轮询，错误指数退避，认证失效时监听凭据目录变化自动恢复。

### 灵活代理、便携配置与内置 MCP
- **开箱适配各种网络环境**：支持系统代理、直连与自定义代理模式并透传给 CLI 子进程；支持中英文、深色/浅色主题与便携/漫游配置存储。
- **原生 MCP 接口**：随包提供 `JeekTokenPlanUsageMcp.exe`（命名管道通信），让 AI 客户端也能查询当前各平台配额，详见 [bin/MCP.md](bin/MCP.md)。
- **Native AOT 独立发布**：免装 .NET 运行时，安装脚本自动创建开始菜单与开机启动快捷方式，不写注册表，支持双源测速自更新。

## 开发与参考

需要 .NET 10 SDK，运行 `Run.cmd` 启动 Debug 版，`Build.cmd` 用于 Release 打包。各 Provider 实现说明见 [Docs/](Docs/)，共享库见 [JeekTools.NET](https://github.com/tifish/JeekTools.NET)。

许可证：[Apache-2.0](LICENSE)
