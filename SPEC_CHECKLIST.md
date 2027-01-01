# HERE Navigation Suite — Master Engineering Checklist

**Repository:** `Makarand9/HERE-Navigation-Suite`  
**Target OS:** Windows 10 Mobile (`MinVersion="10.0.10586.0"`, ARM32 — all supported W10M devices from 512 MB–4 GB RAM, `480x800` to `1440x2560`, including Lumia 1020 `10586` & Lumia 930 `15254.603`)  
**Brand Identity:** 100% Pure HERE Navigation Suite (Zero legacy-app branding) · **Modern 1 (Cyan Pointer Accent)** Logo (`#124191` Deep HERE Blue, `#38B5E6` Sky Cyan, `#000000` ClearBlack AMOLED, `#FFFFFF` Pure White, `#B80F0A` Overspeed Red)

---

## Milestone 1 (`v0.0.1`–`v0.0.8`) — Core Foundation, HERE Maps, HERE Drive+, Zero-Bloat Cache & Bluetooth Bridge
- [x] Repo scaffold + `SPEC_CHECKLIST.md` + modular folder architecture (`Core/`, `Services/`, `Modules/`)
- [x] Automated GitHub Actions ARM32 UWP build (`.github/workflows/build-w10m.yml`) + Day-1 public GitHub Releases + `version.json`
- [x] Phone-only 1-ZIP Auto-Unpacker workflow (`.github/workflows/unpack-update.yml`)
- [x] **Modern 1 (Cyan Pointer Accent)** transparent theme-dynamic logo suite (`theme-dark`, `theme-light`, `SplashScreen`, monochrome `BadgeLogo`)
- [x] **Dynamic Module-Aware Live Tiles** (`71x71`, `150x150`, `310x150`, `310x310`) + **Lock Screen (`badgeAndTileText`)**
- [x] **Global Crash Isolation & RAM/Battery/Storage Guardrails** (`UnhandledException`, `MemoryManager`, 500 MB storage reserve, zero-idle redraw, adaptive GPS)
- [x] **HERE Maps Core**: Full-bleed interactive map, HERE Raster Tile v3 (`&lang=en`), translucent `MAP OPTIONS` overlay (`map` / `satellite` / `night` / `traffic`), floating GPS/Layers/Compass, Place Callout bubble, local Collections (with JSON export)
- [x] **HERE Drive+ Core**: Deep HERE Blue `#124191` maneuver banner, 6-option Route Settings (`Motorways`, `Tolls`, `Ferries`, `Tunnels`, `Unpaved`, `Motorail`) + `Faster`/`Shorter`, active turn-by-turn guidance, red-ring speed limit + dynamic solid Red `#B80F0A` overspeed cell, Voice TTS, ClearBlack `#000000` OLED Windshield Mirror HUD (`ScaleX = -1.0`)
- [x] **Zero-Bloat Raw-PNG Offline Cache** (`15–45 KB/tile`, never `Bgra8`), corridor/area downloader with 500 MB free-storage guard
- [x] **HERE Base Plan (`org980837345`) Monthly Quota Counters + Editable 85% Hard Safety Cap** + **Map & API Provider Popup** (HERE, OSM, Carto English, TomTom free tier, Custom URL)
- [x] **`Bluetooth Bridge`** (RFCOMM UUID `8f6e1c40-5b2a-4d9f-9a11-7e3b2c4d5e6f`) for Airplane-Mode Lumia 1020 relay & A-GPS cold-start fix injection
- [x] **In-App Diagnostic Log** + **Rate-Limit-Free GitHub Releases In-App Updater (`version.json`)**

