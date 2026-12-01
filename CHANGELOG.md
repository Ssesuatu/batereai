# Changelog

## 0.2.0 - 2026-12-01

- **Live Antigravity quota restored for T3 Code 0.1.13+:** T3 Code 0.1.13+ stopped writing
  `usageLimits` for Antigravity, leaving cards stuck on "quota not reported". Batereai now reads
  each configured Antigravity account's existing credentials under
  `userdata\providers\antigravity\*\antigravity-acp` (read-only), refreshes expired OAuth tokens
  using Antigravity's own `agy.exe` client, fetches live model-family quota windows and reset
  timers in the background every two minutes (and on manual Refresh), and caches the last reading
  in `%LOCALAPPDATA%\t3-usage\antigravity.json`.
- **Account email & subscription plan badges:** Cards now display the account email and detected
  subscription tier (`Ultra`, `Pro`, `Plus`, `Free`, etc.) as a compact badge under the toggle
  switch, with optional manual overrides via `~/.t3/t3-usage-plans.json`.
- **Sleeker quota-only Composer Pill:** Simplified the composer pill to focus on the active
  model's effective remaining quota ring, percentage, and reset timer (`[ ◔ 62%  ↻ 2h 13m ]`),
  removing the `WARM`/`CTX` segments and replacing the 1-second polling loop with a calm 60-second
  countdown tick.
- **Instant model picker sync & accurate switching:**
  - Selecting a model from the Board or T3 Code's native picker now updates the active pill and
    board highlight immediately instead of waiting for SQLite WAL flushes.
  - Fixed a prefix-collision bug in `T3Driver.RowMatch` when two provider names share a prefix
    (for example `Alpha` vs `Alpha2`).
  - Preserved the tracked thread ID across transient UI Automation timeouts.
- **Board polish & reliability:** Embedded the Antigravity provider icon directly into
  `Batereai.exe`, added a compact version badge in the Board header, tightened model list rows,
  removed the redundant reset line under card percentages, and skipped Kiro background refreshes
  when the Kiro provider is disabled in T3 Code.

## 0.1.2 - 2026-11-14

First public release.

- **Composer pill inside T3 Code:** anchors left of T3 Code's model picker to show model-specific
  remaining quota (`%`) and reset countdown, prompt-cache warmth (`WARM` / `COLD` / `active`) with
  live or estimated countdown, and conversation context usage (`CTX` with 80% / 90% alerts), plus
  hover tooltips, `−`/`+` segment collapse, and responsive width step-downs.
- **Multi-account & multi-provider Board (`Ctrl+Alt+U`, pill click, tray click, or second launch):**
  top battery-ring overview strip, per-provider quota window bars (`5h`, `Weekly`, `Monthly`,
  `Credits`, and model-family pools), per-model effective quota, one-click model switching into
  T3 Code, provider on/off syncing (`+ Manage` / `M` with `.t3usage.bak` backup and undo),
  **Best fit** (`F`), **Pin on top** (`P`), drag-and-drop card/ring reordering, and full keyboard
  navigation.
- **Manual live refresh (`R`):** refreshes provider quotas through the local T3 Code server across
  Stable, Beta, Dev, and Nightly installs, plus Kiro monthly credits via `kiro-cli` when installed.
- **System tray & autostart:** dynamic battery-fill tray icon, `--background` silent autostart
  (**Start with Windows**), `--quit` shutdown flag, and clean startup on machines where T3 Code has
  not run yet.
- **Local-only & zero-dependency build:** single C# / .NET Framework 4.8 executable using Windows'
  built-in `winsqlite3.dll` (`SQLITE_OPEN_READONLY`), a short-lived `orchestration:read` localhost
  session for manual refresh, and zero telemetry or internet traffic.
