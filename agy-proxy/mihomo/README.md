# `agy-proxy/mihomo/` 目录说明

本目录用于存放**独立 mihomo 实例**所需的内核与基础配置（均已加入 `.gitignore`，不会被提交到 Git）。

请自行准备以下文件放入本目录：

1. **`mihomo-windows-amd64-v3.exe`**（必需）
   - 从 Mihomo 官方 Releases 下载 Windows amd64-v3 可执行文件并重命名为 `mihomo-windows-amd64-v3.exe`（或通过 `-MihomoExe` 指定自定义路径）。
2. **`config.yaml`**（必需）
   - 复制本目录下的 `config.example.yaml` 为 `config.yaml`，填入你自己的代理节点或订阅配置。
   - 运行时脚本会自动生成隔离配置到 `agy-proxy/data/config.yaml`（强制 `127.0.0.1` 回环、`allow-lan: false`、`tun.enable: false`、`redir-host`），**不会修改你这里的原始 `config.yaml`**。
3. **`geoip.dat` & `geosite.dat`**（推荐，`rule` 模式下需要）
   - 若使用 `rule` 模式，请将对应的 Geo 数据库放在本目录，脚本启动时会自动同步到 `agy-proxy/data/`。
