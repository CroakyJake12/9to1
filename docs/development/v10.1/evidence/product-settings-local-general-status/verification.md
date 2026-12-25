# D-0079: Local General device storage, runtime and diagnostics

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Implementation

- Added a real `Device storage & runtime` card to Settings > Local > General
  (`HomeSettingsDestinationPage.LocalGeneral.cs` / `HomeSettings.cui`). It
  reads and reports this device/profile's actual values:
  - disk free/total capacity, profile data directory and database size;
  - canonical Dulche local runtime status (phase, model count and loaded
    count, available/total host RAM, GPU telemetry when reported) through
    `DulcheLocalClient.GetStructuredStatusAsync` with an honest unavailable
    message when the local service cannot be reached within three seconds;
  - diagnostics: log file count and bytes in the profile Logs directory and
    legacy-state presence.
- Added a working `Refresh device status` action and catalog links to the
  existing owning settings views: `Storage & cache`, `Services` (runtime
  diagnostics) and `Models & memory`, alongside Installed Apps, Installed
  Models and Notifications.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), disposable mode-700 copy of QA profile76:
  1. Settings search `device` -> Local General showed the
     `Device storage & runtime` card with real measurements: `83.5 GiB free of
     3.6 TiB`, `profile data /tmp/opencode/setpass5-profile`, `database 1.1 MiB`;
     Dulche phase `ready`, `13 model(s), 3 loaded`, `RAM 24,260 of 96,243 MiB
     available`, GPU `NVIDIA GeForce RTX 5080 11,499/16,303 MiB`; diagnostics
     `1 log file(s) … (1.7 KiB) · legacy state not present`
     (`local-general-status.png`).
  2. Clicking `Refresh device status` refreshed the measurement timestamp without
     errors (`local-general-refreshed.png`); no CUI action failure was logged.
  3. Clicking `Storage & cache` Open navigated to the owning Settings category
     (`storage-cache-link.png`).
