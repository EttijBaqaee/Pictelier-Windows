# Pictelier 0.3.66.28 R2 — Windows x64 独立构建

基线为 Pictelier `b2aa0af4a08a125be1dba555961dd11a6ea5b7b8`。Windows 便携修改与上游版本号相同；AGPL-3.0-only，保留根目录 LICENSE 和 NOTICE 及第三方许可。此目录是 Windows 开发入口；根目录通用部署说明描述上游 Web / Docker，不用于启动 Windows 包。

在可写的 Windows x64 短路径操作，使用 PowerShell 7.2+、系统 Framework64 v4 编译器、官方 .NET SDK 10.0.405 win-x64 ZIP、官方 Node 26.15.1 win-x64 ZIP。解压为下例中的 `sdk`、`node`，源码目录为 `src`；不要在程序或源码里建立缓存和发布输出。SDK 归档 SHA512：`0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282`；Node ZIP SHA256：`d2547f11d5f9b9d227c73ae32ce7c47ea9acfdf1fe77421268909c5e0c37de1e`。

`media` 目录包含 `ffmpeg.exe` 和完整的 `licenses/ffmpeg`，均可从配套成品 `core/ffmpeg.exe` 及 `licenses/ffmpeg` 原样取得。FFmpeg 8.1.4-54-gc9f829d653，Windows x64 LGPLv3+，二进制固定哈希见构建脚本。构建配方、源码快照、许可证、上游地址与再分发注意事项见 `licenses/ffmpeg/README.txt`。依赖包经 npm 锁和 NuGet 锁还原，源码包不含运行库、编译产物、实例配置或账号数据。

```powershell
$env:PATH="$(Resolve-Path .\node);$env:PATH"
$null=New-Item -ItemType Directory -Force cache,nuget,qa
$env:npm_config_cache=(Resolve-Path .\cache).Path
& .\node\npm.cmd --prefix .\src ci --ignore-scripts --no-audit --no-fund
& .\node\npm.cmd --prefix .\src\server ci --ignore-scripts --no-audit --no-fund
pwsh -NoProfile -File .\src\portable\build.ps1 -Runtime .\node -Media .\media -Destination .\out\Pictelier -Sdk .\sdk -Packages .\nuget -Cache .\cache
```

每次使用新输出目录；缓存完整后加 `-Offline`。保留整个发布目录，不要从中手动挑选 DLL。NuGet 图中的 Microsoft.Web.WebView2 是 WinUI 元包的可选项，项目显式排除其资产，不使用 WebView 控件。服务编排仅通过桌面进程与管理进程间的重定向标准输入输出进行；业务服务关闭网页后改走专用 Windows 命名管道，不绑定 TCP。WinUI 管理员校验不改变网页原有登录模式。

## R2：登录与跨系统恢复

凭据管理只使用 WinUI 与本机 `manager.mjs` 的私有标准输入输出通道。没有新增网页恢复接口。桌面会话只在当前进程使用，启动时不再从磁盘恢复管理员登录；顶栏注销不停止网页服务。重置管理员密码时保留数据密钥、轮换恢复码并使旧管理员会话失效。换机后的设备配对与业务数据恢复分开处理。

`config/portable.json` 保留 R1 明文 `APP_SECRET` 配置的读取兼容性。旧配置不会静默生成无人持有的恢复码，须由管理员登录后在凭据恢复中心初始化。新配置默认便携模式；可选 `Device.exe` 的 DPAPI CurrentUser 保护，在磁盘配置中用 `APP_SECRET_DPAPI` 替代明文 `APP_SECRET`。本机解封失败必须进入恢复流程，不能自动替换密钥、初始化旧数据库或静默回退到明文。原有用于设备身份的本机保护与此用途分离。

启用恢复后，实际数据目录的 `Pictelier.recovery` 是可跨系统使用的加密凭据包。它保存两个独立用途的密钥副本：一个用管理员密码，另一个用 32 字节随机恢复码，二者分别可解封同一 `APP_SECRET`。独立导出的 `.pictelier-key` 使用另一条恢复口令，不含设备身份、登录凭据或作品。`portable/recovery.mjs` 使用版本化的 UTF-8 JSON、AES-256-GCM 认证加密；密码与口令使用独立随机盐和 scrypt，随机恢复码直接作为高熵密钥。按用途和版本校验，禁止重新序列化内部密文字段。升级时须保持旧版本解密兼容。完整备份需同时保留数据、配置、单独保管的恢复凭据，不能只依靠系统账户或一份业务 ZIP。

## 隔离验收

仅可用从未启动的成品作为输入。测试副本留在 `qa`，内含随机合成密钥、作品和测试数据，不能发布。不要对实际安装目录运行测试。测试不依赖外网模型。

