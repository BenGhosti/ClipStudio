# ClipStudio Cloud – implementation plan (v1)

Companion to [`cloud-sync.md`](cloud-sync.md) (concept & two-medium model). This document is the **working plan**:
frozen decisions, detailed specs (data model, API, web UI, container, client work packages), milestones and test
checklists – precise enough to start implementation at any time.

Status: **M0–M4 implemented** – shared library (`shared/ClipStudio.Library`), server foundation + data/API/jobs
(`server/ClipStudio.Cloud`), web UI incl. mobile layout, shares, proxies, Docker Compose + Unraid notes
(`server/deploy`), and the desktop app's two-medium cloud mode (Cloud settings dialog, persistent upload/rename
queue with permanent-failure handling, merged library with presence/device filters, verified playback cache for
cloud-only clips, retention policies + "Free up local space…"). Pins were removed from the UI in v2.6. **Remaining:
M5** – test round on the target Docker host with the real stack (deployment pending on the owner's Unraid build).

---

## 0. Frozen decisions (from the owner)

| Topic | Decision |
|---|---|
| Core model | **Two-medium merged library**: local clips of this PC + cloud clips of all devices in one list; presence badges; "cloud-only" is just a per-device retention policy |
| Local retention | **Selectable per device** in settings; default `keep everything`; options: keep everything · keep last N days · keep up to N GB (LRU) · cloud-only (evict after verified upload). Pins always kept. |
| Web exposure | **Existing reverse proxy on the Docker host** (e.g. NPM/SWAG or similar) terminates TLS for the instance domain (placeholder `clips.example.org`) and proxies to the container on port 8080. No Caddy in the default stack (optional Caddy compose for standalone tests only). |
| LAN access | App prefers the **LAN URL** (`http://<host-lan-ip>:8080`) for API/streaming/upload and **falls back to the public domain** when the LAN URL is not reachable. (Assumption: also used for uploads; there is a `UseLanForUploads` toggle, default on – see §11.) |
| Web login | **Single admin account** (no self-registration). Schema prepared for more users later. Friends/family only get share links. |
| Share links | Per-clip list in the web UI, each row with an **X (revoke)** button; **expiry** setting (days/date/never); optional **PIN** protection; **view-only** (no download button/route); **screen recording deterrents** in the shared player (see §6 – browsers cannot truly block OS screen capture, best effort + watermark). |
| Transcoding | Optional **NVIDIA GPU** on the Docker host (NVENC/NVDEC, `h264_nvenc`); browser proxies use it when available, CPU fallback otherwise (older GPUs have no AV1 decode → CPU decode + NVENC or libx264). Heavy work (Medal import/compress, exports, soundboard) stays on the **clients**. |
| Storage layout | **Clips on the HDD array** (e.g. Unraid `/mnt/user/clipstudio/clips`), **appdata on a fast SSD/NVMe share** (e.g. `/mnt/user/appdata/clipstudio`): SQLite, thumbnails, proxies, tmp, logs, optional cache subfolders. Paths are configurable via env (`CLIPSTUDIO__DATA_CLIPS`, `CLIPSTUDIO__DATA_APP`). |
| Domain & branding | Configured per deployment (placeholder `clips.example.org`). Real domains/instance names live only in the untracked `.env` or local notes. The software stays **generic** (may become public on GitHub): domain, instance name, logo/colour are configuration, never hard-coded. |
| Start | Write this plan first; implementation follows milestone by milestone (§8). |
| Snapshots | NAS snapshots / recycle bin protect the cloud medium; appdata (users, tokens, shares, tombstones) goes into the appdata backup. |

---

## 1. Components & containers

| Component | Where | Notes |
|---|---|---|
| `clipstudio-cloud` | Docker host (compose; e.g. Unraid, NAS, home server) | ASP.NET Core **.NET 10**, port 8080 (HTTP, internal/LAN), web UI + REST API + background workers; FFmpeg inside (NVENC if available); SQLite |
| Reverse proxy (existing) | Docker host | `clips.example.org` → `http://<host-lan-ip>:8080`; Let's Encrypt by the existing proxy; request body limit off/large (8 GB); `proxy_request_buffering off`; `proxy_read_timeout 600s` |
| ClipStudio desktop app | each gaming PC | v3 cloud mode: upload queue, merged library, streaming/cache, retention, pins, cloud rename/delete |
| Shares | Unraid | `clipstudio` (array/HDD, no cache) → `/data/clips`; `appdata/clipstudio` (NVMe cache pool only) → `/data/app` |

```
/data/clips/                       (HDD array, share "clipstudio")
  <clipId>/<clipId>.mkv            immutable master MKV named by CLIPSTUDIO_ID
  .trash/<clipId>/<clipId>.mkv     deleted clips, purged after TRASH_DAYS (default 14)
/data/app/                         (NVMe only, appdata share)
  db/cloud.db (+ -wal, -shm)       SQLite
  thumbs/<clipId>_<ver>.jpg        thumbnails (generated once)
  proxies/<clipId>_v<idx>_<ver>.mp4  browser proxies (LRU, PROXY_CACHE_GB default 20)
  tmp/<guid>.part                  in-flight uploads / retag temps
  logs/
  branding/                        optional logo.svg / branding.json (instance name, accent colour)
```

**Docker requirements:** `runtime: nvidia` (or compose `deploy.resources.reservations.devices`), env
`NVIDIA_VISIBLE_DEVICES=all`, `NVIDIA_DRIVER_CAPABILITIES=video,utility,compute`; image `mcr.microsoft.com/dotnet/aspnet:10.0`
+ `ffmpeg` (Debian build uses the installed NVIDIA driver libraries for `h264_nvenc`/`cuda`). Runs as `user: "99:100"`
(Unraid nobody:users) – `/data/app` and `/data/clips` must be writable by that UID. NVENC availability is tested at
startup (tiny test encode, cached like `EncoderDetector`) → fallback chain (see §5.4).

---

## 2. Data model (SQLite, schema v1)

All timestamps UTC ISO-8601 strings. `PRAGMA journal_mode=WAL; foreign_keys=ON; busy_timeout=5000`.

```sql
meta(key TEXT PRIMARY KEY, value TEXT);                       -- schema_version, instance settings

users(id INTEGER PK, username TEXT UNIQUE NOT NULL, password_hash TEXT NOT NULL, role TEXT NOT NULL DEFAULT 'admin',
      created_at TEXT, last_login_at TEXT);
sessions(id TEXT PK, user_id INTEGER, token_hash TEXT UNIQUE NOT NULL, created_at TEXT, expires_at TEXT,
         last_seen_at TEXT, ip TEXT, user_agent TEXT);

devices(id TEXT PK,                                            -- GUID created by server
        name TEXT NOT NULL, platform TEXT, token_hash TEXT UNIQUE NOT NULL, token_prefix TEXT NOT NULL,
        created_at TEXT, created_by TEXT, last_seen_at TEXT, last_ip TEXT, revoked_at TEXT);

clips(id TEXT PK,                                              -- CLIPSTUDIO_ID (32 hex)
      title TEXT NOT NULL,                                     -- raw tag title (display "Untitled" via ClipTitles)
      recorded_utc TEXT, recorded_offset_min INTEGER, duration REAL, mode TEXT, source TEXT, monitors TEXT,
      video_tracks INTEGER, audio_tracks INTEGER, video_titles TEXT, audio_titles TEXT,
      video_codec TEXT, audio_codec TEXT, encoder TEXT, width INTEGER, height INTEGER, fps REAL, bitrate REAL,
      size_bytes INTEGER NOT NULL, sha256 TEXT NOT NULL,
      device_id TEXT, device_name TEXT,                        -- uploading device (name snapshot)
      original_file_name TEXT, medal_source_id TEXT,
      tags_json TEXT NOT NULL,                                 -- all tags for display/search
      uploaded_at TEXT NOT NULL, updated_at TEXT NOT NULL,     -- updated_at = sync cursor (rename, restore, re-upload)
      version INTEGER NOT NULL DEFAULT 1,
      pending_retag INTEGER NOT NULL DEFAULT 0,
      deleted_at TEXT, purged_at TEXT, trash_path TEXT);       -- tombstone + trash purge
CREATE INDEX ix_clips_updated ON clips(updated_at);
CREATE INDEX ix_clips_recorded ON clips(recorded_utc);
CREATE INDEX ix_clips_device ON clips(device_id);

thumbs(clip_id TEXT PRIMARY KEY, state TEXT, file_name TEXT, width INTEGER, height INTEGER, created_at TEXT, error TEXT);
proxies(clip_id TEXT, video_track INTEGER, audio_track INTEGER, state TEXT, file_name TEXT, codec TEXT, encoder TEXT,
        size_bytes INTEGER, created_at TEXT, last_access_at TEXT, error TEXT, PRIMARY KEY(clip_id, video_track, audio_track));
jobs(id INTEGER PK, kind TEXT, clip_id TEXT, payload TEXT, state TEXT DEFAULT 'queued', attempts INTEGER DEFAULT 0,
     created_at TEXT, started_at TEXT, finished_at TEXT, error TEXT);   -- restart-safe work queue
share_links(id TEXT PK, clip_id TEXT NOT NULL, token_hash TEXT UNIQUE NOT NULL, token_prefix TEXT NOT NULL,
            created_at TEXT, created_by TEXT, expires_at TEXT, pin_hash TEXT, revoked_at TEXT,
            view_count INTEGER DEFAULT 0, last_view_at TEXT);
share_views(id INTEGER PK, share_id TEXT, at TEXT, ip_hash TEXT, user_agent TEXT);
```

- **Identity:** `clips.id` is the `CLIPSTUDIO_ID` tag (validated as 32 hex chars; fallback: `X-Clip-Id` header if the
  tag is missing; otherwise 400).
- **Storage name** = clip ID; the display name is derived from tags (same `ClipNaming` schema as the app).
- **Sync cursor** for devices = max `updated_at` of returned rows; tombstones (`deleted_at`) included with
  `includeDeleted=true`.
- **Pins and retention policies are client-side** (per device) – not stored on the server. Optional later: devices
  report their pins/presence to the server for a "replicas" column in the web UI.
- **Rebuild:** `POST /api/v1/admin/reindex` scans `/data/clips/*/*.mkv` (without `.trash`), probes tags with ffprobe,
  upserts clip rows (keeps device assignment where ID known, otherwise "unknown"); users/tokens/shares stay untouched.

---

## 3. REST API v1 (specification)

Auth: device endpoints `Authorization: Bearer csd_<token>`; web endpoints cookie session `cs_session`; share endpoints
token in path. JSON camelCase, errors as `{ "error": "code", "message": "text" }` with proper HTTP status.
All device endpoints update `devices.last_seen_at`.

### 3.1 Auth & health

| Endpoint | Body / Notes |
|---|---|
| `GET /api/v1/health` (public) | `{ status:"ok", version, instanceName, clips, storage:{clipsFreeBytes, clipsBytes, appFreeBytes} }` |
| `POST /api/auth/login` (web) | `{username, password}` → sets `cs_session` cookie (30 d, HttpOnly, Secure, SameSite=Lax); rate-limited |
| `POST /api/auth/logout` | clears cookie |
| `GET /api/v1/me` (cookie) | `{username, role, instanceName}` |

### 3.2 Clips

| Endpoint | Auth | Description |
|---|---|---|
| `POST /api/v1/clips` | device | **Upload.** Raw body = MKV (Content-Type application/octet-stream); headers `X-Clip-Id` (optional, fallback), `X-File-Name` (optional, informational only), `X-Client-Sha256` (optional, verified). Server hashes while streaming to `/data/app/tmp/<guid>.part` (max `MAX_UPLOAD_MB`), runs ffprobe, validates video stream + ID, commits atomically to `/data/clips/<id>/<id>.mkv`, upserts DB (same sha → 200 idempotent, different sha for existing ID → new `version`), queues thumbnail job. `201`/`200` → `ClipDto` incl. `sha256`. |
| `GET /api/v1/clips?since=<cursor>&device=<id>` | device, cookie | List metadata changed after cursor (or all). Response `{ cursor, clips:[ClipDto], deleted:[{id, deletedAt}] }`. `ETag`/`If-None-Match` supported. Excludes purged clips. |
| `GET /api/v1/clips/{id}` | device, cookie | `ClipDto` (404 if never existed; 410 if tombstoned, unless `?includeDeleted=1` as admin) |
| `HEAD/GET /api/v1/clips/{id}/stream` | device, cookie | Original MKV with **Range** support (`Accept-Ranges: bytes`, `ETag = sha256`, `Content-Type video/x-matroska`); 404 if not present locally on the server. FFmpeg reads this URL directly. |
| `PATCH /api/v1/clips/{id}` | device, cookie | `{title}` → DB title updated immediately, `pending_retag=1`, retag job (ffmpeg `-c copy` remux in `<clipId>` dir on the same HDD, atomic replace, new `updated_at`). `200` → `ClipDto`. |
| `DELETE /api/v1/clips/{id}` | device, cookie | Tombstone: `deleted_at=now`, move clip dir to `/data/clips/.trash/<id>/`, revoke its share links, delete thumb/proxy; physical purge after `TRASH_DAYS`. `204`. |
| `POST /api/v1/clips/{id}/restore` | cookie | Clears tombstone if still in trash (moves back), `updated_at=now`. `200` → `ClipDto`. |
| `GET /api/v1/clips/{id}/thumb` | device, cookie | JPEG (480×270, black bars); lazily generated on first request if missing (fast) + queued. `Cache-Control: private, max-age=86400`. |
| `GET /api/v1/clips/{id}/proxy?vt=<idx>&at=<idx>` | cookie, share session | Browser MP4 proxy (H.264/AAC, faststart; default first/“Mix” audio track). `202 {state:"queued|running", progress}` while preparing, `200` with Range when ready. |

`ClipDto` fields: `id, title, displayTitle, recordedAtUtc, recordedOffsetMin, duration, mode, source, monitors,
videoTracks, audioTracks, videoTitles[], audioTitles[], videoCodec, audioCodec, encoder, width, height, fps, bitrate,
sizeBytes, sha256, deviceId, deviceName, originalFileName, medalSourceId, uploadedAt, updatedAt, deletedAt,
hasThumb, proxyState, pendingRetag`. (`displayTitle` uses `ClipTitles.DisplayTitle`: auto titles → "Untitled".)

### 3.3 Shares

| Endpoint | Auth | Description |
|---|---|---|
| `GET /api/v1/clips/{id}/shares` | cookie | List active/expired/revoked links: `{id, url, createdAt, expiresAt, hasPin, viewCount, lastViewAt, revokedAt}` (no token/PIN hashes) |
| `POST /api/v1/clips/{id}/shares` | cookie | `{expiresInDays?: int|null, pin?: string|null}` → `{id, url, expiresAt, hasPin}` (URL shown once: `<BASEURL>/s/<token>`; DB stores hash + prefix) |
| `DELETE /api/v1/clips/{id}/shares/{shareId}` | cookie | Revoke (UI: **X**). `204` |
| `GET /s/{token}` (public) | token | Share page. PIN-protected → PIN prompt first. Expired/revoked/deleted clip → friendly "Link no longer valid" page (410). |
| `POST /s/{token}/unlock` | token | `{pin}` → sets short-lived `cs_share` cookie (12 h), rate-limited (5 tries/min/IP, lockout). |
| `GET /s/{token}/proxy` | token (+ share cookie) | Same proxy as above; **no download route, no original stream for shares**. |
| `GET /s/{token}/thumb` | token | Thumbnail for the share page. |

### 3.4 Devices

| Endpoint | Auth | Description |
|---|---|---|
| `GET /api/v1/devices` | cookie | `[{id, name, platform, createdAt, lastSeenAt, lastIp, uploads, clipCount, revokedAt}]` |
| `POST /api/v1/devices` | cookie | `{name}` → `{device, token}` – token (`csd_` + 43 chars base64url) is **shown once**; DB stores SHA-256 + 6-char prefix |
| `PATCH /api/v1/devices/{id}` | cookie | `{name}` |
| `DELETE /api/v1/devices/{id}` | cookie | Revoke; existing clips stay (device name snapshot kept) |

### 3.5 Admin

| Endpoint | Auth | Description |
|---|---|---|
| `GET /api/v1/admin/storage` | cookie | counts/bytes: clips, trash, thumbs, proxies, tmp, db; free bytes for `/data/clips` and `/data/app` |
| `POST /api/v1/admin/reindex` | cookie | rebuild clip rows from MKV tags on disk |
| `POST /api/v1/admin/cache/clear` `{what:"proxies"|"thumbs"|"tmp"|"all"}` | cookie |
| `POST /api/v1/admin/trash/empty` | cookie | purge trash now |
| `POST /api/v1/admin/password` | cookie | `{currentPassword, newPassword}` |

---

## 4. Web UI (Razor Pages or minimal API + static HTML/JS, no Node build chain)

Design: dark theme similar to the desktop app, **generically branded** – instance name, accent colour, optional logo
from `CLIPSTUDIO__INSTANCE_NAME`, `CLIPSTUDIO__BRAND_COLOR`, `/data/app/branding/logo.svg`.

| Route | Content |
|---|---|
| `/login` | Logo/instance name, username, password, "remember me", error; no registration link. |
| `/` | **Gallery (all devices bundled):** sticky bar with search + filters (Device, Source, Titles: All/Untitled/Named, Monitor, Sort) + admin menu. Responsive card grid: thumbnail, duration badge, title (or "Untitled · Main Monitor"), device chip, date, size, source colour. Click → detail. |
| `/clip/{id}` | Big player (proxy; "Preparing preview …" with progress while the job runs), metadata table (all tags), actions: **Rename** (pencil), **Share** (panel), **Delete** (→ trash, with confirmation), **Download original**. |
| Share panel (in detail) | Form: expiry (1 day / 7 days / 30 days / custom days / never), PIN (optional, 4–8 chars), note "view only – sharing links cannot be downloaded". **List of links with X (revoke)** per row: URL (copy button), created, expiry, PIN badge, views, last view. |
| `/s/{token}` | Public share page (no admin navigation): title, device, date, player, watermark overlay (share prefix + timestamp, moving position, low opacity), PIN prompt if set. **View-only protections:** no download button and no download/stream route for shares; `<video>` with `controlslist="nodownload noplaybackrate"`, `disablepictureinpicture`, `disableRemotePlayback`; context menu / drag / text selection disabled; `Cache-Control: no-store`, `Referrer-Policy: no-referrer`. Honest limit: browsers cannot truly block OS screen recording – the watermark + no-download + no-PiP + gating are best effort. |
| `/devices` | Device list (name, created, last seen, uploads, revoke) + "Add device" (name → token shown once, copy button) + platform hint (Windows). |
| `/storage` | Clip store & appdata usage, trash size, proxy cache size; buttons: Rebuild index from MKVs, Clear proxy cache, Clear thumbnails, Empty trash. |
| `/settings` | Change admin password, logout all sessions, instance info (read-only from env). |

---

## 5. Server implementation details

### 5.1 Project layout

```
client/                          Windows desktop app (existing; see repository README)
    src/ClipStudio.App/, src/ClipStudio.Core/, src/ClipStudio.Tests/
    installer/, scripts/, dist/
shared/ClipStudio.Library/       NEW: net10.0 class library, platform-neutral
    MkvProbe.cs (ffprobe → LibraryClip), ClipNaming.cs, ClipTitles.cs, LibraryQuery.cs, TimeText.cs,
    MediaCommands.cs, ClipTagNames.cs, FfmpegRunner.cs (ex-process runner with timeout/cancel)
    → referenced by client/src/ClipStudio.Core (desktop) and server/ClipStudio.Cloud (server);
      existing tests cover it
server/ClipStudio.Cloud/         ASP.NET Core minimal API + web UI (wwwroot/) + BackgroundServices
    Auth/ (PasswordHasher, CookieSession, DeviceTokenAuth, ShareSession)
    Data/ (Db.cs, migrations via PRAGMA user_version, repositories)
    Endpoints/ (ClipsEndpoints, SharesEndpoints, DevicesEndpoints, AdminEndpoints, AuthEndpoints)
    Jobs/ (JobQueue + ThumbnailWorker, ProxyWorker, RetagWorker, DeleteWorker, CleanupWorker)
    Media/ (FfmpegLocator, NvencDetector, ProxyBuilder, ThumbnailBuilder, Retagger)
    Storage/ (ClipStore: /data/clips paths, trash, temp uploads, sha256)
    wwwroot/ (app.js, app.css, share.js, login)
server/ClipStudio.Cloud.Tests/   xunit + Microsoft.AspNetCore.Mvc.Testing (WebApplicationFactory, temp dirs)
server/deploy/docker-compose.yml, .env.example, Dockerfile, unraid-notes.md
```

### 5.2 Upload pipeline (`POST /api/v1/clips`)

1. Authenticate device (bearer, not revoked, rate-limited per device). Check `Content-Length` ≤ `MAX_UPLOAD_MB`.
2. Stream `Request.Body` to `/data/app/tmp/<guid>.part` while computing SHA-256 (IncrementalHash) and counting bytes.
3. ffprobe the temp file → tags/streams. Require video stream; require `CLIPSTUDIO_ID` tag (or `X-Clip-Id` if tag
   missing → write it into DB as fallback id; the canonical path uses the id).
4. If `X-Client-Sha256` present and differs → delete temp, `400 sha_mismatch`.
5. Upsert: existing non-deleted clip with same sha → delete temp, return `200` (idempotent). Existing with different
   sha → bump `version`, replace file. New → insert.
6. `Directory.CreateDirectory(/data/clips/<id>)`; move temp → `/data/clips/<id>/<id>.mkv` (cross-volume move = copy +
   delete, ~seconds per GB); set `uploaded_at/updated_at = now`, `device_id/device_name`, clear tombstone if restored by
   re-upload (`deleted_at=NULL`, version++).
7. Enqueue `thumbnail` job; respond `ClipDto`.

### 5.3 Jobs (SQLite `jobs` table + `Channel<int>` wake-up)

- **thumbnail**: `ffmpeg -ss min(1, dur*0.2) -i clip -map 0:v:0 -frames:v 1 -vf scale=480:-2 -q:v 4 thumbs/<id>_<ver>.jpg`; failures recorded in `thumbs.error` (placeholder icon in web UI); retries up to 3.
- **proxy** (NVENC → CPU fallback, cached in `/data/app/proxies/<clipId>_v<vt>_a<at>_<ver>.mp4`):
  1. H.264 video + AAC/MP3 audio → `-c copy` remux to faststart MP4 (sub-second).
  2. NVENC: `ffmpeg -hwaccel cuda -i <mkv> -map 0:v:<vt> -map 0:a:<at> -vf scale=-2:'min(1080,ih)' -c:v h264_nvenc -preset p4 -tune hq -rc vbr -cq 26 -b:v 0 -maxrate 12M -bufsize 24M -c:a aac -b:a 160k -movflags +faststart <out>`; on failure retry without `-hwaccel` (CPU decode + NVENC – covers AV1 sources on Pascal).
  3. Fallback CPU: `-c:v libx264 -preset veryfast -crf 23 -c:a aac`.
  Default audio track = title "Mix" if present, else first audio stream. Progress written to `proxies` (ffmpeg `-progress pipe:1`); `state=ready`.
- **retag**: ffmpeg remux (`-map 0 -c copy -map_metadata 0 -metadata title=… -metadata CLIPSTUDIO_TITLE=… -f matroska tmp` in the same HDD folder) → atomic replace → `pending_retag=0`, `updated_at=now`. On failure keep DB title, retry later (job attempts ≤ 3).
- **delete/trash**: move clip dir to `.trash/<id>/`, revoke shares, delete thumb/proxies. `CleanupWorker` purges `.trash` entries older than `TRASH_DAYS`, expired/revoked share rows older than 30 days, tmp files older than 24 h, and proxies not accessed for `PROXY_IDLE_DAYS` or beyond `PROXY_CACHE_GB` (LRU by `last_access_at`).
- Jobs are idempotent and resumed on startup (rows in `queued|running` are re-queued).

### 5.4 Configuration (environment)

| Env | Default | Meaning |
|---|---|---|
| `CLIPSTUDIO__BASEURL` | `http://localhost:8080` | public base URL for share links (e.g. `https://clips.example.org`) |
| `CLIPSTUDIO__INSTANCE_NAME` | `ClipStudio Cloud` | shown in web UI, login, share page |
| `CLIPSTUDIO__BRAND_COLOR` | `#2dd4bf` | accent colour |
| `CLIPSTUDIO__ADMIN_USER` / `CLIPSTUDIO__ADMIN_PASSWORD` | `admin` / – | used **only** on first start (no users yet) to create the admin |
| `CLIPSTUDIO__DATA_CLIPS` / `CLIPSTUDIO__DATA_APP` | `/data/clips` / `/data/app` | bind-mount targets |
| `CLIPSTUDIO__MAX_UPLOAD_MB` | `8192` | upload size cap |
| `CLIPSTUDIO__TRASH_DAYS` | `14` | trash retention before purge |
| `CLIPSTUDIO__PROXY_CACHE_GB` / `CLIPSTUDIO__PROXY_IDLE_DAYS` | `20` / `30` | LRU limits for proxies |
| `CLIPSTUDIO__TRANSCODE` | `auto` | `auto` (NVENC if test encode passes) · `nvenc` · `cpu` |
| `CLIPSTUDIO__PROXY_MAX_HEIGHT` | `1080` | downscale for browser proxies |
| `CLIPSTUDIO__FFMPEG` / `__FFPROBE` | `/usr/bin/ffmpeg` / `/usr/bin/ffprobe` | binary paths |
| `TZ` | `Europe/Berlin` | for log timestamps |

### 5.5 Compose sketch (Docker Compose, e.g. Unraid Compose Manager)

```yaml
services:
  clipstudio-cloud:
    build: .                      # or ghcr.io/<owner>/clipstudio-cloud:<tag>
    image: clipstudio-cloud:0.1
    container_name: clipstudio-cloud
    user: "99:100"
    runtime: nvidia
    environment:
      - NVIDIA_VISIBLE_DEVICES=all
      - NVIDIA_DRIVER_CAPABILITIES=video,utility,compute
      - CLIPSTUDIO__BASEURL=https://clips.example.org
      - CLIPSTUDIO__INSTANCE_NAME=${CLIPSTUDIO_INSTANCE_NAME:-ClipStudio Cloud}
      - CLIPSTUDIO__ADMIN_USER=${CLIPSTUDIO_ADMIN_USER:-admin}
      - CLIPSTUDIO__ADMIN_PASSWORD=${CLIPSTUDIO_ADMIN_PASSWORD}
      - CLIPSTUDIO__TRANSCODE=auto
      - TZ=Europe/Berlin
    volumes:
      - /mnt/user/clipstudio/clips:/data/clips     # HDD array
      - /mnt/user/appdata/clipstudio:/data/app     # NVMe only
    ports:
      - "8080:8080"                                # LAN URL + existing reverse proxy
    restart: unless-stopped
```

`.env.example`: `CLIPSTUDIO_ADMIN_PASSWORD=change-me-long`, `CLIPSTUDIO_INSTANCE_NAME=ClipStudio Cloud`.
Reverse proxy notes: `client_max_body_size 0; proxy_request_buffering off; proxy_read_timeout 600s;` proxy host →
`http://<unraid-ip>:8080`, HTTPS via the existing certificate automation.

### 5.6 Branding / generic product

- No hard-coded domain, no hard-coded owner name in code. Real domains appear only in the untracked `.env` (see `.env.example` for placeholders).
- Instance name, accent colour, logo (`/data/app/branding/logo.svg`) configurable per deployment; default name
  "ClipStudio Cloud". The desktop app keeps its name/icon (later: optional white-label via build config).
- Repository split stays open: cloud lives under `server/` in this repo now; can be moved to its own
  repo later (it only depends on `shared/ClipStudio.Library`).

---

## 6. Web security checklist

- Cookies: `cs_session` (admin) / `cs_share` (share unlock) – HttpOnly, Secure (behind proxy), SameSite=Lax, random
  256-bit, hashed in DB; session expiry 30 d (admin) / 12 h (share); "logout all" deletes all sessions.
- Passwords: ASP.NET `PasswordHasher` (PBKDF2-SHA256); admin bootstrap password from env only on first start (then env
  is ignored); min length 12 validated at bootstrap.
- Login rate limit (10/min/IP, exponential backoff); PIN attempts (5/min/IP → 5 min lockout); generic error messages.
- CSRF: anti-forgery token for cookie-authenticated mutations (header `X-CSRF` from `/api/auth/login`/`/me` response +
  double-submit cookie); device endpoints use bearer tokens (no CSRF).
- Tokens stored hashed only (SHA-256), prefix for identification; logs redact `Authorization`, cookies, tokens.
- Uploads: body size cap, streamed to temp, filename never used as path, ID validated `^[0-9a-fA-F]{32}$`.
- Response headers: `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` (share), `frame-ancestors 'none'`
  / `X-Frame-Options: DENY` for admin UI, `Cache-Control: no-store` for auth/share pages.
- Share page protections as in §4 (view-only, PIN, expiry, revoke, watermark; honest note about OS screen capture).

---

## 7. Desktop app changes (ClipStudio v3) – work packages

### 7.1 Settings (`AppSettings.Cloud`, `config/settings.json`)

```
Cloud: { Enabled, PublicUrl, LanUrl, UseLanPreferentially=true, UseLanForUploads=true,
         DeviceToken (DPAPI-protected on Windows, per-user scope; fallback plain), DeviceName (=machine name),
         UploadAuto=true, UploadOnlyOnLan=false,
         RetentionMode="keepAll" | "Days" | "MaxGb" | "CloudOnly", RetentionDays=30, RetentionMaxGb=50,
         CacheMaxGb=10 }
PinnedClipIds: [ ... ]        (or config/pins.json)
```
Settings page → new card **CLOUD** (enable, URLs, token field password-style, "Test connection" → `/api/v1/health`
with device token via `/api/v1/clips?since=…` probe, device info, upload toggle, retention dropdown + values,
cache size, "Free up local space…", "Upload all local clips"). Setup assistant: optional cloud step (later).

### 7.2 New components (`client/src/ClipStudio.App/Cloud/`)

| Class | Responsibility |
|---|---|
| `CloudClient` | HttpClient; base URL resolution: if `LanUrl` set and `UseLanPreferentially` → quick probe (`/api/v1/health`, 1.5 s timeout, result cached 5 min) → choose LAN else `PublicUrl`; explicit `ForcePublic` for uploads if `UseLanForUploads=false`. Methods: `HealthAsync`, `UploadAsync(path, id, progress, ct)`, `ListAsync(since)`, `StreamUrl(id)`, `Headers`, `DownloadThumbAsync(id, etag)`, `PatchTitleAsync(id, title)`, `DeleteAsync(id)`, `Devices/ Shares` later. |
| `CloudUploadQueue` | Persistent queue (`config/uploads.json`: path, clipId, state, attempts, lastError). Enqueued from `MainForm.HandleClipFinalizedAsync` and after Medal import `Imported`. Worker (background Task, 1 upload at a time): hash file → `POST` with progress → compare server `sha256` → mark uploaded → store `sha256` in local `library.db` (new column `sha256`) → apply retention policy. Retry with backoff (5 s, 30 s, 2 min, 10 min …), pause/resume, events `Changed` for footer/UI. Survives restart; files missing → drop entry. |
| `RetentionService` | After verified upload, on startup + every 15 min + on demand: enforce device policy – evict local clips where `sha256` matches cloud, not pinned, no pending PATCH/queue entry, `IsLocal` only; `FreeUpLocalSpaceAsync()` / `ComputeReclaimable()`; updates local library (delete file + DB row); emits toast "X clips moved out – Y GB freed". |
| `CloudLibrarySource` | Fetches `/api/v1/clips` (cursor/ETag, cached to `cache/cloud/clips-index.json` for offline), maps `ClipDto` → `LibraryClip` (+ cloud fields), caches thumbnails to `cache/thumbs/cloud_<id>_<updated>.jpg`. |
| `ClipSourceResolver` | For a clip: local file? → path; cache file? → path (touch LRU); else authenticated stream URL (+ ffmpeg `-headers`); `EnsureCachedAsync(clip)` downloads stream → `cache/cloud/<id>.mkv` (temp + rename) with LRU cap. |
| `CloudMediaInput` | Helper adding `-headers "Authorization: Bearer …\r\n" -user_agent "ClipStudio/3.0"` (+ `-reconnect*` for streaming) to FFmpeg args in `MediaCommands`, `FfmpegMediaPlayer`, `ExportService`, `ClipFinalizer.RunFfmpegAsync`, `ThumbnailService` when the input is a URL. |

### 7.3 Model changes

- `LibraryClip`: `IsLocal`, `IsCloud`, `PendingUpload`, `CloudTombstone`, `CloudUpdatedAt`, `DeviceName`, `CloudSha256`
  (JsonIgnore/local only as needed). Local `library.db` migration: add columns `sha256 TEXT`, `pinned INTEGER DEFAULT 0`
  (auto `ALTER TABLE` on open, schema version 2).
- `LibraryQuery`: add `Presence` (`all | local | cloudOnly | notInCloud | both`), `Device` filters, `Search` haystack
  unchanged. Unit tests.

### 7.4 UI changes

- **LibraryPage**: build merged list `MergeClientside(localClips, cloudClips)` keyed by ID; badges on cards: teal dot
  `This PC`, purple dot `Cloud`, spinner `Uploading x %`; states `Only on this PC`, `Cloud only`, `Removed from cloud`.
  Header summary + footer upload status ("⬆ 2 uploading · 1 waiting · retry in 20 s", click → uploads popover with
  retry/cancel). Presence + Device dropdowns next to existing filters (Source/Titles/Monitor/Sort). Cloud offline
  banner ("Cloud not reachable – showing cached + local clips"). Card buttons: music note (preview sound), **pencil**
  (rename), folder, **pin** (keep on this PC – visible when policy != keepAll or when pinned).
- **ClipViewerForm**: source = `ClipSourceResolver` (local → cache → URL) for `FfmpegMediaPlayer`; export uses the same
  source; header badges; pin toggle; delete menu ("Remove from this PC…", "Delete from cloud…", "Delete everywhere…"
  with confirmations); rename → retag local (if local) + `PATCH` (online) or queue; optional "Copy link" share later.
- **Storage manager**: cloud section (server status, cached clips size, "Clear playback cache", "Upload all local
  clips", pending uploads list).
- **MainForm**: after `ClipFinalized` → `CloudUploadQueue.Enqueue(result.MkvPath, result.Id)`; after library reload →
  merged refresh; footer sync indicator.

### 7.5 Behaviour rules (must match the concept doc §0b)

1. Never evict/delete a local file before the server confirmed the same SHA-256; never evict pinned clips or clips with
   pending upload/PATCH.
2. Cloud tombstone: merged view shows `Removed from cloud` for local replicas; uploader does not re-upload unless the
   user chooses "Upload again" (which clears the local tombstone and creates version+1 on the server).
3. Rename: newest wins; offline → local retag + queued `PATCH`; when the PATCH succeeds the cloud `updatedAt` moves
   forward and other devices get the new title on their next list refresh.
4. Delete everywhere = `DELETE /api/v1/clips/{id}` + local file/DB removal. Remove from this PC = local eviction only.
5. Offline: everything local works; cloud list from cache; queues persist.

### 7.6 Test plan (client)

- Unit tests (silent): `CloudClient` URL resolution (fake handler; LAN probe fail → fallback), queue retry/backoff with
  a fake uploader, SHA mismatch → not marked uploaded, retention decisions (pinned / unsynced / verified cases),
  merge logic (local only, cloud only, both, tombstone, pending), `LibraryQuery` presence/device filters.
- Integration test against the real server container (manual/optional CI): upload → list → stream → PATCH → DELETE →
  tombstone list → retention evict → second "device" sees the clip.

---

## 8. Milestones (ordered work packages)

| # | Package | Contents | Done when |
|---|---|---|---|
| M0 | **Shared library extraction** | `shared/ClipStudio.Library` (net10.0): MkvProbe, ClipNaming, ClipTitles, LibraryQuery, TimeText, MediaCommands, FfmpegRunner, tag constants; Core/App/Tests switch to it | existing 17 silent tests green, no Windows deps in Library |
| M1 | **Server foundation** | `server/ClipStudio.Cloud` project, config/env, SQLite schema + migration, admin bootstrap, login/sessions, device tokens, health, Dockerfile, compose, `.env.example`, proxy notes | container starts on Unraid, login works, device token creatable, health OK |
| M2 | **Upload / list / stream / tombstones** | POST clips pipeline (hash, probe, validate, commit, idempotent), GET list with cursor + tombstones, stream with Range, PATCH retag, DELETE → trash, restore, thumbnail worker, reindex | curl upload from PC visible in list; ffprobe/ffmpeg can stream from URL; xunit tests green |
| M3 | **Web UI + shares + proxies** | login page, gallery, detail + player, share panel (expiry, PIN, revoke-X) + public share page with protections/watermark, devices page, storage page, proxy worker (NVENC → CPU, cache), admin actions | browser shows gallery, plays clips via proxy, share link works with PIN/expiry/revoke |
| M4 | **App two-medium mode** | settings + token (+DPAPI), `CloudClient`, upload queue, merged library (badges, Presence/Device filters, footer), source resolver (cache/stream), export from either medium, rename/delete two-medium, retention worker + pins + "Free up local space…", offline fallback, "Upload all local clips" | F9 on PC → clip in cloud & web; second PC sees it; eviction only after verification; server off → app still works locally |
| M5 | **Packaging & docs** | compose + host notes, README section, test round on the target Docker host (GPU and CPU paths), acceptance checklist (§10), screenshots | owner can run the stack and the app end-to-end |

Optional later (phase 3): TOTP 2FA, share analytics, PWA/mobile polish, in-app share dialog, chunked/resumable uploads,
device presence reporting to the web UI, per-clip encryption, server-side soundboard export.

---

## 9. Acceptance checklist (end-to-end)

- [ ] Unraid: `clipstudio` share on array, `appdata/clipstudio` NVMe-only; container starts with NVIDIA runtime; startup log shows `NVENC available`.
- [ ] Web: login as admin (rate limit works), create device "Main PC" → token shown once; paste into app → "Test connection" OK (LAN URL preferred, public fallback).
- [ ] App (Main PC): F9 → clip saved locally → uploaded automatically → footer shows progress → local file kept per policy ("keep everything" default).
- [ ] Web gallery shows the clip with thumbnail, title/Untitled, device chip; filters work; detail page plays via proxy (NVENC path, verify `h264_nvenc` in logs; CPU fallback works with `CLIPSTUDIO__TRANSCODE=cpu`).
- [ ] Share link: expiry, PIN prompt, revoke-X revokes immediately, no download route/button, watermark visible.
- [ ] Second PC: add device, app shows cloud clip as "Cloud only"; playback streams (LAN URL); export (MP4 + audio-only) works from the cloud; "Keep on this PC" pins/caches it.
- [ ] Retention: set laptop policy "Cloud only" → new clip evicted after verify; "Free up local space…" evicts only verified, non-pinned clips.
- [ ] Rename in app → tag in cloud copy updated (server retag), other PC shows new title after refresh; rename offline → queued PATCH applied later.
- [ ] Delete from cloud in web → app shows "Removed from cloud" (local copy stays); "Upload again" restores; "Delete everywhere" removes both; trash purge after `TRASH_DAYS`.
- [ ] Server down: app lists local + cached cloud clips, queues keep retrying; server up → queue drains.
- [ ] Host shares/snapshots: clip files on the HDD share; appdata on the SSD/NVMe share; snapshot restore of a deleted clip works from the share.
- [ ] Performance: LAN upload of a 500 MB clip ≈ ≤ 10 s on 1 GbE; gallery (1,000 clips) opens < 1 s; proxy for a 5-min 1080p60 clip ready in ≤ 60 s with GPU (NVENC); CPU-only hosts use the slower libx264 fallback.

---

## 10. Non-goals for v1

- Multi-user roles/registration, public sign-up, OAuth.
- True DRM / verified screen-capture blocking (not possible for self-hosted MP4; best-effort + watermark only).
- Server-side Medal import, server-side video compression, cloud rendering.
- Mobile apps (the web gallery is responsive; PWA later).
- Two-way "presence reporting" from devices to the web UI (which PC holds which clip) – optional later.

---

## 11. Assumptions / open points (low risk, confirm when relevant)

1. **LAN URL scope:** preferred for API + streaming **and** uploads, with public-domain fallback; if uploads should
   always use the domain, set `UseLanForUploads=false` (toggle exists).
2. **Reverse proxy:** assumed an NPM/SWAG-like proxy on the Docker host handling TLS for the instance domain (placeholder
   `clips.example.org`) → `:8080`; exact proxy product to be confirmed when deploying (settings are listed in §5.5).
   proxy product to be confirmed when deploying (settings are listed in §5.5).
3. **NVIDIA GPU (optional):** compose `runtime: nvidia`; recent GPUs offer NVENC H.264 + NVDEC H.264/HEVC, while
   older/Pascal-class GPUs have **no AV1 decode** → AV1 clips are CPU-decoded and NVENC-encoded (fallback chain handles it).
4. **Share recording deterrents** are best effort (no download, no PiP, watermark, gating); OS-level screen capture
   cannot be blocked by a web page.
5. Share-link creation in the desktop app: web UI first; optional in-app "Share" button later.
6. Trash retention 14 days and proxy cache 20 GB are defaults (env-configurable).
