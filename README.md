# DeskCards

A live desktop for a big Windows monitor. The cards sit on the wallpaper behind your apps. Leave the PC alone for 30 seconds and the important ones come up over everything, large enough to read from across the room. Touch the mouse or keyboard and they go back.

![The desktop, with sample data](docs/desktop-sample.jpg)

![The away view, with sample data](docs/away-sample.jpg)

## The desktop

It is off until `Desktop` is `true` in the settings file, or you tick **Desktop** in the tray menu. Each card needs its own source; one without a source stays empty.

| Card | Source |
| --- | --- |
| Day ring and day tuner | Private iCalendar addresses. Tray menu, **Connect a calendar…**; they are kept in Windows Credential Manager |
| To do | `{Station}/api/feeds/todos` |
| Waiting on you | Coding agents that have stopped on your turn, read from a running [agentsview](https://github.com/kenn-io/agentsview) server. DeskCards doesn't start it, and can't read one that requires a token |
| Pull requests | GitHub, with [a token from Windows Credential Manager](#github-token). Renovate and Dependabot are left out |
| Drives | `drives.py`, run over `ssh` on the ZFS machine. Needs key sign-in, Python 3 and `smartctl` there |
| GPUs | This PC's NVIDIA card, and `{Station}/api/feeds/{RackFeed}` for another machine's |

The away view stays down during a full-screen game or slideshow, on the lock screen, and while a film or call is keeping the screen on. It counts only mouse and keyboard use, because some mice and controllers send signals all the time and Windows never sees the PC as idle.

The page is `web/index.html`. Served over http in a browser it runs on sample data: press `A` for the away view and `D` for the desktop. 

The pieces are made to be reused elsewhere: `web/gallery.html` shows each one live with its states and the code to use it, and `web/pieces/README.md` lists their data. To look at either page, run `python -m http.server` in `web`.

### GitHub token

The pull request card uses the first of these it finds in Windows Credential Manager:

1. A generic credential named `DeskCards GitHub` with a token as its password. Add it in Credential Manager under **Windows Credentials**, **Add a generic credential**. The token needs read access to the pull requests, checks and commit statuses of the repositories to watch.
2. The long-lived one `gh` stores. From `gh` 2.108, sign in with `gh auth login --no-expiring` to get one.

`gh`'s expiring tokens, its default since 2.108, are not read, because only `gh` can renew them. Neither is a token `gh` keeps in its `hosts.yml` file.

## Small monitor cards

Always-on-top cards for network, CPU, RAM, disk and power, and a keyboard shortcut guide.

![DeskCards sample](docs/deskcards-sample.png)

The sample image uses made-up readings. The live app reads local hardware counters.


- **Network**: a link-rate badge (wired or Wi-Fi), download and upload traffic in fixed-width columns, and link-change notices (dropped, restored, speed change). Multiple adapters are supported; the details window lists every adapter and recent changes. Traffic is a rolling average, so the numbers do not jump with every sample.
- **CPU**: current load and the last 60 seconds of activity.
- **RAM**: used memory, a used-share bar, and the free amount below the scale. The bar turns amber when free memory stays low.
- **Disk**: system drive usage bar, percent used and free space. Turns amber at 90% used.
- **Power**: combined CPU package and NVIDIA GPU power, with a 60-second trace.
- **Shortcuts** (`Ctrl+Alt+/`): a small guide for the active app. Built-in profiles: Codex, Claude Desktop and Claude Code. Pick a profile in the tray menu to pin it.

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
- `DeskCards.exe --preview` opens the card with sample data.

## Settings

Settings live in `%LOCALAPPDATA%\DeskCards\layout.json`:

| Key | Meaning |
| --- | --- |
| `Left`, `Top` | Saved card position, in device-independent pixels |
| `Idle` | Come up over apps when the PC is idle |
| `Topmost` | Keep above other windows |
| `ActiveOpacity` | Backdrop opacity while active (30–80) |
| `Scale` | Card size: 75, 100, 125 or 150 |
| `Desktop` | Show the desktop |
| `HideMonitors` | Start with the small monitor cards hidden; their shortcut still shows them |
| `IdleSeconds` | How long to wait before the away view comes up (30) |
| `Station` | Base address of the to-do and GPU feeds |
| `RackFeed`, `RackName` | The other machine's GPU feed, and the name to show for it |
| `DriveHost` | `ssh` name of the machine with the drives |
| `PullRequestOwners` | List of GitHub accounts to watch |
| `Agents` | Show agents waiting on you |
| `AgentsView` | Address of the agentsview server (`http://127.0.0.1:8080`) |

## How general is it?

It uses standard Windows APIs and runs on any Windows 10/11 x64 machine with .NET 10. A few readings depend on the hardware:

- CPU package power uses the Intel RAPL counter `\Energy Meter(RAPL_Package0_PKG)\Power`. If that counter is missing (many AMD systems), power falls back to GPU only or "No reading".
- GPU power uses NVIDIA NVML. NVIDIA cards only.
- Disk shows the drive that holds Windows.
- Shortcut profiles are curated for Codex, Claude Desktop and Claude Code. Unknown apps show "No profile for this app".

The desktop needs the Microsoft Edge WebView2 runtime, which Windows 11 includes. It uses the [Geist](https://github.com/vercel/geist-font) typeface, under the SIL Open Font License (`web/fonts/OFL.txt`).

This is an early prototype. There is no installer yet.
