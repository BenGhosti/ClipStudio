# ClipStudio

ClipStudio is a private, self-hosted **Medal alternative for Windows**: continuous capture of **microphone**, **Discord** and **PC audio**, optional **video** per monitor (hardware or software encoders), a RAM-only **Clip Buffer** saved with a configurable global hotkey, and a clean **MKV library** with embedded metadata, in-app viewer/mixer/export, Medal import, rebuildable index and optional self-hosted cloud sync.

## Screenshots

![ClipStudio Library – clip grid with thumbnails, search, filters and inline card actions](docs/screenshots/library.png)

![ClipStudio Viewer – video playback, multi-track audio mixer and export panel](docs/screenshots/viewer.png)

![ClipStudio Settings – clip sound, overlay and cloud options inline](docs/screenshots/settings.png)

## What makes ClipStudio special

- **Instant replay like Medal – but completely yours.** A RAM-only clip buffer keeps the last minutes of audio/video in memory; nothing touches the SSD until you press the hotkey. No account, no subscription, no telemetry, no forced cloud – and if you want cloud access, you host it yourself.
- **Every clip is a multi-track recording, not a flat screen capture.** Microphone, Discord and PC Audio are stored as separate stems (+ a Mix track) in one MKV; multiple monitors become separate video tracks. Hardware encoders (AMD AMF, NVIDIA NVENC, Intel QSV) or software x264/x265/SVT-AV1, HEVC/AV1/Opus – detected automatically.
- **Studio tools built right into the app.** Click a card to open the viewer with a live per-track mute and 0–200 % gain mixer; export the remix as MP4/MKV (video copy, no re-encode) or as audio-only soundboard clips (WAV, MP3, OGG, FLAC, M4A) with an exact time range. The master MKV is never modified.
- **A library that is just files.** One flat folder of master MKVs with all metadata embedded as Matroska tags; `library.db` is only a rebuildable cache. Move, copy or rename the MKVs freely – ClipStudio rebuilds the index from the files. Rename clips inline directly on the card, no dialog.
- **Real Medal import – including what other tools drop.** Brings over Medal clips with all audio tracks and custom clip names (read from Medal v4's own library database), remuxes or compresses them with hardware encoders, and a checkup keeps track of what is missing – duplicate-free.
- **Optional self-hosted cloud (PC + Unraid).** One merged library across your PC and your own ClipStudio Cloud server, with offline upload/rename queue, retention rules (keep all / days / GB / cloud-only with SHA-256-verified eviction and pinned clips), streaming playback/export from the cloud, and browser share links with PIN, expiry, revocation and watermark. LAN-first, unlimited clips, runs in Docker on your own hardware behind your reverse proxy.
- **Feels native and gets out of your way.** Single self-contained .NET 10 WinForms EXE, global hotkey that works inside games (no game hooks or injection), optional clip sound with PC Audio ducking so it never ends up in a clip, click-through “Clipped!” overlay, first-run setup assistant and one inline Settings page without popup mazes.
- **Fast where it matters.** Smooth virtualized library (cards rendered in the background and blitted natively, thumbnails cached in RAM + on disk), smooth 60 fps capture, asynchronous Medal import and FFmpeg-powered playback for HEVC/AV1/Opus without extra codecs.

## Repository layout

```
client\        Windows desktop app (WinForms, .NET 10)
  src\         ClipStudio.App, ClipStudio.Core, ClipStudio.Tests
  installer\   Inno Setup script (ClipStudio.iss)
  scripts\     icon generator (make-icon.ps1)
  dist\        publish output - not tracked in Git (self-contained EXE + installer)
server\        ClipStudio Cloud server (ASP.NET Core .NET 10, web UI, tests, Docker Compose/Unraid deploy)
shared\        platform-neutral library used by client and server (ClipStudio.Library)
docs\          architecture and cloud plans (cloud-sync.md, cloud-plan.md)
scripts\       repository tooling (private-data guard)
.githooks\     optional Git hooks (pre-commit private-data guard)
```

`ClipStudio.slnx` at the repository root builds the client, server and shared projects.

## Features

- **Capture modes** (default: *Off*):
  - **Clip Buffer** – continuously keeps the last X minutes in RAM (audio + video). Press the global hotkey (default **F9**) to save a clip; the buffer keeps running.
  - **Continuous Recording** – records the whole session and writes exactly one master MKV when you stop. F9 is disabled in this mode.
- **Audio tracks** – Microphone (selectable device), Discord (detected automatically, also when it starts later) and PC Audio (everything else). All clips contain 4 audio tracks: `Mix`, `Microphone`, `Discord`, `PC Audio`. Audio codecs: Opus (default), AAC, FLAC.
- **Video** – primary monitor by default, multiple monitors become **separate video tracks** in the same MKV (no composite). Encoder auto-detection: AMD AMF, NVIDIA NVENC, Intel QSV, software fallback (x264/x265/SVT-AV1). Codecs: H.264, HEVC, AV1. Runs of 30 or 60 fps.
- **Quality** – presets *Space-saving*, *Balanced* (default), *High quality*, *Custom* bitrate. A red/yellow/green traffic light rates the bitrate per pixel/frame and shows GB/min and the expected RAM buffer size.
- **RAM buffer** – in Clip Buffer mode both audio and video stay in RAM (bounded by the clip length / RAM budget); nothing is written to the SSD until you press F9. Continuous Recording writes to the data folder while recording.
- **Master MKV** – one `.mkv` per clip in the flat `clips\` folder: `YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv` (auto title = source monitors, e.g. `Main Monitor + Monitor 2`). All metadata lives as Matroska tags (`CLIPSTUDIO_ID`, `RECORDED_AT`, `CLIPSTUDIO_MODE`, `CLIPSTUDIO_MONITORS`, `MEDAL_SOURCE_ID`, …). No JSON sidecars, no folder-per-clip. Files can be moved or renamed freely.
- **Library** – `library.db` (SQLite) is only a cache rebuilt from the MKV tags. The Library page shows clips as cards in a responsive grid (thumbnail, duration, title, source, date, resolution, size):
  - **Hover a card** to play an inline preview of the clip (video and, when enabled, audio in a loop; previews stop while scrolling). The **music-note button** in each card footer toggles the global preview sound (default: off, remembered) – accent note = on, crossed-out note = off – and the same setting is available in **Settings**. Previews of multi-track clips (e.g. Medal imports) mix all tracks when sound is on.
  - **Click a card** to open the **in-app viewer**: playback with audio, seek bar and volume, plus an **audio mixer** (per-track on/off and 0-200 % gain, applied live to playback and to the export) and an **Export** panel. Card footer icons: **pencil** = rename inline right on the card (no dialog: type the name, Enter or clicking elsewhere saves immediately, Esc cancels), **music note** = preview-sound mute toggle, **folder** = show the clip in Explorer. In the viewer the pencil button next to the title renames (dialog), and the **Pin** button keeps a local clip on this PC (never evicted by cloud retention) or saves a cloud-only clip to this PC. **Esc** closes the viewer; **Del** moves the clip to the Windows Recycle Bin (or the cloud trash for cloud-only clips); the red **trash-can button** opens the delete menu (remove from this PC, delete from cloud, delete everywhere). Mixer: for multi-track Medal imports the "All Audio" mix track is not mixed on top of the individual tracks - only the real stems are mixed, so muting/gain changes are immediately audible.
  - **Search and filters**: full-text search (title, monitor, source, date, resolution, “untitled”, …) plus dropdown filters for source (ClipStudio / Medal Import / External), titles (**All / Untitled only / Named only**), monitor (incl. “Audio only”) and sorting (newest, oldest, title A–Z, largest, longest).
  - **Untitled clips**: clips whose title is only the automatic placeholder (source monitors, e.g. `Main Monitor`, `Main Monitor + Monitor 2`, or `Audio` for audio-only clips) are shown as **“Untitled · Main Monitor”** and can be found with the “Untitled only” filter or by searching `untitled`. Giving a clip a real name (Rename) makes it a named clip.
  - Renaming updates the MKV tag via remux and renames the file per the schema; `library.db` and thumbnails follow automatically. Card renames happen inline without any dialog.
  - **Virtualized grid & caching**: only the visible cards plus one row of buffer exist at a time; each card is rendered once in the background into a cached bitmap and blitted with native GDI while scrolling (smooth animated scrolling via mouse wheel, slim vertical scrollbar drag or keyboard; no horizontal scrollbar). Thumbnails are loaded and decoded asynchronously for visible cards, cached on disk (`cache\thumbs`) and in an in-memory LRU bitmap cache; reloads are signature-checked so opening/closing the viewer or switching tabs does not rebuild the grid or lose the scroll position.
- **Export** – only from the library (viewer → Export): remix audio tracks (enable/mute, 0–200 % gain) and export to Downloads or a chosen folder. The master stays untouched.
  - **Video + audio**: **MP4** (video copy + AAC, one video track) or **MKV** (video copy + Opus, optionally all video tracks).
  - **Audio only (soundboard)**: **WAV** (PCM 16-bit), **MP3**, **OGG** (Opus), **FLAC** (lossless) or **M4A** (AAC) – the mixed audio is cut to a chosen time range. Enter times in seconds or `m:ss` (e.g. `0:05`, `12.5`, `0:07.5`; default is the whole clip). Files are named `Title_shortID.ext` for easy soundboard use.
- **Playback** – preview and viewer playback are powered by FFmpeg (raw video frames + PCM audio mixed from the individual tracks), so the app's own HEVC/AV1/Opus clips play without extra codecs. Hover previews are muted; only the viewer plays audio.
- **Clip sound & overlay** – optional short confirmation sound on F9 (built-in pop or custom WAV/MP3/OGG/FLAC/M4A, volume adjustable; PC Audio capture is muted while the sound plays so it never ends up in the clip). Optional click-through “Clipped!” overlay (default off).
- **Medal import** – scans `Clips\` (raw clips) and/or `Edits\` (edited exports), ignoring `Top Clips`, `editor\` and `Imported`. **Custom Medal clip names are read from Medal's own library**: Medal v4+ stores them in `%APPDATA%\Medal\medal-*.db` (SQLite `contents.metadata`), older versions in `store\clips.json`; without a custom name the monitor/game folder or file name is used as fallback. Choose **Remux** (keep original, MP4 → MKV stream copy) or **Compress** (presets/custom bitrate with traffic light, 1080p and 30/60 fps preserved, optional downscale). **All audio tracks are kept**: Medal multi-track clips (Game, Microphone, Discord, …) arrive as separate audio tracks in the master MKV, keeping their original track names (or `Audio 1…N` / `Mix` when untitled). Stable `MEDAL_SOURCE_ID` prevents duplicates, originals are never deleted. An automatic **checkup** compares the Medal inventory with the library, lists missing clips and lets you re-import them. Cancelling or closing the app stops the current FFmpeg encode immediately; stale temp files are cleaned up on the next library sync. Import speed follows the quality preset: AMF `speed` / `balanced` / `quality`, NVENC `p2` / `p4` / `p6`, software x264/x265 `veryfast` / `fast` / `medium`, SVT-AV1 preset `10` / `8` / `6` – hardware encoding runs far faster than real time.
- **Separate folders** – the installer only installs the program. The **data folder** (clips, `library.db`, `cache\`, `logs\`, `config\`) is chosen in the first-run setup assistant and can be moved later. Uninstalling leaves the data folder untouched.
- **Settings (inline, no sub-windows)** – one scrollable page with clearly structured cards: **General** (hotkey capture field – click it, press a key or key combo, saved immediately, Esc cancels; global hover-preview sound toggle; autostart; FFmpeg status; encoder test), **Library & Storage** (disk usage, data folder path with *Use folder & rebuild index*, *Move all data here*, *Rebuild index from MKVs*, *Clear cache*, *Open data folder*; the index is rebuilt from the MKV tags and the clips stay untouched), **Clip Sound**, **Overlay**, **ClipStudio Cloud** (all cloud settings inline: URLs, token, sync toggles, retention policy, test connection, save, upload all, free up local space, clear playback cache, retry queue, queue/status) and **About & license** (logo, version, Ben_Ghosti/Instagram, license text).
- **Performance** - thumbnails are generated asynchronously only for visible cards, cached on disk in `cache\thumbs` and in an in-memory LRU bitmap cache; card bitmaps are rendered off the UI thread and blitted with native GDI, so scrolling stays smooth even on software-rendered desktops; reloads are skipped when nothing changed (same ids/titles/presence) so the grid does not flicker on tab switches or after closing the viewer; hover previews stop while scrolling; library filters and search run on the in-memory index; preview/playback decoding uses paced raw FFmpeg streams without extra copies.
- **ClipStudio Cloud mode (PC + self-hosted cloud)** - optional two-medium library. Configure it in **Settings → CLIPSTUDIO CLOUD** (inline): enable cloud mode, enter the public URL and optional LAN URL (LAN is preferred when reachable; fallback to the public URL), paste the device token from the web UI (stored encrypted with Windows DPAPI), test the connection, choose auto-upload and the local retention policy (*Keep everything*, *Keep last N days*, *Keep up to N GB*, *Cloud only – evict after verified upload*), upload all local clips, free up local space or clear the playback cache. Saved clips and Medal imports upload automatically through a persistent queue (5 s / 30 s / 2 min / 10 min retries; renames are queued offline as PATCH). The Library shows one merged grid with presence badges (**This PC**, **Cloud**, **Cloud only**, **Only on this PC**, **Removed from cloud**, **Uploading x %**), plus **Presence** and **Device** filters. The viewer's Pin button keeps a local clip on this PC (never evicted) or saves a cloud-only clip to this PC; the viewer streams and exports cloud-only clips via the authenticated server URL and offers *Remove from this PC…*, *Delete from cloud…* and *Delete everywhere…* plus cloud rename. Retention never evicts a clip that is not confirmed in the cloud with the same SHA-256 or that is pinned / has pending uploads or renames; offline the library falls back to the cached cloud index and queues keep retrying.
- **First-run setup assistant** - data folder, sources, video/quality with encoder test, hotkey, clip sound, overlay, autostart. Runs whenever no data folder is configured or setup was not completed (for example after deleting `config\settings.json`); the library is then rebuilt from the MKVs in `clips\`.

## Requirements

- Windows 10 version 2004 (build 19041) or newer, 64-bit.
- **FFmpeg** (with ffprobe) for video capture, master MKV finalization, export and Medal import. ClipStudio searches `C:\ffmpeg\bin`, `PATH` and WinGet. Audio-only capture and the Clip Buffer work without FFmpeg (the master MKV is written with FFmpeg, so FFmpeg is required in practice for saving clips).

## Quick start

1. Start `ClipStudio.exe` (installer or the published build in `client\dist\ClipStudio`).
2. On first start the **setup assistant** opens: choose the data folder, sources, video/quality (encoder is tested automatically), hotkey (default F9), clip sound, overlay and autostart.
3. On the **Capture** page select **Clip Buffer** or **Continuous Recording**, then click the start button.
4. In Clip Buffer mode press **F9** (or the “Save last …” button) to save the last minutes as a master MKV. The buffer keeps running.
5. **Library** lists all clips from the `clips\` folder; **Import** brings in Medal clips; **Settings** holds the hotkey, hover-preview sound, clip sound, overlay, autostart, library & storage tools, encoder test, ClipStudio Cloud and About & license.

The hotkey works globally, even while ClipStudio is not in the foreground (e.g. in a game).

## Data folder layout

```
<Data folder>\
  clips\        flat library of master MKVs (YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv)
  library.db    SQLite cache, rebuilt from the MKV tags if deleted
  config\       settings.json, encoders.json
  cache\        work files (removed after each session), the built-in clip sound and generated thumbnails (thumbs\)
  logs\         log files
```

The data folder is remembered per PC in `%LOCALAPPDATA%\ClipStudio\location.txt`. If the pointer is missing, the setup assistant runs again and you can pick the existing folder – the library is rebuilt from the MKVs in `clips\`.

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
| `MEDAL_SOURCE_ID`, `MEDAL_ORIGINAL_FILENAME`, `MEDAL_ORIGINAL_PATH`, `MEDAL_UUID`, … | Medal import metadata (only for imported clips) |

Audio tracks are titled `Mix`, `Microphone`, `Discord`, `PC Audio`; video tracks are titled with their monitor (`Main Monitor`, `Monitor 2`, …). External MKVs without `CLIPSTUDIO_ID` get a fallback ID (`ext-…`) and source `external`. Imported Medal clips keep their original audio tracks and names (e.g. `Game`, `Microphone`, `Discord`); the mixer, export and playback work with any number of audio tracks.

## Building

Prerequisites: .NET 10 SDK (x64); FFmpeg for the integration tests.

```powershell
cd ClipStudio
dotnet build ClipStudio.slnx -c Debug
dotnet run --project client\src\ClipStudio.Tests\ClipStudio.Tests.csproj -c Debug   # silent tests - never plays audio
dotnet publish client\src\ClipStudio.App\ClipStudio.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=none -o client\dist\ClipStudio
```

`dist\`, `bin\` and `obj\` are not tracked in Git (the self-contained EXE is about 138 MB, above GitHub's file size limit).

### Cloud server

The self-hosted ClipStudio Cloud server (upload/sync API, phone-friendly admin web UI, share links with PIN/expiry and
watermark, browser preview proxies via NVENC or CPU, Docker Compose for Unraid) lives in `server\`. Build and test it
with the same solution:

```powershell
dotnet build ClipStudio.slnx -c Debug
dotnet run --project server\ClipStudio.Cloud.Tests\ClipStudio.Cloud.Tests.csproj -c Debug   # silent integration tests
```

See [`server/README.md`](server/README.md) for the API/features and [`server/deploy/unraid-notes.md`](server/deploy/unraid-notes.md)
for Docker Compose, Unraid shares/permissions, the existing reverse proxy and NVIDIA/CPU setup. Real deployment values
(domain, admin password) live only in the git-ignored `server/deploy/.env`; `.env.example` holds placeholders.

### Private data & Git hygiene

Deployment-specific details (real domains, hosts, hardware, local paths) never belong in tracked files, commits or
release builds. They live in **untracked** files only:

- `docs/local/` and `*.private.*` – local notes (git-ignored)
- `.env` / `server/deploy/.env` - deployment configuration (git-ignored; `.env.example` holds placeholders only)
- `scripts/private_terms.local.txt` – list of private terms that must never be committed (git-ignored)

A guard script checks the working tree, the staged changes and the whole history against that term list plus common
secret patterns (private keys, GitHub/AWS/Slack tokens):

```powershell
git config core.hooksPath .githooks                     # enable the pre-commit hook once per clone (needs Python)
python scripts/check_private_data.py                    # scan tracked files
python scripts/check_private_data.py --staged           # what the pre-commit hook runs
python scripts/check_private_data.py --history          # scan every commit
```

### Silent tests

`client\src\ClipStudio.Tests` runs fully silent integration tests: settings/paths, quality advisor, naming, encoder detection, DXGI monitors, Medal scanner filters, a real passive Replay with video+audio (AMF/HEVC on this dev PC) including RAM buffer, master MKV tags and `library.db`, library rebuild/move/rename/retag, external MKV fallback, MP4/MKV export, continuous recording, “Untitled” detection and library filter/sort logic, thumbnail generation, FFmpeg preview-video and audio-mix command checks (decode only, never played), audio-only export in all formats with time ranges, storage statistics/cache clearing/data-folder moves incl. conflict merging and index rebuild, Medal import/checkup using local Medal sample clips (folder from `CLIPSTUDIO_TEST_MEDAL`, default `C:\Medal`; skipped if not present) and multi-track Medal import (synthetic MP4 with Game/Microphone/Discord tracks), plus cloud tests (DPAPI token protection, merged library presence/device filters, retention rules, clip source resolution and a full client integration run against the real server: upload with progress + SHA-256 verification, list, thumbnail, stream download, cloud-only export with bearer headers, PATCH retag, DELETE tombstone and the persistent upload queue). The tests never play audible tones (clip sound is disabled in tests; preview audio is not started).

## Installer

`client\installer\ClipStudio.iss` is an Inno Setup script that installs the published `client\dist\ClipStudio\*` files into the program folder (default `C:\Program Files\ClipStudio`), creates Start Menu/desktop shortcuts and optionally launches ClipStudio after installation. The data folder is chosen on first start (setup assistant), not by the installer. Uninstalling removes only the program files. Build the installer with `iscc client\installer\ClipStudio.iss` (output: `client\dist\installer\ClipStudio-Setup-<version>.exe`).

## Releases & CI (GitHub Actions)

Two workflows live in `.github\workflows`:

- **CI** (`ci.yml`, on push to `main`, pull requests and manual dispatch):
  - private-data guard (`scripts/check_private_data.py` incl. history scan),
  - server integration tests on Ubuntu + Docker image build from `server/deploy/Dockerfile`,
  - Windows client Release build.
  - The client integration tests in `client\src\ClipStudio.Tests` (real DXGI desktop replay, FFmpeg, optional Medal sample clips) need a real desktop session and FFmpeg, so they are run locally (see *Silent tests*), not on hosted CI runners.
- **Release** (`release.yml`, on tags `v*`):
  - verifies that the tag matches `<Version>` in `client\src\ClipStudio.App\ClipStudio.App.csproj` (and `AppVersion` in `client\installer\ClipStudio.iss`),
  - publishes the self-contained `win-x64` single-file EXE, builds the Inno Setup installer (`ClipStudio-Setup-<version>.exe`) and creates a GitHub Release with the installer attached.

Release checklist (local): run `dotnet run --project client\src\ClipStudio.Tests\ClipStudio.Tests.csproj -c Debug` and `dotnet run --project server\ClipStudio.Cloud.Tests\ClipStudio.Cloud.Tests.csproj -c Debug`, bump the version in the app `.csproj` and installer `.iss`, commit, then tag and push:

```powershell
git tag v2.3.1
git push origin v2.3.1
```

## Ideas / future

- **ClipStudio Cloud - two-medium library (PC + self-hosted cloud)** - implemented (milestones M0–M4, `server/` + `shared/` + the desktop cloud mode above): the server (`server/`, ASP.NET Core .NET 10 + SQLite + FFmpeg, Docker Compose/Unraid) provides device tokens, streamed uploads with SHA-256 verification, library API with cursor/tombstones, browser preview proxies (NVENC or CPU fallback), a responsive admin web UI (gallery, detail/player, devices, storage, settings) and view-only share links with expiry, optional PIN, **X** revoke and a moving watermark; the desktop app adds the merged local+cloud library, upload/rename queue, streaming playback/export from the cloud, per-device retention policies and pins. Concept and frozen decisions: [`docs/cloud-sync.md`](docs/cloud-sync.md); detailed plan and API spec: [`docs/cloud-plan.md`](docs/cloud-plan.md); deployment: [`server/README.md`](server/README.md) and [`server/deploy/unraid-notes.md`](server/deploy/unraid-notes.md).

## Branding & license

ClipStudio is made by **Ben_Ghosti** ([@ben_ghosti on Instagram](https://instagram.com/ben_ghosti)). The brand logo
appears in the app header, in the **Settings → About & license** section and as small attribution in the web UI / share pages
("ClipStudio · by Ben_Ghosti"); instance name, color and logo of the cloud server remain configurable per deployment.

**License:** see [`LICENSE`](LICENSE). Summary: everyone may **use, modify and sell** the software (compiled builds),
but **copying, publishing or redistributing the source code is not permitted**. The software is provided "as is",
without warranty. Copyright (c) 2026 BenGhosti. All rights reserved.

## Safety notes

- The Clip Buffer and Continuous Recording are fully passive capture: ClipStudio never plays audio itself, except the optional short clip sound, which is muted out of the PC Audio track.
- The overlay is a click-through, top-most window without any game hook or injection.
- The tests and any UI smoke test run with the clip sound disabled.
