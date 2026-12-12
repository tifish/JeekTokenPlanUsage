# 自动更新

版本号使用 Git 提交数。本地开发版本为 `0.0.0.0`，Debug 禁用常规更新检查和安装，仍可只读探测版本清单。

应用使用 JeekTools.NET 的 `AppUpdateClient`，暂存目录为 `%LocalAppData%\JeekTokenPlanUsage\Update`。启动后 5 秒、每小时、手动菜单和 MCP 共用以下流程。

1. 按应用代理设置并行读取 GitHub 与 CNB 的 `latest.json`。单次限时 8 秒，遇到超时、连接中断、TLS 握手失败或 HTTP 408、500、502、503、504 时，该源最多重试两次，分别等待 1 秒和 3 秒。证书校验始终开启。
2. 收到有效清单后最多再等 400 毫秒，取已返回的最高版本并取消剩余请求。所有源都失败时，托盘通知提示检查网络和代理。日志和 MCP 按源列出每次尝试的结果，仅记录 HTTP 状态、异常类别或套接字错误码。
3. 有新版本时按下载镜像偏好准备更新包，校验解压后弹出非模态确认窗口。选择稍后或关闭窗口会推迟安装。
4. 确认后先保存设置，保存失败则取消安装。暂存的可执行文件通过 `--apply-update` 等待旧进程退出、更新程序文件并重启，保留 Config 和 Logs。

MCP 的 `ui_action` 操作 `check_update` 立即返回操作 ID 和状态。通过 `get_ui_state.operation` 轮询，状态为 `awaiting_user` 时只能在 GUI 确认安装。

排查网络问题时调用无参数的 `probe_update_manifest`。Debug 和正式版均使用上述清单策略，成功返回 `source` 和 `version`，失败返回脱敏的 `error`。探测不会下载更新包、修改待安装版本或触发安装。
