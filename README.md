  <p align="center">
  <img src="assets/banner.jpg" alt="Night Lite Banner" width="100%" />
</p>

<p align="center">
  <img src="assets/icon.png" alt="Night Lite Icon" width="84" />
</p>

<h1 align="center">Night Lite</h1>

<p align="center">
  A sleek, GPU-safe native Windows interface for the built-in <strong>Windows Night Light</strong> feature—built with <strong>C# / .NET 8 and WPF</strong>.
</p>

## Why Night Lite?
Third-party screen tinting apps often inject custom gamma Lookup Tables (`SetDeviceGammaRamp`) directly into the display driver, which can conflict with modern GPUs, WDDM 3.x, Auto Color Management (ACM), or HDR and cause visual artifacts.

**Night Lite never touches your GPU or display driver.** It communicates strictly with Windows' own per-user (`HKCU`) Night Light CloudStore settings—giving you the safety of Windows' native display pipeline with the customization Windows Settings left out.

## Key Features
- **Zero-GPU-Hook Safety:** Strictly standard-user `HKCU` CloudStore sync (no admin privileges, no gamma-ramp APIs, automatic first-run registry backup, 1-click Restore Native State, and Dry-Run Simulation Mode).
- **Live Warmth & Kelvin Control:** Sleek gradient Kelvin/Strength slider (`1200K–6500K`), zero-flash real-time preview while dragging, reactive ambient glow, and 2-way sync with Windows Quick Settings.
- **Power-Aware Laptop Brightness (Native WMI):** Opt-in internal laptop panel control that dims relative to customizable **Plugged In**, **On Battery**, and **Energy Saver** baselines, enforces a `15%` safety floor, syncs passively with `Fn` keys, and restores cleanly on pause or exit.
- **Per-Day Custom Schedules & Calendar Date Rules:** Multi-phase schedules for every day of the week with smooth gradual fade ramps, reusable weekly profiles, multi-day editing, and date-range overrides.
- **Quick Pause & Customizable Global Shortcut:** Pause Night Light (and brightness) for **30 min**, **1 hour**, **2 hours**, **Until Next Shift**, or **Until Tomorrow**—or bind your own global shortcut (default `Alt + End`, native Win32 `RegisterHotKey`, zero keyboard hooks) to toggle pause/resume from anywhere.
- **Conditional Auto-Pause & Smooth Fading:** Automatically suppress Night Light during fullscreen apps/games or when specific user-chosen programs are in the foreground, with optional **Smooth Warmth Fading** (`1–8s`) instead of instant snapping.
- **Mood Presets & System Tray Flyout:** One-click warmth (and optional relative brightness) moods plus a lightweight taskbar tray flyout (`0%` GPU rendering when hidden in the tray).

---

## Getting the App (Installer, Portable ZIP, or Build from Source)

