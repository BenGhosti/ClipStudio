# ClipStudio Cloud on Unraid (Docker Compose)

Generic deployment notes. All host-specific values (domain, paths, passwords) belong in the untracked
`server/deploy/.env`; tracked files contain placeholders only.

## 1. Shares and folders

| Host folder | Container path | Medium | Content |
|---|---|---|---|
| `/mnt/user/clipstudio/clips` | `/data/clips` | HDD array, **no cache** | Master MKVs (`<clipId>/<clipId>.mkv`), `.trash/` |
| `/mnt/user/appdata/clipstudio` | `/data/app` | fast cache pool / NVMe only | `db/cloud.db`, `thumbs/`, `proxies/`, `tmp/`, `logs/`, optional `branding/logo.svg` |

- Create the share `clipstudio` on the array with **Use cache pool = No** (mirror/snapshots can cover it).
- The `appdata` share already exists on Unraid; the container creates `/mnt/user/appdata/clipstudio` on first start.
- The container runs as `99:100` (nobody:users). If it cannot write, fix ownership/permissions of both folders
  (Unraid: `chown -R 99:100 /mnt/user/clipstudio /mnt/user/appdata/clipstudio`, Tools → New Permissions).
- Optional branding: drop a `logo.svg` into `appdata/clipstudio/branding/` (served as `/branding/logo.svg`).

## 2. Configuration (`.env`)

```powershell
Copy-Item server\deploy\.env.example server\deploy\.env
```

Edit `server/deploy/.env` (git-ignored):

- `CLIPSTUDIO_BASEURL` – public HTTPS URL of your instance (e.g. `https://clips.example.org`); used for share links.
  Share pages and cookies work over HTTP for LAN tests, but internet-facing use should always go through HTTPS.
- `CLIPSTUDIO_ADMIN_PASSWORD` – **only used on the very first start** (when the database has no users) and must be at
  least 12 characters. Afterwards change it in the web UI (Settings) and never keep it in tracked files.
- `CLIPSTUDIO_INSTANCE_NAME`, `CLIPSTUDIO_BRAND_COLOR` – generic branding.
- `CLIPSTUDIO_TRANSCODE` – `auto` (default), `nvenc` or `cpu`.
- `CLIPSTUDIO_TRASH_DAYS` (14), `CLIPSTUDIO_PROXY_CACHE_GB` (20), `CLIPSTUDIO_PROXY_IDLE_DAYS` (30),
  `CLIPSTUDIO_MAX_UPLOAD_MB` (8192), `CLIPSTUDIO_PROXY_MAX_HEIGHT` (1080).
- `CLIPSTUDIO_TRUSTED_PROXIES` (optional, comma-separated IPs/CIDRs): peers whose forwarding headers are trusted.
  Empty = loopback and private LAN peers (the normal Docker bridge gateway and LAN reverse proxy). Set it explicitly
  if your proxy reaches the container from another subnet; public peers are never trusted.
- `CLIPSTUDIO_FORCE_SECURE_COOKIES` (optional, default off): forces `Secure` on session/share cookies when the proxy
  does not send `X-Forwarded-Proto: https` (e.g. plain HTTP LAN access would then not keep a login cookie).
- `CLIPSTUDIO_SHARE_KEY` (optional): base64 of 32 random bytes (`openssl rand -base64 32`) used to encrypt stored
  share tokens. Without it the key lives in the SQLite database; with it, a stolen DB/backup alone cannot reveal
  active share links. Keep the key out of the backup that contains `cloud.db`.

`.env` is ignored by Git (`.gitignore` lists `.env` and `server/deploy/.env`). Run
`python scripts/check_private_data.py` before committing – it blocks private terms and secrets.

## 3. Build and start

The compose file builds the image from the repository root (`build.context: ../..`). Either copy the repository to the
Unraid host (for example a projects share) and run the command there, or build the image elsewhere, push it to a registry
you control and replace the `build:` block with `image:`.

From the repository root on the Docker host (or via the Unraid terminal):

```bash
docker compose -f server/deploy/docker-compose.yml --env-file server/deploy/.env up -d --build
docker logs -f clipstudio-cloud
```

Expected startup log lines:

