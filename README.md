# Spooner Systems · private Avalonia port

This is a private Windows x64 port using Spooner Systems 0.2.16 assets
(`cdea180`). The Avalonia client hosts the C# server in process.
The original project’s [license](LICENSE) and [third-party notices](THIRD-PARTY.txt)
remain in this checkout.

## Run

Install the .NET 10 SDK and run the following command from the repository root.

```powershell
dotnet run --project src/SpoonerSystems.Desktop -c Release
```

You can also use **Start Spooner Avalonia.cmd**. The launcher builds the
Release executable if it is missing. Rebuild after source changes.
Settings and saves default to `%LOCALAPPDATA%\SpoonerSystems.Port\data`.
Use **Systems → Setup** to import selected files from an earlier installation.

For development, close the running desktop and open **Start Spooner Hot Reload.cmd**.
Keep its console open while editing. Supported C# changes apply when the
edited code next runs. Reopen a panel to rerun its setup. Compiled AXAML
and startup changes may require a rebuild. Press Ctrl+R in the watcher
to restart or Ctrl+C to stop watching. Save layout drafts before restarting.

## Publish

Each command creates a new self-contained folder in
`src/SpoonerSystems.Desktop/bin/standalone`. Run `SpoonerSystems.Desktop.exe`
from that folder. Keep the entire folder together.

```powershell
# Standard desktop with the browser dashboard and paired-device client
powershell -NoProfile -ExecutionPolicy Bypass -File .\Publish-Spooner.ps1

# Desktop without the app directory, browser dashboard or paired devices
powershell -NoProfile -ExecutionPolicy Bypass -File .\Publish-Spooner.ps1 -NativeOnly
```

## Install a packaged desktop update

For a release ZIP, add `-Archive` to either publish command. The publisher
prints the file path and SHA-256 checksum. The archive includes the updater
for future releases. Keep a trusted copy of `Update-Spooner.ps1` outside
the versioned folders.

To install without a checkout or .NET SDK, obtain the expected SHA-256 from
the publisher through a trusted channel. Run the updater with a local ZIP
or direct HTTPS URL and the 64-character checksum. Redirects are disabled.
For example, to install the native-only edition from a local file, run

```powershell
$checksum = Read-Host 'Expected SHA-256 from the publisher'
.\Update-Spooner.ps1 -NativeOnly -Destination C:\Spooner -Package .\release.zip -Sha256 $checksum
```

Omit `-NativeOnly` for the standard edition. The updater verifies the hash
before unpacking, checks the edition and required files, then switches the
launcher. A checksum verifies the bytes against the supplied value. It does
not establish who published them. Only use builds from a trusted source.

## Update from a checkout or roll back

After updating your checkout, use the .NET SDK and PowerShell to publish a
new folder and switch the launcher. Close the running dashboard before
starting the new build. Settings and saves stay in the same data directory.

```powershell
.\Update-Spooner.ps1
.\Update-Spooner.ps1 -NativeOnly
```

Open `Start Spooner.cmd` or `Start Spooner-Native.cmd` in
`src/SpoonerSystems.Desktop/bin/standalone`. Each edition keeps a separate
launcher. After two successful updates of that edition, add `-Rollback`
to its command to switch back. Repeat to switch forward. Keep both build
folders for rollback. Use the same `-Destination` if you chose a custom path.

The in-app asset updater does not install native executables.

## Source and resources

- [Desktop guide](src/SpoonerSystems.Desktop/README.md) covers settings,
  instruments, overlays, navigation and controls.
- [Server guide](src/SpoonerSystems.Server/README.md) covers the API,
  game files, telemetry and network settings.
- [Test guide](tests/README.md) covers `dotnet test`, signed updates
  and the optional comparison with the archived legacy server.
- `resources/` contains shared fonts, icons, models, textures, blueprint
  data and voices. Native tables and dictionaries are in `resources/tables`
  and `resources/languages`. The app uses `models/holo` for ship geometry,
  `keybinds/` for defaults, and `server/` for lookup data and the wire schema.
- `app/` contains the browser clients. Both listeners map the original
  asset URLs to the shared files. The old `map-js` and `app-fonts` URLs
  use the same files as `app-js` and `fonts`.
- After changing the bundled map, mining, hangar, salvage, wreck or language modules, run
  `dotnet run --file tools/Extract-DashboardData.cs` and rebuild. This
  extracts data without running JavaScript. Keep the generated files
  in Git so the native build works without the browser sources.

## Original baseline

The local tag `archive/python-0.2.11` points to the pre-cleanup port
checkpoint. Only the optional comparison script extracts the original
Python runtime. The original source, launcher, release manifests and
documentation are available in Git at `00d07e6`. Signed asset updates
continue to use the original release format.
