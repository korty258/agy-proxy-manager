# agy-proxy-manager

English | [简体中文](README.md)

A standalone **isolated Mihomo orchestrator + zero-dependency native dark WinForms GUI** companion toolkit for **Antigravity** and upstream **`antigravity-proxy`** on Windows.

It runs a dedicated loopback-only Mihomo instance exclusively for Antigravity—never touching Windows system proxy, system DNS, or TUN adapters—while adding **live host-TUN double-proxy detection** and **one-click clean uninstall** so you can switch smoothly between standalone proxy mode and host TUN (e.g. Clash Verge TUN).

---

## Key Features

- **Zero-Invasion Loopback-Only Proxy**
  - Runs an isolated Mihomo instance strictly bound to `127.0.0.1:17897` (controller `127.0.0.1:19188` with random Bearer secret, internal DNS `127.0.0.1:17875`).
  - Automatically generates `agy-proxy/data/config.yaml` at runtime with `allow-lan: false`, `tun.enable: false`, `dns.enhanced-mode: redir-host`, and eliminates `udp://127.0.0.1:*` DNS self-loops without touching your original `config.yaml`.
- **Host TUN Double-Proxy Guard**
  - Detects active host TUN adapters (`Meta Tunnel`, `Wintun`, `Clash`, `Mihomo`, `sing-tun`, etc.) in real time.
  - Blocks accidental double-proxying by default (with explicit `-AllowHostTun` CLI override or GUI confirmation dialog).
- **Zero-Dependency Native Dark GUI (`AgyProxyManager.exe`)**
  - Pure C# compiled with built-in Windows .NET Framework 4.x `csc.exe` (~70 KB single executable, no external runtimes).
  - Live 2×2 dashboard (Mihomo kernel, DLL patch & process injection ratio, host TUN guard, active outlet & shortcuts), live hot-switching without restarting Antigravity, automatic preference persistence (`agy-proxy/data/preferences.json`), silent minimize-to-tray, and real-time UTF-8 log streaming.
- **Reversible State Transitions**
  - **Stop Mihomo (`stop`)**: Terminates only this instance (verifying both executable path and runtime config path—never touching Clash Verge's Mihomo) and restores `config.json` back to the pre-managed upstream state.
  - **One-Click Uninstall (`uninstall.bat`)**: Gracefully closes Antigravity, stops this Mihomo instance, removes injected patch files and proxy shortcuts (preserving official Antigravity shortcuts and your `agy-proxy/mihomo/` files) for clean host-TUN usage.

---

## Prerequisites (Not Bundled)

This repository contains **only** the source code and scripts of `agy-proxy-manager`:

1. **Upstream `antigravity-proxy` release** (`ide/version.dll`, `ide/config.json`, `launcher/AntigravityLauncher.exe`, `doctor.ps1`, etc.).
2. **Mihomo core binary** (`mihomo-windows-amd64-v3.exe`, GPL-3.0) and your own `config.yaml` (plus `geoip.dat` / `geosite.dat` if using `rule` mode).

---

## Quick Start

1. Download a release zip (or clone this repo) and place `agy-proxy/` and `uninstall.bat` into your extracted upstream `antigravity-proxy` directory.
2. Put your Mihomo binary (`mihomo-windows-amd64-v3.exe`) into `agy-proxy/mihomo/`, copy `agy-proxy/mihomo/config.example.yaml` to `agy-proxy/mihomo/config.yaml`, and configure your proxy nodes.
3. If building from source, run:
   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
   ```
4. Launch `agy-proxy\gui\AgyProxyManager.exe`, pick your outlet node & mode (`global` or `rule`), and click **Start Standalone Proxy & Launch Antigravity**.

---

## Testing & Building

```powershell
# Run 18 PowerShell unit tests
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\agy-mihomo.tests.ps1"

# Build AgyProxyManager.exe and run self-tests
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
```

---

## License

Released under the [MIT License](LICENSE). Third-party components (upstream `antigravity-proxy`, Mihomo core, GeoIP/GeoSite databases) remain subject to their own respective licenses.