## Milestone 2 (`Milestone 2`) — Pure-C# Compact Vector Engine, 3D Extruded Buildings & Offline A* Routing
- [ ] Free GitHub Actions Geofabrik OSM Pack Builder (`Continent -> Country -> State/Region`, e.g. Maharashtra 86–156 MB, India 1.6 GB)
- [ ] Authentic WP8 `download map` hierarchy UI + 4-stream HTTP Range parallel download with auto-resume + microSD storage option
- [ ] Pure-C# spatial vector tile renderer (Day / Night / ClearBlack OLED) + **3D Extruded Buildings** from OSM footprints/heights
- [ ] Pure-C# Bidirectional A* offline turn-by-turn router (car / bike / walk + 6 route avoidances)
- [ ] Full SQLite offline search index (100% of named OSM cities, villages, streets, POIs) with automatic HERE Online -> OSM Offline hybrid fallback

## Milestone 3 (`Milestone 3`) — HERE Drive+ Full 3D Polish, My Commute & Find My Car
- [ ] True 3D perspective map tilt + dynamic roundabout exit number glyphs (`1`–`6`)
- [ ] Free-Drive 3D mode with live speed limit & street bar without active destination
- [ ] **My Commute** Home/Work Live Tile with live green/amber/red traffic bar
- [ ] **Find My Car** (auto-pin on arrival/stop, walking map, Lumia photo + text note, SMS/share, pinned Start tile)

## Milestone 4 (`Milestone 4`) — HERE Transit
- [ ] Pure `#000000` Metro UI (`PLAN ROUTE`, `NEARBY`, `COVERAGE`, `settings`)
- [ ] HERE Public Transit API v8 integration (`DEPART` now/custom, nearby stops mini-map)
- [ ] Side-by-side horizontal Time-Block route comparison + vertical `JOURNEY DETAILS` timeline + per-leg walking map & steps

## Milestone 5 (`Milestone 5`) — HERE City Lens / LiveSight AR, HERE Explore & Nokia Place Tag
- [ ] **LiveSight AR**: Figure-8 compass calibration, Tilt-to-AR split-screen dome, color-coded black AR POI cards, top-left radar, `||` pause, Sightline filter, swipe-up `places`, graceful fallback on devices without compass/gyro
- [ ] **HERE Explore (Beta)**: Time-of-day contextual discovery hub (Morning/Afternoon/Evening/Late Night), customizable Metro category tiles, List/Map/LiveSight toggle
- [ ] **Nokia Place Tag**: Full-bleed `MediaCapture` camera + Reverse Geocode v7 + `WriteableBitmap` Metro postcard photo stamping to Camera Roll

## Milestone 6 (`Milestone 6`) — HERE Auto, HERE Auto Companion & Dual-Mode ELM327 OBD-II
- [ ] Landscape **Auto Home Hub** (`#124191`) + Split-Screen driving UI with permanent left vertical dark icon rail
- [ ] **`Fuel Nearby`** (`Cheapest | Closest | Optimized`) & **`Parking Nearby`** approach cards + 4-card visual `View options`
- [ ] Multi-Driver Profiles + Collections JSON sync + Automatic Last-Mile Handover (`Find My Car` + LiveSight AR)
- [ ] Full **Bluetooth Classic SPP ELM327 OBD-II** telemetry (matching cross-platform Dual-Mode BT 3.0 SPP + BLE 4.0 3 mA auto-sleep adapters like Vgate iCar Pro BT3.0/BLE4.0; auto-detect supported PIDs `01 00/20/40`, RPM, ECU speed, coolant temp, battery voltage, DTCs, fuel level `01 2F` + manual tank fallback)

## Milestone 7 (`Milestone 7`) — Full Suite Polish & Universal W10M Certification
- [ ] Secondary pinned module tiles (`HERE Drive+`, `HERE Transit`, `LiveSight`, `HERE Auto`, `Find My Car`)
- [ ] Stress-testing across 512 MB / 1 GB / 2 GB / 3 GB RAM profiles and `480x800` to `1440x2560` screens
- [ ] Full battery & stability sign-off on Lumia 930 (`15254.603`) and Lumia 1020 (`10586`)
