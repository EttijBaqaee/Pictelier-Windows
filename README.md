# <img src="public/pwa-icon-192.png" alt="" width="32" height="32" align="absmiddle" /> 绘坊 · Pictelier Windows · 0.3.66.30 R3

[![简体中文](https://img.shields.io/badge/简体中文-当前页面-blue)](README.md) [![English](https://img.shields.io/badge/English-Readme-lightgrey)](README.en.md)

绘坊 Windows 版是一款可在自己电脑上运行的 AI 图像与视频创作工作台。解压后双击启动，在原生 WinUI 3 界面中创作、编辑和管理作品。任务记录、图片与视频保存在你指定的目录，也可以开启网页服务，让手机和其他设备访问同一座作品墙。

**[下载 Windows x64 便携版](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.30-win.3/Pictelier-0.3.66.30-Windows-x64.zip)** · [最新发布](https://github.com/EttijBaqaee/Pictelier-Windows/releases/latest) · [使用说明](portable/使用说明.txt) · [Docker / 1Panel 版](https://github.com/EttijBaqaee/pictelier)

> 下载带有 **Windows-x64** 的 ZIP。GitHub 自动生成的 **Source code** 是源码，不能直接启动。无需另装 Docker、Node.js 或 WebView2。程序不含模型、额度或服务商密钥；生成请求会发送到你配置的服务商，可能产生费用。

**快速导航**　[首次使用](#start) · [本次更新](#changes) · [网页与托盘](#access) · [被同步端反代](#sync-nginx) · [升级与恢复](#recovery) · [下载校验](#verify) · [构建与许可](#source)

<a id="start"></a>
## 首次使用

1. 将 ZIP **完整解压**到可写的本机短路径，例如 `D:\Pictelier`。不要只复制 EXE，也不要从压缩包内运行。
2. 双击 `Pictelier.exe`，设置管理员密码，单独保存向导生成的恢复码。已有数据请先阅读[升级与恢复](#recovery)，不要用随机新密钥打开原数据库。
3. 选择数据目录和网页访问方式。**只在本机使用建议关闭网页服务**，需要本机浏览器时选择 `127.0.0.1`。首次默认开启网页并监听 `0.0.0.0:8787`。
4. 用管理员密码登录，在 **设置 → API 配置** 添加节点并设为默认。选择图像或视频，填写提示词、添加可选参考图，提交后在作品墙查看结果。

支持多供应商接口、参考图、蒙版和标注、任务复用、收藏与归档、使用码分发、备份合并与跨实例同步。实际生成能力取决于接口和模型。需要在启动服务前调整端口或数据目录时，可先运行 `Settings.exe`。

<a id="changes"></a>
## 0.3.66.30 R3 更新说明

作品详情、设置和管理工具现在以原生卡片浮在作品墙上。点 ×、遮罩或按 Esc 逐层关闭，保留原工作区、浏览位置和草稿。详情的媒体和操作栏不会随长提示词滚走，左右键切图，窄窗口改为上下排列。

在**提供作品的来源实例**打开「跨实例同步 → 发码与授权 → 同步总上传限速」。新装和升级未设置时均为 **5 MiB/s**；支持 0.001–1024 MiB/s，填 0 才不限速。当前发送和重传共享总额度，普通下载不变。接收端可在提交前有限重连；重新验证授权和完整清单后，仅重取未校验的文件。任务结束或服务重启不保留临时进度。

另一端是 Docker 时，即使已安装 `.30`，也要[重新拉取本次同版修订镜像并重建容器](https://github.com/EttijBaqaee/pictelier/releases/tag/v0.3.66.30)。先更新来源端，再更新接收端。

### 延续 R2 的同步与网络功能

- **后台同步**：可收起详情、切换页面或关闭浏览器。双方暂停接单和派发，保留手动暂停与草稿。使用码用户可登录、退出、搜索、浏览和下载自己的作品，不能提交或查看同步详情。停止须管理员确认。
- **连接和诊断**：主页与通道独立超时、有限重试、连续三次心跳失败才判断失联。按实际待传字节和文件数显示进度，复用、跳过分开统计，提交前不到 100%。对照两端相同编号查看槽位、触发方式、失败阶段与入库结果。
- **逐条授权**：来源端可修改时段或禁止自动同步，无需重配。禁用只撤销自动预约，不中断当前传输和手动请求；恢复允许不会自动开计划。
- **双栈可选**：「便携设置 → 服务与访问」可选 `::`，同时监听 IPv4 和 IPv6，注意检查防火墙。默认仍为 IPv4。关闭网页时仍使用私有管道，不监听 TCP 端口。

> **升级同步：被同步端和接收端都要升到 .30。** 旧槽位保存的地址就是被同步端实际主页时，可沿用有效配对；否则改填主页地址，用新码重新配对。用反代的还要替换[旧同步规则](#sync-nginx)。

1. **被同步端**开启网页服务，在「便携设置 → 上传与同步」开启「允许作为同步源」。「访问路径」新增第七项「同步服务」`SYNCSERVER_BASE_PATH`，填 `/s/` 时通道为 `/s/syncserver`；留空等同于填 `/`，通道为 `/syncserver`。它不继承主页或接口前缀，不占用 `/api`。
2. **接收端**在「接收作品」只填**被同步端主页地址**，保留主页前缀 `APP_BASE_PATH`，不要追加 `/api` 或 `/syncserver`。先点「检查连接」，无需配对码，只显示同步源是否启用。确认已启用后，再用被同步端「发码与授权」生成的 16 位一次性码配对。
3. **验证通过才下发地址**：首次配对在主页验证同步码的加盐密钥证明，不传明码或可复用哈希。手动和定时同步前，用原配对密钥和实例身份验证已有授权。通过后才加密下发同源通道路径和短时一次性通行证明，作品只走 `syncserver`。只改同步前缀无需重新配对。

**「检查连接」只确认是否启用，不保证通道可达。** 首次配对成功后立即检查实际通道，不传作品；每次手动或定时复连也会检查。若主页验证成功但 `syncserver` 不可达，配对仍有效，接收端会关闭该槽位的定时同步并取消等待。仅双方管理员各收到一封站内信，同一对实例的同一次故障不会因已读、重试或重启重复通知。修复后先试手动同步，再按需自行重开定时；定时不会自动恢复。

**手动与定时同步分开。** 配对不传作品，定时默认关闭。手动同步不受定时时段限制，来源忙时最多等待 30 分钟。手动成功、增量保存成功或提交待确认后冷却 15 分钟；失败、中止或丢弃不新增冷却。详见[使用说明](portable/使用说明.txt)。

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

<a id="sync-nginx"></a>
## 被同步端的 Nginx / OpenResty 反代

**内网直连跳过本节。** A 从 B 接收作品，只改 B 的反代。B 是容器时见 [Docker / 1Panel 配置](https://github.com/EttijBaqaee/pictelier#sync-nginx)。

> **「检查连接」成功，配对却提示「来源不支持专用加密通道」？** 先查 B 的**主页**反代。检查连接只向主页发 `HEAD`，配对和复连还要在同一主页升级连接，验证通过后才访问 `syncserver`。A 仅接收时可以保持「仅桌面 · 网页已关闭」，无需为此开启网页服务。

| B 的主页前缀 | B 的同步服务前缀 | A 只填这个主页 | B 的传输路径 |
| --- | --- | --- | --- |
| 留空 | 留空 | `https://image.example.com/` | `/syncserver` |
| `pictelier` | `pictelier` | `https://image.example.com/pictelier/` | `/pictelier/syncserver` |
| `web` | `/s/` | `https://image.example.com/web/` | `/s/syncserver` |

1. **先改主页。** 例如主页前缀为 `pictelier`，改 `location ^~ /pictelier/`，不是补斜杠的 `location = /pictelier`。允许 `HEAD`，保留 `proxy_http_version 1.1;`。把 `proxy_set_header Connection "";` **替换**为下面两行，不要保留旧行或重复添加：

   ```nginx
   proxy_set_header Connection $http_connection;
   proxy_set_header Upgrade $http_upgrade;
   ```

2. **核对传输路径。** 如果同一个 `location` 覆盖两条路径，或独立通道已正确透传升级，只改主页即可。否则按[配置示例](deploy/nginx-sync.conf.example)代理实际通道（如 `location = /s/syncserver`）。两处都要保留 `X-Pictelier-Sync`，透传 `Upgrade: pictelier-sync-v2`，不能写死 `websocket`。`proxy_pass` 末尾不加 `/`。不改普通 `/api` 和静态资源规则。只允许可信内网接收端同步；保留真实客户端 IP，「受信任的代理」只填实际代理地址。
3. **检查并重载反代。** `nginx -t` 通过后执行 `nginx -s reload`。A 仍只填 B 的主页地址。未配对时用 B 新生成的码在 30 秒内配对；已有有效配对时直接试手动同步。

若提示「配对已保存，但无法访问同步服务」，说明主页验证已通过。**保留配对**，检查实际通道路径和升级头。修好后先手动同步，再按需重开定时。直接用浏览器打开通道返回 Nginx 风格的 `404` 属正常现象。

<a id="recovery"></a>
## 升级与恢复

**升级前**核对同步授权，暂停接单，等任务完成，选择「退出绘坊」，备份 `config` 和整个实际数据目录。可使用「设置 → 应用更新」；手动迁入时将新版解压到新目录，首次运行前复制原配置及相对数据目录，保持相对位置。绝对路径仍指向原位置。不要覆盖新版 `core`，不要让两个实例共写数据。按[更新说明](#changes)核对两端地址和授权，确认作品、节点和路径后再恢复接单。

**自 0.3.66.28 R2 起已启用恢复的用户沿用原恢复码，无需重新生成。** 从 0.3.66.28 R1 或更早版本迁入、或尚未启用恢复时，请在 **设置 → 凭据恢复中心** 生成首个恢复码并单独保存。确认实际数据目录已有 `Pictelier.recovery`，重新停机备份。默认便携模式在配置中明文保存 `APP_SECRET`，请勿分享配置或数据目录。

**重装或换机：** 只要保留了启用恢复后的完整停机数据副本（含 `app.db`、`media`、`Pictelier.recovery`），首启可用备份对应的原管理员密码或恢复码恢复。先复制一份用于操作，选择从数据目录恢复，设新密码、保存新恢复码，再选数据副本。旧设备配对可能需要重新建立。恢复码和独立密钥文件都不含作品，无法替代数据备份；未提交的草稿请另存。

<a id="verify"></a>
## 下载校验与系统要求

在下载目录的 PowerShell 中运行以下命令，与 [SHA256SUMS.txt](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.30-win.3/SHA256SUMS.txt) 的同名条目核对：

```powershell
Get-FileHash .\Pictelier-0.3.66.30-Windows-x64.zip -Algorithm SHA256
```

仅提供 x64 桌面版。参考环境为 Windows 11 24H2。Windows 10 和 Windows Server 桌面体验版的组件要求、视频解码限制见[使用说明](portable/使用说明.txt)。应用未进行商业代码签名；遇到安全提示请核对来源和摘要，不要关闭安全防护。

<a id="source"></a>
## 构建与许可

- [0.3.66.30 R3 配套源码包](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.30-win.3/Pictelier-0.3.66.30-Windows-source.zip) · [Windows 发行记录](https://github.com/EttijBaqaee/Pictelier-Windows/releases)
- 配套源码包从本 Windows 仓库的 `v0.3.66.30-win.3` 制作，包含网页、服务端、原生桌面、本地服务管理和更新器，不含 Docker 发布工作流。
- 采用 [AGPL-3.0-only](LICENSE)。原始 MIT 许可、作者和字体归属见 [NOTICE](NOTICE)。如通过网络向用户提供修改版，请按许可向用户提供该版本的对应源码。
- 视频封面使用独立的 [FFmpeg](https://ffmpeg.org/)（LGPLv3+）。程序包 `licenses/ffmpeg/` 提供许可、源码快照、构建脚本及依赖来源：[对应源码](https://github.com/FFmpeg/FFmpeg/tree/c9f829d6537c35a5754b54464cc884e3ad4b69ac) · [构建配方](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a6222845551dbde93de4ada2df6b9e3b0057830a)。其他组件按各自许可证分发。
