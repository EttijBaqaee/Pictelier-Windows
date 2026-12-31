# <img src="public/pwa-icon-192.png" alt="" width="32" height="32" align="absmiddle" /> Pictelier for Windows · 0.3.66.31 R1

[![简体中文](https://img.shields.io/badge/简体中文-Readme-lightgrey)](README.md) [![English](https://img.shields.io/badge/English-Current-blue)](README.en.md)

Pictelier is a portable AI image and video studio for Windows. Create and edit in a native WinUI 3 workspace, keep your gallery and task history on your own computer, and optionally open the same gallery to phones and other devices through the bundled web service.

**[Download Windows x64](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.31-win.1/Pictelier-0.3.66.31-Windows-x64.zip)** · [Latest release](https://github.com/EttijBaqaee/Pictelier-Windows/releases/latest) · [Full guide (Chinese)](portable/使用说明.txt) · [Docker / 1Panel edition](https://github.com/EttijBaqaee/pictelier)

> Choose the **Windows-x64** ZIP, not GitHub's automatic source archives. No separate Docker, Node.js or WebView2 installation is needed. No models, provider credentials or credits are included. Generation requests go to the provider you configure and may incur charges.

## What's new in 0.3.66.31 R1

- **WinUI 3 gallery:** browse and select works beside the floating composer. The last row clears it as its height changes. The parameter scrollbar now sits below the labels.
- **Paging and large images:** visible cards load first, unchanged cards are reused and off-page requests are cancelled. Previews appear while originals load. An authenticated PNG thumbnail fallback handles missing WebP codecs.
- **Details:** references appear below the prompt. Only outputs cycle in the viewer, with two-column parameter cards for the selected image.
- **Sync:** after a brief interruption before commit, the receiver makes bounded retries. It verifies the identity, grant and manifest digest, skips verified files and resumes at the byte offset of the partial file. Each whole file is still checked. Offsets expire when the job ends or the service restarts.
- **Failed tasks:** sync carries recognized HTTP, network or provider codes, not raw responses. Sync again to fill in missing codes for the same source, task and owner. There is no need to delete works, existing errors are preserved and the source must have retained the code.
- **Admin inbox:** delete a single message, mark all as read or confirm deletion of read messages only. A temporary interruption during transfer no longer triggers a false schedule-disabled notice on recovery.
- **Mobile web:** notifications stay centered without clipping as they appear.

Artwork, settings and management tools now open as native cards over the gallery. Click the backdrop, use × or press Esc to go back one layer without losing your gallery position or draft. Arrow keys switch media. Long prompts scroll independently of the preview and actions.

Under **Cross-instance sync → Issue & authorize**, the source administrator can set a shared sync upload limit. New and upgraded installations without a saved value default to **5 MiB/s**. Set 0.001–1024 MiB/s or explicitly enter 0 for unlimited. Changes apply during a transfer; web downloads are unaffected.

## Get started

1. Extract the **entire ZIP** to a short, writable local path such as `D:\Pictelier`. Do not run inside the archive or move just the executable.
2. Open `Pictelier.exe`, set an administrator password and store the recovery code separately. If you already have data, read the migration instructions below first. Never open an existing database with a new random secret.
3. Choose the data directory and web access. **For desktop-only use, disable the web service.** It initially listens on `0.0.0.0:8787`. Select `127.0.0.1` for local browser access only. Use `Settings.exe` to change a port or path before starting the service.
4. Sign in as administrator and add a default provider in API settings. Choose an image or video model, enter a prompt and optionally add reference images. Open the gallery to review downloads, favorites and task history.

Pictelier supports multiple provider protocols, masks and markup, reusable tasks, archives, access codes, backups and cross-instance sync. Model capabilities vary. Use HTTP only on trusted networks. Set up HTTPS and access controls before exposing the web service externally.

## Sync and networking

Pause submissions, drain the queue, stop the app and back up settings, data and `APP_SECRET`. Upgrade the source first, then the receiver. Keep the mount. Pin and pull `ghcr.io/ettijbaqaee/pictelier:0.3.66.31` or import the [offline image](https://github.com/EttijBaqaee/pictelier/releases/tag/v0.3.66.31), then recreate the container. A restart alone will not update it. Confirm cross-core upgrades to [Windows 0.3.66.31 R1](https://github.com/EttijBaqaee/Pictelier-Windows/releases/tag/v0.3.66.31-win.1) manually. Keep valid pairings if the saved URL matches the source home URL. Both peers need the new capabilities for byte-level resume and error-code repair.

- **Background sync:** switching pages or closing the browser does not stop a transfer. Submissions and dispatch pause; drafts and manual pauses survive. Access-code users can sign in and out, search, view and download their works, without sync details or controls. Stopping requires administrator confirmation.
- **Connection and diagnostics:** independent deadlines, bounded retries and three consecutive missed heartbeats before declaring heartbeat loss. Progress uses actual required bytes and files, with reuse and skips counted separately. Check both admin logs by sync ID for the slot, trigger, failure stage and commit state.
- **Per-grant hours and automatic sync:** edit either without pairing again. Disabling cancels scheduled reservations only. Existing transfers and manual requests continue. Restoring permission does not restart scheduling.
- **Optional dual stack:** choose `::` in Portable settings → Service and access for both IPv4 and IPv6. Review firewall rules. IPv4 remains the default. Desktop-only mode still uses a private named pipe with no TCP listener.

> **Update both the source and the receiver to .31.** Keep a valid pairing if the saved URL already points to the source's home page. Otherwise, enter its home URL and pair again with a new code. If you use a proxy, replace the [old sync rule](#sync-nginx).

1. **Source:** enable the web service and **Portable settings → Uploads and sync → Allow as a sync source**. The seventh field in **Access paths**, **Sync service** (`SYNCSERVER_BASE_PATH`), is independent of both home and API paths. Enter `/s/` for `/s/syncserver`. Leave it blank or enter `/` for `/syncserver`. Sync no longer uses `/api`.
2. **Receiver:** under **Receive works**, enter only the **source's home URL**, including its home prefix (`APP_BASE_PATH`). Do not append `/api` or `/syncserver`. **Check connection** needs no pairing code and reports only whether sync is enabled. Once enabled, pair with a 16-character one-time code from **Codes & grants** on the source.
3. **The channel path is shared only after verification.** Pairing at the home URL proves possession of a key derived from the salted code without sending the code or a reusable hash. Manual and scheduled sync verify the existing grant using the pairing key and instance identity. Only then does the source send the same-origin path and a short-lived, single-use pass over the encrypted connection. Artwork travels only through `syncserver`. Changing just the sync prefix does not require pairing again.

**Check connection confirms only whether sync is enabled, not whether the channel is reachable.** The receiver tests the actual channel immediately after pairing without transferring artwork, and again on each manual or scheduled reconnection. If home verification succeeds but `syncserver` is unreachable, the pairing stays valid. The receiver turns off scheduling and cancels pending waits for that slot. Only the two administrators receive an inbox message, one per side. Reading it, retrying or restarting will not trigger another notice for the same outage between those instances. After fixing the route, try manual sync, then re-enable scheduling if needed. It will not resume automatically.

**Manual and scheduled sync are separate.** Pairing transfers no work and scheduling starts off. Manual sync can run outside the scheduled window and wait up to 30 minutes for a busy source. A 15-minute cooldown applies after success, partial save or a commit awaiting confirmation, not after failure, cancellation or discard. The source controls scope, pauses and revocation.

<a id="sync-nginx"></a>
## Nginx / OpenResty on a Windows sync source

**Skip this section for direct LAN connections.** If A receives work from B, change only B's proxy. For a container source see [Docker / 1Panel setup](https://github.com/EttijBaqaee/pictelier/blob/main/README.en.md#sync-nginx).

> **Check connection succeeds but pairing reports “Sync channel unavailable”?** Check B's **home location** first. The check only sends `HEAD` to the home URL. Pairing and reconnection must upgrade the connection at that same URL before the receiver can use `syncserver`. A can stay in **Desktop only · Web off** mode if it only receives works.

| B's home prefix | B's sync prefix | Enter on A | Transfer path on B |
| --- | --- | --- | --- |
| blank | blank | `https://image.example.com/` | `/syncserver` |
| `pictelier` | `pictelier` | `https://image.example.com/pictelier/` | `/pictelier/syncserver` |
| `web` | `/s/` | `https://image.example.com/web/` | `/s/syncserver` |

1. **Start with the home location.** For the `pictelier` home prefix, edit `location ^~ /pictelier/`, not the redirect at `location = /pictelier`. Allow `HEAD` and keep `proxy_http_version 1.1;`. **Replace** `proxy_set_header Connection "";` with these two lines. Do not keep the old directive or add duplicates:

   ```nginx
   proxy_set_header Connection $http_connection;
   proxy_set_header Upgrade $http_upgrade;
   ```

2. **Check the transfer path.** If one location covers both paths or a separate channel already forwards upgrades correctly, only the home location needs fixing. Otherwise, use the [example](deploy/nginx-sync.conf.example) for the actual channel (e.g. `location = /s/syncserver`). Both locations must preserve `X-Pictelier-Sync` and forward `Upgrade: pictelier-sync-v2`, not a hard-coded `websocket`. Do not add a trailing slash to `proxy_pass` or change API and static asset rules. Limit sync to trusted LAN receivers, preserve the real client IP and trust only the actual proxies.
3. **Check and reload the proxy.** Run `nginx -t`, then `nginx -s reload` if the check passes. On A, enter only B's home URL. For a new pairing, generate a fresh code on B and use it within 30 seconds. For a valid existing pairing, try manual sync instead.

If pairing was saved but the sync service is unreachable, home verification succeeded. **Keep the pairing** and check the transfer path and upgrade headers. After fixing the route, try manual sync and re-enable scheduling if needed. Opening the channel directly in a browser normally returns an Nginx-style `404`.

## Upgrade, backup and recovery

Review sync grants, pause intake, wait for tasks, exit Pictelier, and back up `config` and the entire actual data directory. Use the built-in updater or extract the new build into a fresh folder. For manual migration, copy the old configuration and any relative data folders before starting, keeping their original layout. Absolute paths still point to the original location. Never run two instances against one data directory or overwrite the new `core` with files from an old build.

**Keep your existing recovery code from 0.3.66.28 R2 or later.** If upgrading from 0.3.66.28 R1 or earlier, or if recovery is not yet enabled, create and save your first code under **Settings → Credential recovery**. Verify that `Pictelier.recovery` exists in the actual data folder, then make a fresh offline backup. Portable mode stores `APP_SECRET` in plain text by default. Do not share configuration or data folders.

To recover after reinstalling Windows, work on a copy of a complete offline data folder from a recovery-enabled build, including `app.db`, `media` and `Pictelier.recovery`. In first-run setup, select directory recovery with either the original admin password or the recovery code valid for that backup. Choose a new password, save the new code, and point setup to the copied folder. Device pairing may need to be renewed. A key file or recovery code alone cannot restore missing artwork. Save unsubmitted drafts separately.

## Verification and source

```powershell
Get-FileHash .\Pictelier-0.3.66.31-Windows-x64.zip -Algorithm SHA256
```

Compare the result with [SHA256SUMS.txt](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.31-win.1/SHA256SUMS.txt). This x64 build is unsigned. The reference environment is Windows 11 24H2. Other desktop Windows versions have not been individually verified. Media playback and codecs depend on system components.

The [matching source bundle](https://github.com/EttijBaqaee/Pictelier-Windows/releases/download/v0.3.66.31-win.1/Pictelier-0.3.66.31-Windows-source.zip) comes from `v0.3.66.31-win.1` in this Windows repository. It includes the web app, server, native desktop app, local service manager and updater, but no Docker release workflows.

Released under [AGPL-3.0-only](LICENSE). See [NOTICE](NOTICE) for upstream attributions and font licenses. Offer corresponding source to network users of modified versions as required by the license. The separate [FFmpeg](https://ffmpeg.org/) executable is LGPLv3+; the program ZIP includes notices, the [source snapshot](https://github.com/FFmpeg/FFmpeg/tree/c9f829d6537c35a5754b54464cc884e3ad4b69ac), [build scripts](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/a6222845551dbde93de4ada2df6b9e3b0057830a) and dependency information in `licenses/ffmpeg/`. Other components retain their respective licenses.
