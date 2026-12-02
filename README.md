# OpenHW

HWiNFO64-style hardware monitor for Ubuntu (GNOME) and Windows 11: a sensor status window, per-sensor tray icons and
a floating desktop widget of sensor tiles.
Design references are in [`reference/`](reference/) (HWiNFO64 v8.54 captures).

Built with Avalonia 11 / .NET 8. Self-contained: the sensor code started as a copy of openfan-linux's read paths and
its fan control is ported from OpenFan's (owner: "OpenFan is our code"), but it all lives here — OpenHW never depends on
openfan-linux being installed, and now replaces it.

## Download

Ready-built packages from the [latest release](https://github.com/russellmm/OpenHW/releases/latest). These links
always download the newest version; its number and changes are on the release page and in [CHANGELOG.md](CHANGELOG.md).

| System | Download | Install |
|---|---|---|
| Ubuntu (GNOME), x64 | [openhw_amd64.deb](https://github.com/russellmm/OpenHW/releases/latest/download/openhw_amd64.deb) | `sudo apt install ./openhw_amd64.deb` |
| Windows 11, x64 | [openhw_win-x64.zip](https://github.com/russellmm/OpenHW/releases/latest/download/openhw_win-x64.zip) | Unzip to a folder and run `openhw.exe` |

On Windows, the readings and controls that need the OpenHW Helper service (BMC, Super I/O, fans, power limits) need
two more steps:
1. Install [PawnIO](https://pawnio.eu/).
2. Run `openhw-helper.exe --install` once from an elevated prompt in that folder. This registers the service from
   where the exe is.

To update, stop the OpenHW Helper service and OpenHW, replace the files, then start them again. More details are in
[docs/windows-port.md](docs/windows-port.md).

## Install

As a Debian package (app and root helper together, system-wide), from a download above or built from source:

```bash
packaging/build-deb.sh                                   # builds dist/openhw_<version>_amd64.deb, no root
sudo apt install ./dist/openhw_<version>_amd64.deb
```

The package installs the app in `/usr/lib/openhw`, `/usr/bin/openhw`, the menu entry and the `openhw-helper`
service, creates the `openhw` group and adds the installing user to it (reboot once after the first install). It
replaces a helper installed earlier with `install-helper.sh`. Remove with `sudo apt remove openhw`.

For a quick per-user build while developing:

```bash
packaging/install-app.sh
```

This one publishes a Release build to `~/.local/lib/openhw` (on the system drive, so it runs without the source tree),
links `~/.local/bin/openhw`, and adds an "OpenHW" entry with icon to the app grid. No root; re-run to update.
Drive health also needs the root helper — see [Root helper](#root-helper).

## Build and run from source

```bash
dotnet build
dotnet src/OpenHW.App/bin/Debug/net8.0/openhw.dll
```

## Tray icons

`src/OpenHW.App/Tray/` implements the StatusNotifierItem and dbusmenu D-Bus interfaces directly, so each
icon is a picture we draw (value on a colored tile, like HWiNFO). GNOME shows them through the
`ubuntu-appindicators` extension. Each icon has its own session-bus connection. Which sensors get icons, and their
colors, are chosen in **File → Tray Icons…** (as many as you like; default one CPU-temperature icon on red); tray sensors stay
live even inside collapsed groups. **Large tiles** (on by default, Tray Icons → "Large tiles") draw the value at panel
text size on a wider tile in its color — written as small SVG files that GNOME's AppIndicators shows at their own
size; turn it off for the classic 22 px squares. Digits are drawn in a narrow bold face sized to the tile, followed by a short
unit when there is one — ° for temperatures (full size, "32°"), a small W, V, A or % ("55W", "87%"); other units
(MHz, RPM, MB…) are left off because the values are already shortened ("4.5k"). **Show units on the tiles** in Tray
Icons turns units off for all icons. Tiles stay square: GNOME's tray fits every pixmap icon into a square, so a wider
tile would only be shrunk (wide images work only for icons loaded from files, which would mean a new PNG per poll).

Each icon's right-click menu starts with its sensor: the reading, min/max/average, the device it belongs to and a
plain-language explanation — then **Move left** / **Move right**, **Remove from tray** and a **Color** submenu
(presets; a custom color shows ticked, and **Custom color…** opens Tray Icons). The info lines update in place
(dbusmenu `ItemsPropertiesUpdated`), so an open menu or submenu stays open. Icons appear in the panel in the Tray Icons window's
order, top = leftmost: GNOME's extension inserts each new icon left of the previous ones, so OpenHW registers them
last-first. On GNOME the icon size is the extension's `icon-size` setting (22 px on the workstation).

**Hover details.** The same information is the icon's tooltip (the SNI `ToolTip` property, re-sent after every
poll). KDE shows it on hover by itself; GNOME's AppIndicator extension never shows tooltips, so OpenHW ships its own
small GNOME Shell extension, `openhw-tray-hover@russellmm.github.io` (`packaging/gnome-extension/`, installed by the
.deb in `/usr/share/gnome-shell/extensions`). It finds OpenHW's icons in the panel (SNI ids `openhw-tray-*`), and
after a short delay shows the tooltip under the icon — the reading, min/max/avg, device and full explanation —
updating live while the pointer stays and hiding when the icon's menu opens. Turn it on or off with **File → Tray
Icons… → Hover**; the checkbox is GNOME's own extension state (the Extensions app shows the same switch). On Wayland,
GNOME only finds a newly installed extension at login, so after the first install it needs one logout/login; ticking
the box before that makes it start on at that login.

Every sensor row's tooltip in the main window also starts with what the reading means and when it matters
(`SensorExplanations`), before its source and id.

`Tmds.DBus.Protocol`'s `MessageWriter` is a `ref struct`: any helper that writes to it must take it by `ref`,
or its output is silently lost and the bus disconnects the app for sending a malformed reply.

## Desktop widget

OpenFan's desktop overlay, brought into OpenHW (1.1.0) with the same layout, on Linux and Windows alike
(`src/OpenHW.App/Widget/SensorWidget.cs`). It is a borderless panel of colored tiles, one per chosen sensor, each with
its name on top and the value below. The text color is picked from the tile color so it stays readable.
- **File → Widget Icons…** (also in the tray menu, the widget's own right-click menu and a sensor's **Widget
  settings…**): the tiles (sensor, color, order; click a name to rename the tile, clear it for the sensor's own name),
  show/hide, **tiles per row** (1 … n, or all in one row), **size** (XSmall / Small / **Normal** / Large / Huge,
  OpenFan's scales of a 132 × 58 tile), opacity (30–100 %), names on or off, **always on top** and **lock position**.
  The same searchable sensor list as Tray Icons; Enter, double-click or **Add to widget** adds a sensor. Colors are
  the presets plus your custom colors from Tray Icons.
- A sensor row's **Add to widget** / **Remove from widget** does the same from the main window.
- On the desktop: drag the widget anywhere (unless locked). Right-click for tiles per row, size, opacity, names,
  always on top, lock, **Reset position (top-left)**, Show Sensors and **Hide widget**. Double-click opens the sensor
  window. It never takes the focus and has no taskbar button.
- It reopens where you left it (`WidgetX/Y` in settings), pulled back onto a monitor that still exists. On GNOME it
  re-applies that place a few times after appearing, because GNOME moves borderless windows after mapping them.
  Shutdown, logout or Alt+F4 only hide it until the next start (1.1.1). Only **Hide widget**, the Widget Icons
  checkbox or the tray menu's **Show/Hide Widget** keep it hidden.
- Values follow OpenFan's rules: whole numbers for W, temperatures, RPM and %, at most one decimal otherwise, "—" with
  no reading. The widget's sensors stay live while their groups are collapsed or the window is hidden. Hovering a tile
  shows the reading with min / max / average.

## Settings and tray icons

**File → Settings** (also in the tray menu), saved in `~/.config/openhw/settings.json` and applied at once: poll
interval (1–10 s, default 2 s) and start at login (a freedesktop autostart entry, `~/.config/autostart/openhw.desktop`,
optionally with `--tray` to start with only the tray icons). If another tool has put its own launcher in that
entry — e.g. a wrapper that starts OpenHW in a particular systemd slice — OpenHW
keeps it: the box only turns the entry on or off (`X-GNOME-Autostart-enabled`/`Hidden`), and Settings names the
command. **Restart OpenHW now** works under such a launcher too: when OpenHW runs as a systemd user service, a
small waiter starts the same unit again (same name and slice) once the old one has stopped. OpenHW runs once per
session: a second launch (app grid, or the command) shows the running window and exits.

- **Pause sensors while the window is hidden** (off by default): while the window is hidden or minimized, only
  sensors in the tray, with an alert, being logged or with a graph open are read — as if every group were
  collapsed. Your expanded/collapsed layout is unchanged; when the window comes back, the other rows are gray for one
  poll and then live again. Their minimum, maximum, average and graph history skip the hidden time (HWiNFO keeps
  everything running, hence off by default). It saves the most when groups are left expanded.
- **Window scale** (default Automatic): Automatic follows the desktop — on GNOME, the display scale times the text
  scaling factor (GNOME publishes it to X11 apps as `Xft.dpi`). A fixed 100–400 % sizes every OpenHW window, menu and
  dialog instead. It applies when OpenHW starts, so a **Restart OpenHW now** button appears next to it after a
  change. (OpenHW sets Avalonia's `AVALONIA_GLOBAL_SCALE_FACTOR` / `AVALONIA_SCREEN_SCALE_FACTORS` for itself; with
  Automatic, ones you export yourself still apply.)
- **Draw windows in software (no OpenGL)** (off by default, applies at the next start): OpenHW doesn't load the GPU
  driver's OpenGL libraries. Measured 2026-10-24 with the window open: 293 → 228 MB resident, about 0.8% more of
  one core while a window is visible (nothing extra while hidden).

**Memory**: OpenHW sets three .NET runtime options for a smaller footprint — TieredPGO off and GC conserve-memory
(in the runtimeconfig), and a 4 MB gen0 allocation budget (`DOTNET_GCgen0size`; the launcher re-executes itself
once to set it, since the runtime reads it only from the environment — set the variable yourself to override, `0`
for the GC's default). Measured 2026-10-24: 322 → 293 MB resident, 219 → 187 MB private, no extra CPU.

**File → Tray Icons…** (also in the tray menu and a sensor's **Tray icon settings…**) has its own window: the icons —
sensor, color and order (↑ / ↓ = left / right in the panel) — the **custom colors** (add by hex code, `#1E90FF` or
`1e90ff`, or with **Pick…**, a color dialog with a hex field kept in step with the wheel; offered after the presets in
every icon's color list and tray Color submenu, labelled with their hex; ✕ removes one, icons using it keep it), and
a searchable sensor list: every word typed must appear in "Device › Sensor" ("gpu power", "6000 temp", "fclk");
Enter or double-click adds. Sensors already in the tray are grayed "(in tray)" and can't be added twice. **Show
units on the tiles** and **Hover** turn the tiles' units and the hover details on or off (see Tray icons).

## Sensors

`src/OpenHW.Hardware` has one engine per sensor suite (`ISensorEngine`), each with its own discovery and reads:

| Engine | Source |
|---|---|
| `HwmonEngine` | /sys/class/hwmon via libsensors (sysfs fallback): Super I/O, k10temp, HSMP power, SPD5118, NVMe and NIC temps |
| `HsmpEngine` | AMD HSMP platform device (no root): FCLK, MCLK, core clock limit, active frequency limit and its source, C0 residency, DRAM bandwidth, PROCHOT |
| `RaplEngine` | RAPL package and core energy → power, through openhw-helper (`rapl`; the counters are root-only) |
| `DimmEngine` | Per DDR5 DIMM: TS0/TS1, PMIC rails (VDD, VDDQ, VPP, 1.8 V, 1.0 V, VIN), power, alarms — helper `ddr5` (SMBus) |
| `BmcEngine` | The board management controller over IPMI (`/dev/ipmi0`, root-only), through openhw-helper (`bmc`): the BMC's threshold sensors under the board's names — voltage rails, CPU/LAN/PCIe-slot/DIMM temperatures, every fan header, PSU readings |
| `BoardVrEngine` | A known board's PMBus VR (TRX50-SAGE: Infineon XDPE19283B, memory controller rail) — helper `vr` (SMBus); none mapped on the WRX90E-SAGE SE yet |
| `NvidiaEngine` | NVML: temps, fans, power, clocks, load, memory, video clock, PCIe link/throughput, encoder/decoder, P-state, limiters — runs in openhw-helper; the window gets it through `HelperGpuEngine` (`gpus`, `gpuread`) |
| `NvmeEngine` | NVMe SMART health and live activity |
| `EdacEngine` | Memory-controller corrected/uncorrected error counts |
| `SystemEngine` | Memory/swap, pressure stall info, load average, per-core clocks and usage, C-state residency |
| `NetworkEngine` | Download/upload rate and totals per physical interface |

`src/OpenHW.App/Sensors/SensorHub.cs` samples every engine once per poll (2 s by default); the window and tray share
that sample. The engines are read-only; writes (caps, power limits) go through the helper.

Super I/O inputs are named per board (`BoardProfiles`): on the Pro WS TRX50-SAGE WIFI A the voltages, temperatures
and fans carry HWiNFO's names, and on the Pro WS WRX90E-SAGE SE the names its BMC uses (matched against the BMC's
own readings) — evidence in [docs/board-profiles.md](docs/board-profiles.md).
Open-pin inputs HWiNFO doesn't list are hidden; mappings still inferred are flagged in their tooltips.

NVMe SMART needs root, so `NvmeEngine` reads it through OpenHW's own helper (below); without it, drive health
rows stay empty and everything else keeps working. RAPL package and core energy also come through the helper;
effective clocks come from the kernel's APERF/MPERF average (no root). Not read: per-core power (MSRs, would need
CAP_SYS_RAWIO in the helper).

**DIMMs and the board VR** are on the SMBus (`/dev/i2c-N`, root-only), so they come through the helper too. Each
DIMM is its own group, as in HWiNFO: the hub temperature (spd5118, no root), then TS0/TS1 and the PMIC. The helper
only uses buses where the kernel's spd5118 driver has bound a hub, and DDR5's fixed offsets from it (PMIC 0x48+n,
TS0 0x10+n, TS1 0x30+n). The PMIC's rail voltages need its ADC channel selected (register R30); that is the one
register OpenHW writes, only on a PMIC whose vendor id matches what the module's SPD declares, and it is put back
after each sweep. The board VR is read with PMBus reads only, after its IC_DEVICE_ID matches the board profile; its
PAGE is never changed. `tools/smbus-probe/` holds the one-time, read-only scripts that found these devices.

## Menu and shortcuts

The main window has a menu bar — **File** (Hide Window Ctrl+W, Start/Stop Logging…, Alerts…, Tray Icons…, Widget Icons…,
Hardware Check…, BMC Status & Event Log…, BIOS Setup…, BIOS Settings from the BMC…, Sensor Settings…, Settings…,
Exit Ctrl+Q), **View** (Expand All Ctrl+E, Collapse All Ctrl+Shift+E, Show Hidden Sensors, Unhide All
Sensors, Layout Settings…, Reset Min/Max/Average Ctrl+R), **Power** (the power profiles, CPU Frequency… Ctrl+F,
Power Limits… Ctrl+L, Fan Control…, GPU Lending…) and **Help** (About). New features get a menu entry first. The footer is HWiNFO's bar: expand
all and collapse all on the left; the time since the last reset, reset Min/Max/Average (clock), settings (gear) and
close on the right — power controls are in the Power menu and the tray menu only.

The **gear** opens **Sensor Settings**, laid out like HWiNFO's (General, Layout, Customize, Tray Icon, Alerts; OSD,
OSD (RTSS), Logitech LCD and HWiNFO Gadget grayed "To be implemented"); its **Main Settings** button opens
**Settings** (General / User Interface, Safety, SMBus / I2C, Driver Management; License Management grayed). What OpenHW
already had is connected (0.19.0): Polling Period, the Layout, Customize, Tray Icon and Alerts tabs' per-sensor items,
Auto Start / Minimize Main Window on Startup, and openhw-helper's status under Driver Management. The Layout tab's groups
collapse and expand (▾ / ▸, double-click, ← / →; **Collapse All / Expand All**) so groups are easy to reorder. 0.20.0 adds
switches for things OpenHW always did — Row Shading, Highlight changing values, Show ToolTips, Show columns, Change
Item Color, Validate Window Positions — plus Always On Top, Average last N samples, and Enable NVML / SMBus Support /
S.M.A.R.T. Support to turn OpenHW's GPU, DIMM/VR and NVMe health readers off. File → Sensor Settings… opens it too. They are the same
settings as in File → Settings, File → Tray Icons…, View → Layout Settings…, File → Alerts… and the row menu, saved at
once, and a change in either place shows in the other. The rest of the two dialogs is layout only so far (OK and
Cancel just close); more gets connected one item at a time, and the older windows stay until it's all there.

Right-clicking a sensor row opens HWiNFO's sensor menu, item for item:
- **Show Graph** — a live window per sensor with its last 30 minutes (OpenHW keeps that history for every sensor it
  reads; unread stretches are gaps) and Current/Min/Max/Average.
- **Add to tray / Remove from tray**, **Tray icon settings…**.
- **Add to widget / Remove from widget**, **Widget settings…** — the desktop widget (see Desktop widget).
- **Disable / Enable monitoring** (Del / Ins) — the sensor isn't read and its values go blank (a tray icon or open
  graph keeps its own sensor live).
- **Rename** (F2) — your name everywhere the sensor appears; the tooltip keeps the original.
- **Hide** (Shift+Del) — View → **Show Hidden Sensors** brings hidden rows back marked "(hidden)" (right-click →
  Unhide), View → **Unhide All Sensors** clears them.
- **Enable / Disable Logging** — which sensors the next CSV log includes (opt-in: none until you enable them).
- **Layout settings…** — opens View → Layout Settings with this sensor selected (below).
- **Customize values…** — label, unit, multiplier, offset and decimal places for this sensor (below).
- **Alert settings…** — see [Alerts](#alerts).
- OSD, OSD (RTSS) and LG LCD settings are grayed "To be implemented" (Windows-only in HWiNFO).

These choices are kept in `~/.config/openhw/sensors.json`.

**Layout Settings** (View menu, or a sensor's **Layout settings…**) is HWiNFO's Layout tab: every group and sensor
with its Monitoring state, **Monitoring** / **Show** checkboxes for the selected sensor, and the order — ⤒ ↑ ↓ ⤓ move
a sensor within its group, or a whole group among groups. Hidden sensors are listed below (select one and tick Show
to bring it back); Rename… and Customize values… act on the selection; **Restore Original Order** goes back to
OpenHW's order. Groups collapse and expand (▾ / ▸, double-click, ← / →; **Collapse All / Expand All**), so a group moves
up or down without scrolling past every sensor. Per-core rows follow their parent row. A sensor or group that appears later (a new drive, a driver
update) keeps OpenHW's place for it.

**Customize values** (a sensor's **Customize values…**, or the button in Layout Settings) shows the sensor as
reading × multiplier + offset, in a unit and with decimal places of your choice ("Automatic" keeps OpenHW's) — e.g.
°C to °F: unit °F, multiply by 1.8, add 32. The dialog previews the current reading. The customized value is used
everywhere: the window, graphs, tray icons and menus, CSV logs and alert thresholds (an alert's threshold is in the
unit shown, so check alerts after changing a sensor's scale). Unlike HWiNFO, "Multiply by" really multiplies and
takes either decimal separator. Yes/No, P-state and link-width readings can't be customized. **OpenHW's values**
resets the dialog.

**CSV logging**: File → **Start Logging…** asks where to save (default `~/Documents/OpenHW/openhw-<date>-<time>.csv`)
and writes Date, Time and every sensor you enabled logging for (still monitored), in window order ("Device: Sensor [unit]"), one row per poll,
flushed as it goes; the footer shows "● Logging". Logged sensors are read every poll while logging. File → **Stop
Logging** ends it.

**Columns and window**: drag a column header's right edge to resize the column everywhere (double-click it for the
default width); long names trim with "…". Column widths and the window's size, position and maximized state are
saved in `~/.config/openhw/view.json`.

## Hardware Check

**File → Hardware Check…** answers "did OpenHW notice the new hardware?". Linux loads the kernel drivers by itself
at boot (udev); what OpenHW adds is knowing what each sensor is, and remembering your choices per sensor. The check
shows:

- **What changed** since OpenHW last saw the machine: motherboard, BIOS, CPU, memory size, BMC, sensor chips, GPUs and
  drives (added, gone, or moved to another PCIe slot). OpenHW keeps a snapshot in `~/.config/openhw/hardware.json`;
  **Save as current hardware** updates it.
- **Saved settings for sensors that aren't here**: tray icons, alerts, logged, renamed, hidden and customized sensors
  whose sensor is gone — with the sensor it most likely became (★: same name family and kind, e.g. the old board's
  "Water Pump+" → the BMC's W_PUMP+, or a drive's temperature by drive identity), **Move** or **Remove**.
- **What OpenHW can't fully read here**, with the fix where there is one: a BMC whose kernel driver isn't loaded, an
  openhw-helper too old to read it, DIMMs only the BMC can see, a board without a Super I/O profile (raw `in0…` pin
  voltages), no known board VR, a GPU Lending card that isn't in the machine any more — and, as a plain note, a BMC
  whose Redfish service answers this PC without a password.
- **BIOS settings changed** since the snapshot ("Enable Hibernation: Disabled → Enabled"; the first 12, then a
  count), from what the BIOS publishes to the BMC (Setup → Publish HII Resources). Design and findings: [docs/bios-setup.md](docs/bios-setup.md).

About 30 s after it starts (time for the BMC's first answer), OpenHW runs the check and opens the window when
something **new** needs a look — closing the window marks what it showed as seen (0.24.2), so a warning you already
know about doesn't reopen it at every start; otherwise it just keeps the snapshot current. It doesn't open while a card is lent to the VM.
`openhw --hardware-check` prints the same report without a display and changes nothing.

## Power devices: WireView Pro II and UPS

**Thermal Grizzly WireView Pro II** (the meter on a GPU's 12V-2x6 cable): a sensor group per device with each of the
six wires' voltage, current and power, the totals, the current imbalance between wires, the connector temperatures,
the PSU's signalled limit and the device's fault counts. It follows the device, not the GPU: move it to another card
and the readings carry on. openhw-helper reads it (the USB serial port is root-only), with read commands only.

**UPS**: any UPS that Network UPS Tools (NUT) knows shows as a group — input/output voltage, load, output power,
battery charge, voltage and runtime, and whether it's on battery, low, needs a new battery or is overloaded. OpenHW
reads upsd on 127.0.0.1 with read-only commands; it needs no root and changes nothing.

## BMC status and event log

**File → BMC Status & Event Log…** (boards with a BMC) shows the BMC's **status sensors** — CPU_ECC, memory training
errors, PSU presence / AC / over-temperature, watchdog, BIOS/CPU/memory/PCIe hardware change — with their states in
words (red when something failed), and its **System Event Log**, newest first: time, sensor, event, whether it was
asserted or cleared. Read-only: OpenHW never clears the log. Details in [docs/bmc.md](docs/bmc.md).

## BIOS Setup

**File → BIOS Setup…** shows this board's BIOS screen (ASUS UEFI BIOS Utility, Advanced Mode) with **this machine's
current settings** — without rebooting. Every page, setting, choice, default, help text and show/hide rule is decoded
from the BIOS capsule (`tools/bios-data/`); the values come from the machine's UEFI variables (no root needed). The
details panel explains each setting in plain English, lists what each choice means and exactly which values are
allowed, and says why an item is hidden or locked.

Keys as in the real BIOS: ← → tabs, ↑ ↓ items, Enter open/change, + / − step, Esc back, F3 favorites, F4 add/remove
favorite, F5 optimized defaults, F6 Q-Fan, F9 or Ctrl+F search, F10 save the plan, F12 screenshot, Ctrl+H hidden items.

**OpenHW never writes the BIOS.** Changes you make are a *plan*: F10 saves it (`~/.config/openhw/bios/plan.json`) so
you can enter it in BIOS Setup at the next boot; once the machine has a planned value it drops off the plan. "Changed
from defaults" lists (and exports) every setting this machine has away from factory defaults.

**File → BIOS Settings from the BMC…** is the simpler list the BIOS publishes to the BMC over Redfish (Setup → Publish
HII Resources).

## Alerts

Right-click a sensor → **Alert settings…** to add rules: alert when it **is above** / **is below** a value (in the unit
the window shows) **for** a chosen time (at once, 5 s … 5 min — so one spike doesn't fire it), or, for Yes/No sensors,
when it **becomes Yes** / **becomes No**. When a rule fires OpenHW shows a desktop notification (critical, so GNOME
keeps it until dismissed) and turns the sensor's Current cell red; when it clears, a "back to normal" notification
replaces it. One notification per episode; sensors with alerts are read every poll. **File → Alerts…** lists every
rule with its live state (OK / ALERT / off), Edit… and Remove. Rules are kept in `~/.config/openhw/alerts.json`.

## Power limits

**Power Limits…** sets the CPU socket power limit (PPT) and each NVIDIA card's power limit, and shows, for the CPU,
what is limiting the cores right now (HSMP's active frequency limit and its source — e.g. "OPN Max", or "PPT" when
the power limit is what bites). Ranges come from the hardware: NVML's min/max per card, and for the CPU 50 W up to
the SMU's reported maximum (`power1_cap_max`); every write is read back, so a value firmware clamps shows as an
error, not as a limit that isn't real. **Default** puts a card back to NVML's default limit; **Boot value** puts
the CPU back to its boot value (below). A live limit lasts until reboot.

**At boot** sets the value applied at every boot: the CPU's goes in `/etc/openhw/cpu-ppt-mw` (same range as live),
which openhw-helper applies once per boot as it starts (a helper restart later in the session leaves a live limit
alone; until 1.0.1 this was hsmp-control's job, a 9970X-only tool the package now retires), and a card's goes in
OpenHW's own drop-in,
`/etc/systemd/system/nvidia-power-limit.service.d/openhw.conf`. The drop-in names the **card**, not its slot
(`nvidia-smi -i GPU-<uuid> -pl <W>`), so a card keeps its limit when it moves to another PCIe slot or a new
motherboard. It repeats the unit's own per-slot lines first and OpenHW's per-card lines after them (OpenHW's win), each
allowed to fail on its own (`ExecStart=-…`), so an empty slot can't stop the other cards' limits. The unit file itself
is never edited; **Unit value** (or deleting the drop-in) returns to it. The "At boot" row shows what that card will
really get, wherever it sits. Hardware Check flags per-slot lines whose slot is empty or holds another card now.
Without the boot service installed, the row says so and stays read-only.

## Fan control

openhw-helper is the one program that writes fan settings — the BMC's fan zones and the NVIDIA cards' fans. It won't
share fans with OpenFan (whose job this was): BMC fans are refused while OpenFan holds any, NVIDIA fans while OpenFan's
helper runs. The BMC keeps fan settings in its flash, so OpenHW prefers curves the BMC runs itself (written once) over
duties it would have to keep rewriting. The design, the hardware findings and the BMC's interfaces as they really
behave are in [docs/fan-control.md](docs/fan-control.md).

**Fan Control (0.25.0–0.32.0)** — **File → Fan Control…** (under Power until 2026-11-18) (also in the tray menu) is one screen, laid out like
OpenFan's Home: **Controls** (a card per fan — the BMC's seven zones and every NVIDIA fan — with a Curve box, the curve it runs, its duty and RPM)
and **Curves**, as in OpenFan: **graphs** (any number of points over any temperature OpenHW reads — or the hottest of
several, e.g. All DIMMs — drag points, click to add, hysteresis in °C and seconds, max speed; each card shows the
reading as a dot on the curve), **flat** duties (− / +) and **mixes** (max / min / average of other curves; a mix card previews the curve the BMC
would run and warns when it can't keep the mix). **+ Flat / + Graph / + Mix** make a new
curve or duplicate one you already have. Click a fan's name to give it a friendly name (the tooltip keeps the
original). Drag any fan or curve card to reorder it (or use a fan card's **⋮**: left, right, to start, to end). The
window's **⋮** saves and loads **configurations** (curves, assignments, names, card order; Ctrl+N / Ctrl+S /
Ctrl+Shift+S / Ctrl+L, in the shared `configs/fan-profiles/`) as in OpenFan: the file in use is in the title and every change saves there; loading never writes to the BMC by
itself — BMC fans wait for Apply (or **Apply all to the BMC**). Each fan card shows its duty and RPM (from the BMC or
the NVIDIA driver; no calibration needed), with the words "(BMC)" and "RPM" drawn smaller than the numbers (1.1.6).
A BMC zone that drives more than one header gets one RPM per header (1.1.5): the BMC's Zone1 runs **CPU_FAN and
CPU_OPT** from one curve, but they are separate connectors whose fans run at different speeds for the same duty, so
the card shows "20 % (BMC)" and under it "CPU_FAN 480 RPM   CPU_OPT 840 RPM". The headers come from the BMC's own zone
label ("Zone1(CPU_FAN & CPU_OPT)"); a header with nothing connected (no reading) is left out. That line always stays
on one line (1.1.7): 13 pt, and scaled down to fit the card if four-digit speeds would make it too wide. **NVIDIA fans** run their curve through the NVIDIA driver (nothing stored;
untick and the card controls its fans again; a card being lent to a VM gets its fans back first). On BMC fans, where a curve runs
depends on what it reads:

- **Only the BMC's own sensors** (CPU Package, TR1 = the T_Sensor header, LAN, DIMMA1–H1, the PCIe slots PCIE01–07 —
  which read the core temperature of the GPU in each slot) → **it runs on the BMC**. OpenHW turns the curve into the
  BMC's form — the sensors to follow (the hottest counts) and five points, four free and the fifth at 100 °C — never
  slower than drawn (the graph editor shows the BMC version as a green dashed line), and writes it once: **one write**
  to the BMC's flash (two if its sensors change), like Save in the BMC web console, **then none** while it runs, with
  or without OpenHW.
- **Any other sensor** (an NVIDIA GPU through NVML, a drive, …) → **OpenHW drives the fan**, after a warning: every duty
  change is a write to the BMC's flash, so duties move in 5 % steps (faster at once, slower only after a minute,
  behind the curve's hysteresis) and Fan Control counts them per day. If the readings stop for 20 s or OpenHW exits,
  the fan goes back to its BMC curve.

A BMC fan without a curve keeps its BMC curve; **⋮ → Edit BMC curve…** changes that curve directly (sensors and five
points). **⋮ → Alarm thresholds…** sets the RPM below which the BMC logs the fan as slow, failing and stopped (the BMC
defaults to 360 / 360 / 0 RPM, which a quiet fan trips; it stores them in 120 RPM steps), with Restore original.

GPU fans whose curve follows a BMC slot sensor follow their own card's core temperature until the BMC first answers
(~20 s after OpenHW starts). Stopping OpenHW (Exit, `pkill`, logout) gives every fan it drives back at once.
**Restore original** puts back the curve the fan had before OpenHW first changed it. CPU_FAN can't go below 20 % and
W_PUMP+ below 50 %. Choosing sensors uses the BMC's Redfish service and needs a BMC login: **Give OpenHW the BMC
login…** (type it, or read a file with the user on line 1 and the password on line 2); the helper checks it with the
BMC and keeps it in `/etc/openhw/bmc-login`, readable by root only. The live setup is saved in
`fan-curves.json` (and in the configuration file in use) in the folder **Linux and Windows share**:
`C:\StandAlone\OpenHW\configs` on Windows = `/mnt/DriveC/StandAlone/OpenHW/configs` on Linux. The BMC keeps the
curves the last OS wrote, so both work from one file (falls back to `~/.config/openhw` / `%APPDATA%\openhw` when that
folder isn't there; `OPENHW_SHARED_CONFIG` overrides it). Settings copied between the two systems find the same
sensors: the few ids that differ (CPU Package Power and PPT Limit, NVMe temperatures from Windows) are translated
when OpenHW starts, and fan curves' sensors when they're read.

On the ASUS Pro WS WRX90E-SAGE SE every fan header is driven by the BMC — the NCT6798 Super I/O only measures them
— so the driver works through the BMC's seven fan zones (CPU_FAN together with CPU_OPT, CHA_FAN1–5, W_PUMP+), using
ASUS's OEM IPMI commands over `/dev/ipmi0` (`30 0f` reads a zone's curve, `30 0e 04` writes it; ASUS E26328 IPMI
manual, appendix A). It writes only after the board, the BMC's identity and firmware (2.01) and every zone's layout
match what was validated; other boards get no fan writes.

- **Taking a fan over**: a program asks for a duty (1–100 %; the firmware refuses 0 %), which the driver writes as a
  flat curve and reads back. The zone's original curve is first saved to `/var/lib/openhw/fan-restore.json`.
- **Giving it back**: when the program releases the fan, stops renewing its lease for 15 s, the helper stops, or —
  after a crash — the helper starts again, the original curve is written back.
- **Sparing the BMC's flash**: faster is written at once; slower only 30 s after the last write and in steps of 3 % or
  more (it waits as "pending"). Writes per fan are counted.
- **One program per fan**, and nothing is taken over while OpenFan's own BMC driver holds fans (its restore journal
  exists).
- **NVIDIA fans** (helper protocol 15+: `gpufans`, `gpufanset`, `gpufanrelease`): the same leases; a released fan, an
  expired lease, a helper stop or a lend gives the fan back to the card's automatic control. Nothing is stored.

To check one BMC fan from a terminal (it gives the fan back and compares the curve afterwards):

```bash
openhw --fan-test bmc:1 70 --seconds 10
```

## Power modes and CPU frequency caps

The Power menu and the tray menu switch power-profiles-daemon's profile (Power saver / Balanced / Performance —
the same setting as GNOME's power menu; no root needed).

**CPU frequency** (Power → CPU Frequency…, or *CPU Frequency…* in the tray) caps every core at once or each physical core
separately; a core's cap goes to both of its SMT threads' cpufreq policies (`scaling_max_freq`). The window shows each
core's CCD, live clock and current cap ("(OpenHW)" for caps set here, "(other)" for caps from another tool). Caps
are written by the helper, checked against each policy's minimum and hardware maximum, read back, and rolled back
if the kernel doesn't keep them. They last until reboot; OpenHW remembers the ones it set for the current boot in
`~/.config/openhw/cpufreq-caps.json`. With **Re-apply these caps when OpenHW starts**, they are written back each time OpenHW starts —
after a reboot too, when Start at login is on (Settings); only the cores with a saved cap are touched.

Power saver turns CPU boost off and the kernel holds every ceiling at the base clock (4.0 GHz on both the Threadripper 9970X and the PRO 9975WX).
Leaving it normally restores the previous ceiling, but a ceiling stored while boost was off — e.g. a "hardware
maximum" written in power-saver, which is the base clock then — survives, and Performance silently stays at base
clock. So whenever a profile change (from OpenHW, GNOME or `powerprofilesctl`) turns boost back on, OpenHW puts
every core back to its OpenHW cap or, without one, the hardware maximum. A ceiling lower than that found any other
way is offered as **Remove Unexpected CPU Cap** in the Power menu and **Capped at …** in the tray menu, and fixed
only when clicked. Code:
`src/OpenHW.App/Power/`, `src/OpenHW.Hardware/CpuFrequency/`.

## GPU lending

**Power → GPU Lending…** lends one NVIDIA card to a libvirt VM (e.g. a Windows VM with the card passed through)
without logging out, and gets it back — the job RTXinVM did before, folded into OpenHW (2026-10-26).

- **The card is chosen by identity** (its GPU UUID, in `/etc/openhw/card-filter.json` as `CardUuid`), not by slot:
  each time openhw-helper starts it finds the card's current PCI address, and the udev rule and filter follow it.
  Settings from before 0.21.0 had only the address; the card found there gets its UUID recorded. If the card is
  gone and another sits in its old slot, nothing is filtered. The VM's own PCI host device is libvirt's and names a
  slot: after moving the card, check it in virt-manager.
- **Card filter.** One card is kept away from the programs on a list, so nothing that can't let go of it (the GNOME
  desktop, the login screen, OpenHW's own window, which all draw with the GPU) ever opens it. Everything else — any
  terminal, vLLM, Unsloth Studio, llama.cpp, nvidia-smi — sees both cards whenever the VM isn't using one. It's a
  small eBPF cgroup device filter in openhw-helper: a program the helper hasn't classified yet is refused, and every
  app not on the list is classified "allowed" within about 60 ms of starting, so hiding is airtight. Each list entry
  is **Hide now** (until reboot) and/or **Hide from boot** (the helper starts before the login screen and puts the
  filter in force first). Hiding stops a program opening the card; one that already has it keeps it until restarted.
- **Using the card now** lists every process holding the card, with the list entry that would cover it. When a new
  app opens the card, OpenHW asks once (a notification): hide it, close and reopen it when lending, or leave it. An app
  that splits itself across two scopes (Chrome and other Chromium/Electron apps) counts as one app.
  Don't hide an app that launches other programs (a terminal, the Claude app): what it starts is hidden with it.
- **Lend to <VM> / Return.** Lend refuses while anything stands in the way (VM not off, a monitor plugged into the
  card, an app holding it…) and says what. System services and your own services holding the card are paused and
  started again; apps ticked **Close and reopen when lending** (e.g. OpenFan's window) are closed gracefully and
  reopened after the handoff and after the return; the helper releases its own GPU handles and turns persistence
  off so nvidia-persistenced lets go. The libvirt hook does the hardware handoff (VFIO, saving and restoring the
  card's power limit and persistence). It's OpenHW's own (`/usr/lib/openhw/lending/hook.py`, run from
  `qemu.d/50-openhw-lending`) and takes the card — by GPU UUID and its current slot — and the VM from OpenHW's settings,
  so it follows the card to any slot; the VM's own PCI device still names a slot (check it in virt-manager after a
  move). A WirePlumber rule (`/etc/wireplumber/wireplumber.conf.d/51-openhw-lending.conf`) keeps desktop audio off the
  card's HDMI audio, which the handoff also needs free. Return asks the VM for a normal shutdown — never forced — and however the VM
  is shut down, OpenHW notices the card is back and brings everything back.
- Leave the card's monitor unplugged until the VM is running, and unplug it before shutting the VM down: Linux
  makes a framebuffer on a card with a monitor at boot, and the handoff then refuses.
- **Install / Uninstall** (top of the page) takes GPU Lending out of the system and puts it back. Uninstalled: the
  card filter is out of the kernel, the helper no longer starts before the login screen (its drop-in
  `openhw-helper.service.d/lending.conf` is removed), the udev rule that keeps GNOME off the card
  (`61-openhw-lending.rules`), the WirePlumber rule and the libvirt hook launcher (`qemu.d/50-openhw-lending`) are
  removed (RTXinVM's older launcher, if any, stays in `/etc/openhw/lending-off/`); the page shows only Install. Your card, VM, list and filter setting are kept, so Install
  brings it all back as it was. Either way, reboot once to finish. Uninstall waits until the card is returned.

## Root helper

`openhw-helper` (`src/OpenHW.Helper`) is a small daemon for what Linux reserves for root. It listens on
`/run/openhw/helper.sock` (`0660 root:openhw`) and answers only fixed commands: `ping`,
`nvmesmart <controller> <identity>` (both arguments must match a drive the system enumerates),
`cpufreqmax <all|id,id,…> <kHz|max>` (every id must be an existing cpufreq policy and every value lie within that
policy's minimum and hardware maximum; `max` is each policy's `cpuinfo_max_freq`) and `cpufreqrestore` (every capped
policy to its hardware maximum) — see [Power modes and CPU frequency caps](#power-modes-and-cpu-frequency-caps) —
`gpupower <uuid> <mW|default>` (an enumerated card, within NVML's constraints), `cpuppt <mW|boot>`, the read-only
`gpus`, `gpuread` and `gpulimits` (every NVIDIA reading the window shows — the desktop app never opens a GPU itself,
so a device filter on the desktop session can't hide a card from OpenHW, and the app can't hold a card a VM needs),
`ddr5`, `vr`, `rapl`, `bmc`, `bmcstates` and `bmcsel` (the board management controller's sensors, status sensors and
event log over IPMI: Get Device ID, the SDR repository, Get Sensor Reading / Thresholds, Get SEL Info / Entry —
nothing that clears or controls anything), `biossettings` and `bmcaccess` (Redfish reads), `wireview` (WireView Pro II power meters, read-only), the fan driver
(`fans`, `fanset`, `fanrelease`, `fanbeat`, `fancurve`, `fanoriginal`, `fansources`, `fansource`, `bmclogin`,
`bmclogout`, NVIDIA fans `gpufans`, `gpufanset`, `gpufanrelease`, and fan alarm thresholds `bmcthresh`,
`bmcthreshoriginal` — see [Fan control](#fan-control)); protocol 19, the card filter (`cardfilter [on|off]`, `cardselect`, `cardhide`, `cardshow`, `cardforget`)
and lending (`lendstatus`, `cardvms`, `cardvm`, `lend`, `vmreturn`, `lendinstall`, `lenduninstall`) — see [GPU lending](#gpu-lending) — and the boot
values `cpupptboot <mW|none>` and `gpupowerboot <uuid> <W|default>` (see [Power limits](#power-limits)). No client input becomes a path. It caps request lines at 1024 bytes, reads each drive
at most once per 10 s, and runs under a hardened systemd unit (capabilities `CAP_SYS_ADMIN`, `CAP_CHOWN`, `CAP_BPF`,
`CAP_NET_ADMIN`, `CAP_SYS_PTRACE`, `CAP_DAC_READ_SEARCH`; read-only filesystem except `/sys/devices/system/cpu`,
`/sys/devices/platform` (HSMP power cap), the nvidia-power-limit drop-in directory,
`/etc/openhw` and `/sys/fs/bpf` (the card filter, the CPU boot power limit, the BMC login and certificate pin), `/var/lib/openhw` (the fan
restore journal, saved original curves and alarm thresholds), and for GPU Lending's install/uninstall its own drop-in folder,
`/etc/udev/rules.d`, `/etc/libvirt/hooks/qemu.d` and `/etc/wireplumber/wireplumber.conf.d` (fixed file names only); kernel tunables, `/sys/kernel`, `/sys/module`, `/sys/power` and
`/sys/firmware` read-only; network only to the BMC's link-local host interface (169.254.0.0/16, for Redfish); devices limited to NVMe (read), the NVIDIA nodes NVML needs, `/dev/i2c-*`, `/dev/ipmi*` and `/dev/ttyACM*` (the WireView)).
It's `Type=notify` and ordered before the display manager, so the card filter is in force before the login screen. Re-run the install below after updating OpenHW when the helper changes.

Install once, then log out and back in so your account joins the `openhw` group (reboot instead if systemd
lingering is enabled for your account — `ls /var/lib/systemd/linger` — since the user manager keeps its boot-time
groups):

```bash
sudo packaging/install-helper.sh
```

`OPENHW_HELPER_SOCKET` relocates the socket for both ends (the tests use a private socket).

## Tests

```bash
dotnet test
```

Headless: the helper protocol, its validation and the client/server socket round trip run without root or a display.
`tests/OpenHW.App.Tests` renders the real window with Avalonia's headless Skia backend (no display) to check what
rows draw — e.g. that frozen rows render dimmed; it reads this machine's live sensors. `SensorSettingsTests` also
saves a render of every Sensor Settings / Settings tab (to `$OPENHW_CAPTURES`, default `/tmp`) for comparing with the
HWiNFO captures in `reference/settings_menu/`. `BiosSetupTests` renders every BIOS Setup page and checks the plan
against a fake machine's UEFI variables. 396 tests (196 library + 200 headless UI; 8 Windows-only skipped on Linux) as of 1.0.1.

`dotnet src/OpenHW.App/bin/Debug/net8.0/openhw.dll --dump` prints the sensor tree as the window shows it, without
a display — useful for checking changes headlessly. `openhw --ids [file]` lists every sensor's id, group, name and
unit (tab-separated), to compare the ids Linux and Windows use.

## Versions

Semantic versioning (1.0.0 on 2026-11-19 ended the 0.x series): the **minor** number goes up with each round of new
features, the **patch** number for fixes only. The version is set once in `Directory.Build.props` (app, helper and tests share it), every release gets a
[CHANGELOG.md](CHANGELOG.md) entry and a `vX.Y.Z` git tag, and the window footer / Help → About show
`OpenHW X.Y.Z · <git revision>` ("-dirty" if built with uncommitted changes — commit before installing).

## Status

Sensor tree window (HWiNFO layout: device groups, collapsible per-core rows, Current/Min/Max/Average, changed-value
highlight, expand/collapse all, reset) with HWiNFO's sensor menu (graphs, rename, hide, monitoring, logging, alerts,
layout and value customization), HWiNFO's Sensor Settings / Settings dialogs behind the footer gear (what OpenHW
already had is connected; the rest is being connected item by item), any number of tray icons, CSV logging, alerts
with desktop notifications, power-mode switching that keeps boost working, all-core and per-core CPU frequency caps,
CPU and GPU power limits (boot values follow each card by GPU UUID), GPU lending to a VM, BMC sensors over IPMI,
board profiles for the Pro WS TRX50-SAGE WIFI A and the Pro WS WRX90E-SAGE SE, Hardware Check after a hardware
change, and the root helper for NVMe SMART, RAPL, DIMM, VR and BMC sensors, cpufreq ceilings, power limits and the
card filter, and **fan control** for every BMC fan and NVIDIA fan from one OpenFan-style screen (curves the BMC runs
itself, OpenHW-driven curves with flash-write warnings, NVIDIA fans through NVML, configurations, fan alarm
thresholds; 0.25.0–0.35.0), the BMC's status sensors and event log (0.34.0), and **BIOS Setup** — this board's BIOS
screen with this machine's settings, planning changes without writing the firmware (0.37.0), and the **WireView
Pro II** power meter and **UPS** (through NUT) as their own sensor groups (0.38.0).
Ships as a .deb (see [Install](#install)). Planned work is in [ROADMAP.md](ROADMAP.md). A **Windows 11 port** is under
way (most sensor groups incl. CPU temperatures, HSMP, RAPL, board VR, ASUS EC, WireView and UPS; tray; BMC and fan
control through a helper service; CPU/GPU power limits; built with `packaging\windows\build.ps1`) —
status and next steps in [docs/windows-port.md](docs/windows-port.md). Every window and dialog opens
centred on the primary monitor the first time, then where it was last moved.