```powershell
& .\node\node.exe .\src\portable\verify.mjs .\out\Pictelier .\qa
pwsh -NoProfile -File .\src\portable\tests\smoke.ps1 -Source .\out\Pictelier -Scratch .\qa -Sdk .\sdk -Packages .\nuget
```

`verify.mjs` 使用随机回环端口和合成数据；恢复模块的测试位于 `tests/recovery.mjs`。回归时检查错误口令、损坏的恢复文件、无效恢复码和过期请求均不覆盖原配置；确认旧管理员会话失效、服务数据与同机指纹保留、网页无恢复接口。另需模拟 Windows 保护失效，并在干净程序副本中验收仅凭完整数据目录与备份时对应的一项凭据即可恢复。模拟失败不是实际重装或换机测试，禁止用真实用户配置、密钥或数据测试。

`tests/smoke.ps1` 在新目录复制 WinUI 源并替换入口和托盘显示，不激活窗口。以退出码及独立目录中 `smoke.txt` 最后一行 `PASS clean shutdown` 为准。用户交互、真实托盘、媒体硬件和跨操作系统行为需要另行人工验收。上游回归见 `scripts/regression`。构建机的 SDK、时间戳、Zip 压缩实现可能影响输出字节；请按交付清单验证对应的成品。

手动退出使用私有 `exitIfIdle` 请求：沿用服务进程内同一次空闲检查和关停，不先查询再强制关闭。忙时只传计数和活动类型，WinUI 生成默认取消的确认框；选择等待后每两秒串行重试，可撤销，不改变暂停接单设置。更新器的 `exit` 在服务忙时仍取消交接。隐藏测试让真实工作队列等待本机模拟模型返回，构造真实 WinUI 对话框并以测试回调代替显示和点击，检查取消、撤销、排队任务完成后才退出以及空闲直接退出。`verify.mjs` 另用未结束的回环上传验证服务忙时两条退出路径均不中断传输。

## Windows 版本与更新包

本次标签为 `v0.3.66.28-win.2`。同一核心的下一次桌面修订只提升 `portable/windows-version.txt` 中的整数，例如 R3 使用 `v0.3.66.28-win.3`，同步修订用户说明并重新构建。标题、更新检查与安装时的版本握手使用同一个内嵌标签；不要事后改动包内标记。跟进新版核心时，同时更新项目、入口程序集、清单、构建校验及测试版本，重新验证数据库兼容和备份恢复。正式发行应始终单调升版，不能用原标签覆盖已有内容。

```powershell
# 只打包干净、从未启动的 build.ps1 输出；请勿使用个人安装目录。
pwsh -NoProfile -File .\src\portable\package-release.ps1 -Source .\out\Pictelier -Destination .\release
pwsh -NoProfile -File .\src\portable\tests\update.ps1 -Source .\out\Pictelier -Scratch .\qa -Zip .\release\Pictelier-0.3.66.28-Windows-x64.zip
```

打包脚本只产生 Windows 程序 ZIP，输出 SHA-256，不进行任何上传。包内唯一根为 `Pictelier/`，UTF-8 文件名，无显式目录、符号链接和归档注释；不要改用随意的压缩软件二次打包。发布前还需配套确切源码、使用说明、`SHA256SUMS.txt` 及全部授权材料。工作目录使用短路径；更新器按传统 Windows 路径上限校验。

`tests/update.ps1` 在随机测试目录用合成控制台进程驱动真正的更新器，模拟托盘及正常启动、取消、文件占用、启动失败和遗留数据库，检查版本和用户文件；指定 `-Zip` 时额外验证并解压真实成品，不执行包内程序。`tests/smoke.ps1` 验证标题、自动安装条件、离线发布选择与下载，使用模拟 HTTP 响应，不访问 GitHub。新装或升级至 R2 后默认检查只提醒，不自动下载或安装程序包，托盘无人值守安装必须主动启用。不要把测试目录、实例、密钥或工具缓存发布到仓库。

更新客户端仅查询公开仓库 `EttijBaqaee/Pictelier-Windows` 的最近 100 个 Release，部署前请确认所有权；若更换仓库要改 `native/WindowsFeed.cs` 并重编客户端。标签必须为 `v<四段核心版本>-win.<正整数>`，程序资产为 `Pictelier-<四段核心版本>-Windows-x64.zip`（大小写须一致），上限 768 MiB。先准备草稿和全部资产，核对 GitHub REST 返回的 `state=uploaded`、`size`、`digest=sha256:…` 和精确的下载地址，再正式发布。默认仅稳定版；无人值守安装还要求 GitHub 返回 `immutable=true` 且与当前核心版本相同。没有不可变发布时只允许用户手动确认。GitHub 摘要不是发布者独立签名。启用前应保护维护者账户和发布权限，并在独立测试环境验证真实发布与重启。本地脚本不创建仓库、工作流、标签或 Release。
