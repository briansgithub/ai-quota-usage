Implemented locally; **not committed because Android validation is blocked**.

- **Files changed:** Gemini providers/parsers, OAuth handling, domain/repository wiring, dashboard/widget/settings integration, Windows tray display, notification rules, fixtures/tests, README, manifest, and version/signing configuration.
- **Version:** Android 1.6.0 / 18; Windows 1.6.0. Added the requested keystore fallback.
- **Windows:** `dotnet test --no-restore` using the installed .NET 8 SDK: **220 passed, 0 failed**. WPF build: **0 warnings, 0 errors**.
- **Android:** `.\gradlew.bat :app:testDebugUnitTest` could not reach compilation. **0 tests executed**. Offline retries found only Foojay plugin 0.10.0 cached; the repository requests 1.0.0.
- **Auth:** Windows reads `.gemini` credentials without rewriting them and caches refreshed tokens with DPAPI. Android implements browser OAuth with PKCE/state checks and encrypted preferences.
- **Risks:** Live Google sign-in and account-specific quotas remain unverified. OAuth exchange retrieves the published client credential into memory over HTTPS, adding an upstream availability dependency.
- Stash, `local.properties`, and existing commit history remain unchanged. Nothing pushed.

The test-only Gradle override question remains pending because your instructions require asking before further troubleshooting beyond the retry limit. Android compilation/tests and the local commit remain outstanding.