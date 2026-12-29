# ClipStudio Cloud (server)

Self-hosted ClipStudio Cloud server: ASP.NET Core (.NET 10) + SQLite + FFmpeg, with a responsive (phone-friendly)
admin web UI, a device/upload API, browser preview proxies, view-only share links and a Docker Compose deployment for
Unraid or any Docker host.

- Concept & frozen decisions: [`../docs/cloud-sync.md`](../docs/cloud-sync.md)
- Implementation plan (data model, API spec, work packages): [`../docs/cloud-plan.md`](../docs/cloud-plan.md)
- Deployment (Unraid, reverse proxy, NVIDIA/CPU, backups): [`deploy/unraid-notes.md`](deploy/unraid-notes.md)

## Layout

```
server/
  ClipStudio.Cloud/          ASP.NET Core minimal API + web UI (wwwroot/) + background worker
    Auth/                    PBKDF2 password/PIN hashing, tokens, attempt limiter, cookie/CSRF helpers
    Data/                    SQLite schema, clip/device/share/session/job repositories
    Endpoints/               Auth, clips, shares, devices, admin, media endpoints
    Jobs/                    SQLite job queue + CloudWorker (thumbnail, proxy, retag, cleanup)
    Media/                   FFmpeg locator, NVENC detection, thumbnail/proxy/retagger builders
    Storage/                 ClipStore (clips on HDD medium, appdata on fast medium)
    wwwroot/                 app.css, app.js (admin SPA), share.html, share.js (public share page)
  ClipStudio.Cloud.Tests/    Silent integration tests (starts the real server on a loopback port + temp dirs)
  deploy/                    Dockerfile, docker-compose.yml, .env.example, unraid-notes.md
shared/ClipStudio.Library/   Platform-neutral MKV probing/tagging, naming, query, media commands, FFmpeg runner
```

## Features (implemented)

- **Auth**: single admin account bootstrapped from `CLIPSTUDIO__ADMIN_PASSWORD` on first start (min. 12 chars, env
  ignored afterwards), cookie sessions (30 days, HttpOnly + SameSite=Lax, `Secure` on HTTPS responses, host-only), CSRF header `X-CSRF`
  for cookie-authenticated mutations, login rate limiting (per client IP, memory-capped and fail-closed), password change +
  logout-all in Settings. Passwords/PINs use PBKDF2-HMAC-SHA256 with 600k iterations. JSON bodies are limited to 128 KB
  and must be `application/json`; uploads raise the body cap to `MAX_UPLOAD_MB` only after device auth.
- **Devices**: per-device bearer tokens (`csd_…`, shown once, stored as SHA-256 hash + prefix), rename, revoke.
- **Clips**: streamed upload with SHA-256 verification and size cap, ffprobe/tag validation, idempotent re-uploads,
  versioning on changed bytes, list with cursor + tombstones + ETag, Range streaming of the original MKV, thumbnail
  generation, browser proxy MP4s (stream-copy for H.264/AAC, NVENC GPU path, CPU decode + NVENC, `libx264` fallback,
  LRU cache), rename via MKV tag retag (stream copy), delete to `.trash` (tombstone, share revocation), restore, and
  rebuild from MKV tags.
- **Share links**: per-clip list with **X (revoke)**; expiry (1/7/30/custom days or never), optional 6-8 char PIN
  (rate-limited unlock, 12 h cookie), view-only (no download/original-stream route for shares), moving watermark,
  no context menu/drag/selection/print, `controlslist="nodownload noplaybackrate"`, disabled PiP/remote playback.
  Share tokens are stored hashed for lookup and encrypted for the admin list so links can be copied again.
- **Web UI** (dark, generic branding via `CLIPSTUDIO__INSTANCE_NAME`, `CLIPSTUDIO__BRAND_COLOR`, optional
  `/data/app/branding/logo.svg`): login, gallery with search + filters (device, source, titles, monitor, sort),
  detail page with player, audio/video track selector, inline rename, metadata, tags, share panel, download, delete;
  devices, storage maintenance, settings. Mobile layout with bottom navigation, 2-column card grid, no horizontal
  overflow, 16 px inputs.
- **Storage**: clips under `/data/clips/<id>/<id>.mkv` (HDD array), SQLite + thumbs + proxies + tmp under `/data/app`
  (fast medium); cleanup worker purges trash after `TRASH_DAYS`, old share links/sessions/jobs, stale tmp files and
  proxy cache (LRU by size and idle days).
- **Config**: `CLIPSTUDIO__BASEURL`, `INSTANCE_NAME`, `BRAND_COLOR`, `ADMIN_USER`, `ADMIN_PASSWORD`, `DATA_CLIPS`,
  `DATA_APP`, `MAX_UPLOAD_MB`, `TRASH_DAYS`, `PROXY_CACHE_GB`, `PROXY_IDLE_DAYS`, `TRANSCODE` (`auto|nvenc|cpu`),
  `PROXY_MAX_HEIGHT`, `FFMPEG`, `FFPROBE`, `TRUSTED_PROXIES`, `FORCE_SECURE_COOKIES`, `SHARE_KEY`.