### Option 1: Download from GitHub Releases (Recommended for Most Users)
Open the **[Releases](https://github.com/Jonathonathon/Night-Lite/releases)** page on the right side of this repository. Every release is **self-contained** (no `.NET` runtime installation required, and nothing is installed system-wide—all runtime files stay privately inside Night Lite's own folder) and includes two choices:

1. **`NightLite-Setup.exe` — Windows Installer *(Recommended)*** ([Direct Latest Download](https://github.com/Jonathonathon/Night-Lite/releases/latest/download/NightLite-Setup.exe))
   - Installs cleanly per-user in `%LocalAppData%\Programs\Night Lite\` (**zero admin / UAC prompts**), adds a Start Menu shortcut, and registers cleanly in Windows **Settings → Apps → Installed apps**.
   - **Updating later:** Just run the latest `NightLite-Setup.exe`—it automatically closes any running tray instance, upgrades Night Lite in place, and **preserves 100% of your schedules, mood presets, and Windows Night Light backup**.
   - You can check for new versions anytime inside the app under **Safety & Settings → Check for Updates**.
2. **`NightLite-Portable-win-x64.zip` — Portable ZIP** ([Direct Latest Download](https://github.com/Jonathonathon/Night-Lite/releases/latest/download/NightLite-Portable-win-x64.zip))
   - Extract to any folder and double-click `NightLite.exe`—no installation required.

> **SmartScreen note:** Because this is an unsigned open-source app, Windows Defender SmartScreen may show *"Windows protected your PC"* on first launch. Click **More info → Run anyway** if you trust the release (you can also verify downloads against the attached `SHA256SUMS.txt`).

### Option 2: Build It Yourself from Source
Because compiled binaries (`bin/`, `obj/`, `installer/output/`) are excluded from git, cloning the repository gives you source code only. Once you build the project with the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), **`NightLite.exe` is created here**:

| Build Command | Output Location |
| :--- | :--- |
| `dotnet build NightLite.sln -c Release` | `src\NightLite.App\bin\Release\net8.0-windows\NightLite.exe` |
| `dotnet build NightLite.sln` *(Debug)* | `src\NightLite.App\bin\Debug\net8.0-windows\NightLite.exe` |
| `.\scripts\build-installer.ps1` | `installer\output\NightLite-Setup.exe` + `NightLite-Portable-win-x64.zip` |

> **Tip:** You can turn on **Launch Night Lite silently in system tray at Windows startup** inside **Safety & Settings** (or during setup) so it starts quietly minimized (`--minimized`).

---

## Quick Start for First-Time Users
1. **Launch `NightLite.exe`** — On first run, Night Lite automatically saves a backup snapshot of your original Windows Night Light registry state.
2. **Test the Warmth Slider** — In **Control Center**, toggle Night Light on and drag the slider from `6500K` (Daylight) down to `1200K` (Deep Amber) to see live, zero-flash warmth updates.
3. **(Laptop Users) Opt Into Brightness** — Toggle **Laptop Brightness** next to the Night Light switch, then open **Safety & Settings** to customize your **Plugged In / On Battery / Energy Saver** baseline levels.
4. **Customize Your Schedule** — Open the **Schedule** tab to adjust phases, fade durations, or assign custom profiles to specific calendar dates.
5. **Set Up Auto-Pause & Shortcut** — Open **Auto-Pause Rules** to enable fullscreen suppression, exclude color-critical apps/games, or record your preferred global pause shortcut.

---

## How Scheduling Works

Night Lite replaces Windows' basic single-sunset/sunrise toggle with a flexible multi-phase scheduler:

- **Weekly Schedule Profiles:** Maintain multiple reusable weekly routines (e.g., *Standard Week*, *Late Night / Gaming*, *Holiday / Vacation*). Create, rename, duplicate, or set any profile as your default from the top of the **Schedule** tab.
- **Multi-Phase Daily Schedules:** Each day of the week (`Mon–Sun`) can have as many timed phases as you like. Every phase configures:
  - **Start Time & Label** (e.g., *Evening Wind-Down* at `20:00`)
  - **Mood Link or Custom Values** — Pick a saved Mood Preset or customize Warmth (`1200K–6500K`) and optional **Laptop Brightness** (`20%–100%` relative) directly.
  - **Fade (min)** — How many minutes to gradually ramp into that phase's warmth and brightness. Fade durations are automatically clamped so a ramp never overlaps the previous phase.
- **Multi-Day Editing (`Toggle Days`) & Reordering:**
  - Click **Toggle Days** to select several days at once (for example, Mon–Fri) and edit them together.
  - Drag any phase using the `⋮⋮` handle on the left to reorder phases quickly.
  - Schedule edits stay in draft mode until you click **Save**, so you can preview the updated 24-hour warmth curve before applying.
- **Calendar Date Profile Rules:** Assign any saved Schedule Profile to a single date or an inclusive date range (such as a holiday week or late-night project sprint). If two date rules overlap, the **most specific (shortest) date range wins automatically**; when the date passes, Night Lite returns to your default weekly profile.
- **Temporary Manual Overrides:** Dragging the warmth slider or applying a Mood Preset temporarily overrides the active schedule without breaking it. Night Lite automatically resumes your schedule at the next phase shift—or immediately whenever you click **Resume Schedule**.

---

## How Laptop Brightness Works

Laptop brightness control is **opt-in**, **driver-safe**, and **power-aware**:

- **Native WMI Backlight Control (No Hooks, No Admin):** Night Lite communicates exclusively with Windows' built-in `root\wmi` internal display backlight interface. Desktop monitors without an OS-managed internal panel are detected automatically and brightness controls stay cleanly hidden.
- **Power-Aware Relative Dimming:** Laptops rarely run at the same brightness on battery as they do plugged into wall power. Instead of forcing one rigid percentage everywhere, Night Lite uses **three customizable 100% baselines** (configured in **Safety & Settings**):
  - **⚡ Plugged In (AC)** — default `80%`
  - **🔋 On Battery** — default `50%`
  - **🍃 Energy Saver** — default `35%`
  - Schedule phases and Mood Presets (like *Falling Asleep* at `85%` relative) specify a **relative dimming scale (`20%–100%`)** multiplied against whichever power baseline is currently active (for example, `85%` relative resolves to `68%` plugged in, or `42%` on battery—and the UI shows the live resolved percentage next to each phase).
  - Plugging in, unplugging, or toggling Windows Energy Saver automatically recalculates and applies the matching brightness after Windows finishes its power transition.
- **Safety Floor & Battery Saver Protection:**
  - Relative dimming sliders and schedules enforce a hard **20% minimum total brightness floor** (adjustable up to `40%` in Safety & Settings), while direct manual brightness sliders enforce a **15% floor** so the display can never be accidentally blacked out.
  - When **Respect Windows Battery Saver** is enabled, automated schedules will **never brighten** your screen above its current level while Energy Saver is active.
- **Passive 2-Way Hardware Sync:** Using your laptop's physical `Fn` brightness keys or Windows Quick Settings updates Night Lite's slider automatically and pauses scheduled brightness changes until the next phase shift so Night Lite never fights your manual adjustments.
- **Automatic Restore on Pause & Exit:** Quick Pause, Auto-Pause, and the global pause shortcut restore your pre-pause brightness (and re-apply it when you unpause). Exiting Night Lite restores your starting brightness—or your current power baseline if your power source changed during the session.

---

## Auto-Pause Rules & Custom Pause Shortcut

- **Fullscreen Auto-Suppression:** Detects exclusive Direct3D and borderless fullscreen windows using passive Win32 window queries (zero DLL injection, anti-cheat friendly) and restores Night Light automatically when you Alt-Tab or exit.
- **Excluded Programs List:** Pick from currently running apps, browse for an `.exe`, or type a process name (e.g., `photoshop.exe`) to pause Night Light automatically whenever that window is focused.
- **Smooth Warmth Fading:** Instead of snapping abruptly to daylight and back, Night Lite smoothly streams Windows 11's native live preview ramp over `1–8` seconds when Auto-Pause or the Pause Shortcut engages or resumes.
- **Customizable Global Pause Shortcut:** Click the shortcut box in **Auto-Pause Rules** (even while the toggle is OFF) and press your desired key combination (e.g., `Alt + End`, `Ctrl + Shift + P`, or `F9`). Press `Esc` to cancel or **↺ Reset** to return to `Alt + End`. Pressing your shortcut once pauses both warmth and brightness for your chosen duration; pressing it again resumes early.

---

## Requirements, Settings Storage & Uninstalling

- **OS:** Windows 10 or Windows 11 (64-bit). Optimized for Windows 11 native Night Light CloudStore live preview.
- **Privileges:** Standard user only—never asks for UAC / Administrator elevation.
- **Where Your Settings & Backups Live:** Stored locally per user in `%LocalAppData%\NightLite\` (`config.json` and your original first-run Windows Night Light registry backup). Nothing is written to the project folder.
- **Safety & Recovery:** Open **Safety & Settings** at any time to toggle **Dry-Run Mode** (test schedules without writing to Windows), view the live activity log, or click **Restore Native State** to roll back to your original Windows Night Light configuration.
- **Clean Uninstall:** Turn off **Launch automatically at Windows sign-in** in **Safety & Settings**, exit Night Lite from the tray icon, and delete `NightLite.exe` and `%LocalAppData%\NightLite\`.

---

## Architecture
```text
NightLite.sln
├── src/
│   ├── NightLite.Core/            # Pure C#: Bond CloudStore codec, 7-day & date-profile scheduler, power-relative brightness math
│   ├── NightLite.Infrastructure/  # Safe HKCU registry adapter, WMI brightness & power monitor, passive foreground watcher, JSON store
│   └── NightLite.App/             # WPF dark-glass UI, 24h warmth curve control, system tray & quick flyout
└── tests/
    └── NightLite.Core.Tests/      # xUnit test suite covering binary codec round-trips, brightness scaling & schedule logic
```

## Building & Running Tests from Source
Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10/11:

```powershell
# Build Debug or Release
dotnet build NightLite.sln -c Release

# Run unit tests
dotnet test tests\NightLite.Core.Tests\NightLite.Core.Tests.csproj -c Release

# Run directly from source
dotnet run --project src\NightLite.App\NightLite.App.csproj
```

To publish a clean single-file `.exe`:
```powershell
dotnet publish src\NightLite.App\NightLite.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

## License
MIT License — see [LICENSE](LICENSE).
