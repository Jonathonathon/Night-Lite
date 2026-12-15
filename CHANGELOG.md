# Changelog

All notable changes to **Night Lite** are tracked here and published automatically with each GitHub Release.

## [Unreleased]

<!-- New changes are automatically logged here and rolled into the next release by .\scripts\release.ps1 -->

## [1.1.0] - 2026-12-15

### Added
- Automatic background update check on launch with a subtle `UPDATE` badge on the **Settings** tab whenever a newer version is available.
- One-click **Install Update** button that downloads, SHA-256 verifies, silently installs the new release, and automatically restarts Night Lite.

### Fixed
- Improved dual-display warmth sync on laptops with Thunderbolt / external monitors so both the internal panel and external display update together.
- Saving an updated Fade duration in the Schedule tab now immediately recalculates and applies the new transition progress when you are in the middle of an active fade.
- Adjusting the currently active **Power-State Baseline Brightness** slider in Safety & Settings now updates your laptop's screen brightness live as you drag.
- Improved laptop brightness compatibility for ASUS and OEM displays (with automatic Windows Power API fallback when WMI backlight writes are ignored) and added brightness diagnostics to the Activity Log.

## [1.0.0] - 2026-12-09

### Added
- Zero-admin Windows Installer (`NightLite-Setup.exe`) supporting fresh installs and seamless in-place updates while preserving all saved schedules, moods, and Windows Night Light backups.
- Self-contained Portable ZIP option (`NightLite-Portable-win-x64.zip`) with no `.NET` runtime installation required.
- In-app **Version & Updates** section with **Check for Updates** and one-click **Download Update** in **Safety & Settings**.

### Changed
- Updated the built-in **Falling Asleep** mood preset from `55%` to `85%` relative brightness.
- Enforced a hard `20%` minimum total brightness floor across all relative dimming sliders, schedules, and power-state baselines (direct manual brightness sliders retain their `15%` floor).

