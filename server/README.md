# ClipStudio Cloud (server)

Status: **planned - not implemented yet.** This folder is the home of the self-hosted ClipStudio Cloud server.
The frozen decisions are in [`../docs/cloud-sync.md`](../docs/cloud-sync.md); the detailed implementation plan
(schema, API, web UI, container setup, milestones M0-M5) is in [`../docs/cloud-plan.md`](../docs/cloud-plan.md).

## What will live here

```
server/
  ClipStudio.Cloud/          ASP.NET Core (.NET 10) minimal API + web UI (wwwroot/) + background workers
                             - auth: admin login, cookie sessions, device tokens, share links
                             - API: upload, list, stream (Range), thumbnails, browser proxy, retag, delete (tombstone)
                             - media: FFmpeg with NVENC when available, CPU fallback
                             - storage: SQLite + clips on a configurable data folder
  ClipStudio.Cloud.Tests/    xunit + WebApplicationFactory integration tests
  deploy/                    Dockerfile, docker-compose.yml, .env.example, deployment notes
```

The container is meant to sit behind an existing reverse proxy on the Docker host (no proxy bundled in the
default stack). Everything deployment-specific stays in untracked `.env` files; tracked files use placeholders only.

## Shared code

The server and the desktop client (`../client/`) will compile against `../shared/ClipStudio.Library`
(platform-neutral MKV probing/tagging, clip naming, library query, time parsing, FFmpeg helpers). Extracting it
from `client/src/ClipStudio.Core` is milestone **M0** in the plan.

## Roadmap

| Milestone | Content |
|---|---|
| M0 | Extract `shared/ClipStudio.Library`; client switches to it; existing silent tests stay green |
| M1 | Server foundation: project, config/env, SQLite schema + migrations, admin login/sessions, device tokens, health, Dockerfile/compose |
| M2 | Clip pipeline: upload with SHA-256 verification, ffprobe/tag validation, thumbnail + browser proxy jobs, stream with Range |
| M3 | Web UI: gallery, filters, clip detail/player, download, devices/tokens, storage page |
| M4 | Client two-medium mode: cloud settings + token, upload queue, merged library with presence badges, streaming/cache playback, retention/pins |
| M5 | Sharing: per-clip share links, list/revoke, expiry, optional PIN, watermark/screen-record deterrents (best effort) |

## Building (later)

Once the projects exist, they will be added to the root `ClipStudio.slnx`:

```powershell
dotnet build ClipStudio.slnx -c Debug
dotnet run --project server\ClipStudio.Cloud.Tests\ClipStudio.Cloud.Tests.csproj -c Debug
```
