# agy-proxy-manager

[English](README.en.md) | 简体中文

为 Windows 端 **Antigravity** 与上游 **[antigravity-proxy](https://github.com/yuaotian/antigravity-proxy)** 打造的**独立隔离 Mihomo 代理编排套件 + 零依赖深色原生 GUI 控制台**。

它的核心目标是让 **Antigravity 单独走一个仅监听本机回环的独立 Mihomo 实例**，完全不改 Windows 系统代理、不改系统 DNS、不启用 TUN；同时内置**宿主机 TUN 防套娃监测**与**一键卸载切回宿主机 TUN（如 Clash Verge TUN）**，方便在“独立代理”与“宿主机 TUN 纯净模式”之间零心智切换。

---

## 核心特性

- **进程级独立代理（零系统侵入）**
  - 独立 Mihomo 实例强制绑定 `127.0.0.1:17897`（控制口 `127.0.0.1:19188` 带随机 Bearer 密钥、内部 DNS `127.0.0.1:17875`）。
  - 运行时自动改写基础配置到 `agy-proxy/data/config.yaml`：强制 `allow-lan: false`、`tun.enable: false`、`dns.enhanced-mode: redir-host`，并自动消除 `udp://127.0.0.1:*` DNS 自回环，**绝不修改你的原始 `config.yaml`**。
- **宿主机 TUN 防套娃保护**
  - 实时检测宿主机活跃 TUN 虚拟网卡（`Meta Tunnel` / `Wintun` / `Clash` / `Mihomo` / `sing-tun` 等）。
  - 当宿主机开启 TUN 时，默认阻断独立代理启动（CLI 支持 `-AllowHostTun` 覆盖，GUI 弹窗二次确认），防止双层代理套娃。
- **原生深色 GUI 控制台（WinUI 3 + .NET 10 · 全自包含零依赖）**
  - 基于 **WinUI 3 (Windows App SDK) + .NET 10**，采用 Windows 11 Mica 云母材质、Fluent Design 2 控件与 Segoe Fluent Icons，Release 发行包内置完整自包含运行时，解压即用无需预先安装额外组件。
  - 实时 2×2 状态卡片（Mihomo 状态、补丁与进程注入数、TUN 防套娃监测、当前出口与快捷方式）、运行中热切换出口节点、自动记住上次选择的节点与模式（`agy-proxy/data/preferences.json`）、原生 Win32 静默最小化托盘（无系统通知打扰）、可滚动复制的实时 UTF-8 日志流。
- **可逆的状态切换**
  - **停止独立 Mihomo（`stop`）**：安全停止本实例 Mihomo（同时校验进程路径与运行配置，绝不误杀 Clash Verge 等其他 Mihomo），并将 `config.json` 精确还原为托管前的上游部署状态。
  - **一键卸载（`uninstall.bat`）**：安全关闭占用 `version.dll` 的 Antigravity 进程、停止本实例 Mihomo、清理安装目录补丁与代理快捷方式（保留官方 `Antigravity` 快捷方式与 `agy-proxy/mihomo/` 母本），一键回到官方纯净状态以配合宿主机 TUN 使用。

---

## 目录结构

```text
agy-proxy-manager/
├── uninstall.bat                         # 一键卸载切回宿主机 TUN（ASCII + CRLF）
├── upstream-lock.json                    # 绑定经测试验证的上游版本与精确 SHA-256
├── README.md / README.en.md
├── LICENSE                               # MIT
├── THIRD_PARTY_LICENSES/
│   └── antigravity-proxy-LICENSE.txt     # 上游 antigravity-proxy (BSD-2-Clause) 许可声明
└── agy-proxy/
    ├── agy-mihomo.bat                    # 命令行交互菜单 / 子命令入口
    ├── agy-mihomo.ps1                    # 独立 Mihomo 编排、防套娃、配置原子读写核心脚本
    ├── uninstall-proxy.ps1               # 一键卸载与自检脚本
    ├── fetch-deps.ps1                    # 按 upstream-lock.json 拉取并校验上游包 / Mihomo
    ├── agy-mihomo.tests.ps1              # PowerShell 单元测试套件（20 项）
    ├── mihomo/
    │   ├── config.example.yaml           # 脱敏示例配置（复制为 config.yaml 后填入节点）
    │   └── README.md                     # 内核与配置放置说明
    └── gui/
        ├── build.ps1                     # .NET 10 + WinUI 3 自包含发布与 --self-test 自检
        ├── README.md
        └── src/                          # WinUI 3 + .NET 10 XAML / C# 源码（AgyProxyManager.csproj）
```

---

## 快速上手

### 方式一：下载「一体化整合包」（推荐 ⭐）

为防止上游破坏性更新导致兼容问题，**每个 `agy-proxy-manager` 发布版均通过 [`upstream-lock.json`](upstream-lock.json) 严格绑定一个经过测试的上游版本**（当前锁定 [`yuaotian/antigravity-proxy` **`v2.6.20` Lite 纯净版**](https://github.com/yuaotian/antigravity-proxy/releases/tag/v2.6.20) 与精确 SHA-256 哈希，不含宿主 `app.asar` 改写模块）。GitHub Actions 会在发布时按锁定版本自动拉取、强校验哈希并打成开箱即用的 `agy-proxy-manager-<tag>-bundle-win-x64.zip`。

1. 前往 [Releases](../../releases) 下载 **`agy-proxy-manager-<tag>-bundle-win-x64.zip`** 并解压到任意目录（已内置与当前版本绑定验证的上游 `ide/`、`launcher/`、`doctor.ps1` 与编译好的 `AgyProxyManager.exe`）。
2. 准备独立 Mihomo 内核（GPL-3.0，不包含在压缩包内）与个人节点配置：
   - 可直接运行脚本自动下载 [`upstream-lock.json`](upstream-lock.json) 建议的 `MetaCubeX/mihomo` 内核与 Geo 数据库：
     ```powershell
     powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\fetch-deps.ps1" -Mihomo -Geo
     ```
   - 或手动将 `mihomo-windows-amd64-v3.exe`（及 `rule` 模式所需的 `geoip.dat`、`geosite.dat`）放入 `agy-proxy\mihomo\`。
   - 复制 `agy-proxy\mihomo\config.example.yaml` 为 `agy-proxy\mihomo\config.yaml`，填入你自己的代理节点或订阅配置。
3. 双击 `agy-proxy\gui\AgyProxyManager.exe` 打开深色控制台：
   - 确认宿主机 TUN 处于关闭状态
   - 在下拉框选择出口节点与模式（`global` 或 `rule`，会自动记住）
   - 点击 **「启动独立代理并打开 Antigravity」** 即可自动启动独立 Mihomo、校验出口连通性、同步 `version.dll` 与 `config.json` 并通过上游 Launcher 启动客户端

### 方式二：仅下载增量包 / 从源码构建

- 若你本机已经解压了对应兼容版本的上游 `antigravity-proxy`，可下载 [Releases](../../releases) 中的 **`agy-proxy-manager-<tag>-addon-win-x64.zip`**，直接覆盖解压到上游目录根目录即可。
- 若直接 `git clone` 本仓库开发或自用，可按顺序执行：
  ```powershell
  # 1) 按 upstream-lock.json 拉取并严格校验锁定版本（如需强行测试其他版本，可加 -UpstreamTag <tag>）
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\fetch-deps.ps1" -Upstream -Mihomo -Geo

  # 2) 编译 GUI 并运行 --self-test 自检
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
  ```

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
# 运行 20 项 PowerShell 单元测试
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\agy-mihomo.tests.ps1"

# 编译 GUI 并运行 --self-test（含布局、偏好持久化、UTF-8 捕获、子进程管道分离回归测试）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
```

---

## 许可与致谢

- 本项目源码采用 [MIT License](LICENSE) 开源。
- 一体化 Release 发行包中包含未经修改的上游 [`yuaotian/antigravity-proxy`](https://github.com/yuaotian/antigravity-proxy) 官方发布产物（依据 **BSD-2-Clause** 协议再分发，完整授权条款见 [`THIRD_PARTY_LICENSES/antigravity-proxy-LICENSE.txt`](THIRD_PARTY_LICENSES/antigravity-proxy-LICENSE.txt)）。
- 本仓库与 Release 发行包均**不包含** Mihomo 内核（GPL-3.0）、GeoIP/GeoSite 数据库或任何个人代理配置，请通过 `agy-proxy\fetch-deps.ps1` 或官方渠道按各自许可协议自行获取。
