# Privacy

Batereai has **zero telemetry**, **zero analytics**, and never sends data to any Batereai-operated
server.

## What it reads

- T3 Code's data folder (`%USERPROFILE%\.t3`, or `%T3CODE_HOME%` if set): provider quota caches,
  settings, optional plan overrides (`t3-usage-plans.json`), and the local SQLite database for the
  active thread and selected model.
- The T3 Code window, through Windows UI Automation, to place the pill next to the model picker and
  switch models when you click a row on the board.
- The output of `kiro-cli chat --no-interactive /usage`, if Kiro CLI is installed and enabled.
- **Antigravity accounts (only when configured in T3 Code):** Because T3 Code 0.1.13+ no longer
  writes `usageLimits` for Antigravity, Batereai reads the existing Antigravity OAuth token files
  under `~/.t3/userdata/providers/antigravity/*/antigravity-acp` (read-only) and the OAuth client
  ID bundled in T3 Code's local `agy.exe` so it can query live quota for those accounts.

From T3 Code's SQLite database, Batereai reads only thread metadata (id, title, selected model,
timestamps). It never reads the text of your messages, never reads API keys for other providers,
and never writes OAuth tokens to disk or to its log.

## What it writes

| Where | What | When |
| :--- | :--- | :--- |
| `%LOCALAPPDATA%\t3-usage\` | Log (`t3usage.log`, rotated at 1 MB) and primary-instance PID file | Always |
| `%LOCALAPPDATA%\t3-usage\board-layout.json` | Card order and collapsed model lists | When you reorder or collapse cards on the board |
| `%LOCALAPPDATA%\t3-usage\antigravity.json` | Cached Antigravity quota windows, account email, plan tier, and project ID (no tokens) | Only when Antigravity accounts are configured in T3 Code |
| `%LOCALAPPDATA%\t3-usage\kiro.json` | Last Kiro credit reading | Only when Kiro CLI is installed, enabled, and returns usage |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\T3Usage` | Autostart entry | Only if you enable *Start with Windows* |
| `~/.t3/userdata/settings.json` | The `enabled` flag of a provider | Only when you turn a provider on or off in Batereai. A backup is kept as `settings.json.t3usage.bak`. |

## Network

Batereai sends **no telemetry** and never contacts any third-party analytics or Batereai server.
Network activity is limited to:

1. **Local T3 Code server (`ws://localhost`)** — opened only when you trigger a manual **Refresh**
   (`R`), authenticated with a short-lived 2-minute `orchestration:read` session that is revoked as
   soon as the refresh finishes. The session token is never written to disk or to the log.
2. **Google / Antigravity quota endpoints (only if you have Antigravity accounts configured in T3 Code)** —
   direct HTTPS calls from your machine to `oauth2.googleapis.com` (token refresh),
   `www.googleapis.com/oauth2/v2/userinfo` (account email when not already present locally), and
   `daily-cloudcode-pa.googleapis.com` / `cloudcode-pa.googleapis.com` (`loadCodeAssist` and
   `retrieveUserQuotaSummary`) to retrieve your own accounts' live quota windows and subscription
   tier. If you do not configure Antigravity in T3 Code, Batereai makes zero outbound internet
   requests.
