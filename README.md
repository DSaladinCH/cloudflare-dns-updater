# Cloudflare DNS Updater

A small background service that keeps Cloudflare DNS **A records** pointed at your current public IPv4 address (dynamic DNS).

At each interval it:
1. finds your public IP, trying each configured IP source in order until one returns a valid IPv4 address,
2. reads the A records of each configured zone,
3. updates only the records whose IP is out of date. Only the IP is changed; TTL, proxy status, comments and tags stay as they are.

## Quick start (Docker)

Images are published to GitHub Container Registry as `ghcr.io/dsaladinch/cloudflare-dns-updater`, tagged `latest`, the version number (e.g. `2.0.0`) and `sha-<commit>`.

```sh
docker run -d --name cloudflare-dns-updater --restart unless-stopped \
  -e Token=your-api-token \
  -e ZoneIdentifiers=example.com \
  -e RecordNames=home.example.com \
  ghcr.io/dsaladinch/cloudflare-dns-updater:latest
```

Or fill in [`src/docker-compose.yml`](src/docker-compose.yml) and run `docker compose up -d` in that folder.

## Configuration

All settings are read from environment variables. Command-line arguments (`--Token=...`) and an `appsettings.json` next to the executable work too.

| Variable | Required | Default | Description |
|---|---|---|---|
| `Token` | yes | | Cloudflare API token, see [API token](#api-token). |
| `ZoneIdentifiers` | yes | | Zones to update. Each one is either a **zone ID** (32 hex characters, shown on the zone's overview page) or a **zone name** such as `example.com`. |
| `RecordNames` | no | *(all A records)* | Full record names, such as `home.example.com`. **Recommended:** if this is empty, *every* A record in the zones is pointed at your IP. |
| `Period` | no | `00:05:00` | Check interval (`hh:mm:ss`). |
| `IpSources` | no | `cloudflare,icanhazip` | IP sources to try, in order. `cloudflare` uses `https://1.1.1.1/cdn-cgi/trace`; `icanhazip` uses `https://ipv4.icanhazip.com`. |

The service stops at startup with a clear message if a required setting is missing or invalid.

### Lists

`ZoneIdentifiers`, `RecordNames` and `IpSources` accept a comma-separated value, numbered variables (one entry each), or both together. Duplicates are ignored.

```sh
# comma-separated
ZoneIdentifiers=example.com,example.org

# one per variable (double underscore + index)
ZoneIdentifiers__0=example.com
ZoneIdentifiers__1=example.org
```

In `appsettings.json`, a JSON array works too: `"ZoneIdentifiers": ["example.com", "example.org"]`.

### API token

[Create a token](https://developers.cloudflare.com/fundamentals/api/get-started/create-token/) with these permissions, for the zones you want to update:

- **Zone → DNS → Edit**, always required
- **Zone → Zone → Read**, needed when `ZoneIdentifiers` contains zone names (each name is looked up once and then cached)

## Running locally

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```sh
cd src
Token=... ZoneIdentifiers=example.com RecordNames=home.example.com dotnet run
```

To build the Docker image yourself: `docker build -t cloudflare-dns-updater src`.

## Releasing

1. Bump `<Version>` in [`src/cloudflare-dns-updater.csproj`](src/cloudflare-dns-updater.csproj).
2. Run the **Build Docker image** workflow on GitHub (Actions tab → *Run workflow*).

The workflow refuses to run if an image with that version already exists, so every release needs a new version number.

## Project layout

```
.github/workflows/docker.yml      builds and pushes the image to GHCR
src/
  cloudflare-dns-updater.csproj   project file (no solution file needed)
  Program.cs                      host setup and dependency injection
  DnsUpdateWorker.cs              the periodic update loop
  CloudflareApiClient.cs          Cloudflare API calls
  PublicIp.cs                     public IP sources and fallback logic
  UpdaterOptions.cs               settings and validation
  Dockerfile, docker-compose.yml
```

## Supported Platforms
Built with .NET 8, so it runs on Windows, macOS and Linux, or in Docker (linux/amd64 image).
