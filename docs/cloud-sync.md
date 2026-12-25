# ClipStudio Cloud Sync – idea, options & recommendation

**Idea:** a small sync service running in a Docker container (on a NAS, home server or VPS) that keeps your ClipStudio
library in sync with your **own cloud**, makes clips **retrievable from anywhere** (browser, second PC, phone) and
optionally syncs clips back to other ClipStudio installations.

**Short answer:** yes, this fits ClipStudio unusually well – because a ClipStudio library is already "sync-native":
every clip is one self-describing MKV with a stable `CLIPSTUDIO_ID`, and `library.db` is only a rebuildable cache.
The sync service does not need any proprietary database as source of truth; it can rebuild its index from the MKV tags
exactly like the desktop app does. The recommended path is a **tag-aware companion container** (not a blind folder
sync), built in phases: backup + web gallery first, then two-way sync and share links, later an optional in-app Cloud tab.

---

## 1. Why the idea fits the existing design

| ClipStudio property | What it means for sync |
|---|---|
| One `.mkv` per clip, flat `clips\` folder | A clip is a single immutable file – trivial to upload, download, stream, back up. |
| All metadata is inside the MKV tags (`CLIPSTUDIO_ID`, `RECORDED_AT`, `CLIPSTUDIO_MONITORS`, `MEDAL_SOURCE_ID`, …) | The server can rebuild its index purely from the files; no JSON sidecars, no separate metadata upload. |
| Stable `CLIPSTUDIO_ID` (GUID) | Identity is content, not the file name → renames/moves on any device cause no duplicates. |
| `library.db` is only a cache (`SyncAsync`/`RebuildAsync`) | The server index is also a rebuildable cache; losing it is harmless. |
| Clips are finalized atomically (`.<name>.tmp.mkv` → rename to final name) | A folder watcher can simply react to the final rename – no partially written uploads. |
| Thumbnails are generated from the MKV (FFmpeg) and cached in `cache\thumbs` | The server can generate and cache its own thumbnails with FFmpeg; nothing extra needs to be synced. |
| Export/remix already exists (MP4 H.264/AAC proxy, audio-only) | The same code can produce browser-playable proxies or soundboard files in the container. |
| Data folder is freely movable | The local library stays local and fast; the container works on a mounted copy or the `clips\` folder directly. |

**Important rule to keep:** MKVs stay the single source of truth. The cloud side stores MKVs in a canonical layout and
derives its database from their tags – never the other way round. No extra files are written into `clips\`.

---

## 2. What "sync with my own cloud" can mean

Four use cases, increasing in effort:

1. **Backup / archive (one-way up)** – new clips on this PC are uploaded to the cloud automatically. The cloud has a
   web gallery to browse, search, download and share. Local library remains the primary one.
2. **Multi-PC library (two-way)** – main PC and laptop share one library: clips recorded on either device appear on the
   other one (downloaded into `clips\`), including titles and (later) renames.
3. **Retrieval & sharing** – access clips from a browser or phone without ClipStudio; share links like Medal's
   "Create Link" (unguessable URL, optional expiry/password); play or download.
4. **Cloud as a library source inside the app** – an extra "Cloud" view in ClipStudio that streams clips on demand
   without downloading them fully. Most effort, needs app changes and browser/player proxy work.

---

## 3. Options

| | A. Plain file sync (Syncthing / Nextcloud / rclone) | B. Tag-aware sync container (recommended) | C. Cloud upload built into the app | D. Cloud-first library |
|---|---|---|---|---|
| What it is | Sync `clips\` as plain files to a NAS/Nextcloud | Small service (Docker) that watches `clips\`, uploads by clip ID, keeps a tag-derived index, serves web gallery / share links / API | ClipStudio uploads each new clip itself to S3-compatible storage | The library lives in the cloud; local files are only a cache |
| App changes | none | none for phases 1–2 (optional Cloud tab later) | medium (UI, credentials, retry queue, S3 SDK) | large (new library model, streaming player, offline cache) |
| Works with 2+ PCs | poorly (same file renamed on two sides = conflict copies; no ID awareness) | yes – dedupe by `CLIPSTUDIO_ID`, renames become metadata changes | yes, but every PC needs credentials and logic | yes by design |
| Rename / retag | produces duplicate files or lost renames | handled: same ID → title update (and optional rename on other PCs) | same as B, but inside the app | handled |
| Web gallery / share links | no (Nextcloud has a file view, no clip search/filter by tags) | yes – same filters as the app (title, monitor, source, "Untitled", date) | needs a server anyway | yes |
| Thumbnails | not generated | generated server-side (FFmpeg), cached | generated client-side or server-side | server-side |
| Browser playback | only H.264/AAC, no MKV/Opus/HEVC support | download, or on-demand H.264/AAC proxy | download only | proxy/streaming |
| Credentials on every recording PC | sync client config | one device token per PC (or none for read-only mounts) | cloud keys on every PC | cloud keys on every PC |
| Effort | ~0 (install Syncthing/Nextcloud) | medium (2–4 weeks for phase 1–2 as a clean side project) | medium | high |
| Best for | "just get my clips backed up today" | the full Medal-cloud-like experience with own infrastructure | single-PC users without a NAS | large archives |

### A. Plain file sync – the 10-minute quick win

Install Syncthing (or Nextcloud Desktop / rclone bisync) and sync **only the `clips\` folder** (not the whole data
folder). You get an off-site copy of every clip for free. Limitations: no tag search, no gallery, no share links;
`.tmp`/dot-files are synced unless filtered (exclude `.*` and `*.tmp*`); renaming the same clip on two PCs creates
conflict copies; a renamed clip may be re-uploaded as a "new" file. Good as an immediate safety net, not as a product.

### B. Tag-aware sync container – recommended

A small service in Docker with three jobs:

```text
                 +-------------------------------- Docker host (NAS / home server / VPS) --------------------------------+
 PC 1  clips\ -->|  sync agent: watch clips\ (add/rename/retag) -> identify by CLIPSTUDIO_ID -> upload/update metadata   |
 (mount rw)      |                     ^                                                                                  |
                 |                     |  phase 2: pull new clips of other devices into clips\ (temp .name -> rename)      |
                 |  index (SQLite, rebuildable from MKV tags)  <-->  thumbnails (FFmpeg, cache volume)                    |
                 |  web UI / API (ASP.NET Core): gallery, filters, download, range streaming, share links               |
                 +-----------------------------+------------------------------------------+-------------------------------+
                                               |                                          |
                                  own cloud storage (S3-compatible, NAS volume,     Caddy/Traefik reverse proxy
                                  Nextcloud/WebDAV via rclone, …)                    (HTTPS, auth)
                                               ^
 PC 2  clips\  (mount rw, same container or a second instance with a device token)
 Browser / phone -> https://clips.example.org  (gallery, share links)
