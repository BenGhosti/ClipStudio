# ClipStudio Cloud – architecture plan: two-medium library (PC + Unraid cloud)

Status: **implemented** (server + desktop two-medium cloud mode, playback cache, upload queue, retention; see `README.md` and `server/README.md`). Supersedes the earlier "sync companion" sketch.
Refined concept: clips live on **two media** – the local PC library and the Unraid cloud library – as replicas of the
same immutable clips; the app shows their union, and "cloud-only" is simply one retention policy among several.

## 0. Starting point and goal

**Today (ClipStudio v2, local-first):** every PC records clips as master MKVs in its local data folder
(`clips\`), `library.db` is rebuilt from the MKV tags, playback/export/Medal import run locally. The desktop app is
Windows/.NET 10 + FFmpeg.

**Hardware:** an **Unraid server** (HDD array, Docker host, own domain / reverse proxy possible), plus several Windows
gaming PCs that record.

**Target (v3, two-medium model – recommended refinement):**

1. Every PC clips (Clip Buffer / Continuous Recording / Medal import as today) → the finished master MKV is stored
   locally as before **and** replicated to the Unraid server. Clips on the PC and clips in the cloud are **two media
   holding replicas of the same clips** (same `CLIPSTUDIO_ID`) – neither replaces the other.
2. The library in the app is the **union (merged view) of all media** it knows: local clips of this PC + the cloud
   library of all devices. Every clip can be "on this PC", "in the cloud", or both (or only on another device).
3. **Cloud-only is not a separate architecture but one retention policy** (evict local after verified upload). Other
   policies: keep everything locally, keep the last N days, keep up to N GB (LRU, pinned clips excluded).
4. PCs retrieve clips directly when local and **from the LAN/cloud otherwise** (streaming, cache-on-play).
5. A **web interface with login** shows **all cloud clips from all devices bundled** (gallery, filters, search,
   player, download, admin); **sharing via link**; own credentials (web login for people, device tokens for PCs).

The earlier "strict cloud-only" idea is the extreme end of this model (policy `KeepLocalDays = 0`). The two-medium
model is the recommended target because it keeps everything that is good about local clips (instant access, offline
recording, no upload dependency) while adding bundled remote access as a second medium – and it can be rolled out
without a risky cutover.

---

## 0b. Two-medium model: PC = medium 1, cloud = medium 2

**Core idea.** A clip is immutable content identified by `CLIPSTUDIO_ID` (GUID); the only mutable attribute is its
title. Replicating immutable content between media is conflict-free by construction. So a "library" is simply the set
of clips a device knows plus, per clip, the set of media that currently hold it:

```text
                    clip 3f9a…  [Local: yes] [Cloud: yes]   <- fully replicated
                    clip 8c21…  [Local: yes] [Cloud: no ]   <- recorded offline / upload pending -> "Only on this PC"
                    clip b07e…  [Local: no ] [Cloud: yes]   <- recorded on another PC, or evicted here -> "Cloud only"
   device view  =   union of Local(this PC) + Cloud(all devices) + pending uploads
```

**Media / replicas**

| Medium | Holder | Source of metadata | Notes |
|---|---|---|---|
| **Local** | every ClipStudio PC (`clips\` in its data folder) | MKV tags, `library.db` as today | fast, offline, the natural "home" of freshly recorded clips; size governed by the device's retention policy |
| **Cloud** | Unraid `clipstudio` share + `clipstudio-cloud` DB | MKV tags (probed at upload) + server fields (device, sha256, updatedAt) | bundled across devices, web UI, sharing, streaming; protected by NAS snapshots / Unraid parity |
| (later, optional) | external drive / second NAS share | MKV tags | any folder of MKVs can act as a medium – the same presence logic applies |

**Presence in the app.** Every card / row shows where the clip lives: `This PC` badge and/or `Cloud` badge
(+ `Uploading…`, `Pending`, `Only on this PC`, `Cloud only`). Filters gain a **Presence** dropdown:
*All · On this PC · Cloud only · Not in cloud yet · In both*, next to the existing search/source/title/monitor/sort
filters. The library header summarizes: e.g. "412 clips · 380 in cloud · 9 only on this PC · 41 cloud only (cached 6)".

**Retention policies (per device, in Settings → Cloud)**

| Policy | Behaviour | Typical use |
|---|---|---|
| **Keep everything locally** | never evict automatically; cloud is backup + remote access | main PC / "home archive" with plenty of disk |
| **Keep last N days** | evict local copies older than N days once verified in cloud | gaming PC that only needs recent clips |
| **Keep up to N GB (LRU)** | evict oldest *verified-in-cloud, non-pinned* clips when the local library exceeds N GB | laptop / small SSD |
| **Cloud-only (evict after upload)** | delete the local MKV right after the server confirmed SHA-256 | minimal local footprint |

Rules that make eviction safe: evict **only** clips the cloud has confirmed with the same SHA-256 and that have no
pending local change (rename) – never the only copy. **Pins** ("Keep on this PC", per clip) exclude clips from
eviction. A manual **"Free up local space…"** action shows how much can be freed and evicts on request. Cache-on-play
(a separate LRU cache of e.g. 10 GB for cloud-only clips) is independent of the local library and can be cleared any
time.

**Deletion semantics (the only tricky part in a multi-medium world)**

- **Remove from this PC** = evict the local replica. The clip stays in the cloud and stays visible ("Cloud only").
- **Delete from cloud** (web UI or app) = server removes the MKV/thumb/proxies and stores a **tombstone**
  (`deleted_at`) for that clip ID. Other devices keep their local replica (it is *their* copy) but mark it as
  "Removed from cloud" and the uploader does **not** re-upload it automatically (only via an explicit "Upload again").
  Snapshots on the NAS can restore the file on the server side if needed.
- **Delete everywhere** = app calls the cloud delete and also removes the local replica (confirmation dialog,
  irreversible without snapshots).
- Deleting a clip that exists *only* locally needs no server involvement.

**Rename with two media.** Title changes go to every medium that holds the clip. With cloud access: `PATCH` the server
(which retags its MKV copy) and retag the local copy (if present). Offline: retag locally and queue the `PATCH`; the
cloud record gets the new title when the queue runs. Because the file name on the server is the clip ID, the server
never renames files – only tags/DB change. Conflict rule: newest update wins (a `CLIPSTUDIO_UPDATED_AT` tag can make
this deterministic).

**Why this fits the existing app so well**
- The local library, RAM buffer, Medal import and offline recording keep working exactly as today.
- Nothing is "moved" or "migrated": upload is a replication; eviction is optional clean-up.
- The merged library is one list in the UI; `LibraryClip` just gains `IsLocal`, `IsCloud`, `DeviceName`, `CloudUpdatedAt`.
- Playback/export pick the best replica automatically: local file → cache → LAN/cloud stream.
- The web UI is simply the view of the cloud medium.

**Backup.** The Unraid `clipstudio` share holds the cloud replicas and is covered by the NAS snapshots / parity
already planned. That protects the cloud medium against accidental deletion and disk failure; appdata (users, device
tokens, share links, tombstones) belongs in the appdata backup. Local replicas are a natural second copy for people who
keep them, but the system does not depend on it – a clip that is verified in the cloud may be evicted at any time.

---

## 1. Architecture overview

```text
 PC 1 (gaming)                                   UNRAID SERVER (Docker host)                        devices / internet
 +--------------------------------+   upload     +------------------------------------------+    +-----------------------+
 | ClipStudio (cloud mode)        |  HTTPS/LAN   |  caddy (TLS, clips.domain.tld)            |    | Browser (web UI)      |
 |  F9 -> clips\*.mkv (local)      | -----------> |        |                                  |    |  login, gallery,      |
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

## 3. Clip lifecycle (two-medium)

1. **Record / import on PC.** ClipStudio works as today (RAM buffer, F9, master MKV, Medal import with multi-track
   audio). The finished MKV is written to the local data folder `clips\` – the **local medium** and upload source.
2. **Upload.** The app's upload queue sends the MKV to `POST /api/v1/clips` (streamed body, `Authorization: Bearer
   <device token>`, headers `X-Clip-Id`, `X-File-Name`, `X-Client-Sha256`). The server hashes while writing to
   `tmp/`, probes it (`ffprobe`), checks the `CLIPSTUDIO_ID` tag (falls back to the `X-Clip-Id` header), and commits it
   to `clips/<id>/<id>.mkv` (idempotent: re-upload of the same ID replaces the file/version). It generates the
   thumbnail and returns the clip record incl. `sha256`.
3. **Verify & apply the retention policy.** The app compares the SHA-256; only then the clip counts as **in cloud**.
   **Never evict the local file before the server confirmed it** (and never if the local copy has unsent changes).
   The local replica then follows the device's retention policy (§0b): *keep everything* (default on the main PC),
   *keep last N days*, *keep up to N GB (LRU)*, or *cloud-only* (evict right after verification). Pinned clips are
   never evicted automatically.
   - Failure/offline: file stays on the PC as "Only on this PC", queue retries with backoff (visible in the footer;
     e.g. "2 clips waiting for upload, retrying in 30 s").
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
8. **Delete.** Three explicit actions (see §0b): **remove from this PC** (local evict only – the cloud replica stays),
   **delete from cloud** (`DELETE /api/v1/clips/{id}` → tombstone, background worker removes MKV, thumbnail and
   proxies; other devices keep their local replica, mark it "Removed from cloud" and do not re-upload it unless asked)
   and **delete everywhere** (cloud + local, with confirmation). NAS snapshots protect the cloud medium against
   mistakes. No device deletes anything on its own.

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
| `POST /api/v1/clips/{id}/shares` `{expiresInDays?, pin?}` | user | create a view-only share link (expiry 1/7/30/custom days or never, optional 6-8 char PIN) -> `{id, url, ...}` |
| `GET /api/v1/devices` / `POST` / `DELETE {id}` | user / admin | list devices, create device token (shown once), revoke |
| `GET /s/{token}` (+ `/meta`, `POST /unlock`, `/thumb`, `/proxy`) | public + optional PIN | share page: streamed browser preview player + moving watermark; no download/original-stream route |
| `GET /api/v1/health` | public | version, storage stats (for the app's connection test) |

The clip metadata JSON mirrors `LibraryClip` (id, title, recordedAtUtc, offset, duration, mode, source, monitors,
video/audio tracks & titles, codecs, width/height/fps/bitrate, size, deviceId/deviceName, tags) so the desktop app can
reuse `LibraryClip`, `ClipTitles` and `LibraryQuery` as they are. An empty title / auto title is shown as "Untitled"
in the web UI too.

---

## 5. Web interface (login)

- **Login:** single admin account; cookie session (HttpOnly, `Secure` on HTTPS, SameSite=Lax, 30 days), PBKDF2-HMAC-SHA256 (600k iterations, dummy hash on unknown users), login rate limiting per client IP, CSRF header `X-CSRF` for cookie-authenticated mutations. A proxy-terminated HTTPS setup is expected (`X-Forwarded-Proto: https` from a trusted proxy).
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
- **Sharing:** dialog -> expiry (1/7/30 days, custom or never), optional 6-8 character PIN; returns `https://clips.example.org/s/<token>`. Share page shows the title, a view-only browser proxy player, a moving watermark and best-effort UI deterrents; no download button or original-stream route is offered. Browsers cannot technically prevent screen recording or capturing the stream, so the UI says so explicitly. Revoke with X.
- **Devices:** list (name, platform, last seen, uploads, last IP), create/rename/revoke device tokens.
- **Storage / admin:** usage of clip store / appdata / cache, rebuild index from MKV tags, proxy cache clear, logs.
- **Language:** English (consistent with the app).

---

## 6. Credentials & security model

| Credential | Who has it | Format / storage | Notes |
|---|---|---|---|
| **User password** | admin web login | PBKDF2-HMAC-SHA256 hash in DB (per-user salt, 600k iterations) | single admin bootstrapped from `CLIPSTUDIO__ADMIN_USER/PASSWORD` on first start; change it in Settings afterwards |
| **Session cookie** | browser | random 256-bit, hashed in DB (`sessions`), 30 days, HttpOnly + Secure (on HTTPS) + SameSite=Lax | logout / revoke all sessions |
| **Device token** | each PC | 32 random bytes (`csd_.` prefix, base64url, shown once), stored **hashed (SHA-256)** in DB with a lookup prefix | created/revoked in the web UI -> pasted into ClipStudio settings; app stores it in `config\settings.json` DPAPI-protected (plain fallback only if DPAPI fails) |
| **Share token** | public link | 256-bit random (`css_.` prefix), SHA-256 hash in DB for lookup; optional PBKDF2 PIN hash + expiry + revoke; AES-GCM copy for the admin list (key from `CLIPSTUDIO__SHARE_KEY` or DB) | URLs are unguessable; PIN unlock is rate-limited per IP and per share; tokens are not logged by the app (reverse proxy/CDN logs may still contain `/s/<token>` paths) |
| **Upload verification** | app + server | SHA-256 of the MKV compared on both sides | server rejects clips with invalid/duplicate ID conflicts |
| **TLS** | transport | reverse proxy / Cloudflare Tunnel / Caddy with public CA certificate | app listens on plain HTTP 8080 behind the proxy and emits HSTS on HTTPS responses; proxy must redirect port 80 -> 443 and enable HSTS. Client API uses the OS trust store, refuses redirects, and requires `https://` for the public URL (LAN `http://` is allowed locally) |

- **Server hardening:** JSON request bodies are limited to 128 KB and must be `application/json`; the global Kestrel body limit is 1 MB and only the device-authenticated upload endpoint raises it to `CLIPSTUDIO__MAX_UPLOAD_MB`. CSP (`script-src 'self'`, `frame-ancestors 'none'`), `X-Content-Type-Options`, `X-Frame-Options` and `Referrer-Policy` are sent on every response; API JSON is `no-store` and static UI assets revalidate (`no-cache`). Share pages are `no-store` + `no-referrer`. Failed login/PIN limiters are memory-capped and fail closed.
- **At rest:** clips and the SQLite DB (users, device token hashes, sessions, clip metadata) are stored unencrypted on the Unraid shares; protect them with share permissions, Unraid snapshots and disk encryption if needed. Share tokens are encrypted with `CLIPSTUDIO__SHARE_KEY` when set; without it the key lives in the DB, so keep DB backups private either way.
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
   **local retention policy** (keep everything / last N days / up to N GB LRU / cloud-only), playback cache limit (GB,
   LRU), automatic upload on/off. Token protected with DPAPI where available.
2. **CloudClient** (shared library code, `HttpClient`): upload with progress/stream, list (ETag/cursor), stream URL +
   auth header, thumbnail download, retag, delete, health/test.
3. **Upload queue service**: enqueue on `ClipFinalized` (after F9 / continuous stop / Medal import), sequential
   background upload with retry/backoff, SHA-256 verify, then local delete/retention; state visible in the footer and
   in a small "Uploads" popover; survives restarts (queue in `config\uploads.json`); resume by re-uploading (idempotent).
4. **Merged two-medium library**: `LibraryPage` gets a source abstraction (local / cloud) that returns a **merged list
   keyed by `CLIPSTUDIO_ID`**. Extend `LibraryClip` with `DeviceName`, `IsLocal`, `IsCloud`, `IsCached`, `CloudUpdatedAt`,
   `PendingUpload`, `CloudTombstone`. Cards show presence badges (`This PC`, `Cloud`, `Uploading…`, `Only on this PC`,
   `Cloud only`, `Removed from cloud`); header shows the summary (e.g. "412 clips · 380 in cloud · 9 only on this PC ·
   41 cloud only"); `LibraryQuery` gets a **Presence** filter (All / On this PC / Cloud only / Not in cloud yet / In
   both) and a device filter. The cloud list is cached locally so the page still lists cloud clips when offline.
5. **Retention worker & pins**: after verified upload apply the device policy (age / size LRU eviction, never pinned or
   unsynced clips), "Keep on this PC" pin toggle per clip (card menu + viewer), "Free up local space…" dialog listing
   what could be freed and evicting on request, low-disk notice in the footer.
6. **Two-medium metadata sync**: rename retags the local replica (if present) and `PATCH`es the cloud record (offline:
   queue the PATCH; newest update wins, optional `CLIPSTUDIO_UPDATED_AT` tag); server **tombstones** are respected by
   the uploader; "Upload again" re-creates a deleted cloud copy on request.
7. **Playback/Export from either medium**: `ClipSourceResolver` prefers the local replica, then the playback cache
   (`cache\cloud\<id>.mkv`, LRU), then an authenticated stream URL; FFmpeg args get `-headers` for URLs; cache-on-play;
   hover preview from thumbnail (+ stream if cached); export/soundboard works from local file, cache or URL directly.
8. **Delete actions**: "Remove from this PC" / "Delete from cloud" / "Delete everywhere" exactly as in §0b, each with
   confirmation where needed.
9. **Offline/fallback**: the whole local medium works offline; cloud clips come from the cached index; pending uploads
   and PATCHes stay queued; clear status message when the server is unreachable.
10. **Migration of existing local libraries**: "Upload all local clips" streams every local MKV through the upload
    queue (idempotent, resumable). Nothing is deleted – the retention policy decides about local copies afterwards.

The cloud server reuses the platform-neutral parts of `ClipStudio.Core` (MKV probing/tags, naming, `LibraryQuery`,
`ClipTitles`, `ExportService`/`MediaCommands` for proxies and soundboard exports) - best extracted into
`shared/ClipStudio.Library` (net10.0 class library, no Windows dependencies) so desktop app and container share one
implementation of the tag format. The repository already separates `client/` (Windows app) and `server/` (cloud
stack, planned - see `server/README.md`); `shared/` holds the code both sides compile against. The web UI is plain
server-rendered/static HTML+JS (no Node build chain needed).

---

## 8. Risks & things to keep in mind

- **Replica safety (two-medium model):** the cloud medium on the Unraid share is protected by the NAS snapshots /
  parity already in place (enable snapshots or the recycle bin for the `clipstudio` share; appdata with users, device
  tokens, share links and tombstones still needs its own backup – the clip metadata itself is rebuildable from the MKV
  tags). Local replicas are a natural second copy wherever the retention policy keeps them. Invariant: the app must
  **never** evict a local clip before the server confirmed the same SHA-256, and never a clip with unsent changes.
- **Two-medium edge cases:** cloud delete → tombstone so the uploader does not resurrect the clip; eviction only on
  verified, non-pinned clips; rename offline → queued `PATCH`; a clip that exists only on one PC is shown as "Only on
  this PC" and can be uploaded (or shared after upload). These rules are small and covered by the presence model.
- **Upload reliability:** Wi-Fi drops / server reboots during a 1–2 GB upload → files stay in the local medium and are
  retried; idempotent by clip ID. Chunked/resumable upload can be added if large files over WAN/Wi-Fi become a nuisance.
- **HDD latency:** browsing metadata/thumbnails/proxies lives on the SSD cache; only original MKV streaming touches HDDs
  (sequential reads are fine; spinning-up disks adds a short delay on first access).
- **Browser playback** needs proxies (HEVC/AV1/Opus); proxies cost CPU time on first view and cache space.
- **WAN bandwidth:** uploading 0.3–3 GB clips from outside the LAN is slow; the PC can schedule uploads (e.g. only in
  the LAN, or a nightly window). The web UI should offer the proxy (not the original) for remote browser playback.
- **FFmpeg + HTTPS** on Windows: the winget FFmpeg build includes TLS (schannel) and reads `https://` URLs; use a
  proper certificate from a public CA (no self-signed certs). ClipStudio explicitly passes `-tls_verify 1` for
  `https://` inputs and uses the OS trust store for API calls; the public URL must be `https://` and redirects are refused.
  Playback/export use the verified playback cache; the token-header streaming fallback keeps the bearer token in the
  local FFmpeg process arguments for the duration of that process, so treat the desktop as a trusted machine.
- **Domain/DNS:** decides between port forwarding, Cloudflare Tunnel, or VPN-only access – the container itself does
  not care (plain HTTP on 8080 behind the proxy).
- **Security of a home server exposed to the internet:** keep the container updated, strong passwords, rate limits,
  consider 2FA for the admin account, no default credentials. Terminate TLS only at your reverse proxy (Full Strict
  behind Cloudflare), never expose port 8080 to the internet, and let the app trust forwarding headers only from
  loopback/private peers (override with `CLIPSTUDIO__TRUSTED_PROXIES`). The app emits HSTS on HTTPS responses and
  `Secure` cookies when `X-Forwarded-Proto: https` / `CF-Visitor: https` reaches it from a trusted proxy (or set
  `CLIPSTUDIO__FORCE_SECURE_COOKIES=true`).

---

## 9. Phased roadmap

| Phase | Scope | Result |
|---|---|---|
| **1. Server + web UI** (Unraid) | `clipstudio-cloud` container: storage layout, SQLite, tag probing, upload/list/stream/thumb/proxy API, login + users, gallery with filters, clip detail + player, sharing, devices/tokens, storage page; Caddy + compose; upload smoke test via script | clips can be uploaded and viewed/shared in the browser; credentials work |
| **2. App two-medium library** | settings + token, upload queue with verification, **merged local+cloud list with presence badges and Presence/device filters**, thumbnails from server, streaming playback, cache-on-play, export from either medium, retention policies + pins + "Free up local space…", two-medium rename and delete actions (tombstones), "Upload all local clips" | **hybrid operation**: each PC clips → local replica stays per policy → cloud replica appears on every device; strict cloud-only is just "evict after upload" |
| **3. Polish** | 2FA, soundboard export on the web, share analytics, mobile-friendly PWA, optional chunked uploads, optional per-clip encryption, replica/presence reporting from devices to the web UI | comfortable day-to-day use and sharing |

Phase 1 can be built and tested independently of the desktop app; phase 2 is the bigger app change (library source
abstraction, merged view, upload queue, retention worker). Nothing in the current local-first app breaks while this is
developed, and no existing clip has to be moved or deleted.

---

## 10. Decisions (answered by the owner, frozen)

The open questions above have been decided; the detailed implementation plan is in
[`cloud-plan.md`](cloud-plan.md) (§0 has the decision table).

1. **Core model:** two-medium merged library (local + cloud), presence badges, per-device retention policies.
2. **Local retention:** selectable per device, default "keep everything"; options keep-all / last N days / up to N GB
   LRU / cloud-only; pins protected.
3. **External access:** existing reverse proxy on the Docker host (e.g. NPM/SWAG) → container on `:8080` for the
   instance domain (placeholder `clips.example.org`); no Caddy in the default stack. Domain/branding only in
   deployment config — software stays generic.
4. **LAN URL:** preferred for API/streaming/upload with public-domain fallback.
5. **Web login:** single admin account; friends/family only via share links.
6. **Share links:** per-clip list with revoke (X), expiry, optional PIN, view-only browser proxy (no download/original-stream
   route), screen-record deterrents (best effort + watermark; browsers cannot truly block OS capture).
7. **Transcoding:** optional NVIDIA GPU on the Docker host → NVENC/NVDEC for browser proxies only (CPU fallback);
   heavy lifting stays on the clients. Appdata on a fast SSD/NVMe share; clips on the HDD array.
8. **Start:** write the detailed plan first (done: `cloud-plan.md`), then implement milestone by milestone.
