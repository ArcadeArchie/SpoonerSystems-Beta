# Spooner Systems desktop

This private Avalonia desktop client uses the 0.2.16 data and the in-process
C# server. Its window preferences are independent of the old launcher.

## Start

On Windows 10 build 19041 or newer (x64), double-click **Start Spooner Avalonia.cmd** in the distribution
folder. It starts the Release build and builds it first if missing. After
source edits, rebuild or use this command from the distribution root.

```powershell
dotnet run --project src/SpoonerSystems.Desktop -c Release
```

Building requires the .NET 10 SDK or later. The source launcher uses the .NET 10
and ASP.NET Core 10 runtimes. The desktop starts the C# backend inside the
same process and shuts it down on exit. Only one Avalonia instance runs at
a time. The desktop and standalone C# server share a save directory by
default. Run one at a time or use separate `SPOONER_ROOT` directories.

For a private self-contained Windows x64 build run the following command.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Publish-Spooner.ps1
```

Copy the entire timestamped folder under `src/SpoonerSystems.Desktop/bin/standalone`
and launch `SpoonerSystems.Desktop.exe`. This includes the .NET runtime,
the web dashboard, models, voices and lookup tables. It excludes Python,
legacy launchers and personal saves. Each publish creates a fresh folder.
Append `-NativeOnly` to omit the browser dashboard and device pairing.
The local instrument mirror is provided by the C# server in either package.

## Using the app

- **Flight** includes heading, speed, altitude, vertical speed, fuel, hull,
  shields, pilot vitals and navigation. Scroll down for G-load, boost,
  landing clearance, quantum travel, controls, power, weapons, threat
  indicators, countermeasures, shield faces and active contracts.
- **Ship wheel** on Flight and Ground and **Emotes** on On Foot group
  actions by category. Pinned controls have an amber border. Press Escape
  to close the wheel. The footer tracks total time with live telemetry.
- Use the landing button at the left of the dashboard to open the landing
  instruments. You can pop them out or add the panel to a layout. Under
  **Systems → Display**, choose which tabs show the button and whether the
  drawer opens with gear deployment. A drawer opened by gear closes five
  seconds after touchdown. The view uses telemetry for its diagram.
- **On Foot** shows health, oxygen, nutrition, hydration, body temperature,
  pulse, atmospheric conditions, suit warnings, jurisdiction, injuries,
  equipment, contracts and recent events.
- **Ground** displays vehicle speed in km/h and m/s, G-load, compass, crew
  seat, hull, doors, lights, vehicle power, contracts and navigation.
- **MFD** provides four configurable displays and an annunciator strip.
  Choose a screen from the menu on each display. Selections persist in
  `data/desktop.mfd.json` and sync with pop-outs. Power, flight controls,
  weapon configuration and countermeasures use the same approved actions
  as the Keybinds screen. Hover over a control to see its keyboard binding.
- **Keybinds** has four views. **Dashboard** lists approved quick controls.
  **All actions** lists the full game catalogue for the selected build.
  **Controllers** monitors live inputs. **Profiles** manages XML layouts.
  Without a local game build the editor shows the packaged defaults.
  Choose an input slot in **All actions**, click **Press to find** and use
  the control to filter by the exact binding. Keyboard and mouse bindings
  light up when held. The controller monitor lists matching actions.
- **Contracts** shows tracked progress, deadlines and Game.log objectives.
  Search by giver, objective or reward, filter by category, or pin jobs.
  Expand rewards and waypoints to see item choices, blueprint pools and
  locations. **Find blueprint** opens the reward pool. **Plan cargo** stages
  an editable shipment. Hide and restore affect dashboard visibility only.
- **Cargo** tracks shipments, hold usage and stops. It can also compare
  commodity prices and plan profitable routes.
- **Trade** searches player offers on UEX and keeps a local pickup diary.
- **Blueprints** combines the bundled recipes and Wikelo trades with logged
  receipts, a hunt list, material checklists and faction standings.
- **Mining** identifies signatures, estimates laser settings, tracks rock
  composition and hold contents, and manages refinery orders.
- **Map** explores Stanton, Pyro and Nyx in 3D, plots courses and shares
  saved markers with the web dashboard.
- **Systems** shows performance, connection diagnostics, telemetry settings
  and in-game overlay controls.
  Leave the host blank to use this PC. A local passphrase from the game's
  settings takes precedence over a saved fallback. Saved codes are protected
  with Windows DPAPI. Use a remote host only on a trusted LAN.
- **F11** toggles full screen. **Escape** exits full screen. Position, window
  size, maximization and always-on-top are saved to `data/desktop.json`
  under the C# port's root, normally `%LOCALAPPDATA%\SpoonerSystems.Port`.
- **Open web dashboard** opens the bundled dashboard on this session's local
  port in the default browser. It stays available while the desktop is open.
  WebView-specific host commands are unavailable in an external browser.

The desktop uses an available loopback port by default. The other
[server settings](../SpoonerSystems.Server/README.md) apply, including
`SPOONER_PORT` when specified. Game file edits and remote device access
remain opt-in. The server checks newly copied text for coordinates while
Star Citizen is running.

## Systems

Use **Find a setting** to jump to a matching control. On **Display**, click
a numbered monitor to move the dashboard. **Identify screens** briefly
shows the corresponding number on each physical display.

- **Setup** runs the first-launch guide and discovers game folders. Choose
  the old installation's **data** folder to import individual marker,
  blueprint, command usage and voice preference files. Existing saves
  are skipped. Accounts, connections, custom paths and credentials stay
  in the original installation. Restart to reload imported lists.
- **Voice** starts disabled. Select a bundled voice and output device,
  test sounds or choose local WAV or MP3 overrides per warning. Low flying
  silences terrain and pull-up calls.
- **Display** controls visible tabs, capture exclusion, tray behavior and
  automatic cockpit monitor selection. Use the tray icon to unlock the
  dashboard after enabling click-through. **Unlock instruments** restores
  hidden and click-through pop-outs. Recording software may ignore capture
  exclusion. The flight input overlay is designed to remain recordable.
- **Appearance** in Display provides four presets, editable accent and
  background colors, body font, window opacity and 16 language choices.
  Restart after saving. Native controls use matching entries in the bundled
  dictionaries. Desktop messages include machine-assisted translations.
  Player names, identifiers and external service responses retain their original text.
- **Devices** offers private IPv4 listener selection. Save and restart,
  then enable pairing, scan the address QR and enter the one-time code.
  Use a trusted network because traffic is plain HTTP. Devices start
  read-only. Grant controls individually. The keyboard fallback requires
  the local game in the foreground. Remove a device to revoke pairing.
  Open **PC** on the paired dashboard to see the last selected desktop
  layout and up to 200 cargo jobs. With controls enabled, you can rearrange
  and resize panels, adjust accents, switch tabs and pick up or deliver
  cargo. The first layout backup remains available for 24 hours under
  **Systems → Devices**. Finish local layout editing before making changes
  from a device. Native sync also shares favorites, mining targets, language
  and colors. Restart the desktop after appearance changes.
  For browser layouts and browser-specific lists, choose **Sync with the
  open web dashboard instead of Avalonia** and leave that dashboard open.
  **Open mirror** opens a separate loopback-only browser view. An enabled
  mirror can include location and contracts. It pauses outside visible
  instrument tabs and clears the last image after three seconds.
- **Social** connects to the external Spooner party service only on request.
  You can use a guest name or sign in through Discord or Twitch. Account
  sessions are protected with Windows DPAPI. Manage contacts, invitations,
  parties, pilot cards, assistance beacons and group listings here. Choose
  friends or your organization before sending a beacon. It shares the party
  code and entered location. Organization beacons also use your live shard.
  Group listings can be public, friends-only or organization-only.
  **Orgs** supports search, applications, invitations, recruitment settings,
  member ranks, roles and moderation. Permissions depend on membership.
- **Performance** shows a rolling history of up to 600 readings of game and
  server frame rates, latency and loss, covering about ten minutes. Session
  statistics include low server FPS. A shard change resets the graphs and statistics.
- **Support** checks distribution updates and manages local crash reports.
  Native binaries require a new build. Review diagnostic ZIPs before
  sharing them. Sending a report or attached JPEGs requires a separate
  confirmation.

## In-game overlays

Configure cards under **Systems → In-game overlays**. During play the cards
follow the foreground Star Citizen client area in Borderless or Windowed
mode. Switching away hides them. The windows pass clicks through to the
game and never require focus. Windows capture exclusion is requested for
all cards except flight inputs. Check your recording setup before streaming.

- **Notifications** shows completed refinery orders. **Service reminder**
  is optional. It reminds you to repair, rearm and refuel when contacting
  ATC while landed, or on takeoff after a stop of at least five seconds
  in or near a recent armistice zone. It only reminds you once per stop.
- **Open live social** opens the optional web client. Respond to web
  invitations there and native invitations in **Systems → Social**.
- **Mining alerts** uses [Auto-read](#auto-read). Leave Mining selected.
  A pinned signature shows the best match and flags alternatives. A
  confirmed rock replaces the signature with a break estimate for your
  fitted lasers. Extraction mode clears break advice.
- **Marker guide** follows the marker chosen with **Guide** in
  **Map → Save / edit**, even when another tab is open. Use **Stop guide**
  on the same marker to finish. A named location gives an approximate
  distance. A recent coordinate fix on the same body adds a bearing.
  With flight heading available, a pointer shows the turn and a red pin
  marks the estimated direction. The pin uses the game's vertical FOV
  setting (90° fallback) and estimates pitch from flight motion. It can
  drift during free look, banking and sideways flight.
- To refresh that fix, copy coordinates in game or enable the separate
  **Read display info** option and show the game's position readout.
  During guidance Windows OCR checks the top right of the foreground
  game, compares readings at different scales and discards the images.
  Directional guidance requires a fix less than three seconds old.
- **Flight inputs** shows strafe, pitch, yaw, roll and boost using the
  running build's bindings. It starts off. Enable the out-of-seat option
  to use it without seat telemetry. **Centre sticks** samples the neutral
  position after three seconds. Move the controls briefly, then release
  them. **Reset centres** clears the corrections. These controls affect
  the strip only. Two identical HID products may be indistinguishable.

Mining and flight inputs have independent scale, position and background
fill. Position percentages refer to the centre of each card. Overlapping
cards move down when space permits. Settings and axis centres are local
to `data/desktop.overlays.json` and `data/desktop.centres.json`.

## Cargo and trade

Set your hold size in SCU or select a ship after loading prices. **New load**
adds a shipment. Enter whole SCU including any already aboard or delivered.
When importing a contract, review each draft before adding it. The parser
recognizes English pickup and delivery objectives and can leave fields blank
when the game provides only a partial description. Reopening an imported
contract keeps your recorded progress. It does not update the game log.

Enter an amount before **Pick up** or **Deliver**, or leave it empty to move
as much as possible. **Move to top** changes priority. **Pause** leaves an
empty shipment out of the run. The plan groups stops, unloads before picking
up more cargo and splits large loads across trips. It shows the next 100
stops in priority order. **Plot run** sends the stops to the map for a
course and estimated journey time.

**Load prices** uses the C# server's UEX cache. Choose buy or sell prices,
a one-way trip or a loop of two or three profitable legs. Loops use the
most profitable commodity per terminal pair. Estimates use the full hold
and your optional aUEC budget for each leg, subject to stock and demand.
The best 200 matching routes are shown. Unknown volumes, reports older
than two weeks and illegal goods are excluded from routes by default.
Adding a route puts its shipments in your manifest for manual tracking.

In **Trade**, choose **Load listings** to search offers. **View on UEX**
opens the selected listing in the default browser. **Mark messaged** only
records a local checkmark. **Save pickup** stores the note and local time
in the pickup diary. Leave the time blank to clear it. While the app runs,
the footer shows alerts 15 minutes before pickup and when due. **Collected**
removes the entry. The app stores the diary, cargo and pins separately in
`data/desktop.trade.json`, `data/desktop.cargo.json` and `data/desktop.pins.json`.
These files are independent of browser storage.

## Blueprint progress

Use the type and size filters to narrow the results. For recipes with
quality effects, move the material quality slider to preview the combined
stat changes.

Search by material, maker or item. **Refresh** rereads LIVE blueprint
receipts. A manual ownership choice takes precedence over receipts and
starter unlocks. **My standing** records your rank for mission requirements.
Reported percentages refer to the whole reward pool.

Add a recipe or Wikelo trade to the hunt list and check off completed
slots. The shopping list totals unchecked materials across recipes, using
the first listed choices for alternative slots. Select a material to see
which recipes need it or look up commodity buy prices for SCU ingredients.
Removing a hunt entry clears its checks. Progress uses the server's
`blueprints-kept.json` save, shared with the web dashboard.

## Mining and refinery orders

**Signatures** accepts an RS number from the keyboard or keypad. Select
space or surface to narrow down shared signals. The calculator checks
up to 12 rocks of one ore or 24 other signals. Mixed clusters are guesses.
Clear the number to search by resource or place. The detail panel shows
possible composition, quality values and the top five locations per system.
Star a resource to keep it under **Targets + hunt list**. The list also
includes outstanding mineable blueprint materials. Checking one completes
the corresponding recipe slot, including any alternatives. Use the hunt
list to undo. **Where to mine** in the blueprint shopping list opens the
matching resource. **Sell prices** opens the Cargo price browser.

**Break** uses the ship reported by telemetry when recognized. Select
Prospector, MOLE, Golem or Hyun manually to try another setup. Choose
heads and modules and enable the MOLE seats in use. Enter mass in kg and
resistance as a percentage. Check the red or green option only if the
game has already applied the first enabled head's resistance modifier.
Instability and gadget selection are optional. The estimate assumes full
beam strength and active modules switched on. Range refers to the game's
LASER RANGE gauge. Monitor the charge in game and adjust as needed.

**Rock + hold** records the scanned volume and percentage per resource.
Select the scanned quality if known. **Load** on a row adds its calculated
SCU to the hold. Use the hold's own amount box for a different yield.
**New rock** resets the composition and leaves the hold intact.
**Draft refinery order** copies the non-inert materials to a new order.
Remove them from the hold after unloading.

**Refinery** tracks orders by station, method, ores, time left and notes.
Use **New order** to enter an order manually. Changing just the notes
preserves the original due time. Timers run across tabs while the app
is open and overdue orders are recognized at startup. The Mining tab
counts ready orders. Use **Clear** after collection.

Game.log reports completed orders by station and count. The desktop
matches those notices to orders due within 15 minutes or already overdue
at that station. Extra completions appear as log entries. The game log
does not identify the individual orders or announce their creation.

### Auto-read

Enable **Mining → Auto-read** to use Windows OCR. It starts off and remembers
your choice locally. The reader expects English HUD labels and needs an
installed Windows OCR language. If OCR is unavailable, you can still enter
everything manually.

Keep Star Citizen in the foreground. The reader samples the visible game
client area, masks Spooner windows above it and processes images in memory.
It never saves or uploads screenshots. Keep other overlays clear of the HUD.

- While seated, leave **Mining** selected. Aim at a pinned RS signature
  or hold the scan results steady. Confirmed readings populate **Signatures**,
  **Break** and **Rock + hold**. Resistance colour controls the head modifier.
  A confirmed cargo list replaces the recorded hold. Use **Undo** to revert it.
- On foot at a recognized refinery, open the in-game **Refinement Center**
  and leave the processing cards visible for several seconds. This works
  from any desktop tab. Without live telemetry, leave **Mining** selected
  for either type of scan.
- Two matching reads of the station and countdown create or update an
  order. The reader adds the order number, ores, quality and yield when
  legible. It skips uncertain timers and allows an extra minute if the
  terminal omits seconds. **Ores unread** means the timer was confirmed
  but the ore list needs another scan or manual entry.
- Review the result in **Refinery**. You can set the method, add notes and
  correct the timer or ores. Saved corrections survive further scans.
  Deleting a scanned order suppresses repeat imports of that card.

The desktop stores recent scans, targets, fittings, inventory and work
orders in `data/desktop.mining.json`, `data/desktop.mining-lasers.json`,
`data/desktop.mining-hold.json` and `data/desktop.refinery.json`. These
are local saves. Blueprint progress is shared with the web dashboard.

## Navigation map

Drag to rotate, right-drag or Shift-drag to pan and use the wheel to zoom
toward the pointer. Double-click a planet or moon to open its globe.
**Focus** centers the selection and **System** resets the view. Search by
name across systems or clear the search to browse the current view.
Service filters sort by direct distance when a start is available.

Toggle **Clouds** and **Models** independently. Zoom in to see stations,
outposts and the terraformer beams on Nyx 1. Models appear enlarged for
visibility. Select a supported site or Nyx 1 and choose **Inspect 3D** to
rotate and zoom its model. **Back to map** returns to the planner.

Select a location and choose **Set start** for manual planning. **My position**
uses the game location as the start and **Follow** keeps the camera on it.
**Reported area** means a named location from telemetry or Game.log. A
**Coordinate fix** uses newly copied game coordinates in a known system for
up to 90 seconds, expiring on a subsequent jump. **QT target** focuses the
reported quantum destination when it matches the catalogue.

Select a destination and choose **Route**. **+ Stop** appends in visit order.
Choose a quantum drive to update the estimate, then select a leg in **Course**
to see its destination. **Undo** removes the last stop. **Plot course** in
Contracts, **Plot run** in Cargo, **Map pickup** and **Plot diary** in Trade,
and **Map** on a refinery order open the same planner. Without a known start,
the first matched stop becomes the origin. Check the status for unmatched stops.

**Optimize** tries to shorten travel time for 2–24 stops. It can change
the final destination and put deliveries before pickups. Review the order
before flying. The planner keeps the existing order if it finds no improvement.

For a local game, close chat before selecting **Location check**. Spooner
focuses the game and types `/showlocation`. Signed-in beta testers can use
**Report missing location** to preview a name and coordinate fix. Only
**Submit location report** sends that report to the party service.

The planner checks line of sight against spherical bodies at planning time,
using orbital markers, climbs and paired gates where needed. Estimates include
drive acceleration, spool and cooldown, assume 90 seconds per gate and use
0.9 km/s with a 20-second minimum for manual legs. Terrain, traffic, fuel,
landing time and in-game quantum target availability can change the trip.
The map gives guidance only and sends no flight commands.

Click bare ground on a globe to pick a point on the reference sphere, or
select a site or coordinate fix. Choose **Save / edit**, enter a name and
notes, and save. Select an entry under **Saved markers** and return to
**Save / edit** to rename, guide to or delete it. Marker changes use the
same local server and save as the web dashboard. The drive selection is
stored in `data/desktop.drive.json`. The current course lasts for the session.

Sending a marker to the party sends its code to each other member with a
Social ID. For an active danger report on your shard, choose **Still there**
or **Gone** to update the service. **Dismiss** closes the prompt without
sending a response.

## Live instruments

Without telemetry, the dashboard stays in standby. Game log data remains available.
Missing readings show a dash. Vehicle commands require live vehicle data
and are disabled during layout editing, on foot and in EVA.
Enable **Auto page** to follow transitions between Flight, On Foot and
Ground. Manual selection holds until the activity changes. MFD, Custom,
settings and the layout editor remain under manual control.

The landing diagram adjusts its scale as clearance changes. The 2s marker
projects the current vertical speed two seconds ahead. Time to ground assumes
constant vertical speed and level terrain. Held radar and landed states
suppress the projection. The source label distinguishes estimates, held
readings, pad and radar readings. Shield sectors
follow the reported face order. Diagnostics uses hull and warning data.
Sightings shows recent log entries, and Comms shows call sign, shard and
last logged ATC contact. The server has no live target, scan, party roster
or radio feed. The target slot indicates that the feed is unavailable.

## Native holograms

The default Flight and Ground dashboards include **Ship hologram**.
On Foot includes **Pilot hologram**. For existing layouts use **Edit layout**,
choose the hologram under **Add panel**, then **Save layout**. You can also
select either view from an MFD menu or right-click a panel to pop it out.

Drag to rotate and scroll to zoom. Ship holograms inside the compass
stay centered, including during Shift-drag. Other views support Shift-drag
to pan and zoom toward the pointer.
Double-click or choose **Reset** to restore the camera. Each view has its
own camera and model selection for the session.

- **Follow vehicle** matches the reported vehicle class or name. If an exact
  variant is missing it tries a related hull and displays its model ID.
  Banking and pitch are estimates from heading changes, speed and vertical
  speed. Pick a vehicle from the list to inspect a stationary model.
- **Loadout** shows the pilot with available armor, helmet, backpack and
  weapons reported by Game.log. Items with missing meshes or attachments
  are listed in the status tooltip. Hand positions use a fixed carry pose.
  **Body** and **Skeleton** expose injured areas in red even when armor
  covers them. The Personal status panel gives the injury tiers.

Models load from `models/holo` and `resources/pilot` under the distribution
directory. The desktop uses Alimer.Bindings.MeshOptimizer for native mesh
decoding and simplification, then draws the 3D geometry with a CPU depth
buffer. No game files or downloaded models are needed for model inspection.

## Customize the dashboards

Flight, On Foot, Ground, MFD and Custom each keep separate layouts for wide, screen, square
and tall windows. The window width divided by its height determines the shape.
The thresholds are 2.4, 1.25 and 0.8. The editor keeps the starting shape
until you save or cancel. Under **Custom**, use **New page** for another named
dashboard. Select a saved page from the list and use **…** to rename or delete
it. Deleting a page removes all four layouts for that page after confirmation.

**Ship hologram** shows a rotating compass around the model. The inner
arcs show shield levels in reported face order, starting at the top and
continuing clockwise. They stay fixed when you rotate the model. Amber
indicates less than 30% and a red mark indicates a depleted face. The arcs
disappear when individual levels are unavailable. Keep **Shield faces**
for exact percentages and controls, or hide it to free more space.
Flight and Ground layouts that previously had both panels now have an
open slot in manual mode. Use **Add panel** to restore a separate Heading dial.

Right-click a dashboard panel to resize it, change its accent or hide it.
These changes open the layout editor. Choose **Save** to keep them or
**Cancel** to undo the draft. Right-click also works while editing.

Select **Edit layout** and drag a panel onto another to reorder it. With
**Auto arrange** enabled the editor places panels into the first available space.
Dropping a panel into an empty space large enough to hold it turns off
**Auto arrange** and keeps the other panels in place. You can also switch
it off before dragging to choose a specific grid position. Overlapping panels
move down. **Fill gaps** stretches panels into nearby empty cells in manual
mode. Drag a lower right corner to resize, or adjust width and height
with the W and H controls. Choose an accent from the color list. Select
**Hide** or **Add panel** to change the panel set. All instrument panels,
including the four MFD slots, can be placed on any dashboard. Existing
Flight layouts stay intact. To use the expanded default layout, select
**Edit layout**, **Reset** and **Save layout** on Flight.

**Save layout** persists the draft in `data/desktop.layout.json`. **Reset**
affects the current shape. **Reset all** restores defaults across all pages
and shapes and retains the page names. **Cancel** or Escape discards the
draft, including either pending reset. The old single-board format loads as
Flight on the Screen shape. Browser layouts stay independent.

## Instrument windows

Right-click a panel outside the editor and select **Pop out**. The original
stays on the dashboard. Right-click another panel to group it with that
window. In a group, right-click to separate or remove a panel. A group
reflows as you resize its window. Use **Displays** to move a window to a
monitor and **Always on top** to pin it. Close an instrument window to
discard its group. Windows left open when the main window closes are saved
to `data/desktop.panels.json` and restored at startup.

## Send actions and edit keys

Choose **Send action** in Keybinds, or add **Quick controls** to Flight.
Select up to six favorites from Keybinds. Favorites are saved in
`data/desktop.favorites.json`.

The client uses the game API for advertised actions. If the game declines an
action, it won't retry with a key. For other actions, Windows keyboard input
requires a local game, the matching executable and an up-to-date binding
without a dashboard conflict. The app can return focus from its own window
to the game. It checks foreground ownership again before pressing each key.
Sending an action doesn't require permission to change game files.

Editing requires an existing game profile and the server's
`SPOONER_ALLOW_GAME_WRITES=1` setting. Review [the server settings](../SpoonerSystems.Server/README.md)
before enabling it, as it also permits telemetry configuration cleanup.
Close the game, choose the build and action, then select **Record keys**.
Press up to two modifiers and a key. **Unbind** clears a binding and
**Use default** removes its override. Nothing is written until you choose
**Apply change**. The server checks the profile timestamp and backs up the XML.

For the full editor, switch from **Dashboard** to **All actions**. Search by
action, map, category or assigned input. **Conflicts** compares the selected
input within each map and activation mode. The full editor also accepts a
single modifier released on its own. Only Dashboard actions can be sent.

Choose Mouse, Gamepad or Joystick 1–8 under **Input**. Select the game slot
yourself, using the product name from the active profile when available.
Recording takes the first qualifying input and stages it for that slot.
For a mouse, click or scroll inside the highlighted area. You can also enter
an input name or chord such as `maxis_x`, `shoulderl+a` or `button12` and
choose **Stage input**. Review it before applying. Joystick changes preserve
the other slots for that action.

**Controllers** shows live axes and held buttons. Windows Raw Input covers
HID joysticks, throttles, pedals and generic gamepads. For standard Gamepad
recording, use an XInput device. A pad exposed through both APIs may appear
twice. Generic HID inputs can be recorded as joystick controls. Monitoring
is active while the view is selected or while recording a controller input.

## Profiles

Select an exported profile or open an XML file up to 4 MiB. **Install copy**
saves a sanitized external profile in Mappings. **Export** creates a new file
from your current assignments. **Restore original bindings** uses the first
XML kept by the server for this build.

Review the source devices and redirect or skip joystick slots before importing.
Merge replaces the bindings of matching actions, including other devices on
those actions. Replace clears all action maps and updates matching device
options. Both require confirmation. Automatic assignment is a separate
operation covering all detected builds. It can queue until the game closes
and recalculates the assignments before writing.

## Scanner training and navigation reports

Enable **Ask about unread tags** in Mining to review a cropped scanner
reading. Check the digits before teaching it. Unlisted values require
confirmation. Skip pauses prompts for ten minutes. Up to 30 learned
samples are stored in `data/scanner-learned.txt`. Reset training clears
these samples and preserves the prompt setting.

The map can create and import full `SPOON-` codes offline. Short codes
require a lookup. Sending a marker shares its position, name and note
with the chosen friend. The map shows daylight information for supported
surface locations and records a recent known position on death when available.
Fetch danger reports manually or enable one-minute polling for the current
session. Posting shares a named location, pilot name and shard with the
online service. Only active reports for the current shard are shown.
Reports within 30 km of the current position or a quantum destination can
trigger a warning. A named area is less precise than a coordinate fix.

## Verification limits

The automated tests use a mock social service. OAuth providers, live
organization permissions and real invitations depend on the deployed
service. Confirm audio output, tray recovery, capture exclusion, pairing
and in-game keyboard delivery on the target Windows installation.

## Test

```powershell
dotnet test tests/SpoonerSystems.Desktop.Tests -c Release
```

The desktop tests use Avalonia Headless and Skia, synthetic readings, a
temporary game log and an isolated in-process server. Set
`SPOONER_TEST_SCREENSHOTS` to an existing directory to save test renders.

## Hangar, Salvage and Deck

Hangar saves four local fits per ship. Existing plans appear in Fit 1.
Choose components, quality, missiles and compatible modules, then compare
with factory equipment or another ship's fit. Select a hardpoint pin on
the model to expand its slot when the model provides a matching attachment.
**Find blueprints** searches for the parts on the shopping list.
**Restore stock** resets the selected fit. Native fits are independent of
browser storage.

**Set active** chooses the fit used by Salvage. Module changes in Salvage
also update that fit in Hangar. **Follow salvage contract** selects a
recognized wreck from the contract text. Check the target before relying
on the whole-wreck estimates for RMC, construction material and depot trips.

Deck supports favorites, salvage seat filters and separate windows via
**Pop out group**. Bound actions use the active Keybinds profile. Extra
controls such as emotes require the Game API. Press eject or jettison
again within 3.5 seconds to confirm.

Under **Systems → Display**, Lite mode replaces 3D instrument panels with ship
status and equipment readings and hides the Hangar model. The navigation map
is unchanged. Low boost and depletion can be muted individually in voice settings.

## Organizations and party sharing

Open **Edit reporting structure** to view the chart. Scroll or zoom to
find a member or branch. Select its card, enable **Pick new leader**, then
select the new leader's card. Alternatively, use the two lists and **Move
under…**. Changes stay local until you select **Save chart**. A move under
one of the selected member's own reports is blocked. Faded cards represent
members outside the chart.

In **Org**, members with the required permissions can edit reporting lines,
manage goals and rank rules, review promotions and sign-offs, and configure
Discord webhook events. Testing a webhook sends a real message. Sharing
a map marker with an organization posts it to its log and may also relay
it to Discord. The native client does not automatically share contract totals.

Members with diplomacy permission can request and respond to alliances
and manage hostile organizations. Ending an alliance or marking an
organization hostile requires confirmation.

Use the operations calendar to schedule recurring events, RSVP and check
the role and standby lists. Scheduled party requests arrive 15 minutes
before the event. Confirm hosting in the inbox or enable automatic hosting
for this session. Hosting invites attendees to your current party or starts
a new one if you have none.

Party leaders can assign squads and make invitations leader-only. Send
quick messages to the party or a pilot. Mark yourself away manually or let
Windows inactivity set your status after five minutes.

Party telemetry is opt-in for each party. It includes your ship, crew role,
named location, shard, speed, flight mode, hull and shield readings when
available. Crew sharing a ship appear together with its hologram. Party
pins mark recognized locations and may differ from the pilot's exact position.
