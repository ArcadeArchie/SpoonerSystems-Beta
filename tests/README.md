# Spooner Systems server acceptance tests

Run from the distribution root on Windows with the .NET 10 SDK or later.
The first run restores NuGet dependencies. No running game or dashboard is required.

```powershell
dotnet test
dotnet test --filter "FullyQualifiedName~TelemetryTests"
```

By default the xUnit tests exercise the C# server built with the test project.
Each case starts a separate process on a dynamically assigned loopback
port. Its temporary working directory contains synthetic data and a dummy LIVE
build with an empty executable file used only for detection. A restart inside
one test reuses that directory. The fixture removes it after the case finishes.

The C# fixtures use Kestrel on loopback for the simulated game, crash relay
and release downloads. The telemetry service streams invented frames using
the shipped schema. The log case writes only to the fixture's game directory.
The suite does not launch the desktop app, contact the party or update services,
or require a real player profile.

## What the baseline covers

| Area | Behavior checked |
| --- | --- |
| Dashboard | Initial state, settings replacement, restart persistence, rejected writes, live server-sent events, static assets and inline script hashes |
| Telemetry | Protobuf stream for actor, vehicle, weapons and game performance, tracked contract revisions and objective history, rejected credentials, protected saves, game settings, authenticated action discovery and execution |
| Flight | Stable gear height, pad height, radar jumps and dropouts, bias persistence, vertical speed integration, quantum speed, completed hops, stale missile alerts and ship changes |
| Trade | Synthetic UEX catalogs, live terminals, raw ore, cached prices, listing image and slug validation, offline behavior |
| Social | Temporary loopback listener, fake paired devices, control permission checks, revision polling and private replies |
| Remote | One-time pairing codes, framing restrictions and script hashes, revocation of page and API access, filtered configuration and events, origin checks, incremental blueprint edits, game actions and one-time desktop claims |
| Mirroring | Restricted actor data, watcher counts, initial HTML, channel subscriptions and incremental updates |
| Navigation | Clipboard coordinates, map and manifest versions, map news, both model URLs, shop grouping and stale cache fallback |
| Performance | Synthetic PresentMon CSV, stale samples, game FPS, process trees, pagefile growth and low-memory thresholds |
| Server | Explicit debug settings, PC load fields, origin checks, security headers and PNG signature checks |
| Maintenance | Browser error deduplication, gun calibration, local ZIP exports, crash notices, mock submissions, redaction, stable and beta checks, pause and resume, invalid release rejection |
| Game log | Handle, shard, injuries and healing, jurisdiction, armistice, inventory, ship sightings, destruction, refinery, ATC, routes, equipment, blueprint receipts and partial writes |
| Contracts | Acceptance and completion, rewards, map pins, progress, hidden objectives, manual removal and restore, session rollover and remembered steps |
| Saved data | Blueprint conflicts, map edits and deletion, concurrent wheel usage and loading preexisting 0.2.6 saves |
| Game files | Build discovery, log diagnostics, telemetry setup and backups, repeat setup, 5.0 cleanup, missing builds, stale keybind restores and recovery |
| Keybinds | Conflict detection, automatic assignment after shutdown, atomic edits, clear and reset, profile filtering, export, install, import modes and joystick remapping |

Log tests enable the log and contract workers against temporary files. Mission tests
wait for the expected state instead of assuming an immediate update.

These server checks do not cover the Avalonia UI, native
input, overlays, OCR, full game sessions or live network services.
Maintenance tests use a temporary loopback HTTP service and synthetic crash folders.
To exercise a full signed release, run the following from the repository root.

```powershell
$env:SPOONER_VERIFY_RELEASE = '00d07e6'
try { dotnet test tests/SpoonerSystems.Acceptance -c Release --filter FullyQualifiedName~SignedReleaseTests }
finally { Remove-Item Env:SPOONER_VERIFY_RELEASE }
```

This optional check needs the original signed upstream revision and
about 5 GB of temporary space. It checks a modified file, the intact package,
the staged file selection and the version after a server restart.
The examples are fixed, synthetic inputs. Avoid replacing them with
personal saves or regenerating expected results from the implementation under test.

## Desktop tests

