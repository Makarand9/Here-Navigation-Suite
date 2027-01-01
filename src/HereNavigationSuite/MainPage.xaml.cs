using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using HereNavigationSuite.Core;
using HereNavigationSuite.Services;

namespace HereNavigationSuite
{
    public sealed partial class MainPage : Page
    {
        private double _centerLat = 19.0948; // Ahilyanagar default
        private double _centerLon = 74.7480;
        private int _zoom = 12;
        private bool _isNavigating = false;
        private bool _isHudMirrored = false;
        private PlaceResult _selectedPlace;
        private RoutePlan _activeRoute;
        private int _currentStepIndex = 0;

        public MainPage()
        {
            this.InitializeComponent();
            this.Loaded += MainPage_Loaded;
            DiagLog.LogAdded += OnDiagLogAdded;
            GpsEngine.FixUpdated += OnGpsFixUpdated;
        }

        private async void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            TxtHereApiKey.Text = AppSettings.HereApiKey;
            TxtTomTomKey.Text = AppSettings.TomTomApiKey;
            ChkAvoidTolls.IsChecked = AppSettings.AvoidTolls;
            ChkAvoidMotorways.IsChecked = AppSettings.AvoidMotorways;
            ChkAvoidUnpaved.IsChecked = AppSettings.AvoidUnpaved;

            RefreshQuotaAndDiagnostics();
            await RefreshOfflineStatsAsync();
            await RenderTilesAsync();
            LiveTileService.UpdateModuleTile("HERE Maps", "Ready · " + AppSettings.ActiveProvider, "Zoom " + _zoom);
        }