## Security / reverse proxy

- **TLS**: the container speaks plain HTTP on `8080`; terminate TLS at your reverse proxy (or Caddy/Cloudflare
  Tunnel) and never expose `8080` to the internet. The app emits `Strict-Transport-Security` and sets `Secure`,
  `HttpOnly`, `SameSite=Lax` on cookies only for HTTPS requests. Add a port-80 -> 443 redirect and HSTS at the
  proxy as well, and use Full (Strict) TLS when Cloudflare is in front.
- **Forwarding headers**: `CF-Connecting-IP`, `X-Real-IP`, `X-Forwarded-For` (last entry) and `X-Forwarded-Proto`
  (first entry; `CF-Visitor` fallback) are only read when the direct peer is a trusted proxy - loopback/private
  LAN peers by default, or the IPs/CIDRs in `CLIPSTUDIO__TRUSTED_PROXIES`. Requests from untrusted peers use the
  real socket address and plain-HTTP cookie flags. If the proxy does not forward the scheme, set
  `CLIPSTUDIO__FORCE_SECURE_COOKIES=true`.
- **Share links**: view-only browser playback via the proxy, optional PIN (per-IP and per-share rate limits),
  expiry, revocation, moving watermark. Share tokens are hashed for lookup and encrypted with AES-GCM for the admin
  list; set `CLIPSTUDIO__SHARE_KEY` (32 random bytes, base64) to keep the key out of the SQLite database/backups.
- **Client trust**: the desktop app uses the OS trust store and validates TLS certificates; the public URL must be
  `https://` (LAN URL may be `http://`), redirects are refused, and FFmpeg gets an explicit `-tls_verify 1` for
  `https://` inputs. The device token is a bearer credential - treat it like a password.

## Build, test and run

```powershell
dotnet build ClipStudio.slnx -c Debug
dotnet run --project server\ClipStudio.Cloud.Tests\ClipStudio.Cloud.Tests.csproj -c Debug   # silent integration tests
```

The tests locate `ffmpeg`/`ffprobe` via `CLIPSTUDIO_TEST_FFMPEG`, the WinGet links or `PATH`. They start real server
processes on loopback ports with temporary data folders; no audio is ever played.

Local development run (PowerShell, temporary folders):

```powershell
$env:CLIPSTUDIO__DATA_CLIPS = "$env:TEMP\cs-cloud\clips"
$env:CLIPSTUDIO__DATA_APP   = "$env:TEMP\cs-cloud\app"
$env:CLIPSTUDIO__ADMIN_PASSWORD = "local-dev-password-123"
$env:CLIPSTUDIO__TRANSCODE = "cpu"
dotnet run --project server\ClipStudio.Cloud\ClipStudio.Cloud.csproj -c Debug
# open http://localhost:5000 (or set ASPNETCORE_URLS=http://localhost:8080)
```

## Docker Compose (Unraid or any Docker host)

```bash
cp server/deploy/.env.example server/deploy/.env   # fill in real values; .env is git-ignored
docker compose -f server/deploy/docker-compose.yml --env-file server/deploy/.env up -d --build
```

See [`deploy/unraid-notes.md`](deploy/unraid-notes.md) for shares, permissions (99:100), NVIDIA runtime, the existing
reverse proxy (body size/ranges/timeouts), backups, updates and troubleshooting.

## API overview

- Public: `GET /api/v1/health`; share pages `GET /s/{token}`, `/s/{token}/meta`, `POST /s/{token}/unlock`,
  `/s/{token}/thumb`, `/s/{token}/proxy`.
- Web session (`cs_session` cookie + `X-CSRF` for mutations): `POST /api/auth/login`, `POST /api/auth/logout`,
  `GET /api/v1/me`, clip list/get/thumb/proxy/PATCH/DELETE/restore, shares CRUD, devices CRUD,
  admin storage/reindex/cache/trash/password/sessions.
- Device (`Authorization: Bearer csd_…`): `POST /api/v1/clips`, `GET /api/v1/clips`, `GET /api/v1/clips/{id}`,
  `HEAD/GET /api/v1/clips/{id}/stream`, `GET /api/v1/clips/{id}/thumb`, `GET /api/v1/clips/{id}/proxy`,
  `PATCH /api/v1/clips/{id}`, `DELETE /api/v1/clips/{id}`.

## Desktop app cloud mode (M4)

The Windows app (`client/`) connects to this server: **Settings → CLIPSTUDIO CLOUD → Cloud settings…** lets you enable
cloud mode, enter public/LAN URLs and the device token (DPAPI-protected), test the connection, choose the local
retention policy, upload all local clips or free up local space. Newly saved/imported clips upload automatically
(persistent queue with retries and offline renames), the library shows the merged PC + cloud view with presence badges
(This PC, Cloud, Cloud only, Only on this PC, Removed from cloud, Uploading x %), presence/device filters, save to
PC, streaming playback and export from the cloud, and cloud/local rename and delete actions. See the root README.
