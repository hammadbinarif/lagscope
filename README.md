# LagScope

**A Task Manager replacement for Windows that answers one question: why is my PC laggy right now, or a minute ago?**

![LagScope while a Chrome tab pins the CPU: lag-spike banner, live meters, a 10-minute timeline of labelled spikes, ranked suspects and the app list](docs/screenshots/overview-dark.png)

Task Manager shows a list of processes sorted by CPU. LagScope tells you *what is causing the lag*:

- **"Why is it slow?"** ranks suspects with plain-language reasons: CPU hogs, memory leaks ("grew +1.2 GB in 5 min"),
  disk paging, driver interrupt time (DPC/ISR), low memory.
- **10 minutes of history, rewindable.** It records every second, all the time. Click or drag the timeline to see
  exactly what was running when the stutter happened, even if it has already stopped.
- **Lag spikes are detected and labelled** (CPU, DRIVER, DISK, MEMORY) with the culprit, and the tray helper can
  notify you when one happens.
- **Apps, not just processes.** Process trees are grouped into apps with totals, per-process 60-second trends,
  memory growth, disk I/O, hard faults, window titles and service names.
- **Actions:** kill, kill whole app/tree, suspend/resume, set priority, open file location, search online.
  Critical Windows processes are protected.
- **Stays responsive when the PC isn't.** The collector is a Windows service running at high priority and costs about
  0.15% CPU on a 16-core machine.

The UI is a web page served on `127.0.0.1` only, opened in its own Edge app window.

---

## Screenshots

All screenshots use LagScope's built-in **demo mode**: simulated data, no real machine. To try it yourself without
installing anything, clone the repo and open `ui/index.html` straight from disk in Edge or Chrome.

### Rewind to the stutter you just felt

The mouse froze for a moment, but CPU looks fine. Click the **DRIVER** spike on the timeline and LagScope shows that
moment: 5.6% of all CPU time (39% of one core) went to device drivers. Task Manager never shows this.

![Rewound to a driver-interrupt spike: the suspects panel blames device drivers (DPC/ISR) and explains the symptoms](docs/screenshots/rewind-driver.png)

### Find out what thrashed the disk

A **DISK** spike three minutes ago: the Windows Search indexer caused 2,400 hard page faults per second, which stalls
every other app. The same panel also flags a dev server leaking memory (+642 MB in 5 minutes).

![Rewound to a disk-paging spike: Search Indexer ranked first with hard faults and disk I/O, Node.js flagged for a memory leak](docs/screenshots/rewind-disk.png)

### Apps, not a wall of processes

Processes are grouped into apps, with 60-second trends, memory growth and hard faults. Every Chrome helper is labelled
(Renderer, GPU process, Network Service) instead of eleven identical `chrome.exe` rows. One menu suspends the app,
changes its priority, opens its file location or kills the whole tree.

![Process table grouped by app with Chrome expanded and its actions menu open: suspend, priority, open file location, kill all 11 processes](docs/screenshots/actions-menu.png)

### Kill with confidence

Every kill says what it will free and what you will lose. Critical Windows processes are marked **Protected** and
can't be killed by mistake.

![Kill confirmation for Node.js: frees about 2.5 GB, ends every process in the app, children first](docs/screenshots/kill-confirm.png)

---

## Contents

