# HERE Navigation Suite for Windows 10 Mobile

A standalone, 100% pure **HERE Navigation Suite** UWP app targeting **Windows 10 Mobile (`10.0.10586.0`+)** across all supported ARM32 devices—from 512 MB–1 GB Lumias up to Lumia 930, Lumia 1020, Lumia 950/XL, and HP Elite x3.

## Highlights (Milestone 1 — `v0.1.0.0`)
- **Authentic Metro UI & Modern 1 (Cyan Pointer Accent) Logo:** Transparent theme-dynamic Start Tiles (`theme-dark` / `theme-light`), Deep HERE Blue `#124191` splash, Dynamic Module-Aware Live Tiles (`71x71`, `150x150`, `310x150`, `310x310`), and Windows 10 Mobile Lock Screen (`badgeAndTileText`).
- **HERE Maps & HERE Drive+ Core:** English HERE Raster Tile v3 (`&lang=en`), translucent `MAP OPTIONS`, 6-option Route Settings, active turn-by-turn guidance with Voice TTS, dynamic solid Red `#B80F0A` overspeed warning, and ClearBlack `#000000` OLED Windshield Mirror HUD.
- **Zero-Bloat Raw-PNG Offline Cache + 85% Billing Guardrail:** Stores raw compressed PNG bytes (`15–45 KB/tile`, never 32-bit `Bgra8`), enforces a 500 MB free-storage safety reserve, tracks per-API monthly HERE Base Plan counters with an editable 85% cap, and includes a Map & API Provider Popup (HERE, OSM, Carto English, TomTom, Custom URL).
- **`Bluetooth Bridge`:** Native RFCOMM (`8f6e1c40-5b2a-4d9f-9a11-7e3b2c4d5e6f`) relay + A-GPS cold-start injection for Airplane-Mode Lumia 1020.
- **Day-1 GitHub Releases & In-App Updater:** Every build publishes ARM `.appx`, `.cer`, `.zip`, and rate-limit-free `version.json` directly to GitHub Releases.

See [`SPEC_CHECKLIST.md`](SPEC_CHECKLIST.md) for the complete Milestone 1–7 engineering checklist.
