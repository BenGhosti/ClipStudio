# ClipStudio

ClipStudio is a lightweight Medal-style recorder for Windows: continuous capture of **microphone**, **Discord** and **PC audio**, optional **video** per monitor (hardware or software encoders), a RAM-only **Clip Buffer** saved with a configurable global hotkey, and a clean **MKV library** with embedded metadata, remix/export, Medal import and a rebuildable index.

## Features

- **Capture modes** (default: *Off*):
  - **Clip Buffer** – continuously keeps the last X minutes in RAM (audio + video). Press the global hotkey (default **F9**) to save a clip; the buffer keeps running.
  - **Continuous Recording** – records the whole session and writes exactly one master MKV when you stop. F9 is disabled in this mode.
- **Audio tracks** – Microphone (selectable device), Discord (detected automatically, also when it starts later) and PC Audio (everything else). All clips contain 4 audio tracks: `Mix`, `Microphone`, `Discord`, `PC Audio`. Audio codecs: Opus (default), AAC, FLAC.
- **Video** – primary monitor by default, multiple monitors become **separate video tracks** in the same MKV (no composite). Encoder auto-detection: AMD AMF, NVIDIA NVENC, Intel QSV, software fallback (x264/x265/SVT-AV1). Codecs: H.264, HEVC, AV1. Runs of 30 or 60 fps.
- **Quality** – presets *Space-saving*, *Balanced* (default), *High quality*, *Custom* bitrate. A red/yellow/green traffic light rates the bitrate per pixel/frame and shows GB/min and the expected RAM buffer size.
- **RAM buffer** – in Clip Buffer mode both audio and video stay in RAM (bounded by the clip length / RAM budget); nothing is written to the SSD until you press F9. Continuous Recording writes to the data folder while recording.
- **Master MKV** – one `.mkv` per clip in the flat `clips\` folder: `YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv` (auto title = source monitors, e.g. `Main Monitor + Monitor 2`). All metadata lives as Matroska tags (`CLIPSTUDIO_ID`, `RECORDED_AT`, `CLIPSTUDIO_MODE`, `CLIPSTUDIO_MONITORS`, `MEDAL_SOURCE_ID`, …). No JSON sidecars, no folder-per-clip. Files can be moved or renamed freely.
- **Library** – `library.db` (SQLite) is only a cache rebuilt from the MKV tags. Search, rename (re-tags the MKV via remux and renames the file), open in Explorer, export.
- **Export** – only from the library: remix audio tracks (enable/mute, 0–200 % gain) and export as **MP4** (video copy + AAC, one video track) or **MKV** (video copy + Opus, optionally all video tracks). The master stays untouched.
- **Clip sound & overlay** – optional short confirmation sound on F9 (built-in pop or custom WAV/MP3/OGG/FLAC/M4A, volume adjustable; PC Audio capture is muted while the sound plays so it never ends up in the clip). Optional click-through “Clipped!” overlay (default off).
- **Medal import** – scans `Clips\` (raw clips) and/or `Edits\` (edited exports), ignoring `Top Clips`, `editor\` and `Imported`. Choose **Remux** (keep original, MP4 → MKV stream copy) or **Compress** (presets/custom bitrate with traffic light, 1080p and 30/60 fps preserved, optional downscale). Stable `MEDAL_SOURCE_ID` prevents duplicates, originals are never deleted. An automatic **checkup** compares the Medal inventory with the library, lists missing clips and lets you re-import them.
- **Separate folders** – the installer only installs the program. The **data folder** (clips, `library.db`, `cache\`, `logs\`, `config\`) is chosen in the first-run setup assistant and can be moved later. Uninstalling leaves the data folder untouched.
- **First-run setup assistant** – data folder, sources, video/quality with encoder test, hotkey, clip sound, overlay, autostart. Can be reopened any time from Settings.

## Requirements

- Windows 10 version 2004 (build 19041) or newer, 64-bit.
- **FFmpeg** (with ffprobe) for video capture, master MKV finalization, export and Medal import. ClipStudio searches `C:\ffmpeg\bin`, `PATH` and WinGet. Audio-only capture and the Clip Buffer work without FFmpeg (the master MKV is written with FFmpeg, so FFmpeg is required in practice for saving clips).

## Quick start

1. Start `ClipStudio.exe` (installer or the published build in `dist\ClipStudio`).
2. On first start the **setup assistant** opens: choose the data folder, sources, video/quality (encoder is tested automatically), hotkey (default F9), clip sound, overlay and autostart.
3. On the **Capture** page select **Clip Buffer** or **Continuous Recording**, then click the start button.
4. In Clip Buffer mode press **F9** (or the “Save last …” button) to save the last minutes as a master MKV. The buffer keeps running.
5. **Library** lists all clips from the `clips\` folder; **Import** brings in Medal clips; **Settings** holds hotkey, clip sound, overlay, autostart, encoder test and folder options.

The hotkey works globally, even while ClipStudio is not in the foreground (e.g. in a game).

## Data folder layout

```
<Data folder>\
  clips\        flat library of master MKVs (YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv)
  library.db    SQLite cache, rebuilt from the MKV tags if deleted
  config\       settings.json, encoders.json
  cache\        work files (removed after each session) and the built-in clip sound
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

Audio tracks are titled `Mix`, `Microphone`, `Discord`, `PC Audio`; video tracks are titled with their monitor (`Main Monitor`, `Monitor 2`, …). External MKVs without `CLIPSTUDIO_ID` get a fallback ID (`ext-…`) and source `external`.

## Building

Prerequisites: .NET 10 SDK (x64); FFmpeg for the integration tests.

```powershell
cd ClipStudio
dotnet build ClipStudio.slnx -c Debug
dotnet run --project src\ClipStudio.Tests\ClipStudio.Tests.csproj -c Debug   # silent tests – never plays audio
dotnet publish src\ClipStudio.App\ClipStudio.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=none -o dist\ClipStudio
```

`dist\`, `bin\` and `obj\` are not tracked in Git (the self-contained EXE is about 129 MB, above GitHub's file size limit).

### Silent tests

`src\ClipStudio.Tests` runs fully silent integration tests: settings/paths, quality advisor, naming, encoder detection, DXGI monitors, Medal scanner filters, a real passive Replay with video+audio (AMF/HEVC on this dev PC) including RAM buffer, master MKV tags and `library.db`, library rebuild/move/rename/retag, external MKV fallback, MP4/MKV export, continuous recording, and Medal import/checkup using the local `C:\Medal` samples (skipped if not present). The tests never play audible tones (clip sound is disabled in tests).

## Installer

`installer\ClipStudio.iss` is an Inno Setup script that installs the published `dist\ClipStudio\*` files into the program folder (default `C:\Program Files\ClipStudio`), creates Start Menu/desktop shortcuts and optionally launches ClipStudio after installation. The data folder is chosen on first start (setup assistant), not by the installer. Uninstalling removes only the program files.

## Safety notes

- The Clip Buffer and Continuous Recording are fully passive capture: ClipStudio never plays audio itself, except the optional short clip sound, which is muted out of the PC Audio track.
- The overlay is a click-through, top-most window without any game hook or injection.
- The tests and any UI smoke test run with the clip sound disabled.