- [Screenshots](#screenshots)
- [Requirements](#requirements)
- [Install (quick)](#install-quick)
- [Install step by step (for AI agents and scripted installs)](#install-step-by-step-for-ai-agents-and-scripted-installs)
- [Using LagScope](#using-lagscope)
- [Install options](#install-options)
- [Updating](#updating)
- [Uninstalling](#uninstalling)
- [Troubleshooting](#troubleshooting)
- [Files and locations](#files-and-locations)
- [Development](#development)
- [How it works](#how-it-works)
- [Security model](#security-model)
- [Known limits and roadmap](#known-limits-and-roadmap)

---

## Requirements

| Requirement | Details |
|---|---|
| OS | Windows 10 (21H2 or later) or Windows 11, **64-bit (x64)** |
| Admin rights | Needed **once**, to install the service. Day-to-day use doesn't need admin. |
| .NET 8 SDK (x64) | Builds LagScope and provides the runtimes it needs (ASP.NET Core 8 + Windows Desktop 8). Install: `winget install Microsoft.DotNet.SDK.8`. Having a newer SDK (9 or 10) as well is fine, but the **.NET 8** SDK or runtimes must be present. |
| Git | To clone the repo (or download the ZIP from GitHub instead) |
| Internet access | During install only, to download NuGet packages from nuget.org |
| Microsoft Edge | Preinstalled on Windows; used for the app window. Falls back to the default browser if missing. |

---

## Install (quick)

In an **elevated** PowerShell (right-click PowerShell → *Run as administrator*), signed in as the Windows user who
will use LagScope:

```powershell
winget install Microsoft.DotNet.SDK.8          # skip if already installed
git clone https://github.com/hammadbinarif/lagscope.git "$env:USERPROFILE\LagScope-src"
cd "$env:USERPROFILE\LagScope-src"
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

Then open LagScope from the **tray icon**, the **Start menu** (LagScope), or press **Ctrl+Alt+L**.

Check the install (no admin needed):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify.ps1
```

---

## Install step by step (for AI agents and scripted installs)

Follow these steps in order. Every step says what success looks like. Run commands in **Windows PowerShell or
PowerShell 7** on the target machine.

### Rules to follow

1. **Install as the person who will use LagScope.** The installer grants *the current Windows user* access to the
   access token and sets up the tray helper, Start-menu shortcut and hotkey *for that user*. If an elevation prompt
   asks for a *different* admin account's password, that account gets set up instead, and the real user's tray
   can't connect. In that case, have the real user sign in with an admin account or temporarily get admin rights.
2. **Elevation needs a human.** `install.ps1` and `uninstall.ps1` need admin rights. Agent shells are usually not
   elevated. Use the `Start-Process -Verb RunAs` command below, which shows a UAC prompt the user must approve.
   Never try to bypass UAC.
3. **Don't run a development build on port 47800** while the service is installed. It takes the port, the service
   then fails to start, and the UI reports "Access token rejected". Use `--port 47811` (or any free port) for dev builds
   and stop them when done.
4. **Never print or log the access token** (`%ProgramData%\LagScope\token.txt`). It allows killing processes as SYSTEM.

### Step 1: Check the machine

```powershell
[Environment]::Is64BitOperatingSystem          # must be True
[Environment]::OSVersion.Version               # Major 10; Build >= 19044
dotnet --list-runtimes                         # look for Microsoft.AspNetCore.App 8.* and Microsoft.WindowsDesktop.App 8.*
dotnet --list-sdks                             # any SDK >= 8.0 can build
git --version
```

Success: 64-bit Windows 10/11, and git present. If .NET 8 is missing, do step 2.

### Step 2: Install the .NET 8 SDK (if missing)

```powershell
winget install --id Microsoft.DotNet.SDK.8 --exact --accept-source-agreements --accept-package-agreements
```

Then **open a new PowerShell window** (so `dotnet` is on PATH) and rerun `dotnet --list-runtimes`.
Success: `Microsoft.AspNetCore.App 8.x` and `Microsoft.WindowsDesktop.App 8.x` are listed.
If winget isn't available, download the **.NET 8 SDK x64 installer** from https://dotnet.microsoft.com/download/dotnet/8.0.

### Step 3: Get the source

```powershell
git clone https://github.com/hammadbinarif/lagscope.git "$env:USERPROFILE\LagScope-src"
cd "$env:USERPROFILE\LagScope-src"
```

If you downloaded a ZIP instead, unblock the files after extracting, or Windows may refuse to run the scripts:

```powershell
Get-ChildItem -Recurse "$env:USERPROFILE\LagScope-src" | Unblock-File
```

Success: the folder contains `scripts\install.ps1`, `src\`, `ui\`.

### Step 4: Run the installer (elevated)

If the shell is already elevated:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\LagScope-src\scripts\install.ps1"
```

If it isn't (typical for agents), this opens an elevated window; **the user must approve the UAC prompt**:

```powershell
Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',"`"$env:USERPROFILE\LagScope-src\scripts\install.ps1`""
```

What it does, in order (about 1 to 2 minutes, mostly the first build):

1. Stops any running LagScope service or tray helper (so files can be replaced).
2. Builds and publishes the service to `C:\Program Files\LagScope` and the tray helper to `C:\Program Files\LagScope\tray`.
3. Creates the access token in `C:\ProgramData\LagScope\token.txt` (kept on reinstall), readable only by SYSTEM,
   Administrators and the installing user.
4. Registers the `LagScope` Windows service (LocalSystem, automatic start, restarts on failure) and starts it.
5. Adds the tray helper to the user's sign-in startup, creates the Start-menu shortcut, and starts the tray helper
   **as the normal (non-elevated) user**.

Success: the script ends with `LagScope is installed and running.` A green LagScope icon appears in the tray
(it may be in the hidden-icons overflow).

### Step 5: Verify

Run as the installing user; admin isn't needed:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\LagScope-src\scripts\verify.ps1"
```

Success: every line says `PASS` and it ends with `All checks passed.` (exit code 0). If anything fails, the line says
what to do; also see [Troubleshooting](#troubleshooting).

### Step 6: Hand over to the user

Tell the user: open LagScope with **Ctrl+Alt+L**, the tray icon, or Start menu → LagScope. Uninstall with
`scripts\uninstall.ps1` (elevated).

---

## Using LagScope

| Area | What it shows |
|---|---|
| **Status pill** (top) | "Running smoothly", "Lag spike 0:42 ago · culprit", or "Lagging now · culprit" |
| **Gauges** | CPU, memory in use (and commit), **disk paging** (hard faults/s), **driver time** (DPC/ISR %, worst core). Each has a 90-second sparkline. |
| **Timeline** | Last 10 minutes of CPU and memory, with red bands for lag spikes. **Click or drag to rewind**; everything below then shows that moment. ←/→ step one second. |
| **Why is it slow?** | Up to 5 ranked suspects with reasons, plus Show / Suspend / Kill buttons |
| **Memory breakdown** | In use / modified / standby (cache) / free, commit vs. limit, kernel pools, top memory users |
| **Process table** | Apps (grouped process trees) with CPU, 60-second trend, memory, Δ memory over 5 min, disk I/O, hard faults, PID. Expand an app to see its processes, with window titles, service names, or roles like "GPU process" and `vite.js --port 3000`. |

**Actions** (⋯ button or right-click a row): suspend/resume, priority (Low → High), open file location,
search online, kill process, kill process + children, kill all processes in an app. Kills ask for confirmation and
show how much memory they free. Rows marked 🔒 are protected (critical Windows processes, service hosts, LagScope itself).

**Keyboard:** `/` filter · `Del` kill selected · `S` suspend/resume selected · `Esc` clear / back to live.

**Tray icon:** green = smooth, amber = spike in the last 2 minutes, red = lagging now, grey = can't reach the service.
Left-click opens LagScope. Right-click: status, notifications on/off, start with Windows, exit.
Notifications appear when a spike lasts 3+ seconds (at most one every 2 minutes); clicking one opens LagScope
rewound to that moment.

---

## Install options

```powershell
.\scripts\install.ps1 [-InstallDir <path>] [-Port <number>] [-Hotkey <keys>]
```

| Option | Default | Notes |
|---|---|---|
| `-InstallDir` | `C:\Program Files\LagScope` | Pass the same value to `uninstall.ps1` |
| `-Port` | `47800` | Local port for the UI/API. Pass the same value to `verify.ps1 -Port`. |
| `-Hotkey` | `Ctrl+Alt+L` | Modifiers `Ctrl`, `Alt`, `Shift`, `Win` plus one key name, e.g. `Ctrl+Shift+F12` |

Lag-spike thresholds are constants in `Thresholds` in [`src/LagScope.Service/History.cs`](src/LagScope.Service/History.cs)
(CPU > 90%, driver time > 3% total or > 25% on one core, hard faults > 2000/s for 3 s, commit > 92% or available RAM < 5%).

---

## Updating

```powershell
cd "$env:USERPROFILE\LagScope-src"
git pull
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1    # elevated
```

Reinstalling is safe: it stops the running copies, replaces the files and keeps the access token and settings.

## Uninstalling

Elevated, as the user who installed it:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1
```

This removes the service, the tray helper and its sign-in entry, the program files, the token and the Start-menu
shortcut. The Edge profile used by the LagScope window (`%LOCALAPPDATA%\LagScope`) is left; delete it by hand if wanted.

---

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| UI or tray says **"Access token rejected"** | Another copy of LagScope (usually a dev build) is using the port, so the installed service couldn't start. Find it: `Get-NetTCPConnection -LocalPort 47800 -State Listen \| % { Get-Process -Id $_.OwningProcess }`. Stop it, then start the service elevated: `Start-Service LagScope`. Close and reopen the LagScope window. |
| Service is **Stopped** or won't start | Event Viewer → Windows Logs → Application, source **LagScope**. "Port 47800 is already in use" → see the row above, or reinstall with `-Port`. After three quick failures Windows stops restarting it until you run `Start-Service LagScope` (elevated) or reboot. |
| UI says **"Can't reach the LagScope service"** | The service is stopped. `Get-Service LagScope`, then `Start-Service LagScope` (elevated). |
| Yellow banner: **tray helper isn't running** | Start it from Start menu → LagScope. Make sure "Start with Windows" is ticked in its menu. |
| Yellow banner: **running without admin rights** | You're running a dev build in a console, not the installed service. Install it with `install.ps1`. |
| `install.ps1` fails with **NU1301** / "Unable to load the service index" | A private NuGet feed in your user-wide NuGet config needs credentials. The repo's `nuget.config` already limits sources to nuget.org; if it still happens, run `dotnet nuget locals all --clear` and retry. |
| **"running scripts is disabled on this system"** | Use `powershell -NoProfile -ExecutionPolicy Bypass -File <script>` as shown above. For ZIP downloads, also `Unblock-File` the files. |
| `dotnet` **not recognized** right after installing the SDK | Open a new PowerShell window. |
| **Hotkey does nothing** | Another app already uses it (the tray shows a notice at start). Reinstall with e.g. `-Hotkey "Ctrl+Shift+Alt+L"`. |
| The LagScope window shows an **Edge "administrator" warning** | The tray helper was started elevated. Exit it from the tray menu and start it from the Start menu, or sign out and back in. |
| Some processes show no path or title | Normal for protected processes (e.g. antivirus). When running as the installed service, everything else is visible. |

---

## Files and locations

| What | Where |
|---|---|
| Service program | `C:\Program Files\LagScope\LagScope.exe` (Windows service `LagScope`, runs as LocalSystem) |
| Tray helper | `C:\Program Files\LagScope\tray\LagScope.Tray.exe` |
| Access token | `C:\ProgramData\LagScope\token.txt` (SYSTEM, Administrators, installing user) |
| Tray settings | `%LOCALAPPDATA%\LagScope\tray.json` |
| Edge profile for the LagScope window | `%LOCALAPPDATA%\LagScope\edge-profile` |
| Start at sign-in | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` → `LagScope Tray` |
| Start-menu shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\LagScope.lnk` |
| Logs | Event Viewer → Application, source `LagScope` |
| UI / API | `http://127.0.0.1:47800/` (loopback only) |

---

## Development

### Repository layout

| Path | What |
|---|---|
| `src/LagScope.Service/` | The service: collector, history and lag detection, WebSocket + action API, static file host |
| `src/LagScope.Tray/` | WinForms tray helper: icon, hotkey, notifications, window titles, Explorer |
| `ui/index.html` | The web UI: one file, no dependencies, copied into the service's `wwwroot` at build |
| `ui/demo.js` | Demo mode: a simulated PC used when `ui/index.html` is opened from disk (`file://`). Never served by the service |
| `docs/screenshots/` | README screenshots, captured from demo mode (see below) |
| `scripts/` | `install.ps1`, `uninstall.ps1`, `verify.ps1`, `screenshots.ps1` (regenerates `docs/screenshots` from demo mode with headless Edge) |
| `nuget.config` | Limits package sources to nuget.org |

### Run from source

Without admin rights some system processes can't be inspected or controlled (the UI shows a banner). **Use a port
other than 47800 if the service is installed.**

```powershell
dotnet run --project src/LagScope.Service -- --port 47811 --open
```

This prints a URL containing a dev access token (stored in `%LOCALAPPDATA%\LagScope\token.txt`) and opens it.

To test the tray helper the way the installed service uses it (the service can't see the desktop), add
`--no-desktop` to the service and run the tray against the same port:

```powershell
dotnet run --project src/LagScope.Service -- --port 47811 --no-desktop
dotnet run --project src/LagScope.Tray -- --port 47811
```

Note that the tray helper runs one instance per user session. Exit the installed one from its menu first.

### Command-line options

| Program | Option | Meaning |
|---|---|---|
| `LagScope.exe` | `--port <n>` | Port to listen on (default 47800) |
| | `--open` | Open the UI after starting (console mode) |
| | `--no-desktop` | Behave like the installed service: no window titles or Explorer from the service itself; rely on the tray helper |
| | `--token-file <path>` | Use a specific token file |
| `LagScope.Tray.exe` | `--port <n>` | Service port (default 47800) |
| | `--hotkey <keys>` | Global hotkey (default `Ctrl+Alt+L`) |
| | `--open` | Open the UI (if the tray is already running, only does that) |

### Target framework

Both projects target `net8.0-windows`. .NET 8 support ended in November 2026; moving to .NET 10 means changing
`TargetFramework` to `net10.0-windows` in both `.csproj` files, the runtime checks in `scripts/verify.ps1`, and the
SDK requirement in this README.

---

## How it works

```
 ┌─────────────────────────── Session 0 (SYSTEM) ───────────────────────────┐
 │  LagScope.exe (Windows service, High priority)                            │
 │   Sampler thread, 1×/s ─► Collector ─► History (600 samples + lag events) │
 │   Kestrel on 127.0.0.1:47800: /  (UI)   /ws (live + rewind)   /api/action │
 └───────────────▲──────────────────────────────────────▲───────────────────┘
                 │ WebSocket (token)                     │ WebSocket ?client=tray (token)
 ┌───────────────┴──────────┐               ┌────────────┴───────────────────┐
 │ Edge app window: ui/      │               │ LagScope.Tray.exe (your session)│
 │ index.html                │◄── goto ──────│ icon · hotkey · notifications   │
 │ views, rewind, actions    │               │ window titles ─► service        │
 └───────────────────────────┘               │ open file location ◄─ service   │
                                             └────────────────────────────────┘
```

**Collection (once per second, a few milliseconds of work):**

- One `NtQuerySystemInformation(SystemProcessInformation)` call returns every process with CPU times, private
  working set, commit, **hard fault count**, I/O bytes, parent PID and thread states (all threads suspended →
  "Suspended").
- `GetSystemTimes` → total CPU. `GetPerformanceInfo` → commit, kernel paged/non-paged pools.
  PDH → DPC and interrupt time per core, and the standby/modified/free memory lists.
- Labels: window titles (from the tray helper, or directly in dev mode), the services inside each `svchost.exe`,
  roles from command lines (Chrome/Edge/Electron `--type=…`, runtime scripts like `node vite.js`), and file descriptions.

**Grouping into apps:** walk up the parent chain until reaching a launcher (Explorer, services, shells, terminals),
so e.g. all Chrome processes form "Google Chrome", while a `node` dev server started from a terminal is its own app.
Roots with the same executable are merged. Windows core processes form "Windows system" and all `svchost.exe` form
"Service Host"; both are protected. Parent links are validated by creation time to survive PID reuse.

**History and lag detection:** a 600-sample ring buffer (10 minutes). Each second is checked against the thresholds
in [Install options](#install-options); consecutive matching seconds merge into one event, which records its peak
and culprit (top app by the relevant metric).

**Suspects:** per app, score = CPU (5 s average) + memory growth over 5 min / 50 MB + hard faults / 50 + disk MB/s / 5.
Only apps with a concrete reason are listed. Driver time and low memory add system-level suspects.

**Messages:** on connect the UI gets `hello` (10 minutes of system series + events); every second `point` (one series
sample + events) and, while live, `view` (full process table, suspects, memory). Rewinding sends `{type:"view", t}`
and gets that second's view; the tray only receives `point`s.

---

## Security model

The service runs as LocalSystem and can kill processes, so access is locked down:

- Listens on `127.0.0.1` only, so it's never reachable from the network.
- Requests whose `Host` isn't `127.0.0.1:<port>`/`localhost:<port>` are rejected (defeats DNS rebinding), and so are
  requests whose `Origin` is any other site.
- Every API and WebSocket call needs a random 256-bit token, stored in `%ProgramData%\LagScope\token.txt` with an ACL
  for SYSTEM, Administrators and the installing user only. The token reaches the page in the URL fragment (never sent
  to the server as part of the URL), is kept in session storage, and is removed from the address bar.
- POSTs must be `application/json` (forcing a CORS preflight, which is never approved). Strict Content Security
  Policy, no framing, `no-store` caching.
- Every action re-checks PID plus process creation time, so a reused PID can't be hit by mistake. Critical Windows
  processes, service hosts and LagScope itself are refused server-side.
- Window titles from the tray stay on the machine and are only shown in the local UI.

---

## Known limits and roadmap

- **Driver attribution:** DPC/ISR time is measured but the specific driver isn't named yet (needs an ETW kernel
  session). Meanwhile, [LatencyMon](https://www.resplendence.com/latencymon) can name it.
- **Without the tray helper**, the installed service shows no window titles, sends no notifications, and "open file
  location" copies the path instead. The UI shows a banner when that's the case.
- Per-process GPU and network usage aren't shown yet.
- Single machine, single user: the token is set up for the installing user.


---

## License

[MIT](LICENSE)