```

**Storage layout:** MKVs are stored under their clip ID, e.g. `<bucket>/clips/<clipId>.mkv`, plus optional
`<clipId>.meta.json` only if needed for sync bookkeeping (or keep everything in the DB; files remain the truth).
When another PC downloads a clip, the file name is rebuilt from the MKV tags with the normal ClipStudio schema
(`YYYY-MM-DD_HH-MM-SS_Title_shortID.mkv`) – so it behaves exactly like a locally recorded clip.

**Tech choice that fits the repo:** a .NET 10 ASP.NET Core app (`ClipStudio.Sync`), reusing the platform-neutral parts
of `ClipStudio.Core` (MKV probing, tag constants, naming, `LibraryQuery`, `ExportService`, `ThumbnailService`) – best
extracted into a small `ClipStudio.Library` project. Runs on Linux x64/arm64; FFmpeg is already a dependency of the
project. The same container image can run as a "sync agent" on PCs and as "server" (API + web UI), or as one all-in-one
container for a NAS.

**Storage backends ("my own cloud"):**
- S3-compatible: MinIO (self-hosted), Backblaze B2, Wasabi, Hetzner Object Storage, Cloudflare R2, AWS S3.
- Plain volume / NAS share (bind mount) – simplest if the container runs on the NAS itself.
- WebDAV / SFTP / Nextcloud through built-in upload or `rclone` sidecar.
- Optional client-side encryption (rclone crypt, or per-clip AES before upload) if the bucket is not fully trusted.

**Web gallery / retrieval (phase 1–2):**
- Same filters as the desktop library: search, source, "Untitled only", monitor, sort.
- Thumbnail grid with hover metadata; click → detail page with download, version history, "Open in ClipStudio" hint.
- Share links: random 128-bit token, optional expiry and password, revocable; stream or download.
- Playback in the browser: browsers do not reliably play MKV with HEVC/AV1 + Opus. Solutions: download the original,
  or let the server create an **H.264/AAC MP4 proxy on demand** (same FFmpeg arguments as ClipStudio's "Export → MP4");
  cache the proxy. Audio-only soundboard exports (WAV/MP3/…) could be offered the same way.
- Streaming: HTTP range requests for progressive download/streaming of MP4 proxies and of the original MKV.

**Two-way sync details (phase 2):**
- Identity = `CLIPSTUDIO_ID`. Each device has a stable device ID (stored in its data folder) and a token.
- Upload: on new final file → hash + size + probe tags → `PUT clips/<id>.mkv` (resumable multipart for large files),
  index updated from the tags. On retag/rename (same ID, new size/mtime) → upload the new version; the index takes
  title/file name from the tags. To make "last change wins" deterministic, retag could write one extra tag
  (`CLIPSTUDIO_UPDATED_AT`); until then the server's own receive time decides.
- Download: device pulls index entries newer than its last sync cursor that it does not have locally → downloads to
  `clips\.<name>.tmp.mkv` → rename to the final schema name. ClipStudio's own library sync then picks it up.
- Renames on another device: the server knows the canonical title; a device that owns the clip locally can rename the
  file accordingly (only when the content matches by ID and nothing else touched it).
- Deletes are **never propagated automatically**. Deleting on the server or on a device is explicit; the other side
  keeps the file unless a retention rule says otherwise. Local cleanup rules ("keep N days local") are opt-in.
- Conflicts are practically impossible for content (IDs are GUIDs, files are written atomically). Title conflicts:
  newest update wins.
- Stale temp files (`.*.tmp.mkv`) are ignored by the watcher for at least 10 minutes (same rule as the library sync).

**Security & privacy:**
- Clips contain voice chat (Discord), microphone and screen content – treat the storage as sensitive.
- HTTPS only (Caddy/Traefik with Let's Encrypt, or access only through VPN/Tailscale), no public bucket.
- Device tokens per PC (revocable), separate read-only tokens for web users, strong first-run admin password.
- Encryption at rest (bucket-side or client-side). Share links: unguessable token, optional password and expiry.
- The container needs only: read access to `clips\` (phase 1) or read/write (phase 2), storage credentials, and a data
  volume for index + thumbnails.

**Sizing notes:**
- One ClipStudio clip is typically 0.05–0.8 GB (5 min 1080p60 ≈ 0.3–0.8 GB); a Medal import of ~410 GB is the
  worst case. At 40 Mbit/s upload that is ≈ 23 hours of background upload – resumable, throttled and scheduled
  (e.g. 22:00–07:00, or LAN only) to keep gaming unaffected.
- Upload only starts when a clip is finalized (F9 → MKV written), never during the RAM buffered recording.
- Don't point ClipStudio's data folder itself at an SMB/NFS share: SQLite WAL does not work reliably over network
  filesystems and FFmpeg/ffprobe would run over the network. Keep the library local; let the container do the syncing.
- The index is tiny (a few hundred bytes per clip) and rebuildable from the bucket by scanning MKV tags.

---

## 4. Recommended roadmap

| Phase | Scope | Result |
|---|---|---|
| **0. Today** | Sync `clips\` with Syncthing/Nextcloud (exclude `.tmp*`, `.*`) or run the planned container in backup mode | off-site copy of every clip |
| **1. Backup + gallery** | `ClipStudio.Sync` container: watcher → S3/volume upload, index from MKV tags, thumbnails via FFmpeg, web gallery with the library's filters, download, share links, Docker Compose + Caddy | clips retrievable from anywhere, zero app changes |
| **2. Two-way** | device tokens, sync cursor, pull missing clips into `clips\`, title/rename propagation, optional retention rules, sync status API | laptop + main PC share one library |
| **3. In-app cloud view (optional)** | "Cloud" tab or cloud filter in ClipStudio, quick "Share" button in the viewer, sync status in the footer; on-demand MP4 proxy for browser playback | Medal-cloud-like experience inside the app |

The cleanest delivery form: a separate repository (e.g. `ClipStudio.Sync`) consuming the shared library code, with a
`docker-compose.yml` (sync + web + optional MinIO + Caddy) and a Helm/systemd example. If the shared code stays in this
repo as a class library, the container can be built from here directly.

---

## 5. Open questions (to decide before phase 1)

1. Where should the container run – NAS, home server, VPS? Is Docker + a volume for the shared code available?
2. Which "own cloud" is the target: S3-compatible bucket (MinIO/B2/Wasabi/Hetzner/R2), a NAS share, or Nextcloud/WebDAV?
3. One PC or several? Is two-way sync needed right away, or is backup + web access enough first?
4. Should clips be reachable from the internet (share links for friends) or only from your own devices/VPN?
5. Is encryption at rest required (client-side before upload)?
6. Retention: keep everything, or only recent clips in the cloud and older ones locally?

Answer these and phase 1 can be planned concretely.
