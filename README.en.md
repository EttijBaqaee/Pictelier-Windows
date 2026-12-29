# <img src="public/pwa-icon-192.png" alt="" width="32" height="32" align="absmiddle" /> Pictelier for Windows · 0.3.66.28 R2

[![简体中文](https://img.shields.io/badge/简体中文-Readme-lightgrey)](README.md) [![English](https://img.shields.io/badge/English-Current-blue)](README.en.md)

Pictelier is a portable AI image and video studio for Windows. Create and edit in a native WinUI 3 workspace, keep your gallery and task history on your own computer, and optionally open the same gallery to phones and other devices through the bundled web service.

**[Download Windows x64 · 214.8 MiB](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.28-win.2/Pictelier-0.3.66.28-Windows-x64.zip)** · [Latest release](https://github.com/EttijBaqaee/Pictelier-Windows/releases/latest) · [Full guide (Chinese)](portable/使用说明.txt) · [Docker / 1Panel edition](https://github.com/EttijBaqaee/pictelier)

> Choose the **Windows-x64** ZIP, not GitHub's automatic source archives. No separate Docker, Node.js or WebView2 installation is needed. No models, provider credentials or credits are included. Generation requests go to the provider you configure and may incur charges.

## Get started

1. Extract the **entire ZIP** to a short, writable local path such as `D:\Pictelier`. Do not run inside the archive or move just the executable.
2. Open `Pictelier.exe`, set an administrator password and store the recovery code separately. If you already have data, read the migration instructions below first. Never open an existing database with a new random secret.
3. Choose the data directory and web access. **For desktop-only use, disable the web service.** It initially listens on `0.0.0.0:8787`. Select `127.0.0.1` for local browser access only. Use `Settings.exe` to change a port or path before starting the service.
4. Sign in as administrator and add a default provider in API settings. Choose an image or video model, enter a prompt and optionally add reference images. Open the gallery to review downloads, favorites and task history.

Pictelier supports multiple provider protocols, masks and markup, reusable tasks, archives, access codes, backups and cross-instance sync. Model capabilities vary. Use HTTP only on trusted networks. Set up HTTPS and access controls before exposing the web service externally.

## What's new in R2

- **Recovery:** reset the admin password with a recovery code, optionally protect the local secret with your Windows account, or export a separate encrypted key file.
- **Sign-in:** signing out leaves web users and jobs online. Exiting the app requires a fresh admin login on the next launch. Access codes work in the web app only.
- **Safe shutdown:** when work is in progress, cancel the exit or wait for all jobs to finish. You can revoke the wait. Closing the window normally hides it in the tray instead of shutting down the service.
- **Gallery:** the code filter now shows both states. The icon and name at the top left open this repository.
- **Updates:** stable builds are checked daily by default. Notifications do not download or install anything. Unattended tray updates require explicit opt-in. Windows releases are separate from Docker images.

## Upgrade, backup and recovery

Pause intake, wait for queued tasks, exit Pictelier, and back up `config` and the entire actual data directory. Extract the new build into a fresh folder. Before starting it, copy the old configuration and any relative data folders, keeping their original layout. Absolute paths still point to the original location. Never run two instances against one data directory or overwrite the new `core` with files from an old build.

**Upgrading from R1 or earlier?** Create and save your first recovery code under **Settings → Credential recovery**. Verify that `Pictelier.recovery` exists in the actual data folder, then make a fresh offline backup. Portable mode stores `APP_SECRET` in plain text by default. Do not share configuration or data folders.

To recover after reinstalling Windows, work on a copy of a complete offline data folder from a recovery-enabled build, including `app.db`, `media` and `Pictelier.recovery`. In first-run setup, select directory recovery with either the original admin password or the recovery code valid for that backup. Choose a new password, save the new code, and point setup to the copied folder. Device pairing may need to be renewed. A key file or recovery code alone cannot restore missing artwork. Save unsubmitted drafts separately.

## Verification and source

```powershell
Get-FileHash .\Pictelier-0.3.66.28-Windows-x64.zip -Algorithm SHA256
```

Compare the result with [SHA256SUMS.txt](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.28-win.2/SHA256SUMS.txt). This unsigned x64 build was tested on Windows 11 24H2. Other desktop Windows versions have not been individually verified. Media playback and codecs depend on system components.

Based on [Pictelier 0.3.66.28](https://github.com/EttijBaqaee/pictelier/tree/b2aa0af4a08a125be1dba555961dd11a6ea5b7b8). This edition retains the web app, server and task processing and adds the Windows GUI, local service management and updater. The [matching source bundle](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.28-win.2/Pictelier-0.3.66.28-Windows-source.zip) retains upstream Docker docs and workflows. Use [the Windows build guide](portable/BUILD.md) for this edition. This repository does not run the Docker release workflows.

Released under [AGPL-3.0-only](LICENSE). See [NOTICE](NOTICE) for upstream attributions and font licenses. Offer corresponding source to network users of modified versions as required by the license. The separate [FFmpeg](https://ffmpeg.org/) executable is LGPLv3+; the program ZIP includes notices, the [source snapshot](https://github.com/FFmpeg/FFmpeg/tree/c9f829d6537c35a5754b54464cc884e3ad4b69ac), [build scripts](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a6222845551dbde93de4ada2df6b9e3b0057830a) and dependency information in `licenses/ffmpeg/`. Other components retain their respective licenses.
