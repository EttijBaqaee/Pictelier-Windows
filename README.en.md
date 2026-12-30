# <img src="public/pwa-icon-192.png" alt="" width="32" height="32" align="absmiddle" /> Pictelier for Windows · 0.3.66.30 R1

[![简体中文](https://img.shields.io/badge/简体中文-Readme-lightgrey)](README.md) [![English](https://img.shields.io/badge/English-Current-blue)](README.en.md)

Pictelier is a portable AI image and video studio for Windows. Create and edit in a native WinUI 3 workspace, keep your gallery and task history on your own computer, and optionally open the same gallery to phones and other devices through the bundled web service.

**[Download Windows x64](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.30-win.1/Pictelier-0.3.66.30-Windows-x64.zip)** · [Latest release](https://github.com/EttijBaqaee/Pictelier-Windows/releases/latest) · [Full guide (Chinese)](portable/使用说明.txt) · [Docker / 1Panel edition](https://github.com/EttijBaqaee/pictelier)

> Choose the **Windows-x64** ZIP, not GitHub's automatic source archives. No separate Docker, Node.js or WebView2 installation is needed. No models, provider credentials or credits are included. Generation requests go to the provider you configure and may incur charges.

## Get started

1. Extract the **entire ZIP** to a short, writable local path such as `D:\Pictelier`. Do not run inside the archive or move just the executable.
2. Open `Pictelier.exe`, set an administrator password and store the recovery code separately. If you already have data, read the migration instructions below first. Never open an existing database with a new random secret.
3. Choose the data directory and web access. **For desktop-only use, disable the web service.** It initially listens on `0.0.0.0:8787`. Select `127.0.0.1` for local browser access only. Use `Settings.exe` to change a port or path before starting the service.
4. Sign in as administrator and add a default provider in API settings. Choose an image or video model, enter a prompt and optionally add reference images. Open the gallery to review downloads, favorites and task history.

Pictelier supports multiple provider protocols, masks and markup, reusable tasks, archives, access codes, backups and cross-instance sync. Model capabilities vary. Use HTTP only on trusted networks. Set up HTTPS and access controls before exposing the web service externally.

## What's new in 0.3.66.30 R1

> **Update both the source and the receiver to .30.** Keep a valid pairing if the saved URL already points to the source's home page. Otherwise, enter its home URL and pair again with a new code. If you use a proxy, replace the [old sync rule](#sync-nginx).

1. **Source:** enable the web service and **Portable settings → Uploads and sync → Allow as a sync source**. The seventh field in **Access paths**, **Sync service** (`SYNCSERVER_BASE_PATH`), is independent of both home and API paths. Enter `/s/` for `/s/syncserver`. Leave it blank or enter `/` for `/syncserver`. Sync no longer uses `/api`.
2. **Receiver:** under **Receive works**, enter only the **source's home URL**, including its home prefix (`APP_BASE_PATH`). Do not append `/api` or `/syncserver`. **Check connection** needs no pairing code and reports only whether sync is enabled. Once enabled, pair with a 16-character one-time code from **Codes & grants** on the source.
3. **The channel path is shared only after verification.** Pairing at the home URL proves possession of a key derived from the salted code without sending the code or a reusable hash. Manual and scheduled sync verify the existing grant using the pairing key and instance identity. Only then does the source send the same-origin path and a short-lived, single-use pass over the encrypted connection. Artwork travels only through `syncserver`. Changing just the sync prefix does not require pairing again.

**Check connection confirms only whether sync is enabled, not whether the channel is reachable.** The receiver tests the actual channel immediately after pairing without transferring artwork, and again on each manual or scheduled reconnection. If home verification succeeds but `syncserver` is unreachable, the pairing stays valid. The receiver turns off scheduling and cancels pending waits for that slot. Only the two administrators receive an inbox message, one per side. Reading it, retrying or restarting will not trigger another notice for the same outage between those instances. After fixing the route, try manual sync, then re-enable scheduling if needed. It will not resume automatically.

**Manual and scheduled sync are separate.** Pairing transfers no work and scheduling starts off. Manual sync can run outside the scheduled window and wait up to 30 minutes for a busy source. After a manual transfer ends, the same two instances must wait at least 15 minutes before syncing again. Turning off scheduling does not prevent manual sync. The source controls scope, pauses and revocation.

<a id="sync-nginx"></a>
## Nginx / OpenResty on a Windows sync source

**Skip this section for direct LAN connections.** If A receives work from B, change only B's proxy. For a container source see [Docker / 1Panel setup](https://github.com/EttijBaqaee/pictelier/blob/main/README.en.md#sync-nginx).

| B's home prefix | B's sync prefix | Enter on A | Transfer path on B |
| --- | --- | --- | --- |
| blank | blank | `https://image.example.com/` | `/syncserver` |
| `pictelier` | `pictelier` | `https://image.example.com/pictelier/` | `/pictelier/syncserver` |
| `web` | `/s/` | `https://image.example.com/web/` | `/s/syncserver` |

1. **One block with a shared prefix:** set both fields to `pictelier` and edit the existing `location ^~ /pictelier/` to proxy both paths. With separate prefixes, keep the home proxy and use the [example](deploy/nginx-sync.conf.example) to replace the old sync-only block, matching the actual transfer path (e.g. `location = /s/syncserver`). Leave the regular `/api` rule alone.
2. Allow `HEAD` on the home page. **Both home verification and channel transfers** need the custom `Upgrade: pictelier-sync-v2` forwarded as shown below, not a hard-coded `websocket`. Set `proxy_pass` to the service address and port without a trailing slash. Limit sync to trusted LAN receivers, preserve the real client IP and trust only the actual proxy addresses.

   ```nginx
   proxy_http_version 1.1;
   proxy_set_header Connection $http_connection;
   proxy_set_header Upgrade $http_upgrade;
   proxy_set_header X-Pictelier-Sync $http_x_pictelier_sync;
   ```

3. Run `nginx -t`, then `nginx -s reload` if the test passes. Select **Check connection** on A, then try pairing or syncing. The home check (e.g. `HEAD /web/`) exposes only a protocol marker and `X-Pictelier-Sync-Enabled: yes/no` for sync, never the path. **An Nginx-style 404 page is expected when opening `/syncserver` directly.** Only a valid pass lets the receiver read channel status or upgrade the connection for transfers.

## Upgrade, backup and recovery

Review sync grants, pause intake, wait for tasks, exit Pictelier, and back up `config` and the entire actual data directory. Use the built-in updater or extract the new build into a fresh folder. For manual migration, copy the old configuration and any relative data folders before starting, keeping their original layout. Absolute paths still point to the original location. Never run two instances against one data directory or overwrite the new `core` with files from an old build.

**Keep your existing recovery code from 0.3.66.28 R2 or later.** If upgrading from 0.3.66.28 R1 or earlier, or if recovery is not yet enabled, create and save your first code under **Settings → Credential recovery**. Verify that `Pictelier.recovery` exists in the actual data folder, then make a fresh offline backup. Portable mode stores `APP_SECRET` in plain text by default. Do not share configuration or data folders.

To recover after reinstalling Windows, work on a copy of a complete offline data folder from a recovery-enabled build, including `app.db`, `media` and `Pictelier.recovery`. In first-run setup, select directory recovery with either the original admin password or the recovery code valid for that backup. Choose a new password, save the new code, and point setup to the copied folder. Device pairing may need to be renewed. A key file or recovery code alone cannot restore missing artwork. Save unsubmitted drafts separately.

## Verification and source

```powershell
Get-FileHash .\Pictelier-0.3.66.30-Windows-x64.zip -Algorithm SHA256
```

Compare the result with [SHA256SUMS.txt](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.30-win.1/SHA256SUMS.txt). This x64 build is unsigned. The reference environment is Windows 11 24H2. Other desktop Windows versions have not been individually verified. Media playback and codecs depend on system components.

The [matching source bundle](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.30-win.1/Pictelier-0.3.66.30-Windows-source.zip) comes from `v0.3.66.30-win.1` in this Windows repository. It includes the web app, server, native desktop app, local service manager and updater, but no Docker release workflows.

Released under [AGPL-3.0-only](LICENSE). See [NOTICE](NOTICE) for upstream attributions and font licenses. Offer corresponding source to network users of modified versions as required by the license. The separate [FFmpeg](https://ffmpeg.org/) executable is LGPLv3+; the program ZIP includes notices, the [source snapshot](https://github.com/FFmpeg/FFmpeg/tree/c9f829d6537c35a5754b54464cc884e3ad4b69ac), [build scripts](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a6222845551dbde93de4ada2df6b9e3b0057830a) and dependency information in `licenses/ffmpeg/`. Other components retain their respective licenses.
