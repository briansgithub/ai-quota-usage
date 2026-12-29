# Usage Widget for Windows

Native Windows 10/11 x64 port of Usage Widget 1.5.2. One self-contained `.exe` shows Cursor, Grok Bot, and OpenAI Codex usage: **percent used** labels (`37% used`) and bars filled to the used fraction. Bar **color** is pace-relative, not raw used-%: expected used = elapsed fraction of that meter’s window (5-hour, 7-day weekly, Cursor billing-cycle start/end). Behind pace → red, on pace → pale, ahead → green, saturating at ±25 percentage points of delta (actual − expected). 100% used is always green. Unknown windows stay pale. A thin tick marks the on-pace position. Cursor and Grok Bot also show an **on-demand** dollar-cap bar when the account has a spend limit (`On-demand  $12.34 / $50`, % of cap, reversed green→white→red, no pace tick, no threshold notifications). Reset lines stay `Reset: <weekday> <hour> (<Xd Yh>)` with closer deadlines emphasized, plus `Manual resets: N (exp MM/DD)`, stale/error state, and an activity-driven refresh (every 1.5–15 minutes per service, see [Adaptive refresh](#adaptive-refresh-178)) plus manual refresh. All times are America/New_York. Since **1.7.6** the mini panel and dashboard follow the Android 1.7.17 widget and app; see [Mini panel and dashboard](#mini-panel-and-dashboard-176).

This folder is the Windows port. Quota remaining notifications are implemented here and in the Android app.

## How it looks on Windows

There is no Windows 11 Widgets-board tile. The glanceable surface is:

- A **system-tray** icon (bold blue meter with a dark rim, multi-resolution 16–256). Hover shows **only** the compact used-% popup (native NotifyIcon tooltip is suppressed; the icon’s accessible name stays “Usage Widget”). The popup is anchored to the tray icon on the work-area side of the taskbar, with a 10 DIP gap, and stays up while the pointer is over the tray icon. It hides as soon as the pointer leaves the icon, including when the pointer is over the popup or the gap. The popup lists the mini panel's visible quota bars in the same order, including its on-demand and usage-left settings. If there are no visible bars, it shows a single short status line. Left-click restores windows hidden with Minimize. Double-click opens the full window. Right-click: Open, Refresh, Sign in, Always on top, Start with Windows, **Exit**. A tiny corner dot marks **stale** (amber) or **error/expired** (red) only — high used-% is green on the bars, so there is no orange “low remaining” cue.
- A compact **mini panel** (Keep on top **off** by default, default size **280×680**). Click the title strip (or the pin button on the left) to toggle Always on top; refresh and the widget-settings gear sit at the lower right; drag past the system drag threshold only moves it. Double-click does not toggle twice. Hover to fade in **Minimize** (tray), **Maximize/Restore** (full window), **X / Exit**. Right-click the title strip for **Keep on top**, kept in sync with the tray. Resize from any edge or corner; **all content scales** to the measured stack (Cursor, Grok Bot, **Codex**, and the footer) so the last card is never cropped and there is no scrollbar. **Model logos scale with the window**: they shrink with the panel when it is smaller than the default, and grow with the larger side when the panel is widened or heightened. Stopwatch, calendar, and puzzle icons stay at the design size and sit to the right of the model logo. Size and position are saved and clamped to the monitor work area. The panel never uses the taskbar.
- A **full window** with the same cards plus sign-in/sign-out, pacing %, notification toggles, quiet hours, and start-with-Windows. Its Minimize also hides to the tray; its X exits the app the same way.

## Mini panel and dashboard (1.7.6)

Same layout and wording as the Android 1.7.17 home-screen widget and app (`ANDROID_PARITY_PLAN.md` lists what was ported):

- **Rows**: group and software headings, one line per bar (`title`, optional `2 windows · 12h slack`, `37%`), a thin pace bar, then one caption under a run of bars with the same reset: `Wed 1 PM · 1d 15h · [1] 12/10`. The dim `·` separates values; the countdown is live, colored by urgency (bold unless more than two days out, `due` once passed); manual-reset credits ride on the weekly (else 5-hour, else plan) caption, or on the software heading (`Codex · [1] 12/25`) when there is none. Every weekly bar with a 5-hour partner (Codex, Claude, Gemini Google and 3rd-party weekly) shows its own slack and the number of 5-hour windows still needed, at that model's learned rate.
- **Pacing options** (dashboard settings): **5-hr limits first** lists the 5-hour group above weekly/monthly when Group by limit length is on. **Skip 1–10 AM** treats 1:00–10:00 AM in the PC's local time zone as unusable, so even-pace markers, slack, latest starts, reminder times, and weekly-only even pace count usable hours only.
- **Sign-in rows**: `Claude · Sign in`; a notice such as Gemini's request to sign in again shows as is and opens that sign-in.
- **Refreshing**: the title reads `Refreshing…` and the refresh button turns into a spinner while a refresh runs (at once on click, never longer than 3 minutes). The panel shows quota rows only; the next-refresh time is on the dashboard.
- **Dashboard**: header icons refresh (spinner while refreshing), widget settings, alerts and diagnostics. **Widget settings** is a collapsible card, collapsed until the header gear or the mini panel gear opens it. Then `Updated 3m ago · 2:14 PM`, a faint `Next refresh · 12m`, the **widget preview** (the same rows as the panel), and the **Accounts** card (Re-auth / Sign in / Sign out, notices joined to the status line) with the Alerts and diagnostics link. **Keep reset times** is always listed and enabled once **Only models with usage remaining** is on.

## Prompt history (1.7.7)

### Adaptive refresh (1.7.38)

Each service (Codex, Gemini/Antigravity, Allmodels, Cursor/Grok Bot, Gemini Web, Claude) uses a per-provider adaptive schedule calibrated to how its own usage webpage refreshes, with concurrent provider fetches and in-memory metadata caching (OpenAI session JWT + 60 s reset credits, Claude org ID, Allmodels recent top-up, Gemini `loadCodeAssist`) to minimize HTTP requests per check:

| Provider | Active (bars moving) | Warm (agent active) | Idle (`<30m` / `30–60m` / `>60m`) |
|---|---|---|---|
| **Codex** (`chatgpt.com` polls 5–30 s in background) | 30 s – 2 min | 45 s (onset 10–20 s) | 2 / 4 / 5 min |
| **Gemini (Antigravity)** (first-party OAuth RPC) | 30 s – 2 min | 45 s (onset 10–20 s) | 2 / 4 / 6 min |
| **Allmodels** (30 s frontend `staleTime`, cached top-up) | 30 s – 2 min | 60 s (onset 10–20 s) | 2 / 4 / 5 min |
| **Cursor / Grok Bot** (60 s `/api/usage-summary` `staleTime`) | 60 s – 2.5 min | 90 s (onset 15–30 s) | 3 / 5 / 6 min |
| **Gemini Web** (no site auto-poll, 3.8 KB GraphQL GET) | 60 s – 3 min | 2 min (onset 15–30 s) | 3 / 5 / 6 min |
| **Claude** (5 min foreground site poll, Cloudflare) | 60 s – 3 min | 90 s (onset 15–30 s) | 5 / 8 / 10 min |
| **Failures (all providers)** | — | — | 5, 10, 20, 30 min (HTTP 429: 15, 30 min) |

Every interval gets ±20% random jitter plus a small random offset (clamped to the provider's min gap, 25–50 s), so requests never land on a fixed beat, and new agent activity never overrides failure/429 backoff. "Agent working" comes from file-change notifications on `~/.claude/projects` (Claude Code), `~/.codex/sessions` (Codex), `~/.gemini/antigravity` (Antigravity), and `~/.cursor/ai-tracking` + `~/.cursor/chats` (Cursor), plus mirrored folders from other PCs under `~/AgentLogs/<pc>/`. The widget never reads those files. These background checks fetch only the services that are due and do not show the spinner; the refresh button, sign-in and reset instants still fetch everything concurrently. The dashboard's faint line shows `Next refresh · 30s · Checking often: Codex ~30s, Claude ~1.5m` while a service is on a fast schedule. With **Debug logging** on, `log.txt` records each check and every service's mode and next check.

The dashboard's **Prompt history** card keeps a copy of every prompt the agent-dispatch hub has recorded, from every PC (Claude Code, Codex, Antigravity and dispatched tasks), like the Android app's prompt history. After each usage refresh it fetches new and recently changed prompts from the hub's `/api/analytics/ledger` (at most every 10 minutes, the whole ledger once a day; **Sync now** fetches everything). The card shows the count per PC, the last sync, the latest prompts (time, PC, tool, model, 5-hour %), **Export…** (JSON Lines) and **Open folder**. The hub address defaults to BigBoy's Tailscale address `http://100.99.98.52:8780` and can be changed in the card.

Each of the three cards (full window **and** mini panel) shows signed-in / not signed in / **sign-in expired**. A **Sign in** button appears only when that card needs it (never signed in, expired/rejected session, or an HTTP 401/403). Transient network errors keep last-good numbers with a stale marker and **Retry**. There is no visible Sign out; right-click a card for **Sign out** (Grok Bot: “also signs out Cursor”, and the reverse), plus Sign in / Refresh when useful. Cookie paste remains as a fallback.

## How each service signs in

There is **no separate Grok/xAI account** in this app (Android or Windows). Grok Bot weekly usage is Cursor’s Sand/Bot meter.

| Card | Real login | Cookie the fetcher needs | After sign-in |
| --- | --- | --- | --- |
| **Cursor** | WebView2 at `https://cursor.com/dashboard/spending` (WorkOS / Google / GitHub / email as the site offers). No invented desktop OAuth. | `WorkosCursorSessionToken` on `cursor.com` | `GET cursor.com/api/usage-summary` |
| **Grok Bot** | **Same Cursor login.** The Grok card’s Sign in opens that same Cursor WebView2. Signing out of Grok signs out of Cursor (shared session). | Same `WorkosCursorSessionToken` | `POST cursor.com/api/dashboard/get-sand-usage-status` with `Origin: https://cursor.com` |
| **Codex** | WebView2 at ChatGPT login (`chatgpt.com/auth/login`, fallback `auth.openai.com`). No device-code flow — ChatGPT does not publish one this app can use. | `__Secure-next-auth.session-token` (and chunks) on `chatgpt.com` | `GET /api/auth/session` then WHAM `/backend-api/wham/usage` |

The sign-in window auto-closes once that session cookie is present **in WebView2** (not merely leftover in local storage), then usage refreshes immediately.

Notifications are Windows toasts via the tray app: “usage is back” for 5-hour and weekly resets, use-it-or-lose-it pacing alerts, and **quota remaining** threshold crossings (Grok Bot weekly and Cursor models on by default; Codex off). Toasts are tagged by notification slot like Android notifications: each 5-hour limit shares one slot across its threshold, reset and global-reset toasts, so a newer figure replaces the older toast in Action Center, and only the latest of several in one refresh is shown. When a 5-hour window resets, its old toast is removed from Action Center even if "usage is back" toasts are off. Fired-state is stored in `%LocalAppData%\UsageWidget\settings.json`. Dismissing a usage, pacing, quota, or stale notification on the phone or a PC records that alert on the dispatch hub, and the other devices clear the same notification within about 15 seconds. **Send test notification** is in Settings, or:

```text
UsageWidget.exe --test-notification
```

That posts a toast through the running instance (flag file) or standalone, then exits if no instance was running.

## Run

1. Unzip `UsageWidget-win-x64-1.5.2.zip`.
2. Double-click `UsageWidget.exe`.
3. If SmartScreen says “Windows protected your PC”, choose **More info → Run anyway**. The build is unsigned.
4. On each of the three cards, tap **Sign in**. Grok Bot uses your Cursor sign-in; Codex uses ChatGPT. The window closes by itself when the session cookie is captured.

Requires 64-bit Windows 10 (1809+) or Windows 11. WebView2 Evergreen is already on Windows 11; on older Windows 10 install [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) if the sign-in window is blank.

No .NET runtime install is needed (self-contained win-x64).

## Where data is stored

`%LocalAppData%\UsageWidget\`

| File | What |
| --- | --- |
| `cookies.bin` | Session cookies, DPAPI-encrypted for the current Windows user |
| `snapshot.json` | Last-good usage snapshot (no passwords) |
| `settings.json` | Panel position and size, keep-on-top, alerts, quota threshold rules/fired-state, quiet hours, start-with-Windows, debug logging |
| `prompt_history.jsonl` | Every PC's prompts from the dispatch hub, one record per line, oldest first (analysis-ready); `prompt_history.meta.json` holds the sync state |
| `log.txt` | Optional debug log (Settings → Write debug log, or `USAGEWIDGET_DEBUG=1`) |
| `webview\` | WebView2 profile (browser cookies for the embedded sign-in window) |

Sign-out from the app clears that provider’s cookies. Uninstall = delete the folder and the exe.

## Build from source (optional)

From `windows/` with the .NET 8 SDK:

```bash
dotnet test UsageWidget.Core.Tests/UsageWidget.Core.Tests.csproj -c Release
dotnet publish UsageWidget.App/UsageWidget.App.csproj -c Release -r win-x64 --self-contained true \
  /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true \
  /p:EnableCompressionInSingleFile=true /p:DebugType=none
```

**Auto-update (BigBoy and machine1):** run `tools/install-auto-update.ps1` once per PC. It registers the per-user `UsageWidgetAutoUpdate` logon task, which polls the publish exe every 30 s. When it differs from `%LOCALAPPDATA%\UsageWidget\UsageWidget.exe` and is not an older version, it exits the running widget, installs the new exe (keeping `.previous`/`.previous2`) and starts it. machine1 sees BigBoy's publish folder through the Syncthing mirror, so one `dotnet publish` on BigBoy updates both. Log: `%LOCALAPPDATA%\UsageWidget\auto-update.log`.

Cross-compiling from Linux works with `EnableWindowsTargeting`. Core unit tests run on Linux.

## Not ported

- Android home-screen Glance widget / WorkManager (Windows uses tray + mini panel + DispatcherTimer).
- Windows 11 Widgets Board (not required).
- EncryptedSharedPreferences / Android Keystore (Windows uses DPAPI).
- Notification channels and POST_NOTIFICATIONS (Windows toasts / optional balloon fallback).
- Hidden WebView HTML fallback uses a 1×1 WebView2 window instead of Android’s hidden WebView.

Paid usage and model selection are not part of this app.
