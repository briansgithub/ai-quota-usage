# Windows ↔ Android widget UI/UX parity plan (Windows 1.7.6)

Goal: the Windows mini panel, its dashboard preview and the dashboard itself look and behave like
the Android home-screen widget and app as of **Android 1.7.17**. Windows was last brought in line
with Android at **Windows 1.7.3** (Android 1.7.5, `c130dcb`, 2026-11-26) plus the hover-visibility
and 5-hour ordering follow-ups (`0ef3f07`, `d788edf`).

## What Android changed since Windows 1.7.3 (UI/UX only)

Reviewed with `git log main` from `c130dcb` to `ab8470a`.

| Android commit | Change | Windows today |
| --- | --- | --- |
| `cd57a2e` live reset countdowns | Reset captions count down between refreshes; past deadlines read **due** | Panel re-renders every second, so it is already live; "due" already used |
| `1f8096c` reset credits inline | Manual-reset credits ride on the reset caption: `Wed 1 PM · 1d 15h · [1] 12/10`; no separate "Manual" line | Separate `Manual [1]  12/10` row under the section |
| `126a09b` dashboard refresh indicator | App-bar refresh icon turns into a spinner while refreshing | Text "Refresh" button; status line swaps to "Refreshing…" |
| `ef029f6` inline settings easy to reach | App-bar gear; **Widget settings** card collapses (collapsed by default, opened by the widget gear); Accounts move to their own card below the preview with the **Alerts and diagnostics** link | Settings always expanded, accounts inside the settings card |
| `1fe30fd` / `d788edf` pace ordering | Short bars sorted by even pace | Already ported |
| `63c232a` Gemini sign-in notice (1.7.15) | Section notice shows as a tappable warn row in the widget (no "· Sign in" suffix); Accounts status joins it with " · " | Notice shown only in the dashboard accounts list |
| `c173423` 5h window count | Weekly slack reads `2 windows · 12h slack` | `12h slack` |
| `32954cee` Gemini pacing | Slack on **every** weekly bar with a 5-hour partner (Codex, Claude, Gemini Google weekly, Gemini 3rd-party weekly), each with its own learned rate | Slack only on Codex/Claude weekly (first spec per section) |
| `924b5be` 1.7.16 spinner + delimiters | While refreshing, header reads **Refreshing…** and the refresh button becomes a spinner; reset lines and software headings separate values with a dim `·` (`Codex · [1] 12/25`) | Double-space separators; no refreshing state on the panel |
| `c6d0411` 1.7.17 spinner cap | Spinner can never stick: hard 3-minute cap | n/a |
| `a01d4ab` (pre-1.7.3) widget header | Widget shows quota bars only, no "next MM:SS" footer; refresh and gear sit in the header | Footer still shows `next MM:SS` beside refresh/gear |

Out of scope (Android-only features, not widget UI/UX parity): the separate **Quota by Prompt**
widget and Token Efficiency Analytics screens (`62d0c8f`, `3ffbb67`, `3d6fc27`; they need the
agent-dispatch server over Tailscale), Android refresh plumbing (WorkManager, alarms, Glance state),
and the dashboard's Analytics app-bar button. The tray hover popup has no Android counterpart and
keeps its current design.

## Steps (one commit each)

1. **Plan** – this file.
2. **Core rows** (`UsageWidget.Core`, tests ported from Android `WidgetRowsTest`):
   - `WidgetRow.Reset` gains `Credits`; `WidgetRow.Manual` is removed. Credits go on the caption of
     the section's weekly bar (else its 5-hour bar) that has a reset; without one they go on the plan
     caption, else on the software heading (`Codex · [1]`). Format `[n] MM/dd, MM/dd`.
   - `WidgetRow.Meter` gains `WindowsNeeded`; slack comes from new `PacingPlanner.ForWeeklyMeter`
     for every weekly bar with a 5-hour partner; `PacingPlanner.FormatSlackWithWindows`.
   - `WidgetRow.SignIn` gains `WithSuffix`; an OK section with a `Notice` adds a notice row.
   - `WidgetRows.Delimiter = "·"`.
   - `RefreshSpinner` (show while a refresh runs, never longer than 3 minutes) and
     `RefreshSchedule.FormatNextRefresh` (`Next refresh · 12m`, like Android's dashboard).
3. **Mini panel + preview** (`WidgetView`, `MiniPanelWindow`):
   - Reset caption: muted clock, dim `·`, urgency-colored duration (bold unless relaxed, 12 pt when
     imminent), dim `·`, muted credits, single line with ellipsis.
   - Slack label `N windows · Xh slack`; notice rows without the suffix.
   - Title strip reads **Refreshing…** while refreshing and the footer refresh glyph becomes a
     spinning indicator; the `next MM:SS` footer text is dropped (Android widget shows bars only).
4. **Dashboard** (`DashboardWindow`, `DisplaySettingsPanel`):
   - Header: icon refresh (spinner while refreshing), gear (expand + scroll to widget settings),
     alerts – Android app-bar order.
   - Collapsible **Widget settings** card with chevron, collapsed by default, expanded by the mini
     panel gear or the header gear.
   - Status: stale banner, `Updated 3m ago · 2:14 PM`, faint `Next refresh · 12m`.
   - Preview, then an **Accounts** card with the **Alerts and diagnostics** link, then the footer note.
   - Settings copy matches Android; **Keep reset times** is always listed, disabled until the filter
     is on; account status joins the notice with " · ".
5. **Docs + version** – Windows 1.7.6, `windows/README.md` and `SYNOPSIS.md`; run Core tests and a
   WPF build (`EnableWindowsTargeting`).

## Status

Done on branch `windows/android-ui-parity`, one commit per step above. Verified with the Core test
suite (Linux, `dotnet test`) and a WPF build with `EnableWindowsTargeting`; the WPF windows themselves
still need a look on Windows.
