# Antigravity 独立代理控制台 (AgyProxyManager)

零外部依赖的 Windows 原生深色桌面控制台（.NET Framework 4.x WinForms），用于管理 `agy-proxy` 独立 Mihomo 实例与宿主机 TUN 模式之间的切换。

## 功能概览

- **实时状态看板**：每 5 秒后台无感刷新独立 Mihomo 进程、端口、内核版本、当前出口、补丁 `version.dll` 注入比例与宿主机 TUN 虚拟网卡状态。
- **防套娃保护**：宿主机开启 TUN 时顶部红框告警；点击启动前再次实时检测，弹窗提醒防止双层代理套娃。
- **节点记忆与热切换**：自动解析 `agy-proxy\mihomo\config.yaml` 中的所有节点与分组（兼容行内与块式 YAML），自动将用户选择的节点与模式保存到 `agy-proxy\data\preferences.json`，并在 Mihomo 运行期间支持直接热切换出口。
- **一键操作**：一键启动并打开 Antigravity、一键卸载切回宿主机 TUN、停止独立 Mihomo（回退至上游部署状态）、创建/恢复代理快捷方式、运行上游 `doctor.ps1` 只读体检。
- **静默托盘与单实例唤起**：点击右上角关闭默认静默最小化到系统托盘（不弹系统通知），再次双击 EXE 自动唤起已运行窗口。

## 从源码编译

Windows 10/11 自带 .NET Framework 4.x 编译器，无需安装 Visual Studio 或 .NET SDK：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
```

编译产物：`agy-proxy\gui\AgyProxyManager.exe`（约 70 KB）。
