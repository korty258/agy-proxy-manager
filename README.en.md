# agy-proxy-manager

English | [简体中文](README.md)

A standalone **isolated Mihomo orchestrator + zero-dependency native dark WinForms GUI** companion toolkit for **Antigravity** and upstream **[antigravity-proxy](https://github.com/yuaotian/antigravity-proxy)** on Windows.

It runs a dedicated loopback-only Mihomo instance exclusively for Antigravity—never touching Windows system proxy, system DNS, or TUN adapters—while adding **live host-TUN double-proxy detection** and **one-click clean uninstall** so you can switch smoothly between standalone proxy mode and host TUN (e.g. Clash Verge TUN).

---

## Key Features

- **Zero-Invasion Loopback-Only Proxy**
  - Runs an isolated Mihomo instance strictly bound to `127.0.0.1:17897` (controller `127.0.0.1:19188` with random Bearer secret, internal DNS `127.0.0.1:17875`).
  - Automatically generates `agy-proxy/data/config.yaml` at runtime with `allow-lan: false`, `tun.enable: false`, `dns.enhanced-mode: redir-host`, and eliminates `udp://127.0.0.1:*` DNS self-loops without touching your original `config.yaml`.
- **Host TUN Double-Proxy Guard**
  - Detects active host TUN adapters (`Meta Tunnel`, `Wintun`, `Clash`, `Mihomo`, `sing-tun`, etc.) in real time.
  - Blocks accidental double-proxying by default (with explicit `-AllowHostTun` CLI override or GUI confirmation dialog).
- **Modern Native Dark GUI (`AgyProxyManager.exe`, WinUI 3 + .NET 10)**
  - Built with **WinUI 3 (Windows App SDK) + .NET 10**, featuring Windows 11 Mica backdrop, Fluent Design 2 controls, Segoe Fluent Icons, and fully self-contained packaging in Releases (zero pre-installed runtimes required).
  - Live 2×2 dashboard (Mihomo kernel, DLL patch & process injection ratio, host TUN guard, active outlet & shortcuts), live hot-switching without restarting Antigravity, automatic preference persistence (`agy-proxy/data/preferences.json`), silent minimize-to-tray, and real-time UTF-8 log streaming.
- **Reversible State Transitions**
  - **Stop Mihomo (`stop`)**: Terminates only this instance (verifying both executable path and runtime config path—never touching Clash Verge's Mihomo) and restores `config.json` back to the pre-managed upstream state.
  - **One-Click Uninstall (`uninstall.bat`)**: Gracefully closes Antigravity, stops this Mihomo instance, removes injected patch files and proxy shortcuts (preserving official Antigravity shortcuts and your `agy-proxy/mihomo/` files) for clean host-TUN usage.

---

## Quick Start

### Option 1: All-in-One Bundled Release (Recommended)

To prevent breaking upstream changes from silently breaking compatibility, **each release of `agy-proxy-manager` is strictly pinned via [`upstream-lock.json`](upstream-lock.json)** to a tested [`yuaotian/antigravity-proxy`](https://github.com/yuaotian/antigravity-proxy) release (currently **`v2.6.20` Lite**, pure proxy build without host `app.asar` hooks) and its exact SHA-256 checksum. GitHub Actions fetches that pinned release, verifies the checksum, and packages an out-of-the-box `agy-proxy-manager-<tag>-bundle-win-x64.zip`.

1. Download **`agy-proxy-manager-<tag>-bundle-win-x64.zip`** from [Releases](../../releases) and extract it (includes the verified pinned upstream `ide/`, `launcher/`, `doctor.ps1`, and pre-built `AgyProxyManager.exe`).
2. Prepare your Mihomo core binary (GPL-3.0, not bundled) and proxy nodes:
   - Auto-download the recommended `MetaCubeX/mihomo` core (from `upstream-lock.json`) + Geo databases:
     ```powershell
     powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\fetch-deps.ps1" -Mihomo -Geo
     ```
   - Or manually place `mihomo-windows-amd64-v3.exe` (and `geoip.dat` / `geosite.dat` for `rule` mode) into `agy-proxy\mihomo\`.
   - Copy `agy-proxy\mihomo\config.example.yaml` to `agy-proxy\mihomo\config.yaml` and add your proxy nodes.
3. Launch `agy-proxy\gui\AgyProxyManager.exe`, select your outlet node & mode (`global` or `rule`), and click **Start Standalone Proxy & Launch Antigravity**.

### Option 2: Addon-Only Release or Source Clone

- Already have the compatible upstream `antigravity-proxy` extracted? Download **`agy-proxy-manager-<tag>-addon-win-x64.zip`** from [Releases](../../releases) and extract it into your upstream folder.
- Building from source after `git clone`:
  ```powershell
  # 1) Fetch & strictly verify the pinned upstream antigravity-proxy + Mihomo + Geo databases (pass -UpstreamTag <tag> to test an override)
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\fetch-deps.ps1" -Upstream -Mihomo -Geo

  # 2) Build AgyProxyManager.exe and run self-tests
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
  ```

---

## Testing & Building

```powershell
# Run 20 PowerShell unit tests
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\agy-mihomo.tests.ps1"

# Build AgyProxyManager.exe and run self-tests
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "agy-proxy\gui\build.ps1" -RunSelfTest
```

---

## License & Attribution

- Source code in this repository is licensed under the [MIT License](LICENSE).
- Bundled Release archives (`*-bundle-win-x64.zip`) redistribute unmodified official releases of [`yuaotian/antigravity-proxy`](https://github.com/yuaotian/antigravity-proxy) under the **BSD-2-Clause** license (full notice in [`THIRD_PARTY_LICENSES/antigravity-proxy-LICENSE.txt`](THIRD_PARTY_LICENSES/antigravity-proxy-LICENSE.txt)).
- Mihomo core binaries (GPL-3.0) and GeoIP/GeoSite databases are not included in the repository or Release archives; obtain them separately via `agy-proxy\fetch-deps.ps1` or upstream releases.
