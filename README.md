# Work Internet 6 — Regular

Portable Windows application, version 6.0.2.0. Run Release\Regular\WorkNetworkApp-V6-Regular.exe. A matching copy is on the desktop.

English/Persian language switch, persisted per Windows user. Persian labels and status messages use right-to-left text. Native technical diagnostics and Windows-provided errors may remain in English. Dark interface with uniform off-white text, dark buttons and fields. Table-based layouts expand with the window; smaller windows scroll vertically. English and Persian renders checked at 660x560, 980x780 and 1440x1000.

Network setup, domain authentication, encrypted remembered login, restore, HTTPS checks, browser launch and signed updates retain the V5 Regular implementation. V5 login database and V3 network restore paths are retained deliberately for compatibility. Setup/restore request Windows administrator approval. The interface preferences use LocalAppData\WorkInternetV6.

Build: powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build-V6.ps1
The build reuses the existing V5 private update signing identity and Obfuscar installation. No private signing key is copied into this folder or the application.

Validation: release build; encrypted SQLite credential round trip, replacement and deletion; signed bundle verification; rejection of modified executable, footer, manifest and signature. English and Persian preview renders inspected. Network operations were not executed against the real work network. Source and compiled resource inventory reviewed for edition isolation.

Updates expect WorkNetworkApp-V6-Regular.exe in the existing Regular GitHub repository. No release has been published by this build. Until a signed V6 asset is published, the updater may report unavailable. The EXE is not Authenticode-signed.

Minimal icon: two connection arcs and a dot on a charcoal rounded tile. Rendered from geometric shapes with supersampling. PNG and multi-resolution ICO live in Regular.

## V6.0.2 UI refinement
Buffered layouts and early text colors remove late native theme changes. Language switching updates labels in one layout pass without starting a network check, preserves diagnostic text and connection results, and saves the preference asynchronously. Native input fields remain enabled and become read-only during operations to preserve text colors. Rounded inputs and panels, owner-painted checkbox, short button hover transitions, and a small animated connection visual. The orbit runs only while busy and visible and respects Windows client-area motion settings. The history plot records mean successful HTTPS response durations per check, while two bars show per-target durations. These are response times, not bandwidth. Failed samples break the plotted line. No synthetic data appears in normal operation. Details expand on demand.

Validation: initial text-color consistency, 40 language switches with no network checks or result loss (32.46 ms average on this machine), busy input colors, timer animation advancement, three window sizes, plot rendering including missing samples, existing encrypted credential and signed-update tamper checks. Live work-network login was not exercised.

Design references: https://learn.microsoft.com/en-us/dotnet/desktop/winforms/advanced/how-to-reduce-graphics-flicker-with-double-buffering-for-forms-and-controls and https://developer.apple.com/videos/play/wwdc2025/219/
