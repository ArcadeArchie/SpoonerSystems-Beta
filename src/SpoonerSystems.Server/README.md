# Spooner Systems local C# server

This private C# backend follows Spooner Systems Beta 0.2.16 assets (cdea180).
The [Avalonia desktop](../SpoonerSystems.Desktop/README.md) hosts this
server in the desktop process on an automatically selected loopback port.
This ASP.NET Core process serves the bundled web dashboard, JSON and
server-sent events on loopback. Open http://127.0.0.1:7821/ after startup.

## Run

From the distribution root on Windows x64, with the .NET 10 SDK or later and
the .NET 10 ASP.NET Core runtime, run the following command.

```powershell
dotnet run --project src/SpoonerSystems.Server
```

The first build restores NuGet packages. The build uses the Windows x64 tools
from Grpc.Tools to compile the telemetry messages and client directly from
`server/telemetry_schema.bin`. The running C# service has no Python dependency.

After `READY 7821`, use a second terminal to inspect the server. Stop it with
Ctrl+C in the first terminal.

```powershell
Invoke-RestMethod http://127.0.0.1:7821/api/state
Invoke-RestMethod http://127.0.0.1:7821/api/paths
```

## Standalone settings

Set any of these environment variables before starting the process.

| Variable | Default and purpose |
| --- | --- |
| `SPOONER_PORT` | HTTP port 7821. Use 0 for an available port. |
| `SPOONER_ROOT` | Defaults to `%LOCALAPPDATA%\SpoonerSystems.Port`. Saves are under its `data` subdirectory. Use a separate directory for the port. |
| `SPOONER_DISTRIBUTION` | Directory containing `resources`, `models`, `server` and optionally `app`. The original signed layout is also supported. By default the server searches parent directories of the save location, executable and working directory. |
| `SPOONER_AUTO_UPDATE` | Set to 1 to check at startup and every two hours. Scheduled downloads honor the dashboard's `autoUpdate` setting. Manual checks and installs are always available. |
| `SPOONER_RELAY` | Report and guest beta service. Defaults to `https://party.citizenspooner.com`. |
| `SPOONER_UPDATE_REPO` | Release repository, default `citizenspooner/SpoonerSystems-Beta`. The app uses the GitHub releases API, with a raw VERSION fallback. |
| `SPOONER_UPDATE_API`, `SPOONER_UPDATE_PEEK`, `SPOONER_BETA_FROM` | Override the release API base URL, VERSION URL or permitted beta download prefix. Use HTTPS or loopback HTTP. |
| `SC_GAME_ROOT` | Restrict game discovery to a directory containing LIVE and PTU, or to an individual build. |
| `SC_KEYBIND_DATA` | Override the action list directory. Defaults to the port's `keybinds` folder if present, then the bundled LIVE and PTU lists. |
| `SPOONER_TELEMETRY_PORTS` | Local gRPC ports to try in order. Defaults to `50051,2942,2943,2944,2945`. |
| `SPOONER_UEX` | Base URL for trade and shop data. Defaults to `https://api.uexcorp.space/2.0`. |
| `SPOONER_SOCIAL_BIND` | Optional private IPv4 address and dedicated port for remote devices, e.g. `192.168.1.10:7822`. Unset by default. |
| `SPOONER_ALLOW_GAME_WRITES` | Off by default. Setting 1 permits telemetry configuration, keybind changes, assignments and profile file operations. Only use with a dedicated test build until verified with the game. |

Keep `SPOONER_TEST_*` variables reserved for the acceptance harness.

## Game discovery and configuration

Without `SC_GAME_ROOT` the server remembers the running installation in
`data/game-found.json`, reads `gameRoots` or `gameRoot` from the dashboard
settings and defaults to `%ProgramFiles%\Roberts Space Industries\StarCitizen`.
`GET /api/paths?find=1` checks common locations on fixed drives.
`GET /api/paths?check=...` checks a local path. Build details include log
diagnostics and telemetry settings. The reader also checks the running
game's log for its loopback telemetry port.

With game writes enabled, `POST /api/telemetry/enable` edits legacy
`USER.cfg` files, skipping builds with game-managed options. The server
also checks 5.0 builds for obsolete gRPC lines about 20 seconds after
startup and records processed paths in `data/old-lines-done.json`.
An empty `POST /api/telemetry/old-lines` repeats this cleanup manually.
Edits back up nonempty configurations as `USER.cfg.before-spooner-*`.

## Remote devices and mirroring

The standard package includes the browser clients under `app`. Native-only
packages leave the device listener disabled and keep the local mirror available.

Set `SPOONER_SOCIAL_BIND` to this PC's LAN address and a dedicated port
before starting the server. Use a trusted network because the connection
uses plain HTTP. The port stays bound while the server is running.
Enable device access in dashboard settings and choose **Show a code**,
or send `{"on":true,"code":true}` to the local `POST /api/remote`.
Open `/pair` at the device address and enter the single-use code within
five minutes. The server stores hashes of device tokens in `data/remote.json`.