The solution also includes a separate [Avalonia test project](../src/SpoonerSystems.Desktop/README.md#test).
It renders the native desktop headlessly and checks the in-process C# server,
window settings, telemetry setup, contract controls, dashboard layout editing
and keybind changes against a temporary profile. Synthetic UEX feeds cover
route pricing, hold limits and pickup tracking. The blueprint checks load
the bundled catalogue and exercise shared saves, receipts and shopping
lists without touching the player's data. Mining tests compare signature
matches and laser settings to the bundled tables and 0.2.11 reference
calculations, and exercise refinery timers, log replay and hold persistence.
Auto-read tests simulate HUD readings and repeated terminal visits, including
switching tabs, stopping the reader, correcting timers and deleting orders.
When Windows OCR is available, the tests also recognize a pinned signature
and a refinery card drawn in memory. They never capture the real screen.
Overlay tests cover layout, timing, marker projection, display-info parsing,
device bindings, centre calibration, saved options and the desktop-only
notification bridge. Set `SPOONER_TEST_OVERLAY_WINDOWS=1` in an interactive
Windows session to also exercise an off-screen layered window, including
non-activation, click-through styles, capture exclusion and disposal.
Map tests cover catalogue and telemetry lookup, coordinate transforms,
orbital detours, gate transfers, mission and cargo stops, interactive globe
rendering and marker edits through the local server. Hologram tests load
compressed vehicle and pilot models, verify camera movement, gear placement,
injury highlighting and hull matching, and exercise the dashboard, MFD
and pop-out views. Input routing tests
use a fake keyboard target. Run the desktop suite independently
with `dotnet test tests/SpoonerSystems.Desktop.Tests`. The comparison script
below runs only the server acceptance tests.

## Comparing against the archived Python server

Run both implementations with the same assertions from PowerShell. The script
builds the solution in Release mode and restores your previous environment on exit.
Only this comparison requires the historical Python runtime. Git extracts the
runtime, server and two Python adapters from checkpoint `89f1144` (local tag
`archive/python-0.2.11`) into a temporary directory removed after the run.
Both passes use the same C# game and HTTP fixtures. The original memory and
frame-time hooks are only needed by the archived Python process.

```powershell
.\tests\Compare-Servers.ps1
```

For a normal C#-only run use `dotnet test`. To test a different compatible server
executable, set `SPOONER_ACCEPTANCE_HOST`. The tests start it themselves.

```powershell
dotnet build
$env:SPOONER_ACCEPTANCE_HOST = (Resolve-Path 'src/SpoonerSystems.Server/bin/Debug/net10.0/SpoonerSystems.Server.exe').Path
try { dotnet test --no-build } finally { Remove-Item Env:SPOONER_ACCEPTANCE_HOST }
```

### Host contract

1. Use the working directory (`SPOONER_TEST_ROOT`) for all state. Read and
   write saves in its `data` folder. Use only `SC_GAME_ROOT` for game builds.
   Keep discovery inside the fixture. Never start outbound services or a
   real game process. Read static assets from the temporary workspace.
2. With `SPOONER_TEST_LOG=1`, simulate a running game and tail
   `LIVE\Game.log` under the fixture game root. Otherwise report no running game.
3. If `SPOONER_TEST_TELEMETRY_PORT` is set, connect only to that gRPC port on
   `127.0.0.1`. The fake game can require a synthetic passphrase supplied by
   the fixture's game settings or the link API. Otherwise leave telemetry in
   its initial state.
4. Read synthetic trade data from `uex/<feed>.json` in the workspace.
   If `SPOONER_TEST_SOCIAL_PORT` is nonzero, serve pairing and device requests
   on that additional loopback port using the fixture's temporary devices.
   Use only fixture data for clipboard text, frame timing and memory readings.
5. Bind the dashboard API to `127.0.0.1` on an OS-assigned port. Once listening,
   print and flush `READY <port>` as the first stdout line. Send logs to stderr.
6. Shut down and release files when stdin closes. Exit with code zero within
   five seconds. The tests launch a new process to verify persistence.

## Desktop package updates

Run `./tests/Test-DesktopUpdate.ps1` in PowerShell from the checkout root.
It builds small local ZIP fixtures, checks rejection of incomplete, mismatched and wrong-edition packages,
simulates an HTTPS download, installs a second version and rolls back. It never launches a packaged
executable or connects to an update service.

## Browser telemetry

Run `node tests/browser/telemetry.mjs` from the repository root with Node 22.15+
to check offline startup, old demo preferences, live data and disconnects.
Simulation and guided tour fixtures stay under `tests/browser`.