- `FFmpeg: /usr/bin/ffmpeg, ffprobe: /usr/bin/ffprobe, transcode mode: auto`
- `NVENC available.` or `NVENC not available - browser proxies use CPU encoding (libx264).`
- `ClipStudio Cloud 0.1.0 - instance '...', clips: /data/clips, appdata: /data/app, base URL: ...`
- `Cloud worker started.`

Compose Manager (Unraid plugin): create a stack from `server/deploy/docker-compose.yml` and supply the variables from
`.env` as stack environment variables. Because the compose file builds from `../..`, either point the build context to
the repository checkout on the host or use a prebuilt `image:`.

### CPU-only host

Quick path without NVIDIA: use the CPU override stack (sets `runtime: runc` and `TRANSCODE=cpu`):
`docker compose -f server/deploy/docker-compose.cpu.yml --env-file server/deploy/.env up -d --build`

Remove `runtime: nvidia` and the two `NVIDIA_*` environment entries from the compose file (you can keep them in a local
override or copy of the compose file). Everything works without a GPU; browser proxies are encoded with `libx264`.

### NVIDIA GPU (optional, for faster browser proxies)

1. Install the Unraid NVIDIA driver plugin and make sure the `nvidia` Docker runtime is available.
2. Keep `runtime: nvidia` and `NVIDIA_VISIBLE_DEVICES=all`, `NVIDIA_DRIVER_CAPABILITIES=video,utility,compute`.
3. `CLIPSTUDIO_TRANSCODE=auto` tests `h264_nvenc` with a tiny encode at startup. NVENC is only used for browser
   proxies; thumbnails and retagging are CPU-only and all heavy work (import/export) stays on the desktop clients.
4. Older GPUs may lack AV1 decode: AV1 sources are decoded on the CPU and encoded with NVENC, or fall back to
   `libx264` automatically. No configuration needed.

## 4. Reverse proxy (existing)

Do **not** add another proxy container. Point your existing reverse proxy (Nginx Proxy Manager, SWAG, Traefik, …) at
`http://<unraid-ip>:8080` and let it terminate TLS for your instance domain. Required settings for large uploads and
long-lived streams:

```nginx
client_max_body_size 0;          # uploads up to CLIPSTUDIO_MAX_UPLOAD_MB (default 8 GB)
proxy_request_buffering off;     # stream uploads straight to the container
proxy_read_timeout 600s;
proxy_send_timeout 600s;
proxy_buffering off;             # smooth Range streaming for playback
```

- Forward `Host`, `X-Forwarded-For`, `X-Forwarded-Proto` and (when using Cloudflare) `CF-Connecting-IP` (standard for
  NPM/SWAG + Cloudflare) so cookies get the `Secure` flag and login/PIN rate limiting sees the real client IP.
  The server **only trusts these headers from trusted peers** (loopback/private LAN by default, or
  `CLIPSTUDIO_TRUSTED_PROXIES`). From a trusted proxy it prefers `CF-Connecting-IP`, then `X-Real-IP`, then the
  **last** `X-Forwarded-For` entry (the one appended by your reverse proxy) - never the client-controlled first entry.
  `X-Forwarded-Proto` accepts a list (`https, http`), with `CF-Visitor` as fallback. `Secure` cookies and HSTS are
  emitted only when the request arrives over HTTPS (`X-Forwarded-Proto: https` or `CF-Visitor: https`).
- Do not expose port 8080 directly to the internet; only the reverse proxy / Cloudflare tunnel should reach it. If
  your proxy is not on a private address (e.g. an external tunnel host), set `CLIPSTUDIO_TRUSTED_PROXIES` to its IP.
- Use **Full (Strict)** TLS at the proxy (valid certificate, HTTPS to origin if available) and enable HSTS there as
  well; the app already sends `Strict-Transport-Security` on HTTPS responses, but a plain-HTTP first request can only
  be redirected by the proxy. If the proxy does not send `X-Forwarded-Proto: https`, set
  `CLIPSTUDIO_FORCE_SECURE_COOKIES=true` (then logins only work over HTTPS).
- No WebSocket support is needed.
- Keep the host port (`8080`) reachable only on your LAN. The desktop app can use `http://<unraid-ip>:8080` as LAN URL
  and the public HTTPS URL (must start with `https://`) as fallback/share URL.
- Optional extra hardening at the proxy: request rate limits for `/api/auth/login` and `/s/*`, and access-log
  redaction of `/s/<token>` paths (share tokens are in the URL by design; the app itself never logs them).