New devices have read access. Grant controls per device for approved game
actions, alert toggles, blueprint edits, map markers and social commands.
The server can send game actions over gRPC. Key requests and alert toggles
need a desktop window to claim and acknowledge them. Remove a device in
settings to revoke its cookie.

Paired clients read the active dashboard at `/api/look`. The open web
dashboard publishes through the loopback route of the same name. The
Avalonia publisher uses `/api/desktop/look`. Each publisher reads pending
edits from its own `/in` subroute and acknowledges the last applied
sequence when it publishes. Changing publishers clears the queue. Turning
off controls drops that device's pending edits. A device can choose its own
automatic tab switching even in read-only mode. Only a device with controls
can request a location check. It receives fresh fixes for up to 20 seconds
after a successful request.

The local `/api/stream?stream=1` feed hides actor and mission details
and includes the latest `/api/mirror` view. Mirror clients publish frames
to `/api/mirror/frame?ch=...` and subscribe via `/api/mirror/live?ch=...`.
The old `/stream` page displays the upstream retirement notice.

The Avalonia client also supports pairing from **Systems → Devices**.
Its optional local instrument mirror is available at `/desktop-mirror`
on the loopback listener. It uses the `desktop` mirror channel and can
show location and contract data. The LAN listener does not serve this page.

The desktop patches selected preferences through `POST /api/desktop/preferences`.
The local `POST /api/desktop/import` accepts a save name and JSON data for
`markers`, `blueprints-kept` or `wheel-used`. It validates each file through
the corresponding save logic and skips existing destinations. The server
never needs access to a caller-supplied import path.

## Telemetry and actions

The local connection looks for GameTelemetryPassphrase in the build's
attributes.xml. When several builds exist, an active game favors the most
recent Game.log, otherwise the most recent settings file wins. A code
entered through `PUT /api/telemetry/link` with a `code` field is the fallback.
Windows DPAPI protects that code under the current account in
`data/telemetry-link.dat`. Send `{"clear":true}` to remove it. GET on the same
route returns the source, connection status and targets without the code.
Saving settings reconnects the stream.

An empty `host` uses loopback. A private IP selects a game on a trusted LAN
using the configured ports other than 50051. The game protocol is unencrypted.
Only a code entered for that host is sent. Switching machines clears the
previous typed code. Hostnames other than localhost and automatic passphrase
sharing across devices are unsupported.

`GET /api/actions` lists the game's actions. `GET /api/actions/dash` filters
them for dashboard controls. `POST /api/action` accepts `action` and an optional
`hold` in milliseconds from 1 to 10000 for holdable actions. The server requires
a live 5.0 session and checks both the game and packaged lists. Self-destruct
and FOIP channel cycling are excluded. This sends a game RPC even when game
file writes are disabled.

## Keybinds

- The native desktop uses `GET /api/desktop/binds` on loopback. It returns
  approved actions, the matching build and executable, assignment modes,
  conflicts, file timestamps and edit permissions. Without an installation
  the endpoint shows the packaged defaults and disables keyboard editing.
  Add `?catalog=true` to include map-specific actions, categories, axis flags,
  effective device inputs and overrides. The native editor sends `onlySlot`
  for joystick changes so that other stick slots survive. Native imports send
  `requireBindings` to reject empty results and `sourceSaved` for saved files
  to detect changes after preview.
- `GET /api/binds` shows effective keyboard and controller mappings and
  conflicts. GET on `/api/binds/assign` previews changes. POST applies them
  with an adjacent backup, or queues them until the game closes. The queue
  survives restarts and the server recalculates the plan before applying it.
- Read `/api/keybinds/user?build=LIVE` before editing. The first read keeps
  the original XML. Send `build` and the returned `saved` timestamp with
  `set`, `import` or `restore` requests under `/api/keybinds/`. Each backs up
  the current XML. An empty input clears a binding and null restores the
  default. Edits are blocked during play unless the legacy override file
  `data/keybinds/edit-while-running.on` exists. Automatic assignment always waits.
- `profile` previews inline XML or a profile filename. `install` creates a
  sanitized layout, `export` saves the current profile and `folder` opens
  the mappings directory in Explorer. Import accepts `add` or `replace` mode
  and a joystick `swap` object such as `{"2":1,"3":0}` to remap or skip sticks.

## Changes through 0.2.11

- The remote pairing page and paired dashboard deny framing and allow
  their rendered inline scripts by hash. The dashboard assets include
  the 0.2.10 and 0.2.11 cargo, trade, social and flight updates.
- Tracked contract details survive frames containing only the same nonzero
  revision in the same telemetry stream. A change of revision without details
  clears the active contract. `data/contract-seen.json` retains up to 24
  distinct objective texts for each of the latest 40 contracts.

- The flight estimator uses the departure pad's elevation for short takeoffs,
  falls back to vertical speed during radar jumps, and flags readings with
  `radarCal`, `radarPad` and `radarHeld`. Stable landed samples and measured
  bias are kept per ship in `gear-heights-2.json` and `gear-bias.json`.
  The local `landing-trace.csv` retains up to 3,000 low-altitude samples.
