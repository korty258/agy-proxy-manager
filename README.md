# agy-proxy-manager

[English](README.en.md) | 简体中文

为 Windows 端 **Antigravity** 与上游 **`antigravity-proxy`** 打造的**独立隔离 Mihomo 代理编排套件 + 零依赖深色原生 GUI 控制台**。

它的核心目标是让 **Antigravity 单独走一个仅监听本机回环的独立 Mihomo 实例**，完全不改 Windows 系统代理、不改系统 DNS、不启用 TUN；同时内置**宿主机 TUN 防套娃监测**与**一键卸载切回宿主机 TUN（如 Clash Verge TUN）**，方便在“独立代理”与“宿主机 TUN 纯净模式”之间零心智切换。

---

## 核心特性

- **进程级独立代理（零系统侵入）**
  - 独立 Mihomo 实例强制绑定 `127.0.0.1:17897`（控制口 `127.0.0.1:19188` 带随机 Bearer 密钥、内部 DNS `127.0.0.1:17875`）。
  - 运行时自动改写基础配置到 `agy-proxy/data/config.yaml`：强制 `allow-lan: false`、`tun.enable: false`、`dns.enhanced-mode: redir-host`，并自动消除 `udp://127.0.0.1:*` DNS 自回环，**绝不修改你的原始 `config.yaml`**。
- **宿主机 TUN 防套娃保护**
  - 实时检测宿主机活跃 TUN 虚拟网卡（`Meta Tunnel` / `Wintun` / `Clash` / `Mihomo` / `sing-tun` 等）。
  - 当宿主机开启 TUN 时，默认阻断独立代理启动（CLI 支持 `-AllowHostTun` 覆盖，GUI 弹窗二次确认），防止双层代理套娃。
- **原生深色 GUI 控制台（零第三方依赖）**
  - 纯 C# + .NET Framework 4.x WinForms 编译成单文件 `AgyProxyManager.exe`（约 70 KB，无需安装额外运行时）。
  - 实时 2×2 状态卡片（Mihomo 状态、补丁与进程注入数、TUN 防套娃监测、当前出口与快捷方式）、运行中热切换出口节点、自动记住上次选择的节点与模式（`agy-proxy/data/preferences.json`）、静默最小化托盘（无系统通知打扰）、实时 UTF-8 日志流。
- **可逆的状态切换**
  - **停止独立 Mihomo（`stop`）**：安全停止本实例 Mihomo（同时校验进程路径与运行配置，绝不误杀 Clash Verge 等其他 Mihomo），并将 `config.json` 精确还原为托管前的上游部署状态。
  - **一键卸载（`uninstall.bat`）**：安全关闭占用 `version.dll` 的 Antigravity 进程、停止本实例 Mihomo、清理安装目录补丁与代理快捷方式（保留官方 `Antigravity` 快捷方式与 `agy-proxy/mihomo/` 母本），一键回到官方纯净状态以配合宿主机 TUN 使用。

---

## 目录结构

```text
agy-proxy-manager/
├── uninstall.bat                     # 一键卸载切回宿主机 TUN（ASCII + CRLF）
├── README.md / README.en.md
├── LICENSE                           # MIT
└── agy-proxy/
    ├── agy-mihomo.bat                # 命令行交互菜单 / 子命令入口
    ├── agy-mihomo.ps1                # 独立 Mihomo 编排、防套娃、配置原子读写核心脚本
    ├── uninstall-proxy.ps1           # 一键卸载与自检脚本
    ├── agy-mihomo.tests.ps1          # PowerShell 单元测试套件（18 项）
    ├── mihomo/
    │   ├── config.example.yaml       # 脱敏示例配置（复制为 config.yaml 后填入节点）
    │   └── README.md                 # 内核与配置放置说明
    └── gui/
        ├── build.ps1                 # 使用系统自带 csc.exe 编译与 --self-test 自检
        ├── README.md
        └── src/                      # 零依赖 WinForms 深色 GUI 源码
```

---

## 快速上手

### 前置依赖（本仓库不包含第三方二进制）

1. **上游 `antigravity-proxy` 发行包**（提供 `ide/version.dll`、`ide/config.json`、`launcher/AntigravityLauncher.exe`、`doctor.ps1` 等）。
2. **Mihomo 内核**（Windows amd64-v3 可执行文件，推荐从 Mihomo 官方 Releases 获取）与你自己的 `config.yaml` 代理配置。

### 安装步骤

1. 从本仓库 [Releases](../../releases) 下载打包好的 zip（或克隆本仓库后自行编译），将本项目的 `agy-proxy/` 目录与 `uninstall.bat` 放入上游 `antigravity-proxy` 解压后的根目录中。
2. 准备独立 Mihomo 文件放入 `agy-proxy/mihomo/`：
   - 放入 `mihomo-windows-amd64-v3.exe`
   - 复制 `agy-proxy/mihomo/config.example.yaml` 为 `agy-proxy/mihomo/config.yaml` 并填入你的代理节点
   - （可选，`rule` 模式需要）放入 `geoip.dat` 与 `geosite.dat`
3. 若是从源码克隆，先在 PowerShell 中编译 GUI：
   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
   ```
4. 双击 `agy-proxy\gui\AgyProxyManager.exe` 打开深色控制台：
   - 确认宿主机 TUN 处于关闭状态
   - 在下拉框选择出口节点与模式（`global` 或 `rule`，会自动记住）
   - 点击 **「启动独立代理并打开 Antigravity」** 即可自动启动独立 Mihomo、校验出口连通性、同步 `version.dll` 与 `config.json` 并通过上游 Launcher 启动客户端

---

## 常用命令行用法

```powershell
# 交互式菜单
.\agy-proxy\agy-mihomo.bat

# 启动独立代理并通过上游 Launcher 打开 Antigravity（不传 -Outlet 时读取上次偏好或自动选首个节点）
.\agy-proxy\agy-mihomo.bat start -Launch

# 指定出口节点与模式启动
.\agy-proxy\agy-mihomo.bat start -Launch -Mode global -Outlet "Your-Node-Name"

# 查看详细状态（含出口连通性测试、注入比例、TUN 检测）
.\agy-proxy\agy-mihomo.bat status

# 创建/恢复桌面与开始菜单的「Antigravity (代理)」快捷方式
.\agy-proxy\agy-mihomo.bat install-shortcuts

# 停止独立 Mihomo 并恢复上游 config.json（须先退出 Antigravity）
.\agy-proxy\agy-mihomo.bat stop

# 一键卸载所有补丁与代理快捷方式，切回官方纯净状态 / 宿主机 TUN
.\uninstall.bat
```

---

## 本地测试与构建

```powershell
# 运行 18 项 PowerShell 单元测试
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\agy-mihomo.tests.ps1"

# 编译 GUI 并运行 --self-test（含布局、偏好持久化、UTF-8 捕获、子进程管道分离回归测试）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
```

---

## 许可与致谢

- 本项目源码采用 [MIT License](LICENSE) 开源。
- 本仓库**不包含**任何上游 `antigravity-proxy` 二进制、Mihomo 内核（GPL-3.0）或个人代理配置，请遵守各上游项目许可协议并自行获取对应组件。
