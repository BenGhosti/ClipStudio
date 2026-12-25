# ClipStudio v2 – Plan

A lightweight Medal replacement, not tied to a single PC. One master MKV per clip, library reconstructed
exclusively from MKV files, versioned with Git.

## 1. Capture modes (default: Off)

| Mode | Behavior |
|---|---|
| **Off** | No load, no buffer, no files. |
| **Clip Buffer (Replay)** | Runs continuously in a **RAM ring** holding the last X min Y sec (default 5:00). **F9** saves the excerpt as an MKV; the buffer keeps running. No continuous SSD writes. |
| **Continuous Recording** | **Exactly one MKV per session**, written directly into the library (crash-safely flushed; recoverable on next start if needed). No automatic rotation. |

Audio (microphone, Discord, PC audio) and video can be enabled individually.

## 2. Video & monitors

- **One monitor OR several monitors as separate video tracks** in the same MKV (no compositing).
  - 1 monitor = 1 video track; 2 monitors = 2 video tracks etc., all sharing the same timeline/audio synchronization.
  - Each video track has its own resolution/FPS; codec/quality are global; the number of simultaneous tracks is
    benchmarked on the main PC (AMF limit); the UI warns when there are too many/too large monitors.
- Detect/test hardware at runtime: **AMF** (AMD RDNA GPU: H.264/HEVC/AV1), NVENC, QSV, otherwise software.
  Selection **Auto / Hardware / Software** + codec.
- Master MKV contains: n video tracks (monitor 1..n) + 4 audio tracks (Mix, Microphone, Discord, PC Audio).
- **Auto title = only the source monitors:** main monitor first, then Monitor 2, 3, 4 … following Windows numbering
  (e.g. `Main Monitor`, `Main Monitor + Monitor 2`, `Monitor 2 + Monitor 3`). Never a game/app name.
- Benchmark on the main PC follows later; until then encoder auto-detection and conservative defaults apply.

## 3. Quality: presets + custom with traffic light

- Presets: **Space-saving / Balanced (default) / High quality** (codec, bitrate/quality, audio bitrate, GOP).
- **Custom:** video codec, bitrate (Mbps) or quality mode, FPS, encoder speed/GOP, audio codec/bitrate,
  optional downscale.
- **Traffic light (green/yellow/red)** rates whether the setting makes sense for resolution × FPS × codec:
  - Green = sensible range (good quality, acceptable size)
  - Yellow = borderline (very low bitrate → quality loss, or unnecessarily high → waste)
  - Red = pointless (e.g. 1080p60 at 1 Mbps or 1080p30 at 60 Mbps)
- Shows the **estimated GB/min** and the required **RAM for the buffer** right next to it.
- Thresholds are calibrated on the main PC (codec/AMF).

## 3b. Hotkey, clip sound, overlay

- **Hotkey freely assignable globally** (default F9), in the setup assistant and settings; conflict check when setting it.
- **Clip sound:** short confirmation sound when clipping (F9): on/off, volume, built-in sounds or a custom
  file (WAV/MP3/OGG) with a preview button. Default: on, quiet.
  - Important: the sound must not end up in the PC Audio track. PC capture is muted for the short sound duration
    (~0.2–0.3 s), **after** the clip end point has been fixed. The saved clip stays clean;
    future clips have a minimal PC gap at that spot, Discord/microphone keep running.
- **Overlay (toggleable):** optional, click-through “Clipped!” overlay (~1.5–2 s, top-right corner,
  monitor selectable), default **off**, can be enabled in the setup assistant. No game hook, no interaction with the game.

## 4. RAM buffer

- Only **fully encoded 1–2 second segments** live in RAM, never raw video.
- **F9 = stream copy**: segments + audio chunks are muxed into the master MKV without re-encoding.
- Rules of thumb: 5 min 1080p60 ≈ 0.3–0.8 GB, 1440p up to ~1.2 GB (codec/bitrate dependent).
- RAM limit configurable (default 2 GB), live display + warning. The buffer is lost on a crash;
  continuous recording lives on disk.

## 5. Only master MKV, flat library, no JSON

- One flat library folder, **one `.mkv` per clip** – no folder per video, no sidecar JSONs.
- **All metadata as Matroska tags inside the MKV:** ID, title, recording time (UTC + timezone), duration, game/app,
  sources, video/audio codecs, bitrates, monitor tracks, mode, and for imports the Medal original name.
- File name: `YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv`. Renaming/moving allowed; the app finds clips again via the
  embedded ID/tags.
- `library.db` is only a **rebuildable cache** built exclusively from the MKVs
  (startup / “refresh library”). Title change = update tags via remux + rename file.

## 6. Library, mixing, export

- Open clip, mix tracks (gain/mute/solo), **export to Downloads or a chosen folder**:
  - **MP4** (H.264/AAC, compatible): choose one video track (monitor), mixed audio.
  - **MKV**: desired video/audio tracks, video copied, only audio re-muxed.
- The master MKV stays untouched.

## 7. Installation, folders, setup assistant

