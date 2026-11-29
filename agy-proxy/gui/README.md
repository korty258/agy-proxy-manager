# Antigravity 独立代理控制台 (AgyProxyManager)

基于 **WinUI 3 (Windows App SDK 1.8) + .NET 10** 构建的 Windows 11 原生深色 Fluent Design 2 桌面控制台，用于管理 `agy-proxy` 独立 Mihomo 实例与宿主机 TUN 模式之间的切换。

## 功能概览

- **Fluent Design 2 + Mica 云母界面**：原生深色 Mica 材质背景、扩展自定义标题栏、原生 `InfoBar` 状态与防套娃冲突横幅、Segoe Fluent Icons 与内置 `ContentDialog` 确认弹窗。
- **实时状态看板**：每 5 秒后台无感刷新独立 Mihomo 进程、端口、内核版本、当前出口、补丁 `version.dll` 注入比例与宿主机 TUN 虚拟网卡状态。
- **防套娃保护**：宿主机开启 TUN 时顶部红色告警；点击启动前再次实时检测，弹窗提醒防止双层代理套娃。
- **节点记忆与热切换**：自动解析 `agy-proxy\mihomo\config.yaml` 中的所有节点与分组（兼容行内与块式 YAML），自动将用户选择的节点与模式保存到 `agy-proxy\data\preferences.json`，并在 Mihomo 运行期间支持直接热切换出口。
- **原生 Win32 静默托盘与单实例唤起**：关闭窗口默认静默隐藏到系统托盘（不弹系统通知），根据运行状态动态切换托盘盾牌角标颜色，再次双击 EXE 自动唤起已运行窗口。

## 从源码编译与自包含发布

需要安装 **.NET 10 SDK**：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
```

发布产物输出至 `agy-proxy\gui\publish\AgyProxyManager.exe`（默认开启 `--self-contained true` 与 `WindowsAppSDKSelfContained=true`，可直接分发整个 `gui` 目录给未安装运行时的用户）。
