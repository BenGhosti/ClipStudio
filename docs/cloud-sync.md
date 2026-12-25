# ClipStudio Cloud – architecture plan for a cloud-only library on Unraid

Status: **planning / proposal** (nothing implemented yet). Supersedes the earlier "sync companion" sketch.

## 0. Starting point and goal

**Today (ClipStudio v2, local-first):** every PC records clips as master MKVs in its local data folder
(`clips\`), `library.db` is rebuilt from the MKV tags, playback/export/Medal import run locally. The desktop app is
Windows/.NET 10 + FFmpeg.

**Hardware:** an **Unraid server** (HDD array, Docker host, own domain / reverse proxy possible), plus several Windows
gaming PCs that record.

**Target (v3, cloud-only):**

1. Every PC clips (Clip Buffer / Continuous Recording / Medal import as today) → the master MKV is uploaded to the
   Unraid server. **Long-term storage is cloud-only**; PCs do not keep a permanent library, only a small upload /
   playback cache.
2. PCs retrieve clips **primarily from the LAN** (fast, no WAN detour) – metadata, thumbnails, streaming, export.
3. A **web interface with login** shows **all clips from all devices bundled** (gallery, filters, search, player,
   download, admin).
4. **Sharing via link** (like Medal's "Create Link"), domain + HTTPS.
5. Own credentials/accounts: web login for people, device tokens for PCs.

**Why this changes the design:** in "cloud-only" the local `clips\` folder is no longer the library – it is a
*staging area*. The library list, thumbnails and playback must come from the server. So the app needs a **cloud
library mode**; a pure sidecar that only copies files is not enough.

---

## 1. Architecture overview

```text
 PC 1 (gaming)                                   UNRAID SERVER (Docker host)                        devices / internet
 +--------------------------------+   upload     +------------------------------------------+    +-----------------------+
 | ClipStudio (cloud mode)        |  HTTPS/LAN   |  caddy (TLS, clips.domain.tld)            |    | Browser (web UI)      |
 |  F9 -> staging clips\*.mkv     | -----------> |        |                                  |    |  login, gallery,      |
 |  upload queue (background)     |              |        v                                  |    |  filters, player,     |
 |  after verify: keep 0..N days  |              |  clipstudio-cloud (ASP.NET Core, .NET 10) |<---|  devices, users       |
 |  local cache (LRU, max GB)     | <----------- |   /api/v1/clips        (list, upload)    |    |                       |
 |  library = cloud list          |  LAN stream  |   /api/v1/clips/{id}/stream (HTTP Range)  |    +-----------------------+
 |  viewer/export via URL or cache|              |   /api/v1/clips/{id}/thumb  /proxy        |    +-----------------------+
 +--------------------------------+              |   /s/{share-token}     (public links)     |<---| Share link (public)   |
 PC 2, PC 3 ... (same setup)                     |        |                                  |    +-----------------------+
                                                 |  SQLite (appdata): clips, devices, users, |
                                                 |  sessions, shares, sync cursors           |
                                                 |  thumbnail/proxy cache + background jobs  |
                                                 +---------------------+--------------------+
                                                                       | bind mounts
                                      /mnt/user/clipstudio/clips  (HDD array, cache: yes)   <- MKV files (truth)
                                      /mnt/user/appdata/clipstudio (cache pool)             <- DB, thumbs, proxies, tmp
```

**Components**

| Component | Where | Job |
|---|---|---|
| **ClipStudio app, cloud mode** | each PC | record/import as today; upload finished MKVs in the background; show the server library; stream/cache playback; export from server; rename/delete via API |
| **clipstudio-cloud** | Unraid Docker container | REST API + web UI + background workers (thumbnails, MP4 proxies, retag, delete, cleanup); SQLite; storage on the Unraid shares |
| **caddy** (or existing NPM/SWAG/Cloudflare Tunnel) | Unraid Docker container | HTTPS for `clips.domain.tld`, Let's Encrypt, reverse proxy to clipstudio-cloud |
| **Unraid shares** | HDD array / cache pool | `/mnt/user/clipstudio/clips` = clip storage; `/mnt/user/appdata/clipstudio` = DB + caches |

No MinIO/S3 layer is needed: the Unraid HDD array *is* the storage, mounted as a plain directory. (The storage access
is wrapped in `IClipStore`, so an S3 backend could be added later.)

---

## 2. Unraid layout

| Unraid share | Container path | Setting | Contents |
|---|---|---|---|
| `clipstudio` | `/data/clips` | Array (HDD), **Use cache pool: Yes** | `/data/clips/<clipId>/<clipId>.mkv` – one immutable MKV per clip, file name = clip ID (display name comes from tags/DB). New uploads land on the SSD cache → fast LAN streaming; the Unraid **Mover** shifts old clips to the HDD array automatically. |
| `appdata/clipstudio` | `/data/app` | Cache pool (SSD) | `library.db` (SQLite on local disk – WAL is fine here), `thumbs/`, `proxies/`, `tmp/` (in-flight uploads), `logs/`, `backups/` |

- **Clip storage:** a clip is written while uploading to `/data/app/tmp/<uploadId>.part`, verified (SHA-256, ffprobe),
  then moved atomically into `/data/clips/<clipId>/<clipId>.mkv`. No partial files ever appear in the clip store.
- **Size planning:** 1080p60 HEVC ≈ 0.06 GB/min → ~3.6 GB/h of gameplay; 410 GB Medal import is the upper bound.
  Proxy cache cap (default 20 GB) and a tmp cap (default 10 GB) protect the cache pool.
- **Backups:** the MKVs are protected by Unraid parity (not a backup). Appdata (users, device tokens, share links,
  DB) should be included in Unraid's appdata backup. A "Rebuild index from MKVs" admin action can re-create all clip
  metadata from the MKV tags (users/links/tokens live only in the DB).
- **Docker Compose** (Unraid "Compose Manager" plugin or `docker compose` via the User Scripts plugin; paths/PUID/PGID
  as usual on Unraid):

```yaml
services:
  clipstudio-cloud:
    image: ghcr.io/your-org/clipstudio-cloud:0.1   # to be built; or build: .
    container_name: clipstudio-cloud
    user: "99:100"                                   # Unraid nobody:users
    environment:
      - CLIPSTUDIO__BASEURL=https://clips.example.org
      - CLIPSTUDIO__ADMIN_USER=admin
      - CLIPSTUDIO__ADMIN_PASSWORD=${CLIPSTUDIO_ADMIN_PASSWORD}   # used only on first start (creates admin)
      - CLIPSTUDIO__MAX_UPLOAD_MB=4096
      - CLIPSTUDIO__PROXY_CACHE_GB=20
      - CLIPSTUDIO__PROXY_PRESET=veryfast
    volumes:
      - /mnt/user/clipstudio/clips:/data/clips
      - /mnt/user/appdata/clipstudio:/data/app
    ports:
      - "8080:8080"        # LAN direct (optional); public access via caddy below
    restart: unless-stopped

  caddy:
    image: caddy:2
    container_name: clipstudio-caddy
    ports: ["80:80", "443:443"]
    volumes:
      - /mnt/user/appdata/clipstudio/caddy/Caddyfile:/etc/caddy/Caddyfile:ro
      - /mnt/user/appdata/clipstudio/caddy/data:/data
      - /mnt/user/appdata/clipstudio/caddy/config:/config
    depends_on: [clipstudio-cloud]
    restart: unless-stopped
# Caddyfile:
#   clips.example.org {
#       encode zstd gzip
#       reverse_proxy clipstudio-cloud:8080
#   }
```

- **Network access options:**
  - *Port forwarding + DNS A record* `clips.example.org` → home IP (works if not behind CGNAT; Caddy does Let's Encrypt).
  - *CGNAT / no ports open:* **Cloudflare Tunnel** (free) or **Tailscale Funnel** in front of the container – no port
    forwarding needed, still HTTPS on the own domain.
  - *LAN:* clients can use `https://clips.example.org` via router hairpin NAT / split DNS, or a LAN override
    `http://192.168.x.x:8080` in the app settings (optional "LAN URL" field) to bypass DNS/ACME issues. LAN uploads to
    the LAN URL, the rest keeps the public URL.
  - Video traffic over WAN is data-heavy: browser playback always goes through the **proxy** (see §5); PCs outside the
    LAN can still stream the original (FFmpeg HTTP range) or let the web UI share a proxy.

---

## 3. Clip lifecycle (cloud-only)

1. **Record / import on PC.** ClipStudio works as today (RAM buffer, F9, master MKV, Medal import with multi-track
   audio). The finished MKV is written to the local data folder `clips\` – now the **staging area**.
2. **Upload.** The app's upload queue sends the MKV to `POST /api/v1/clips` (streamed body, `Authorization: Bearer
   <device token>`, headers `X-Clip-Id`, `X-File-Name`, `X-Client-Sha256`). The server hashes while writing to
   `tmp/`, probes it (`ffprobe`), checks the `CLIPSTUDIO_ID` tag (falls back to the `X-Clip-Id` header), and commits it
   to `clips/<id>/<id>.mkv` (idempotent: re-upload of the same ID replaces the file/version). It generates the
   thumbnail and returns the clip record incl. `sha256`.
3. **Verify & clean up local.** The app compares the SHA-256; only then the clip counts as uploaded. **Never delete
   the local file before the server confirmed it.** Then, depending on device settings:
   - `KeepLocalDays = 0` (default, **cloud-only**): delete the local MKV right after verification.
   - `KeepLocalDays = N`: keep it up to N days (fast local replay / offline), then remove it.
   - Failure/offline: file stays on the PC, queue retries with backoff (visible in the footer; e.g. "2 clips waiting
     for upload, retrying in 30 s").
4. **Browse.** The Library page loads the clip list from the server (`GET /api/v1/clips`, ETag/cursor incremental) and
   merges it with local clips that are still pending upload. Thumbnails come from
   `GET /api/v1/clips/{id}/thumb`, cached locally in `cache\thumbs\cloud\…`.
5. **Play.** The viewer plays from the local cache if present, otherwise streams directly from
   `GET /api/v1/clips/{id}/stream` (HTTP Range, `Authorization: Bearer …`). FFmpeg reads HTTP(S) URLs and sends Range
   requests for seeking natively; the extra header is passed with `-headers "Authorization: Bearer …\r\n"` before `-i`.
   While playing, the clip can be cached in `cache\cloud\<id>.mkv` (LRU, capped, e.g. 10–20 GB) so a second view is
   local. Hover previews and the viewer mixer work unchanged (they just get a URL or a cached path as input).
6. **Export / soundboard.** FFmpeg reads the clip from the cache or directly from the stream URL and writes the MP4 /
   MKV / WAV / MP3 / … to the chosen local folder – identical arguments as today, only the input changes.
7. **Rename.** `PATCH /api/v1/clips/{id}` → the server retags the MKV (FFmpeg stream-copy remux, temp file, atomic
   replace; the clip ID and the storage path stay the same) and updates the DB. The file name on disk never changes;
   downloaded copies are named from the tags.
8. **Delete.** `DELETE /api/v1/clips/{id}` (app or web UI, with confirmation) → DB marks it deleted, a background
   worker removes the MKV, thumbnail and proxies. Deletion is explicit on the server only; other devices never delete
   anything on their own.

**Why the server needs no "sync" between PCs at all:** every PC uploads to the same server; every PC reads the same
server list. There is no peer-to-peer sync, no conflict handling between PCs – the ID (GUID) + server-side verification
are enough. A per-device upload cursor and `ETag` keep list refreshes cheap.

---

## 4. API sketch (v1)

| Method & path | Auth | Purpose |
|---|---|---|
| `POST /api/v1/clips` | device token | upload a clip (streamed body, headers as above) → clip record incl. `sha256` |
| `GET /api/v1/clips?since=<cursor>&device=<id>` | device token / user cookie | list all clips (metadata from tags + device, size, cached flags); ETag |
| `GET /api/v1/clips/{id}` | device / user | one clip |
| `PATCH /api/v1/clips/{id}` `{title}` | device / admin | retag title (server remux) |
| `DELETE /api/v1/clips/{id}` | device / admin | delete clip + files (background) |
| `GET /api/v1/clips/{id}/stream` | device / user | original MKV, HTTP Range (seeking/streaming/FFmpeg) |
| `GET /api/v1/clips/{id}/thumb` | device / user | JPEG thumbnail (generated once, cached) |
| `GET /api/v1/clips/{id}/proxy` | user / share session | on-demand H.264/AAC MP4 for the browser (Range, cached) |
| `POST /api/v1/clips/{id}/shares` `{expiresAt?, password?, allowDownload?}` | user | create share link → `{url, token}` |
| `GET /api/v1/devices` / `POST` / `DELETE {id}` | user / admin | list devices, create device token (shown once), revoke |
| `GET /s/{token}` (+ `/s/{token}/stream`) | public + optional password | share page: player + download |
| `GET /api/v1/health` | public | version, storage stats (for the app's connection test) |

The clip metadata JSON mirrors `LibraryClip` (id, title, recordedAtUtc, offset, duration, mode, source, monitors,
video/audio tracks & titles, codecs, width/height/fps/bitrate, size, deviceId/deviceName, tags) so the desktop app can
reuse `LibraryClip`, `ClipTitles` and `LibraryQuery` as they are. An empty title / auto title is shown as "Untitled"
in the web UI too.

---

## 5. Web interface (login)

- **Login:** cookie session (HttpOnly, Secure, SameSite=Lax), password hashes with PBKDF2 (ASP.NET Core
  `PasswordHasher`), login rate limiting, "remember me". Admin creates further users (family/friends optional).
- **Gallery (all devices bundled):** thumbnail cards like the desktop library; filters: search text (title, monitor,
  source, date, "untitled"), **device**, source (ClipStudio / Medal Import / External), title kind (All / Untitled /
  Named), monitor, sort; badge for device name and upload date.
- **Clip detail:** player, full metadata (tags), devices, size, original download, rename, delete, "create share link",
  "download soundboard audio" (WAV/MP3/OGG/FLAC/M4A, optional time range – same FFmpeg logic as the desktop app).
- **Player / codec caveat:** browsers cannot reliably play MKV with HEVC/AV1 + Opus. The server therefore renders an
  **H.264 + AAC MP4 proxy on demand** (`-c:v libx264 -preset veryfast -crf 23 -c:a aac`, first audio track or the
  "Mix" track) and caches it under `appdata/proxies` (LRU, cap). Start quickly with a fragmented MP4
  (`-movflags frag_keyframe+empty_moov`) and cache the finished file. Clips that are already H.264/AAC are remuxed in
  milliseconds (`-c copy`).
- **Sharing:** dialog → expiry (1 h / 1 day / 7 days / never), optional password, "allow download"; returns
  `https://clips.example.org/s/<token>`. Share page shows the title, player (proxy) and download button; revocable.
- **Devices:** list (name, platform, last seen, uploads, last IP), create/rename/revoke device tokens.
- **Storage / admin:** usage of clip store / appdata / cache, rebuild index from MKV tags, proxy cache clear, logs.
- **Language:** English (consistent with the app).

---

## 6. Credentials & security model

| Credential | Who has it | Format / storage | Notes |
|---|---|---|---|
| **User password** | people (web login) | PBKDF2 hash in DB (per-user salt) | created by admin; first admin via env `CLIPSTUDIO__ADMIN_USER/PASSWORD` on first start or a one-time setup token printed in the container log |
| **Session cookie** | browser | random 256-bit, hashed in DB (`sessions`), 30 days, HttpOnly + Secure + SameSite=Lax | logout / revoke all sessions |
| **Device token** | each PC | 32 random bytes (base64url, shown once), stored **hashed (SHA-256)** in DB with a lookup prefix | created/revoked in the web UI → pasted into ClipStudio settings; app stores it in `config\settings.json` (optionally DPAPI-protected) |
| **Share token** | public link | 128-bit random, hashed in DB; optional password hash + expiry + revoke | URLs are unguessable; access is rate-limited and logged |
| **Upload verification** | app + server | SHA-256 of the MKV compared on both sides | server rejects clips with invalid/duplicate ID conflicts |
| **TLS** | transport | Caddy + Let's Encrypt (or Cloudflare Tunnel / existing NPM/SWAG) | tokens never travel over plain HTTP to the internet; LAN direct http is optional and documented |

- Clips contain voice chat, microphone and screen content → treat the server as sensitive: no public bucket/share
  without token, strong admin password, ideally 2FA (TOTP) for the admin account in a later step, restrict who can
  create accounts. Optional per-clip encryption at rest is possible later (keeps tags searchable only after unlock –
  not part of phase 1).
- The container needs write access to `/data/clips` and `/data/app` only; it does not need host networking or
  privileged mode.
- The app never stores user passwords, only the device token. Logs redact `Authorization` headers and tokens.

---

## 7. What has to change in ClipStudio (v3 work packages)

1. **Settings → Cloud**: enable, server URL (+ optional LAN URL), device name, device token, "Test connection";
   local retention (`Keep local copies: 0 days = cloud-only / N days`), local cache limit (GB, LRU), automatic upload
   on/off. Token protected with DPAPI where available.
2. **CloudClient** (shared library code, `HttpClient`): upload with progress/stream, list (ETag/cursor), stream URL +
   auth header, thumbnail download, retag, delete, health/test.
3. **Upload queue service**: enqueue on `ClipFinalized` (after F9 / continuous stop / Medal import), sequential
   background upload with retry/backoff, SHA-256 verify, then local delete/retention; state visible in the footer and
   in a small "Uploads" popover; survives restarts (queue in `config\uploads.json`); resume by re-uploading (idempotent).
4. **Library as cloud list**: `LibraryPage` gets a source abstraction (local / cloud / merged). In cloud mode the list
   comes from the server; local pending-upload clips are merged in ("Uploading…" badge). Extend `LibraryClip` with
   `DeviceName`, `IsCloud`, `IsCached`. Search/filter/sort (`LibraryQuery`) stay; add a device filter.
5. **Playback/Export from cloud**: `ClipSourceResolver` returns a local path (cache) or an authenticated URL; FFmpeg
   args get `-headers` for URLs; cache-on-play with LRU; hover preview from thumbnail + stream if cached; export works
   from cache or URL directly.
6. **Rename/Delete**: in cloud mode via API (rename triggers server-side retag; delete with confirmation).
7. **Offline/fallback**: server unreachable → cached clips + pending uploads stay usable; clear status message.
8. Existing local libraries can be migrated once: "Upload all local clips" button (streams through the queue) and
   delete local files after verification.

The cloud server reuses the platform-neutral parts of `ClipStudio.Core` (MKV probing/tags, naming, `LibraryQuery`,
`ClipTitles`, `ExportService`/`MediaCommands` for proxies and soundboard exports) – best extracted into a
`ClipStudio.Library` class library (net10.0, no Windows dependencies) so desktop app and container share one
implementation of the tag format. The web UI is plain server-rendered/static HTML+JS (no Node build chain needed).

---

## 8. Risks & things to keep in mind

- **Single point of truth:** with cloud-only, the Unraid array holds the only copy. Parity is not a backup → keep an
  appdata backup and consider a second copy of the `clipstudio` share (second array/cloud/offline USB) for important
  clips. The app must **never** delete a local clip before the server confirmed the upload (SHA-256 match).
- **Upload reliability:** Wi-Fi drops / server reboots during a 1–2 GB upload → files stay in staging and are retried;
  idempotent by clip ID. Chunked/resumable upload can be added if large files over WAN/Wi-Fi become a nuisance.
- **HDD latency:** browsing metadata/thumbnails/proxies lives on the SSD cache; only original MKV streaming touches HDDs
  (sequential reads are fine; spinning-up disks adds a short delay on first access).
- **Browser playback** needs proxies (HEVC/AV1/Opus); proxies cost CPU time on first view and cache space.
- **WAN bandwidth:** uploading 0.3–3 GB clips from outside the LAN is slow; the PC can schedule uploads (e.g. only in
  the LAN, or a nightly window). The web UI should offer the proxy (not the original) for remote browser playback.
- **FFmpeg + HTTPS** on Windows: the winget FFmpeg build includes TLS (schannel) and reads `https://` URLs; use a
  proper Let's Encrypt certificate (no self-signed certs for streaming).
- **Domain/DNS:** decides between port forwarding, Cloudflare Tunnel, or VPN-only access – the container itself does
  not care (plain HTTP on 8080 behind the proxy).
- **Security of a home server exposed to the internet:** keep the container updated, strong passwords, rate limits,
  consider 2FA for the admin account, no default credentials.

---

## 9. Phased roadmap

| Phase | Scope | Result |
|---|---|---|
| **1. Server + web UI** (Unraid) | `clipstudio-cloud` container: storage layout, SQLite, tag probing, upload/list/stream/thumb/proxy API, login + users, gallery with filters, clip detail + player, sharing, devices/tokens, storage page; Caddy + compose; upload smoke test via script | clips can be uploaded and viewed/shared in the browser; credentials work |
| **2. App cloud mode** | settings + token, upload queue with verify/retention, cloud library list merged with pending uploads, thumbnails from server, streaming playback, cache-on-play, export from cloud, rename/delete, "Upload all local clips" migration | **cloud-only operation**: each PC clips → clip lands on Unraid → all devices see it in ClipStudio; local disk only holds staging/cache |
| **3. Polish** | 2FA, soundboard export on the web, device filter, share analytics, mobile-friendly PWA, optional chunked uploads, optional per-clip encryption | comfortable day-to-day use and sharing |

Phase 1 can be built and tested independently of the desktop app; phase 2 is the bigger app change (library source
abstraction + upload queue). Nothing in the current local-first app breaks while this is developed.

---

## 10. Decisions needed before phase 1

1. **Domain & access:** which domain/subdomain (`clips.example.org`)? Port forwarding possible or CGNAT (→ Cloudflare
   Tunnel / Tailscale)? Own reverse proxy already on Unraid (NPM/SWAG) or should Caddy be part of the compose stack?
   Is `clipstudio`/`appdata` share naming OK (array share with cache: yes)?
2. **LAN URL:** should PCs use `http://<unraid-ip>:8080` directly for uploads/streaming (fastest, no hairpin NAT) and
   the domain only for the web/external access?
3. **Local retention default:** 0 days (pure cloud-only: delete right after verified upload) – or a few days on the
   recording PC? Cache-on-play limit (e.g. 10 GB)?
4. **Users:** just one admin account, or logins for friends/family? (affects registration UI / roles)
5. **Backup of the clip share:** Unraid parity only, or an additional copy/offsite target for the clip share?
6. **Proxy transcoding:** is CPU transcoding in the container fine (previews cached), or is there a GPU/iGPU in the
   Unraid box that FFmpeg should use (QSV/VAAPI)?