        private async void OnDiagLogAdded(string line)
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    DiagLogText.Text = DiagLog.GetAllText();
                });
            }
            catch { }
        }

        private void MainPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (MainPivot == null) return;
            int idx = MainPivot.SelectedIndex;
            if (idx == 0)
            {
                LiveTileService.UpdateModuleTile("HERE Maps", "Exploring map (" + AppSettings.MapStyle + ")", AppSettings.ActiveProvider);
            }
            else if (idx == 1)
            {
                string line1 = _isNavigating && _activeRoute != null ? DriveInstructionText.Text : "Drive+ ready";
                LiveTileService.UpdateModuleTile("HERE Drive+", line1, DriveEtaText.Text, _isNavigating ? 1 : 0);
            }
            else if (idx == 2)
            {
                LiveTileService.UpdateModuleTile("HERE Offline", OfflineStatsText.Text, BtBridgeStatusText.Text);
            }
            else if (idx == 3)
            {
                RefreshQuotaAndDiagnostics();
            }
        }

        private static void LatLonToTile(double lat, double lon, int zoom, out int tileX, out int tileY)
        {
            double latRad = lat * Math.PI / 180.0;
            int n = 1 << zoom;
            tileX = (int)Math.Floor((lon + 180.0) / 360.0 * n);
            tileY = (int)Math.Floor((1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) / 2.0 * n);
            tileX = Math.Max(0, Math.Min(n - 1, tileX));
            tileY = Math.Max(0, Math.Min(n - 1, tileY));
        }

        private async Task RenderTilesAsync()
        {
            int cx, cy;
            LatLonToTile(_centerLat, _centerLon, _zoom, out cx, out cy);
            MapCoordsText.Text = string.Format(CultureInfo.InvariantCulture,
                "Z{0} | {1:F4}, {2:F4} | {3}", _zoom, _centerLat, _centerLon, AppSettings.ActiveProvider);

            Image[,] grid = new Image[,]
            {
                { Tile00, Tile01, Tile02 },
                { Tile10, Tile11, Tile12 },
                { Tile20, Tile21, Tile22 }
            };

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int tx = cx + dx;
                    int ty = cy + dy;
                    Image target = grid[dy + 1, dx + 1];
                    try
                    {
                        byte[] raw = await TileCacheService.GetOrFetchRawPngAsync(_zoom, tx, ty, true);
                        if (raw != null)
                        {
                            target.Source = await TileCacheService.DecodeToBitmapAsync(raw);
                        }
                    }
                    catch { }
                }
            }
        }

        private async void MapViewport_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (Math.Abs(e.Delta.Translation.X) < 18 && Math.Abs(e.Delta.Translation.Y) < 18) return;
            double scale = 360.0 / (Math.Pow(2, _zoom) * 256.0);
            _centerLon -= e.Delta.Translation.X * scale;
            _centerLat += e.Delta.Translation.Y * scale;
            _centerLat = Math.Max(-85.0, Math.Min(85.0, _centerLat));
            await RenderTilesAsync();
        }

        private async void BtnZoomIn_Click(object sender, RoutedEventArgs e)
        {
            if (_zoom < 18) { _zoom++; await RenderTilesAsync(); }
        }

        private async void BtnZoomOut_Click(object sender, RoutedEventArgs e)
        {
            if (_zoom > 3) { _zoom--; await RenderTilesAsync(); }
        }

        private void BtnMapOptions_Click(object sender, RoutedEventArgs e)
        {
            MapOptionsDrawer.Visibility = (MapOptionsDrawer.Visibility == Visibility.Visible)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private async void BtnStyleDay_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "day";
            MapOptionsDrawer.Visibility = Visibility.Collapsed;
            await RenderTilesAsync();
        }

        private async void BtnStyleNight_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "night";
            MapOptionsDrawer.Visibility = Visibility.Collapsed;
            await RenderTilesAsync();
        }

        private async void BtnStyleSat_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "satellite";
            MapOptionsDrawer.Visibility = Visibility.Collapsed;
            await RenderTilesAsync();
        }

        private async void BtnCycleProvider_Click(object sender, RoutedEventArgs e)
        {
            string[] order = new string[] { "HERE_V3", "CARTO_EN", "OSM", "TOMTOM" };
            int idx = Array.IndexOf(order, AppSettings.ActiveProvider);
            AppSettings.ActiveProvider = order[(idx + 1) % order.Length];
            DiagLog.Info("PROVIDER", "Switched map provider to " + AppSettings.ActiveProvider);
            await RenderTilesAsync();
        }

        private async void BtnGpsToggle_Click(object sender, RoutedEventArgs e)
        {
            if (GpsEngine.IsRunning)
            {
                GpsEngine.Stop();
                BtnGpsToggle.Content = "GPS: OFF";
            }
            else
            {
                string status = await GpsEngine.StartAsync();
                BtnGpsToggle.Content = GpsEngine.IsRunning ? "GPS: ON" : "GPS: ERR";
                HeaderStatusText.Text = status;
            }
        }

        private async void OnGpsFixUpdated(GpsFix fix)
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    _centerLat = fix.Lat;
                    _centerLon = fix.Lon;
                    int kmh = (int)Math.Round(fix.SpeedKmh);
                    DriveSpeedText.Text = kmh.ToString();

                    // Authentic HERE Drive+ dynamic solid Red (#B80F0A) overspeed alert
                    bool overspeed = kmh > 60;
                    SpeedCellBorder.Background = new SolidColorBrush(overspeed
                        ? Color.FromArgb(255, 184, 15, 10)
                        : Color.FromArgb(255, 0, 0, 0));

                    HudSpeedEtaText.Text = string.Format("{0} km/h | {1}", kmh, DriveEtaText.Text);
                    if (_isNavigating)
                    {
                        await RenderTilesAsync();
                    }
                });
            }
            catch { }
        }

        private async void BtnSearch_Click(object sender, RoutedEventArgs e)
        {
            string q = SearchInputBox.Text;
            if (string.IsNullOrWhiteSpace(q)) return;
            HeaderStatusText.Text = "Searching...";
            var results = await HereApiService.SearchPlacesAsync(q, _centerLat, _centerLon);
            SearchResultsList.ItemsSource = results;
            SearchResultsPanel.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            HeaderStatusText.Text = results.Count + " result(s)";
        }

        private async void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var place = SearchResultsList.SelectedItem as PlaceResult;
            if (place == null) return;
            _selectedPlace = place;
            SearchResultsPanel.Visibility = Visibility.Collapsed;
            SelectedPlaceTitle.Text = place.Title;
            SelectedPlaceSubtitle.Text = place.Address;
            PlaceCalloutPanel.Visibility = Visibility.Visible;

            _centerLat = place.Lat;
            _centerLon = place.Lon;
            _zoom = 14;
            await RenderTilesAsync();
        }

        private async void BtnRouteToSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            double originLat = (GpsEngine.LastFix != null) ? GpsEngine.LastFix.Lat : 19.0948;
            double originLon = (GpsEngine.LastFix != null) ? GpsEngine.LastFix.Lon : 74.7480;

            HeaderStatusText.Text = "Routing...";
            _activeRoute = await HereApiService.CalculateRouteAsync(originLat, originLon, _selectedPlace.Lat, _selectedPlace.Lon);
            if (_activeRoute != null && _activeRoute.Success)
            {
                _currentStepIndex = 0;
                DriveStepsList.ItemsSource = _activeRoute.Steps;
                DriveRemDistText.Text = string.Format(CultureInfo.InvariantCulture, "{0:F1} km", _activeRoute.TotalDistanceMeters / 1000.0);
                DriveEtaText.Text = string.Format("{0} min", Math.Max(1, (int)Math.Round(_activeRoute.TotalDurationSeconds / 60.0)));

                if (_activeRoute.Steps.Count > 0)
                {
                    UpdateActiveManeuver(_activeRoute.Steps[0]);
                }
                MainPivot.SelectedIndex = 1; // Switch to Drive+
                HeaderStatusText.Text = _activeRoute.ProviderUsed;
                LiveTileService.UpdateModuleTile("HERE Drive+", _selectedPlace.Title, DriveEtaText.Text + " · " + DriveRemDistText.Text, 1);
            }
            else
            {
                HeaderStatusText.Text = "Route failed";
            }
        }

        private void UpdateActiveManeuver(RouteStep step)
        {
            DriveDistText.Text = (step.DistanceMeters >= 1000)
                ? string.Format(CultureInfo.InvariantCulture, "{0:F1} km", step.DistanceMeters / 1000.0)
                : string.Format("{0} m", (int)Math.Round(step.DistanceMeters));
            DriveInstructionText.Text = step.Instruction;
            string arrow = "↑";
            string lower = (step.Instruction ?? "").ToLowerInvariant();
            if (step.RoundaboutExit > 0) arrow = "↻" + step.RoundaboutExit;
            else if (lower.Contains("left")) arrow = "↰";
            else if (lower.Contains("right")) arrow = "↱";
            DriveArrowGlyph.Text = arrow;

            HudArrowText.Text = arrow;
            HudDistText.Text = DriveDistText.Text;
            HudInstrText.Text = step.Instruction;
        }

        private async void BtnSaveFavorite_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            try
            {
                StorageFile file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                    "collections.txt", CreationCollisionOption.OpenIfExists);
                string line = string.Format(CultureInfo.InvariantCulture, "{0}|{1:F6}|{2:F6}\n",
                    _selectedPlace.Title, _selectedPlace.Lat, _selectedPlace.Lon);
                await FileIO.AppendTextAsync(file, line);
                HeaderStatusText.Text = "Saved to Collections";
                DiagLog.Info("COLLECTIONS", "Saved place: " + _selectedPlace.Title);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("COLLECTIONS", "Save error: " + ex.Message);
            }
        }

        private async void BtnStartNav_Click(object sender, RoutedEventArgs e)
        {
            if (_activeRoute == null || !_activeRoute.Success || _activeRoute.Steps.Count == 0)
            {
                DriveInstructionText.Text = "Search a destination on Map and tap DRIVE+ first.";
                return;
            }
            _isNavigating = true;
            if (!GpsEngine.IsRunning) await GpsEngine.StartAsync();
            UpdateActiveManeuver(_activeRoute.Steps[_currentStepIndex]);
            await VoiceTtsService.SpeakAsync(TtsPlayer, _activeRoute.Steps[_currentStepIndex].Instruction);
            LiveTileService.UpdateModuleTile("HERE Drive+", _activeRoute.Steps[_currentStepIndex].Instruction, DriveEtaText.Text, 1);
            DiagLog.Info("DRIVE+", "Active navigation started.");
        }

        private void BtnStopNav_Click(object sender, RoutedEventArgs e)
        {
            _isNavigating = false;
            TtsPlayer.Stop();
            DriveInstructionText.Text = "Navigation stopped.";
            LiveTileService.UpdateModuleTile("HERE Navigation Suite", "Navigation stopped", "Ready");
            DiagLog.Info("DRIVE+", "Active navigation stopped.");
        }

        private void BtnOledHud_Click(object sender, RoutedEventArgs e)
        {
            OledHudOverlay.Visibility = (OledHudOverlay.Visibility == Visibility.Visible)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void BtnToggleHudMirror_Click(object sender, RoutedEventArgs e)
        {
            _isHudMirrored = !_isHudMirrored;
            HudMirrorTransform.ScaleX = _isHudMirrored ? -1.0 : 1.0;
        }

        private void RouteOpt_Changed(object sender, RoutedEventArgs e)
        {
            if (ChkAvoidTolls == null || ChkAvoidMotorways == null || ChkAvoidUnpaved == null) return;
            AppSettings.AvoidTolls = ChkAvoidTolls.IsChecked == true;
            AppSettings.AvoidMotorways = ChkAvoidMotorways.IsChecked == true;
            AppSettings.AvoidUnpaved = ChkAvoidUnpaved.IsChecked == true;
        }

        private async void BtnDownloadRegion_Click(object sender, RoutedEventArgs e)
        {
            bool safe = await MemoryAndBatteryGuard.HasSafeStorageForDownloadAsync(50UL * 1024UL * 1024UL);
            if (!safe)
            {
                OfflineProgressText.Text = "Blocked by 500 MB storage safety guard. Free up space first.";
                return;
            }

            BtnDownloadRegion.IsEnabled = false;
            int downloaded = 0;
            try
            {
                for (int z = 11; z <= 13; z++)
                {
                    int cx, cy;
                    LatLonToTile(_centerLat, _centerLon, z, out cx, out cy);
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            OfflineProgressText.Text = string.Format("Caching Z{0} tile ({1} done)...", z, downloaded);
                            byte[] raw = await TileCacheService.GetOrFetchRawPngAsync(z, cx + dx, cy + dy, true);
                            if (raw != null) downloaded++;
                        }
                    }
                }
                OfflineProgressText.Text = "Map is ready — cached " + downloaded + " raw compressed PNG tiles.";
            }
            catch (Exception ex)
            {
                OfflineProgressText.Text = "Cache paused: " + ex.Message;
            }
            finally
            {
                BtnDownloadRegion.IsEnabled = true;
                await RefreshOfflineStatsAsync();
            }
        }

        private async void BtnClearCache_Click(object sender, RoutedEventArgs e)
        {
            await TileCacheService.ClearCacheAsync();
            await RefreshOfflineStatsAsync();
            OfflineProgressText.Text = "Cache cleared.";
        }

        private async Task RefreshOfflineStatsAsync()
        {
            var stats = await TileCacheService.GetCacheStatsAsync();
            OfflineStatsText.Text = string.Format(CultureInfo.InvariantCulture,
                "Cached tiles: {0} ({1:F2} MB raw PNG)", stats.Item1, stats.Item2);
        }

        private async void BtnConnectBridge_Click(object sender, RoutedEventArgs e)
        {
            BtBridgeStatusText.Text = "Connecting to Bluetooth Bridge...";
            string msg = await BluetoothBridgeService.ConnectAsync();
            BtBridgeStatusText.Text = msg;
        }

        private void BtnDisconnectBridge_Click(object sender, RoutedEventArgs e)
        {
            BluetoothBridgeService.Disconnect();
            BtBridgeStatusText.Text = "Status: Disconnected";
        }

        private async void BtnSaveKeys_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.HereApiKey = TxtHereApiKey.Text.Trim();
            AppSettings.TomTomApiKey = TxtTomTomKey.Text.Trim();
            DiagLog.Info("SETTINGS", "Saved API keys cleanly.");
            RefreshQuotaAndDiagnostics();
            await RenderTilesAsync();
        }

        private void RefreshQuotaAndDiagnostics()
        {
            QuotaSummaryText.Text = string.Format(
                "Tiles: {0}/{1} | Geocode: {2}/{3} | Route: {4}/{5} (85% safety cap active)",
                AppSettings.GetQuotaUsed("Tile"), AppSettings.GetQuotaCap("Tile"),
                AppSettings.GetQuotaUsed("Geocode"), AppSettings.GetQuotaCap("Geocode"),
                AppSettings.GetQuotaUsed("Route"), AppSettings.GetQuotaCap("Route"));
            RamSummaryText.Text = "RAM Watchdog: " + MemoryAndBatteryGuard.GetRamSummary();
            DiagLogText.Text = DiagLog.GetAllText();
        }

        private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            UpdateStatusText.Text = "Checking GitHub Releases version.json...";
            var res = await UpdateService.CheckForUpdatesAsync();
            UpdateStatusText.Text = res.Message;
            if (res.UpdateAvailable)
            {
                await UpdateService.OpenDownloadAsync(res.DownloadUrl);
            }
        }

        private async void BtnExportLog_Click(object sender, RoutedEventArgs e)
        {
            string path = await DiagLog.ExportToLocalFolderAsync();
            UpdateStatusText.Text = "Log exported: " + path;
        }
    }
}
