# ClipStudio

**Your private, self-hosted Medal alternative for Windows.** ClipStudio keeps the last minutes of your gameplay in RAM and saves them as a multi-track MKV with one hotkey – plus a built-in viewer, audio mixer, export, Medal import and optional self-hosted cloud sync.

**[⬇ Download the latest release](https://github.com/BenGhosti/ClipStudio/releases/latest)** · Made by **Ben_Ghosti** ([@ben_ghosti](https://instagram.com/ben_ghosti)) · [License](LICENSE)

![ClipStudio Library – clips as cards with thumbnails, Select/view selector, search, filters and rename / organize-tags / preview-sound / folder buttons](docs/screenshots/library.png)

## Why ClipStudio?

- **Instant replay like Medal – but it is yours.** The clip buffer lives only in RAM; nothing is written to your SSD until you press the hotkey. No account, no subscription, no telemetry, no forced cloud.
- **Multi-track recordings, not flat screen captures.** Microphone, Discord, Spotify and PC audio (all other apps & system sounds) are saved as separate stems (+ a Mix track) in one MKV; multiple monitors become separate video tracks.
- **Studio tools built in.** Play back, remix (mute / 0–200 % gain per track) and export straight from the app – no external editor needed.
- **A library that is just files.** One flat folder of master MKVs with all metadata embedded as Matroska tags. `library.db` is only a rebuildable cache – copy, move or rename the files freely and ClipStudio rebuilds the index.
- **Real Medal import.** Brings over Medal clips including all audio tracks and custom clip names (read from Medal v4's own database), remuxed or compressed with hardware encoders, duplicate-free.
- **Optional self-hosted cloud.** Merge your PC and your own ClipStudio Cloud (Docker / Unraid) into one library with offline upload queue, retention rules, streaming playback and browser share links with PIN, expiry, revocation and watermark – running on your own hardware.
- **Native, fast and quiet.** One self-contained Windows EXE, global hotkey that works inside games (no game hooks or injection), smooth virtualized library, hardware encoders (AMD AMF, NVIDIA NVENC, Intel QSV) with software fallback.

## Key features

### 🎬 Instant replay & recording
- **Clip Buffer** (default off): continuously keeps the last X minutes of audio and video in RAM; press **F9** (or your custom hotkey) to save a clip – the buffer keeps running.
- **Continuous Recording**: records the whole session and writes exactly one master MKV when you stop (F9 is disabled while recording).
- **Audio**: Microphone (selectable device), Discord (auto-detected, even when it starts later), **Spotify** (own process-loopback stem, auto-detected) and **PC Audio** (all other apps & system sounds; Spotify/Discord are not duplicated in it - the Spotify loopback stream is aligned sample-accurately and subtracted live, including the live meters and waveform) - always 5 tracks: `Mix`, `Microphone`, `Discord`, `Spotify`, `PC Audio`. Codecs: Opus (default), AAC, FLAC.
- **Microphone noise gate**: optional gate with an adjustable threshold in dBFS (−70 to −5 dB; opens above the threshold, closes 10 dB below), plus **Live test** (level meter with threshold/peak markers) and **Clap test** (3-second peak measurement) in Settings → Preview & Microphone.
- **Video**: primary monitor by default; multiple monitors become separate video tracks in the same MKV. H.264, HEVC, AV1; 30 or 60 fps; hardware encoders (AMF / NVENC / QSV) or software x264 / x265 / SVT-AV1. Low-latency encoder settings and a capture-time anchor (FFmpeg `showinfo` on frame 0) keep audio and video in sync in the recorded MKV.
- **Quality advisor**: presets *Space-saving*, *Balanced*, *High quality*, *Custom* with a red/yellow/green traffic light, GB/min and a realistic RAM estimate (5 raw float32 audio tracks + video GOP ring + app/encoder overhead).

![ClipStudio Capture – Microphone, Discord, Spotify and PC Audio tracks, clip buffer mode, encoder and realistic RAM estimate](docs/screenshots/capture.png)

### 🎥 Viewer, mixer & export
![ClipStudio Viewer – Organize, playback, multi-track audio mixer, export panel and filmstrip trim timeline](docs/screenshots/viewer.png)

- **Click a card** to open the in-app viewer (click the card footer icons for rename / organize (category, tags, hide) / preview-sound mute toggle / show in folder; hover a card for an inline preview).
- **Audio mixer**: per-track on/off and 0–200 % gain, applied live to playback and to the export. For Medal multi-track imports the `All Audio` mix track is skipped when real stems exist, so muting/gain is immediately audible.
- **Trim / cutter** (filmstrip editor in the viewer, below playback): a **filmstrip timeline** with generated thumbnails, a playhead and **two draggable handles** – pull the handles to cut the start/end (the range outside is dimmed, the selected area outlined), click or drag on the strip to scrub. The **Start / End** fields (`m:ss.f` or seconds) stay in sync with the handles; `I` / `O` set start / end at the current playhead position. **Trim & overwrite** cuts the clip frame-accurately (H.264/AAC re-encode, all audio/video tracks and Matroska tags kept) and the **original MKV is overwritten** in place after verification; duration, library index, thumbnail and the cloud copy (re-upload) follow automatically. The viewer waits until trimming has finished (no closing/exporting during the encode).
- **Export** (from the viewer): **MP4** (video copy + AAC) or **MKV** (video copy + Opus, optionally all video tracks), or **audio only** soundboard clips as **WAV / MP3 / OGG / FLAC / M4A** with an exact time range (whole clip default). The export never modifies the master MKV (only **Trim & overwrite** does).
- **Reliable custom buttons**: every mouse-up counts as a click – including rapid double-clicks (Windows sends `WM_LBUTTONDBLCLK` for the second press; FlatButton and ToggleSwitch normalize it back to a normal click), with mouse capture so slight movement/focus changes never swallow a click. Play/Pause, toggles, sliders, seek bar, analyzer list and trim timeline all handle rapid clicks; microphone live/clap tests start/stop the WASAPI device off the UI thread. Card footer icons (rename, organize, preview sound, folder) also keep working while selection mode is active.
- **Shortcuts** (viewer): `Space` play/pause (instant, non-blocking), `←`/`→` seek ±1 s (`Shift` = ±0.1 s), `Home`/`End` jump to start/end, `I`/`O` set trim start/end at the playhead, `Esc` closes the viewer, `Del` moves a local clip to the Windows Recycle Bin (cloud-only clips go to cloud trash); the red trash-can button opens the delete menu.
- **Organize** (card tag icon or viewer **Organize**, local clips): assign a **category** and comma-separated **tags** or mark a clip as **hidden/invisible**. New tags are created automatically when you type them. Hidden clips disappear from the normal gallery and are available again via Library → Visibility → *Hidden clips*. Category, tags and the hidden flag are stored as MKV tags (`CLIPSTUDIO_CATEGORY`, `CLIPSTUDIO_TAGS`, `CLIPSTUDIO_HIDDEN`) and survive rebuilds, renames and trimming. Cloud-only clips keep a **Save to PC** button.
- **Batch actions**: click **Select** in the Library toolbar (or Ctrl/Shift+click cards) to multi-select; the batch bar offers **All**, **Tags & category…** (set/clear category, add/replace/remove/clear tags, hide/show), quick **Hide** / **Show**, **Delete** (move local clips to the Recycle Bin) and **Cancel**.

### 🗂️ Library
![ClipStudio Library in compact list view with large thumbnails and the same filters/toolbar](docs/screenshots/library-list.png)
![ClipStudio Library batch actions – multiple selected clips with All, Tags & category, Hide, Show, Delete and Cancel](docs/screenshots/library-batch.png)

- **Virtualized smooth grid / list**: only visible cards exist, rendered in the background and blitted natively – smooth animated scrolling with mouse wheel, slim vertical scrollbar drag or keyboard. No horizontal scrollbar. One **view dropdown** switches between *Grid – Small / Medium / Large cards* and compact single-column **List view** (saved in settings).
- **Hover preview refinements**: adjustable hover delay (Instant 0.15 s, Fast 0.3 s, Normal 0.5 s, Relaxed 0.9 s) and preview audio volume (global mute toggle on every card footer).
- **Inline rename**: click the pencil on a card, type the name directly on the card, `Enter` or clicking elsewhere saves instantly (MKV tag + file name + cloud copy), `Esc` cancels. No dialogs.
- **Thumbnails** are generated asynchronously for visible cards and cached on disk (`cache\thumbs`) and in RAM.
- **Search & filters**: full text (title, monitor, source, date, resolution, category, tags, `untitled`, `hidden`, …), source (ClipStudio / Medal Import / External), titles (All / Untitled only / Named only), monitor, presence and device (cloud mode), category (All categories / Uncategorized / your categories), visibility (Visible clips / Hidden clips / All clips), sorting (newest, oldest, title A–Z, largest, longest). `Ctrl+F` focuses search. Hidden clips are excluded from the default gallery.
- **Master MKV** per clip in the flat `clips\` folder: `YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv`, metadata as Matroska tags (`CLIPSTUDIO_ID`, `RECORDED_AT`, `CLIPSTUDIO_MODE`, `CLIPSTUDIO_MONITORS`, `MEDAL_SOURCE_ID`, …). No JSON sidecars, no folder-per-clip.

### 🎮 Medal import
- Scans Medal `Clips\` and/or `Edits\` (ignores `Top Clips`, `editor\` and `Imported`).
- Reads **custom clip names from Medal v4's own library** (`%APPDATA%\Medal\medal-*.db`; older versions fall back to `store\clips.json`), otherwise uses the game/monitor folder or file name. Names with emojis, quotes, slashes and other special characters are decoded robustly (strict UTF-8 code-point parsing that stops cleanly at malformed/truncated bytes, no split surrogate pairs), kept in the title and MKV tags, and sanitized safely for file names (invalid characters / reserved Windows device names handled, truncation never cuts an emoji in half).
- **Remux** (stream copy, keeps original) or **Compress** (hardware-accelerated presets/custom bitrate, 1080p and 30/60 fps preserved, optional downscale).
- **All audio tracks are kept** (Game, Microphone, Discord, …) with their original names. Duplicate-free via `MEDAL_SOURCE_ID`; originals are never deleted; a built-in **checkup** lists missing clips for re-import.

### ⚙️ Settings & quality of life
![ClipStudio Settings – section navigation with Preview & Microphone (noise gate dB slider, live/clap test, hover preview controls)](docs/screenshots/settings.png)

- **Settings with section navigation** – one clear left rail: **General** (click-to-capture hotkey field, autostart, automatic updates, FFmpeg status, encoder test), **Preview & Microphone** (hover-preview sound, hover delay, preview volume, **microphone noise gate** with dB threshold slider, live level meter and clap test), **Library & Storage** (disk usage, data folder switch/move, **Rebuild index from MKVs**, clear cache, open folder + **Storage Analyzer**), **Sound & Overlay**, **ClipStudio Cloud** and **About & License**. Only the active section is shown; smooth double-buffered scrolling.
- **Microphone noise gate**: optional gate on the microphone stem with an adjustable threshold in dBFS (−42 dBFS default; opens above the threshold, closes 10 dB below, 8 ms attack / 160 ms release) so keyboard, fans and room noise stay out of speech pauses. **Live test** shows the current mic level against the threshold; **Clap test** measures the peak of a 3-second clap/speech test and reports whether the gate opens.
- **Storage Analyzer**: scans the local library for the **10 largest clips** (show in folder or move to the Recycle Bin right from the list) and real duplicates (same file size + identical SHA-256), plus total library size and free disk space. Runs once on demand (and again after deleting), not on every tab switch.

![ClipStudio Settings - Storage Analyzer listing the largest local clips and duplicate summary](docs/screenshots/settings-analyzer.png)

- **Windows polish & housekeeping**: dark scrollbars for log/license boxes, dark context menus, no GDI leaks in the overlay, F9 gives mode-specific feedback, clearing the cache is blocked during recording/import, moving the data folder compares SHA-256 before treating same-name/same-size files as identical, and old daily logs are pruned to the 30 newest files.
- **Clip sound**: optional short confirmation sound on save (built-in pop or custom WAV / MP3 / OGG / FLAC / M4A, volume adjustable). PC Audio capture is muted while it plays so it never ends up in a clip.
- **Overlay**: optional click-through top-most "Clipped!" overlay (default off, no game hooks).
- **First-run setup assistant**: data folder, sources, video/quality with encoder test, hotkey, clip sound, overlay, autostart. Runs whenever setup is not completed (for example after deleting `config\settings.json`); the library is rebuilt from the MKVs in `clips\`.
- **Silent auto-updater with SHA-256 verification**: checks GitHub releases automatically in the background on startup, downloads `ClipStudio-Setup-<version>.exe` silently into `%LOCALAPPDATA%\ClipStudio\updates` (progress shown in Settings), verifies it against the release's `SHA256SUMS.txt` manifest before accepting it and again immediately before the elevated installer runs (so a swapped file in `%LOCALAPPDATA%` is rejected), and installs it when you press **Install update** (ClipStudio restarts automatically; cancelling UAC or an install failure restarts the existing app with a toast). The automatic check/download can be turned off; manual **Check for updates** / **Download update** / **Install update** are always available in **Settings → About & license**. No data is sent – only the public releases feed is read.

### ☁️ ClipStudio Cloud (optional, self-hosted)
![ClipStudio Settings – ClipStudio Cloud section with retention policy, playback cache and queue dashboard](docs/screenshots/settings-cloud.png)

- **Two-medium library**: one merged grid across this PC and your own ClipStudio Cloud server with presence badges (**This PC**, **Cloud**, **Cloud only**, **Only on this PC**, **Removed from cloud**, **Uploading x %**) and Presence / Device filters.
- **Configured inline** in Settings → ClipStudio Cloud: public URL + optional LAN URL (LAN preferred when reachable), device token (DPAPI-encrypted), auto-upload, local retention policy (*Keep everything*, *Keep last N days*, *Keep up to N GB*, *Cloud only – evict after verified upload*), test connection, upload all, free up local space, clear playback cache, retry queue.
- **Cloud queue dashboard**: a dedicated status panel shows the connection state, base URL, cloud index freshness, per-upload rows with live progress bars (uploading %, retry countdown, queued), pending renames, paused state, last error and local library / playback cache size.
- **Persistent upload/rename queue** with retries (5 s / 30 s / 2 min / 10 min) and permanent-failure handling: rejected uploads (e.g. audio-only clips, which the server does not accept) are marked **failed** instead of retrying forever, with **Pause/Resume queue**, **Retry queue now** and **Clear failed uploads**; offline the library falls back to the cached cloud index. Cloud index polling uses `ETag`/`If-None-Match` and only rewrites `clips-index.json` when something changed.
- **Verified playback cache**: cloud-only clips are downloaded into `cache\cloud\playback` (SHA-256 verified against the cloud index, version sidecar, LRU limit by **Playback cache GB**) before playback/export, so they play smoothly and offline afterwards; **Clear playback cache** really empties it. Viewer playback and export use this verified cache, so the device token normally never reaches an FFmpeg command line; if the remote streaming fallback is ever used, FFmpeg is explicitly told to verify the TLS certificate (`-tls_verify 1`). **Upload all local clips** also re-uploads clips that were previously removed from the cloud (tombstones).
- **Safe eviction**: only clips verified in the cloud with matching SHA-256 are evicted; pending uploads and queued renames are never touched.
- **Cloud viewer/export** downloads cloud-only clips into the verified playback cache first (with progress) and then plays/exports locally; the server (ASP.NET Core .NET 10 + SQLite + FFmpeg, Docker Compose for Unraid behind your reverse proxy, plus a CPU-only compose override) offers a responsive admin web UI, browser preview proxies (NVENC or CPU), and **view-only share links with expiry, optional 6–8 character PIN, X revoke and a moving watermark**.
- **Reverse-proxy aware security**: the server only reads forwarding headers (`CF-Connecting-IP`, `X-Real-IP`, `X-Forwarded-For` last entry, `X-Forwarded-Proto`, `CF-Visitor`) from trusted loopback/private proxies (override with `CLIPSTUDIO__TRUSTED_PROXIES`), so direct clients cannot spoof their IP or cookie scheme. `Secure` cookies and HSTS are emitted on HTTPS requests, passwords/PINs use PBKDF2-HMAC-SHA256 with 600k iterations, JSON bodies are limited to 128 KB and must be `application/json`, limiters are memory-capped and fail closed, logout requires CSRF, reindex never resurrects tombstones, uploads use unique staging files, placeholder admin passwords are rejected, and the health endpoint caches disk usage instead of walking the HDD array every 30 s. The desktop client requires `https://` for the public URL (LAN `http://` stays allowed), refuses redirects and uses the OS certificate trust store.

## Quick start

1. **Download** `ClipStudio-Setup-<version>.exe` from the [latest release](https://github.com/BenGhosti/ClipStudio/releases/latest) and run it (Windows 10 2004+ / Windows 11, 64-bit). Keep the recommended optional tasks checked: **Install FFmpeg** (downloads the latest essentials build into `C:\Program Files\ClipStudio\ffmpeg\bin`) and **Visual C++ 2015-2022 Redistributable** (only runs if missing). Both can be unchecked, and the installer warns instead of aborting if you are offline.
2. If you skipped FFmpeg in the installer: `winget install Gyan.FFmpeg` or put `ffmpeg.exe` + `ffprobe.exe` into `C:\ffmpeg\bin` or `PATH`.
3. Start ClipStudio: the **setup assistant** opens (data folder, sources, video/quality with encoder test, hotkey, clip sound, overlay, autostart).
4. On the **Capture** page choose **Clip Buffer** or **Continuous Recording** and press start.
5. In Clip Buffer mode press **F9** (or *Save last …*) to save the last minutes as a master MKV. The buffer keeps running.
6. **Library** lists all clips from `clips\`, **Import** brings in Medal clips, **Settings** holds everything else.

> The hotkey works globally, even while ClipStudio is in the background (e.g. in a game).

## Requirements

- **Windows 10 version 2004 (build 19041) or newer / Windows 11**, 64-bit.
- **FFmpeg** with `ffprobe` for video capture, master MKV finalization, thumbnails, export and Medal import. Easiest: keep the **Install FFmpeg** task checked in the setup. ClipStudio searches its own `ffmpeg\bin` folder, `C:\ffmpeg\bin`, `PATH`, WinGet and common install locations.

---

## Documentation

### Repository layout

```
client\        Windows desktop app (WinForms, .NET 10, self-contained single-file EXE)
  src\         ClipStudio.App, ClipStudio.Core, ClipStudio.Tests
  installer\   Inno Setup script (ClipStudio.iss)
  scripts\     icon generator
  dist\        publish output – not tracked in Git
shared\        platform-neutral library used by client and server (ClipStudio.Library)
server\        ClipStudio Cloud server (ASP.NET Core .NET 10, web UI, tests, Docker Compose/Unraid)
docs\          cloud architecture & plans, screenshots
scripts\       repository tooling (private-data guard)
.githooks\     optional Git pre-commit private-data guard
.github\       GitHub Actions workflows (CI + release)
```

### Data folder layout

```
<Data folder>\
  clips\        flat library of master MKVs (YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv)
  library.db    SQLite cache, rebuilt from the MKV tags if deleted
  config\       settings.json, encoders.json
  cache\        work files, built-in clip sound, generated thumbnails (thumbs\)
  logs\         log files
```

The installer only installs the program; the data folder is chosen on first start (setup assistant) and remembered per PC in `%LOCALAPPDATA%\ClipStudio\location.txt`. If the pointer or `config\settings.json` is missing, the setup assistant runs again and the library is rebuilt from the MKVs in `clips\`. Moving or switching the data folder in Settings leaves the clips untouched.

### Matroska tags in every master MKV

| Tag | Meaning |
|---|---|
| `title` | Clip title (auto: source monitors, editable in the library) |
| `CLIPSTUDIO_ID` | Stable clip ID (used as file/DB key) |
| `CLIPSTUDIO_SCHEMA` | Tag schema version (`1`) |
| `RECORDED_AT`, `RECORDED_AT_LOCAL`, `TIMEZONE_OFFSET_MIN` | Recording start (UTC, local with offset) |
| `CLIPSTUDIO_DURATION` | Clip duration in seconds |
| `CLIPSTUDIO_MODE`, `CLIPSTUDIO_SOURCE` | `replay`, `continuous`, `import`, `external` / `clipstudio`, `medal` |
| `CLIPSTUDIO_MONITORS`, `CLIPSTUDIO_VIDEO`, `CLIPSTUDIO_ENCODER`, `CLIPSTUDIO_FPS`, `CLIPSTUDIO_VIDEO_BITRATE` | Source monitors, codec/resolution/fps, encoder name, target bitrate |
| `CLIPSTUDIO_AUDIO`, `CLIPSTUDIO_AUDIO_TRACKS`, `CLIPSTUDIO_AUDIO_BITRATE` | Audio codec and track info |
| `MEDAL_SOURCE_ID`, `MEDAL_ORIGINAL_FILENAME`, `MEDAL_ORIGINAL_PATH`, `MEDAL_UUID`, … | Medal import metadata (imported clips only) |

Audio tracks are titled `Mix`, `Microphone`, `Discord`, `PC Audio` (or keep Medal's original track names); video tracks are titled with their monitor (`Main Monitor`, `Monitor 2`, …). External MKVs without `CLIPSTUDIO_ID` get a fallback ID (`ext-…`) and source `external`.

### Building

Prerequisites: .NET 10 SDK (x64); FFmpeg for the integration tests.

```powershell
git clone https://github.com/BenGhosti/ClipStudio.git
cd ClipStudio
dotnet build ClipStudio.slnx -c Debug
dotnet run --project client\src\ClipStudio.Tests\ClipStudio.Tests.csproj -c Debug        # silent client tests
dotnet run --project server\ClipStudio.Cloud.Tests\ClipStudio.Cloud.Tests.csproj -c Debug # silent server tests
dotnet publish client\src\ClipStudio.App\ClipStudio.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=none -o client\dist\ClipStudio
iscc client\installer\ClipStudio.iss   # output: client\dist\installer\ClipStudio-Setup-<version>.exe
```

`dist\`, `bin\` and `obj\` are not tracked in Git (the self-contained EXE is about 138 MB).

### Silent tests

`client\src\ClipStudio.Tests` runs fully silent integration tests (never plays audible tones): settings/paths, quality advisor, naming, encoder detection, DXGI monitors, Medal scanner filters, real passive replay with video+audio into RAM buffer → master MKV with tags → `library.db`, library rebuild/move/rename/retag, external MKV fallback, MP4/MKV export, continuous recording, “Untitled” detection, thumbnails, FFmpeg preview/audio-mix commands, audio-only export in all formats, storage stats/cache clearing/data-folder moves, category/tags/hidden metadata (MKV tags, filters, survival through trim), trim clearing the cloud SHA, new settings defaults/normalization + storage analyzer (largest clips, duplicate detection) + update checksum manifest parsing + playback cache LRU/version helpers, Spotify stem separation (PC Audio excludes time-shifted Spotify, live waveform continuity), cloud integration incl. verified playback cache download and permanent upload failures, Medal import/checkup (uses `CLIPSTUDIO_TEST_MEDAL`, default `C:\Medal`; skipped if missing) and multi-track Medal import, plus cloud tests (DPAPI token protection, merged library filters, retention rules, clip sources and a full client integration run against the real server: upload with SHA-256 verification, list, thumbnail, stream, cloud-only export, PATCH retag, DELETE tombstone, persistent upload queue).

`server\ClipStudio.Cloud.Tests` runs the silent server integration suite (bootstrap, auth/CSRF/device tokens, upload pipeline, Range streaming, rename, thumbnails + proxy, delete/tombstone/restore/trash, share links incl. expiry/PIN/revoke, storage/cache/reindex). GitHub CI runs the private-data guard (tracked files + full history), the server integration tests (including proxy-header, Secure-cookie, HSTS and request-limit checks), the Docker build, and on Windows the client Release build plus the headless client test suite (`CLIPSTUDIO_TEST_HEADLESS=1`: cloud logic + real-server integration, recording, encoder, naming, Spotify and analysis tests; tests that need a live desktop capture run locally).

### ClipStudio Cloud server

The server lives in `server\` (ASP.NET Core .NET 10 + SQLite + FFmpeg, Docker Compose for Unraid) and provides device tokens, streamed uploads with SHA-256 verification, library API with cursor/tombstones, browser preview proxies (NVENC or CPU fallback), a phone-friendly admin web UI (gallery, player, devices, storage, settings) and view-only share links with expiry, optional PIN, **X** revoke and a moving watermark.

- API/features: [`server/README.md`](server/README.md)
- Architecture & decisions: [`docs/cloud-sync.md`](docs/cloud-sync.md), [`docs/cloud-plan.md`](docs/cloud-plan.md)
- Unraid / Docker Compose / reverse proxy / NVIDIA setup: [`server/deploy/unraid-notes.md`](server/deploy/unraid-notes.md)
- Real deployment values (domain, admin password) live only in a git-ignored `server/deploy/.env`; [`server/deploy/.env.example`](server/deploy/.env.example) holds placeholders.

### Installer & releases

`client\installer\ClipStudio.iss` (Inno Setup) installs the published `client\dist\ClipStudio\*` files into `C:\Program Files\ClipStudio`, creates Start Menu/desktop shortcuts and optionally launches ClipStudio. Uninstalling removes only the program files (including a bundled `ffmpeg` folder), never the data folder.

Optional installer tasks (checked by default on a fresh install, skipped if already present):
- **Install FFmpeg** – downloads the latest FFmpeg *essentials* build from gyan.dev, extracts `ffmpeg.exe` and `ffprobe.exe` (plus `FFMPEG-LICENSE.txt`) into `{app}\ffmpeg\bin`. ClipStudio finds this copy automatically. The download takes a moment and needs internet; without internet the installer shows a notice and you can install FFmpeg later.
- **Install Microsoft Visual C++ 2015-2022 Redistributable (x64)** – checks the registry and downloads/runs `vc_redist.x64.exe` silently only when it is missing.

Two GitHub Actions workflows live in `.github\workflows`:

- **CI** (`ci.yml`): private-data guard (tracked files + full history), server integration tests on Ubuntu + Docker image build, Windows client Release build.
- **Release** (`release.yml`, triggered by tags `v*`): verifies that the tag matches `<Version>` in `client\src\ClipStudio.App\ClipStudio.App.csproj` and `AppVersion` in `client\installer\ClipStudio.iss`, publishes the self-contained EXE, builds the Inno Setup installer and creates a GitHub Release with `ClipStudio-Setup-<version>.exe` attached.

Release checklist: run the silent client and server tests locally, bump the version in both files, commit, then:

```powershell
git tag v2.8.2
git push origin v2.8.2
```

The app checks the latest GitHub release via `GET https://api.github.com/repos/BenGhosti/ClipStudio/releases/latest` (see `client\src\ClipStudio.Core\UpdateService.cs`). The release workflow attaches `SHA256SUMS.txt`; the updater verifies the installer against it before accepting and again right before the elevated install. A tag pushed to GitHub is the update signal for installed apps.

### Private data & Git hygiene

Deployment-specific details (real domains, hosts, passwords, local paths) never belong in tracked files, commits or release builds. They live in **untracked** files only: `docs/local/`, `*.private.*`, `.env` / `server/deploy/.env` and `scripts/private_terms.local.txt` (all git-ignored).

```powershell
git config core.hooksPath .githooks             # enable the pre-commit private-data hook once per clone (needs Python)
python scripts/check_private_data.py             # scan tracked files
python scripts/check_private_data.py --staged    # what the pre-commit hook runs
python scripts/check_private_data.py --history   # scan every commit
```

### License

ClipStudio is **source-available, not open source** – it stays BenGhosti's code and rules. Full text: [`LICENSE`](LICENSE).

- ✅ **You may use ClipStudio** (the compiled app) free of charge, for private and commercial purposes.
- ❌ **No modification, editing, reverse engineering or derivative works** of the Software, in whole or in part.
- ❌ **No selling, redistribution, sharing or publishing** of the Software (original or modified) – including the source code.
- Copyright (c) 2026 BenGhosti. All rights reserved. The Software is provided “as is”, without warranty.

ClipStudio is made by **Ben_Ghosti** ([@ben_ghosti on Instagram](https://instagram.com/ben_ghosti)). The brand logo appears in the app header, in **Settings → About & license** and as small attribution in the web UI / share pages (`ClipStudio · by Ben_Ghosti`); instance name, color and logo of the cloud server remain configurable per deployment.

### Safety notes

- ClipStudio is fully passive capture: it never plays audio itself, except the optional short clip sound, which is muted out of the PC Audio track.
- The overlay is a click-through, top-most window without any game hook or injection.
- Tests and UI smoke tests run with the clip sound disabled.
