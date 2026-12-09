# Changelog

All notable changes to **Night Lite** are tracked here and published automatically with each GitHub Release.

## [Unreleased]

<!-- New changes are automatically logged here and rolled into the next release by .\scripts\release.ps1 -->

## [1.0.0] - 2026-12-09

### Added
- Zero-admin Windows Installer (`NightLite-Setup.exe`) supporting both fresh installs and in-place updates while preserving all saved schedules, moods, and Windows Night Light backups.
- Self-contained Portable ZIP download (`NightLite-Portable-win-x64.zip`) requiring zero `.NET` runtime installation.
- In-app **Version & Updates** panel with **Check for Updates** and one-click **Download Update** in **Safety & Settings**.
- Graceful `--exit` shutdown handling so installer upgrades cleanly restore brightness and close minimized tray instances.
- Automated GitHub Actions release workflow and self-tracking release script (`scripts/release.ps1`).

### Changed
- Updated the built-in **Falling Asleep** mood preset from `55%` to `85%` relative brightness (with automatic migration for existing configs).
- Enforced a hard `20%` minimum total brightness floor across all relative dimming sliders, schedules, and power-state baselines (direct manual brightness sliders retain their `15%` floor).
- Expanded `README.md` with installer/portable download instructions and full guides for scheduling and power-aware laptop brightness.

