# DeskCards

Small always-on-top cards for the Windows desktop: network, CPU, RAM, disk, power and a keyboard shortcut guide.

![DeskCards sample](docs/deskcards-sample.png)

The sample image uses made-up readings. The live app reads local hardware counters.

## Cards

- **Network**: a link-rate badge (wired or Wi-Fi), download and upload traffic in fixed-width columns, and link-change notices (dropped, restored, speed change). Multiple adapters are supported; the details window lists every adapter and recent changes. Traffic is a rolling average, so the numbers do not jump with every sample.
- **CPU**: current load and the last 60 seconds of activity.
- **RAM**: used memory, a used-share bar, and the free amount below the scale. The bar turns amber when free memory stays low.
- **Disk**: system drive usage bar, percent used and free space. Turns amber at 90% used.
- **Power**: combined CPU package and NVIDIA GPU power, with a 60-second trace.
- **Shortcuts** (`Ctrl+Alt+/`): a small guide for the active app. Built-in profiles: Codex, Claude Desktop and Claude Code. Pick a profile in the tray menu to pin it.

- **To-dos**: a separate see-through card that reads a list from a web address. One item is written out large and changes every 20 seconds; point at a row to hold it. Each line starts the day the item was opened and runs to today. It rests on the desktop behind other windows and comes forward when the PC is idle.

![To-do card sample](docs/todo-card-sample.png)

## Controls

- Drag the card to move it.
- Right-click the card to open the details window.
- Tiny buttons on the card: **−** and **+** change the size (75%, 100%, 125%, 150%); **ⓘ** opens details.
- Tray icon menu: show/hide, auto-reveal after 30 seconds idle, keep above other windows, backdrop opacity, card size, move to primary screen, details, shortcut profile, exit.
- `Ctrl+Alt+F10` (or `Ctrl+Alt+F11`) shows or hides the card.
- The card hides itself while a Moonlight or Sunshine stream session is active.

## Build

Needs Windows 10/11 x64 and the .NET 10 SDK.

```powershell
dotnet build DeskCards.csproj -c Release
dotnet publish DeskCards.csproj -c Release -o release
dotnet publish DeskCards.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o bundle
```

Run `release\DeskCards.exe` (needs the .NET 10 Desktop Runtime) or `bundle\DeskCards.exe` (self-contained, no runtime install needed). Start with `--primary` to place the card on the primary screen.

Command-line helpers:

- `DeskCards.exe --check` prints one JSON snapshot (CPU, memory, disk, power, links) and exits. Exit code 0 means the core readings worked.
- `DeskCards.exe --sample-png path.png` renders the sample image.
- `DeskCards.exe --todo-png path.png [picture|-] [feed.json]` renders the to-do card, with sample items unless a saved feed is given.
- `DeskCards.exe --preview` opens the card with sample data.

## Settings

Settings live in `%LOCALAPPDATA%\DeskCards\layout.json`:

| Key | Meaning |
| --- | --- |
| `Left`, `Top` | Saved card position, in device-independent pixels |
| `Idle` | Reveal after 30 seconds idle |
| `Topmost` | Keep above other windows |
| `ActiveOpacity` | Backdrop opacity while active (30–80) |
| `Scale` | Card size: 75, 100, 125 or 150 |

| `TodoFeed` | Web address of the to-do list. The to-do card is off until this is set |
| `TodoOnly` | Start with only the to-do card; the shortcut still shows the monitors |
| `TodoLeft`, `TodoTop` | Saved to-do card position |
| `TodoOpacity` | To-do card backdrop (30–95) |

The to-do list is JSON, read every minute without signing in:

```json
{
  "items": [{ "title": "Renew the passport", "detail": "Fill in the form.", "since": "2026-11-02T09:00:00Z" }],
  "sources": [{ "status": "fresh" }]
}
```

Any other `status`, or no sources, is shown as out of date.

## How general is it?

It uses standard Windows APIs and runs on any Windows 10/11 x64 machine with .NET 10. A few readings depend on the hardware:

- CPU package power uses the Intel RAPL counter `\Energy Meter(RAPL_Package0_PKG)\Power`. If that counter is missing (many AMD systems), power falls back to GPU only or "No reading".
- GPU power uses NVIDIA NVML. NVIDIA cards only.
- Disk shows the drive that holds Windows.
- Shortcut profiles are curated for Codex, Claude Desktop and Claude Code. Unknown apps show "No profile for this app".

The to-do card uses the [Outfit](https://github.com/Outfitio/Outfit-Fonts) typeface, included under the SIL Open Font License (`Fonts/OFL.txt`).

This is an early prototype. There is no installer yet.