- **Installer (Inno Setup):** installs only the program into the chosen installation folder, Start Menu/desktop
  shortcuts, uninstaller; never touches the data folder.
- **Data folder:** freely selectable (`clips\`, `library.db`, `cache\`, `logs\`, `config\`), fully movable;
  uninstalling deletes no data.
- **Setup assistant on first start** (can be reopened later from settings):
  1. Choose data folder (with free space display; read an existing library or create a new one)
  2. Sources: microphone, Discord, PC audio, monitors (single/several as video tracks)
  3. Encoder test: hardware (AMF/NVENC/QSV) vs. software, codec + preset (default: Balanced) with traffic light
  4. Buffer length X min Y sec + RAM need; default mode stays “Off”
  5. Hotkey freely selectable (default F9), clip sound (on/off, file, volume, preview), overlay on/off,
     autostart optional
  6. Optionally offer Medal import (`Clips\` and/or `Edits\`)
  - Configuration is stored in the data folder, not in the installation folder.

## 8. Medal import (main PC: `D:\Medal`, ~411 GB in `Clips`, 1080p 30/60 fps)

**Detected structure (as of 2026-12-25):**

- Clip folder: `D:\Medal` (registry `HKCU\Software\Medal\ClipFolders\<id>`).
  - `Clips\`: **about 2,000 MP4 / ~411 GB** (various games and screen recordings, …)
  - `Top Clips` 13, `Imported` 12, `Edits` 142, `editor\` (drafts/render) 177, `.Thumbnails` (JPGs)
- Metadata: `%APPDATA%\Medal\store\clips.json` (20.9 MB, object with ~2,010 UUID entries):
  `GameTitle`, `TimeCreated` (Unix), `duration`, `Size`, `clipType`, `FilePath`, `originalFilePath`,
  `clipID`/`Content.contentId`, `metadata.bitrate`, `Content.sourceWidth/Height`. SQLite DB as backup.
- Videos: H.264, mostly 1920×1080 ~60 fps, **7–21 Mbit/s (median 16.3)**, 5-min clips 560–740 MB; some
  1600×900/720p, VFR and long screen recordings (25 min / 5.3 GB). Remux to MKV possible, compression potential large.
- Paths in `clips.json` are partly outdated (`C:\Medal\...`): matching first by file name in the current
  clip folder, then by metadata; files without a metadata entry are imported using file name/folder/timestamp.

**Import (Clips + Edits, selectable separately):**

- Import sources:
  - `D:\Medal\Clips\` = raw clips (~2,000 files / ~411 GB)
  - `D:\Medal\Edits\` = finished edited exports (~140 files / ~9 GB)
  - Both can be toggled individually in the import assistant (default: both on).
  - Not imported: `Top Clips` (copies), `editor\` (unfinished drafts/render), `Imported` (foreign clips).
- Matching for `Edits`: first by metadata (`FilePath`/`clipID`), otherwise by file name/timestamp;
  files without a metadata entry are imported using file name/folder/timestamp.
- Options per import: **Remux** (keep original) or **compress** (presets + custom/traffic light, 1080p,
  30/60 fps, optional downscale). Batch queue, pause/resume, duplicate detection, size forecast.
- Tags per imported MKV: `MEDAL_SOURCE_ID` (= Medal UUID, otherwise path+size hash), original file name,
  original title (`GameTitle`), `TimeCreated` (UTC + local), duration, game/category, source path, source bitrate.
  New file in our own schema (`Time_Title_shortID.mkv`).
- **ClipStudio never deletes Medal originals** (deleting happens only in Medal itself).

**Automatic completion checkup:**

- Expected set = all clips from the selected sources (`Clips\` and/or `Edits\`), matched against `clips.json`
  metadata; files without a metadata entry via file name/timestamp. Every expected clip must exist in the library
  as a valid MKV with `MEDAL_SOURCE_ID`, matching duration and video stream.
- Report: “X of Y imported” + list of missing/faulty clips, buttons “Re-import missing” and
  “Check again”. Scanning again finds new Medal clips without creating duplicates.

## 9. Order

1. Main-PC benchmark: AMF (H.264/HEVC/AV1), multiple monitors/video tracks, RAM/bitrate, audio sync.
2. MKV tags + library sync + folder separation.
3. Video RAM ring + F9 saving (stream copy, multiple video tracks).
4. Continuous recording (one MKV per session).
5. Library with mixer/export.
6. Medal import (`Clips\` + `Edits\`) with presets/custom/traffic light + completion checkup.
7. Installer + setup assistant.
8. Long-run/crash tests, packaging.

## 10. Open points

- Benchmark on the main PC (AMF, several monitors, AV1) later – defines traffic-light thresholds and the maximum
  number of video tracks; until then auto-detection with software fallback.
- Everything else (import `Clips\` + `Edits\`, data folder freely selectable, hotkey freely assignable, custom
  clip sound, toggleable overlay, installer + setup assistant, Git) is settled.

## Git

- Private repo: https://github.com/BenGhosti/ClipStudio (branch `main`), plan: `plan.md`.
- Commit every change in small steps; larger features on their own branches. `dist/`, `bin/`, `obj/` stay out.
