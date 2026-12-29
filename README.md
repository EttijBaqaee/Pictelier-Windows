# <img src="public/pwa-icon-192.png" alt="" width="32" height="32" align="absmiddle" /> 绘坊 · Pictelier Windows · 0.3.66.28 R2

[![简体中文](https://img.shields.io/badge/简体中文-当前页面-blue)](README.md) [![English](https://img.shields.io/badge/English-Readme-lightgrey)](README.en.md)

绘坊 Windows 版是一款可在自己电脑上运行的 AI 图像与视频创作工作台。解压后双击启动，在原生 WinUI 3 界面中创作、编辑和管理作品。任务记录、图片与视频保存在你指定的目录，也可以开启网页服务，让手机和其他设备访问同一座作品墙。

**[下载 Windows x64 便携版 · 214.8 MiB](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.28-win.2/Pictelier-0.3.66.28-Windows-x64.zip)** · [最新发布](https://github.com/EttijBaqaee/Pictelier-Windows/releases/latest) · [使用说明](portable/使用说明.txt) · [Docker / 1Panel 版](https://github.com/EttijBaqaee/pictelier)

> 下载带有 **Windows-x64** 的 ZIP。GitHub 自动生成的 **Source code** 是源码，不能直接启动。无需另装 Docker、Node.js 或 WebView2。程序不含模型、额度或服务商密钥；生成请求会发送到你配置的服务商，可能产生费用。

**快速导航**　[首次使用](#start) · [本次更新](#changes) · [网页与托盘](#access) · [升级与恢复](#recovery) · [下载校验](#verify) · [构建与许可](#source)

<a id="start"></a>
## 首次使用

1. 将 ZIP **完整解压**到可写的本机短路径，例如 `D:\Pictelier`。不要只复制 EXE，也不要从压缩包内运行。
2. 双击 `Pictelier.exe`，设置管理员密码，单独保存向导生成的恢复码。已有数据请先阅读[升级与恢复](#recovery)，不要用随机新密钥打开原数据库。
3. 选择数据目录和网页访问方式。**只在本机使用建议关闭网页服务**，需要本机浏览器时选择 `127.0.0.1`。首次默认开启网页并监听 `0.0.0.0:8787`。
4. 用管理员密码登录，在 **设置 → API 配置** 添加节点并设为默认。选择图像或视频，填写提示词、添加可选参考图，提交后在作品墙查看结果。

支持多供应商接口、参考图、蒙版和标注、任务复用、收藏与归档、使用码分发、备份合并与跨实例同步。实际生成能力取决于接口和模型。需要在启动服务前调整端口或数据目录时，可先运行 `Settings.exe`。

<a id="changes"></a>
## 0.3.66.28 R2 更新说明

- **凭据恢复中心**：用恢复码重置管理员密码，可选 Windows 当前用户保护，也能单独导出加密密钥文件。重装后不必依赖旧系统账户。
- **登录与注销**：顶栏注销只结束桌面登录；完全退出再启动需要重新输入管理员密码。桌面端不接受使用码。
- **安全退出**：生成、排队、上传、备份或同步等操作未完成时，退出前会询问。默认取消，也可等任务完成后自动退出，等待期间可以撤销。
- **作品墙与导航**：使用码筛选明确显示「不含使用码」或「含使用码」；左上角图标与标题打开本仓库。
- **应用更新**：默认每日检查稳定版，只提醒，不自动下载或安装。手动检查、安装及托盘空闲更新选项见 **设置 → 应用更新**。Windows 版本独立发布，不拉取 Docker 镜像。

<a id="access"></a>
## 网页与托盘

| 操作 | 结果 |
| --- | --- |
| 关闭网页服务 | 桌面通过本机管道工作，不监听配置的 TCP 端口。其他设备不能访问。 |
| 开启网页服务 | 使用默认设置时本机访问 `http://127.0.0.1:8787/`，局域网设备使用电脑的实际 IP 地址。管理员可在网页端分发使用码。 |
| 最小化或点 × | 托盘可用时隐藏窗口，当前登录和任务继续。双击托盘图标还原。 |
| 注销 | 返回桌面登录页，不停止服务或注销其他网页用户。 |
| 退出绘坊 | 从窗口或托盘菜单请求停止本实例。不会自动改动暂停接单设置。 |

HTTP 本身不加密。只在可信网络开放服务；对外访问请配置 HTTPS 和访问控制。程序不自动修改防火墙。便携设置和凭据恢复仅在本机桌面端提供。

<a id="recovery"></a>
## 升级与恢复

**从 R1 或更早版本迁入：** 暂停接单，等队列清空，选择「退出绘坊」。备份 `config` 和整个实际数据目录。将新版解压到新目录，首次运行前复制原配置及相对数据目录，保持相对位置；绝对路径仍指向原位置。不要覆盖新版 `core`，不要让两个实例共写数据。核对作品、节点与路径后再恢复接单。

**旧版升级不会自动生成恢复码。** 登录后立即在 **设置 → 凭据恢复中心** 生成首个恢复码并单独保存。确认实际数据目录已有 `Pictelier.recovery`，重新停机备份。默认便携模式在配置中明文保存 `APP_SECRET`，请勿分享配置或数据目录。

**重装或换机：** 只要保留了启用恢复后的完整停机数据副本（含 `app.db`、`media`、`Pictelier.recovery`），首启可用备份对应的原管理员密码或恢复码恢复。先复制一份用于操作，选择从数据目录恢复，设新密码、保存新恢复码，再选数据副本。旧设备配对可能需要重新建立。恢复码和独立密钥文件都不含作品，无法替代数据备份；未提交的草稿请另存。

<a id="verify"></a>
## 下载校验与系统要求

在下载目录的 PowerShell 中运行以下命令，与 [SHA256SUMS.txt](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.28-win.2/SHA256SUMS.txt) 的同名条目核对：

```powershell
Get-FileHash .\Pictelier-0.3.66.28-Windows-x64.zip -Algorithm SHA256
```

仅提供 x64 桌面版。本次验收环境为 Windows 11 24H2。Windows 10 和 Windows Server 桌面体验版的组件要求、视频解码限制见[使用说明](portable/使用说明.txt)。应用未进行商业代码签名；遇到安全提示请核对来源和摘要，不要关闭安全防护。

<a id="source"></a>
## 构建与许可

- [Windows 构建与隔离测试](portable/BUILD.md) · [R2 配套源码包](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.28-win.2/Pictelier-0.3.66.28-Windows-source.zip) · [Windows 发行记录](https://github.com/EttijBaqaee/Pictelier-Windows/releases)
- 基于 [Pictelier 0.3.66.28](https://github.com/EttijBaqaee/pictelier/tree/b2aa0af4a08a125be1dba555961dd11a6ea5b7b8)，沿用网页、服务端和任务处理，新增 Windows 原生桌面、本地服务管理和更新器。配套源码 ZIP 保留基线的 Docker 说明和工作流，Windows 构建入口为 `portable/BUILD.md`。本仓库不执行 Docker 发布工作流。
- 采用 [AGPL-3.0-only](LICENSE)。原始 MIT 许可、作者和字体归属见 [NOTICE](NOTICE)。如通过网络向用户提供修改版，请按许可向用户提供该版本的对应源码。
- 视频封面使用独立的 [FFmpeg](https://ffmpeg.org/)（LGPLv3+）。程序包 `licenses/ffmpeg/` 提供许可、源码快照、构建脚本及依赖来源：[对应源码](https://github.com/FFmpeg/FFmpeg/tree/c9f829d6537c35a5754b54464cc884e3ad4b69ac) · [构建配方](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a6222845551dbde93de4ada2df6b9e3b0057830a)。其他组件按各自许可证分发。