- The server page gets CPU and GPU load percentages and used and total
  physical memory in MiB under `pc`. Windows counters are sampled every
  two seconds while requested. Unsupported readings are null. `debugInfo`
  stays null until a running game's settings explicitly specify the option.
- `GET /api/cargo` merges commodity and raw ore prices from UEX, excludes
  unavailable terminals and caches the result in `data/cargo.json` for
  30 minutes. `GET /api/market` keeps up to 600 listings in memory for
  ten minutes. Both reuse reference data for a day and return cached
  results with an error on a failed refresh.
- `memory` includes process-tree usage and Windows pagefile headroom.
  When game FPS is unavailable, the server can read frame timings from
  `tools/presentmon/PresentMon.exe` if installed. This checkout lacks that tool.
- While Star Citizen runs on Windows, the server checks new clipboard
  text up to 400 bytes for the game's exact coordinate format. It keeps
  the last matching fix in memory. `/api/mapbuild` compares the packaged
  map and LIVE build. `/api/models` lists the holograms in `models/holo`.
- `/api/shops` caches shop information. After 90 seconds and then every
  30 minutes the server checks for existing shop and cargo cache files
  older than a day and attempts to refresh them.
- `/api/social` accepts local dashboard documents and returns queued
  device requests. Replies are routed to the device that asked.
- The API sends content security and nosniff headers. The local
  `/api/debug/shot` endpoint accepts a PNG signature and a maximum request
  size of 12,000,000 bytes. It saves the image as `data/viewer-shot.png`.
- The upstream desktop launcher now reads keyboard assignments directly
  from `/api/binds`. Cargo, trade, social and landing camera UI changes
  are in the upstream web assets.

## Diagnostics and releases

- `/api/clientlog` deduplicates browser errors in `data/page-errors.log`.
  `/api/guncheck` saves calibration overrides under `data` and serves them
  at the original pilot asset URLs across restarts.
- Unhandled process exceptions are saved locally. `/api/report/pending`
  and `/api/report/dismiss` track notices. `/api/report/gamecrash` reads
  Star Citizen's latest crash metadata. `POST /api/report?quiet=1` creates
  a local ZIP on the desktop or in the data directory. Inspect it before
  sharing because it includes raw logs and settings.
- Only explicit requests to `/api/report/send` and `/api/report/sendgame`
  submit reports. They can include the player handle, note, supplied pictures,
  redacted diagnostic excerpts and memory information. The game report can
  include crash, GPU and Star Citizen launcher logs. The server records
  successful submissions in `data/crash-sent.json`.
- `GET /api/update` returns the running asset version and download state.
  The local dashboard can check, install, pause and resume downloads,
  request beta access or switch back to stable. Downloads honor
  `downloadMbps`. An accepted release must have the publisher's Ed25519
  signature, the requested version and every listed file's size and SHA-256.
- An install stages the dashboard, models, keybind lists and game lookup
  data under `data/update`. On restart, the directory selected by the
  `active` marker takes precedence over bundled assets. To revert, stop
  the app and rename the marker. Inactive release directories can then
  be removed. The checkout, saves and executables stay in place.
  Native binaries, embedded desktop resources, action permissions and
  generated telemetry code require a separate build.

## Coverage and limits

- Dashboard state and live events use `/api/state` and `/api/stream`.
  The reader handles gRPC frames for actor, vehicle, weapons, game performance
  and events. Flight output includes calibrated radar height, short radar
  dropouts, vertical speed estimates of height, quantum speed, jump summaries
  and filtering of stale missile warnings.
- The reader follows the most recently modified build's Game.log. It waits
  for complete lines and resets on truncation or a new opening timestamp.
  It reads identity, shard, injuries, healing, armor and weapons, ship
  sightings, boarding, destruction, refinery completions, ATC, inventory
  locations, jurisdiction, armistice, quantum routes, fuel and arrivals.
- While the game is running, `helper.missions` contains active contract
  cards with objectives, map pins and rewards. The reader marks inferred
  objectives with `derived` and remembered steps with `recalled`. It reads
  the build's localization files at session start.
- `POST /api/contracts/remove` accepts a JSON object with `mid` to hide a card
  or `title` for a session-specific title entry. Send `{"back":true}` to
  restore current entries. This only changes dashboard visibility.
- `GET /api/blueprints/got` merges receipts in LIVE and its log backups.
  It returns each blueprint's latest timestamp. Learned place names and
  contract steps, along with hidden missions, persist in the port's data folder.
- The build copies the packaged metadata into LogData. LogTables.json
  contains place names, contract categories, givers and wording from
  the private 0.2.6 baseline. Keep the port and lookup data private.
- The reader follows one running build. As in 0.2.11, armor readiness
  reflects the available packaged meshes. Missing meshes stay unavailable.
- Settings, blueprints, map markers and wheel usage use the 0.2.6 JSON formats.
  The port does not automatically migrate existing user data.

Run `dotnet test tests/SpoonerSystems.Acceptance` for the C# server.
The optional `.\tests\Compare-Servers.ps1` script also exercises the archived
Python baseline. See [the test guide](../../tests/README.md)
for how the synthetic game and temporary saves work.