## 5. First start and smoke test

1. Open `https://<your-domain>/login` (or `http://<unraid-ip>:8080/login` on the LAN) and sign in with the admin
   credentials from `.env`.
2. **Devices → Add device** → copy the token (shown once) into the ClipStudio desktop app (cloud settings, M4).
3. Upload a clip (desktop app or API), check the Library gallery, open the clip detail and let the browser prepare a
   preview; confirm `docker logs clipstudio-cloud` shows `Proxy ready ... via nvenc` (GPU) or `via libx264` (CPU).
4. Create a share link (expiry, optional PIN), open it on a phone, unlock with the PIN, check the moving watermark and
   that there is no download button. Revoke it with the **X** button and confirm the link is no longer valid.
5. `Storage` page: rebuild index, clear caches, empty trash – all operations are safe to repeat.

## 6. Data protection, backups and cleanup

- **Snapshots/recycle bin**: the `clipstudio` share (clips + `.trash`) is covered by Unraid share snapshots/recycle
  bin settings. Back up `appdata/clipstudio` (SQLite DB with users, device tokens, share links, tombstones; thumbs;
  proxies are disposable).
- **Trash**: deleting a clip moves its folder to `/data/clips/.trash/<id>` and revokes its share links. The cleanup
  worker purges trash older than `CLIPSTUDIO_TRASH_DAYS` (14) – `Storage → Empty trash` purges immediately.
- **Proxy cache**: LRU cap `CLIPSTUDIO_PROXY_CACHE_GB` (20) and idle limit `CLIPSTUDIO_PROXY_IDLE_DAYS` (30);
  clear it any time from the Storage page.
- **Temp uploads**: `/data/app/tmp` is cleaned after 24 hours; interrupted uploads never appear in the library.
- **Rebuild**: `Storage → Rebuild index from MKVs` re-reads all MKV tags under `/data/clips/*/*.mkv` (the SQLite clip
  table is a rebuildable cache). If the DB is lost completely, start with the same volumes and run a rebuild; devices
  and share links must be recreated.

## 7. Updating

```bash
docker compose -f server/deploy/docker-compose.yml --env-file server/deploy/.env up -d --build
```

The database schema is created/upgraded on start. The `.env` and both data folders stay untouched. Never commit the
real `.env`; keep a private copy of it in your password manager.

## 8. Troubleshooting

| Symptom | Fix |
|---|---|
| `413 Request Entity Too Large` on upload | Raise `client_max_body_size` in the reverse proxy (set `0` = unlimited; the app enforces `CLIPSTUDIO_MAX_UPLOAD_MB`). |
| Upload stalls / times out behind the proxy | `proxy_request_buffering off;`, `proxy_read_timeout 600s;` and `proxy_send_timeout 600s;`. |
| `Permission denied` in container logs | Folders must be writable by UID/GID `99:100` (`chown -R 99:100` on the two host folders). |
| `NVENC not available` | NVIDIA driver plugin/runtime missing, or `runtime: nvidia` removed; set `CLIPSTUDIO_TRANSCODE=cpu` to silence detection. |
| Browser preview takes long | CPU fallback (`libx264`) on long clips; add a supported NVIDIA GPU or lower `CLIPSTUDIO_PROXY_MAX_HEIGHT`. |
| Share links point to `localhost` | Set `CLIPSTUDIO_BASEURL` to your public URL in `.env` and recreate the stack. |
| Server exits on first start | `CLIPSTUDIO__ADMIN_PASSWORD` missing or shorter than 12 characters – set it in `.env`. |
| Forgot admin password | Stop container, remove the `users`/`sessions` rows via sqlite (or delete `appdata/clipstudio/db/cloud.db` and run `Storage → Rebuild index`), set a new password in `.env`, start again. |
| Login loop / cookie not kept behind proxy | Proxy must send `X-Forwarded-Proto: https` (or `CF-Visitor: https`) from a trusted peer, or set `CLIPSTUDIO_FORCE_SECURE_COOKIES=true`. |
| Rate limits see proxy IP | Proxy IP is not in `CLIPSTUDIO_TRUSTED_PROXIES` (default: loopback/private peers only). |
| Share links unreadable after moving DB | Set the same `CLIPSTUDIO_SHARE_KEY` you used before; changing/removing it invalidates existing share links. |
