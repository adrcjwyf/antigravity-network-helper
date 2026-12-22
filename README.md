# Antigravity 启动器 · Windows x64

在同一个窗口启动 Antigravity 独立版或 VS Code，检查代理连接，并处理更新后的重启。

**[下载安装包](https://github.com/adrcjwyf/antigravity-network-helper/releases/latest/download/AntigravityLauncher-Setup.exe)**　·　[便携版 ZIP](https://github.com/adrcjwyf/antigravity-network-helper/releases/latest/download/AntigravityLauncher-portable-win-x64.zip)　·　[更新记录与 SHA-256](https://github.com/adrcjwyf/antigravity-network-helper/releases/latest)

## 开始使用

1. 安装需要的官方客户端或 VS Code 和对应扩展。开启代理客户端的 Windows 系统代理。支持本机 HTTP CONNECT、混合端口及免认证 SOCKS5。
2. 运行安装包，或将便携包完整解压到可写目录，双击 `AntigravityLauncher.exe`。两者均含 Python 运行环境。GitHub 自动生成的 Source code 压缩包只含源码。
3. 选择「启动独立版」或「启动 VS Code」。首次使用和出口变化时，请核对两家 HTTPS 服务测得的 IPv4，再决定是否保存。找不到客户端时，可在设置中指定位置。
4. 使用期间可以将启动器挂到托盘。「一并强制退出」会结束受管理的应用，操作前请先保存工作。

## 客户端更新后

启动器最多保留原端口 90 秒，等待客户端重新启动。若只剩后台进程，点击「恢复窗口」。若显示「待接入」，请保存工作并点击「重连」。强制重启前会再次确认。

代理检查通过仅表示辅助代理可用。工具只管理经它转发的连接，其他流量和上游 DNS 由相应应用与代理客户端决定。公开版不含节点、订阅、个人出口或订阅专用扩展。

详见 [使用说明](使用说明.txt)。

## 从源码构建

在装有 .NET Framework 4.x 的 Windows x64 电脑上，从仓库根目录运行以下 PowerShell 命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\启动器源码\Build.ps1
```

打包时，将 Python 官方的 `python-3.12.10-embed-amd64.zip` 放在仓库上级目录。打包脚本会核对 SHA-256，并将安装包和便携 ZIP 输出到上级目录。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\启动器源码\Package.ps1 -PythonArchive ..\python-3.12.10-embed-amd64.zip
```
