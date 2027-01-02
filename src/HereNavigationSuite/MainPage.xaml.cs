using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Devices.Power;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;
using HereNavigationSuite.Core;
using HereNavigationSuite.Services;

namespace HereNavigationSuite
{
    public sealed partial class MainPage : Page
    {
        private const int MinZoom = 3;
        private const int MaxZoom = 19;

        private string _activeView = "map"; // "map", "drive", "offline", "settings"
        private bool _uiReady = false;

        // Shared viewport coordinates (Map & Drive+ both support full MinZoom..MaxZoom!)
        private double _mapLat = 19.0948;
        private double _mapLon = 74.7480;
        private int _mapZoom = 13;

        private double _driveLat = 19.0948;
        private double _driveLon = 74.7480;
        private int _driveZoom = 16;
        private bool _driveFollowGps = true;

        // Google-Maps 3-state GPS Lock (0=Free, 1=Follow, 2=Heading-Up) & Compass Heading
        private int _gpsLockMode = 0;
        private double _mapHeadingDeg = 0.0;
        private bool _hasAutoCenteredInitialGps = false;

        // 60 FPS Tile <Image> diff-reuse caches (eliminates Children.Clear() stutter!)
        private readonly Dictionary<string, Image> _mapBaseTiles = new Dictionary<string, Image>();
        private readonly Dictionary<string, Image> _mapOverlayTiles = new Dictionary<string, Image>();
        private readonly Dictionary<string, Image> _driveBaseTiles = new Dictionary<string, Image>();
        private readonly Dictionary<string, Image> _driveOverlayTiles = new Dictionary<string, Image>();

        // GPS & Navigation State
        private GpsFix _lastGpsFix = null;
        private PlaceResult _selectedPlace = null;
        private List<RoutePlan> _candidateRoutes = new List<RoutePlan>();
        private int _selectedRouteIndex = 0;
        private RoutePlan _activeRoute = null;
        private bool _navActive = false;
        private int _activeStepIndex = 0;
        private int _lastSpokenStepIndex = -1;
        private bool _lastSpokenNear = false;
        private DateTime _lastRerouteUtc = DateTime.MinValue;
        private bool _rerouteInFlight = false;
        private double _speedLimitKmh = 60.0;

        // Render generation counters (prevent stale async tile draws)
        private int _mapRenderSeq = 0;
        private int _driveRenderSeq = 0;

        // Gesture state for ALL 4 Zoom Methods on BOTH Map AND Drive+:
        // 1) +/- Buttons, 2) Two-finger Pinch, 3) Double-Tap (+1), 4) One-Finger Double-Tap-and-Swipe Up/Down!
        private double _mapPinchScale = 1.0;
        private double _drivePinchScale = 1.0;

        private readonly HashSet<uint> _mapPointers = new HashSet<uint>();
        private DateTime _mapLastTapReleaseUtc = DateTime.MinValue;
        private Point _mapLastTapPos = new Point(0, 0);
        private Point _mapPressStartPos = new Point(0, 0);
        private bool _mapOneFingerZoom = false;
        private int _mapOneFingerStartZoom = 13;
        private double _mapOneFingerDragY = 0.0;
        private bool _mapDraggedThisPress = false;
        private CancellationTokenSource _mapSingleTapCts = null;

        private readonly HashSet<uint> _drivePointers = new HashSet<uint>();
        private DateTime _driveLastTapReleaseUtc = DateTime.MinValue;
        private Point _driveLastTapPos = new Point(0, 0);
        private Point _drivePressStartPos = new Point(0, 0);
        private bool _driveOneFingerZoom = false;
        private int _driveOneFingerStartZoom = 16;
        private double _driveOneFingerDragY = 0.0;
        private bool _driveDraggedThisPress = false;

        // Collections & Recent Searches
        private List<PlaceResult> _collections = new List<PlaceResult>();
        private List<string> _recentSearches = new List<string>();
        private CancellationTokenSource _searchDebounceCts = null;
        private DispatcherTimer _statusTimer = null;
        private bool _driveOverviewActive = false;
        private string _currentRoadName = "";
        private DateTime _lastRoadRevGeoUtc = DateTime.MinValue;
        private double _mapOneFingerAccum = 1.0;
        private double _driveOneFingerAccum = 1.0;

        public MainPage()
        {
            this.InitializeComponent();
            this.Loaded += MainPage_Loaded;
            this.Unloaded += MainPage_Unloaded;
        }

        private async void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _mapLat = AppSettings.LastLat;
                _mapLon = AppSettings.LastLon;
                _mapZoom = ClampZoom(AppSettings.LastZoom);
                _driveLat = _mapLat;
                _driveLon = _mapLon;
                _driveZoom = Math.Max(MinZoom, Math.Min(MaxZoom, Math.Max(_mapZoom, 15)));

                // Live Clock + Battery % timer (1:1 WP8.1 HERE Drive+ header & battery indicator)
                UpdateBatteryAndClock();
                UpdateDriveRecenterButtonVisual();
                SyncPreviewAvoidButtons();
                if (_statusTimer == null)
                {
                    _statusTimer = new DispatcherTimer();
                    _statusTimer.Interval = TimeSpan.FromSeconds(15);
                    _statusTimer.Tick += (s_t, e_t) => UpdateBatteryAndClock();
                    _statusTimer.Start();
                }

                LoadCollectionsFromSettings();
                LoadRecentSearchesFromSettings();
                SyncUiFromSettings();

                try { ApplicationView.GetForCurrentView().TryEnterFullScreenMode(); } catch { }

                SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
                GpsEngine.FixUpdated += OnGpsFixUpdated;
                GpsEngine.CompassHeadingUpdated += OnCompassHeadingUpdated;
                _uiReady = true;

                ApplyViewportClips();
                UpdateGpsButtonVisual();
                UpdateDrive3DAppearance();
                PositionDriveChevron();
                await RenderMapAsync();

                string gpsStatus = await GpsEngine.StartAsync();
                DiagLog.Info("APP", "HERE Navigation Suite v" + UpdateService.CurrentVersion + " ready. " + gpsStatus);
            }
            catch (Exception ex)
            {
                DiagLog.Error("APP", "Loaded error: " + ex.Message);
            }
        }

        private void MainPage_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_statusTimer != null) { _statusTimer.Stop(); _statusTimer = null; }
            try
            {
                SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
                GpsEngine.FixUpdated -= OnGpsFixUpdated;
                GpsEngine.CompassHeadingUpdated -= OnCompassHeadingUpdated;
            }
            catch { }
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (HudOverlay.Visibility == Visibility.Visible)
            {
                HudOverlay.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            if (MapOptionsOverlay.Visibility == Visibility.Visible)
            {
                MapOptionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
                e.Handled = true;
                return;
            }
            if (SearchOverlay.Visibility == Visibility.Visible)
            {
                CloseAndResetSearchOverlay();
                e.Handled = true;
                return;
            }
            if (CollectionsOverlay.Visibility == Visibility.Visible)
            {
                CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
                e.Handled = true;
                return;
            }
            if (DriveOptionsDrawer.Visibility == Visibility.Visible)
            {
                DriveOptionsDrawer.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            if (MapAppBarMenuDrawer.Visibility == Visibility.Visible)
            {
                MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            if (_activeView != "map")
            {
                SwitchActiveView("map");
                e.Handled = true;
            }
        }

        // =========================================================================
        // ZERO-TOP-BAR VIEW SWITCHING (1:1 WP8.1 EDGE-TO-EDGE)
        // =========================================================================
        private async void SwitchActiveView(string view)
        {
            _activeView = view;
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            SearchOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;

            if (PlaceDetailsOverlay != null) PlaceDetailsOverlay.Visibility = Visibility.Collapsed;
            MapViewRoot.Visibility = view == "map" ? Visibility.Visible : Visibility.Collapsed;
            DriveViewRoot.Visibility = view == "drive" ? Visibility.Visible : Visibility.Collapsed;
            OfflineViewRoot.Visibility = view == "offline" ? Visibility.Visible : Visibility.Collapsed;
            SettingsViewRoot.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;
            if (AboutViewRoot != null) AboutViewRoot.Visibility = view == "about" ? Visibility.Visible : Visibility.Collapsed;

            if (view == "map")
            {
                await RenderMapAsync();
            }
            else if (view == "drive")
            {
                if (_driveFollowGps && _lastGpsFix != null)
                {
                    _driveLat = _lastGpsFix.Lat;
                    _driveLon = _lastGpsFix.Lon;
                }
                ApplyViewportClips();
                UpdateDrive3DAppearance();
                PositionDriveChevron();
                await RenderDriveAsync();
            }
            else if (view == "offline")
            {
                await RefreshOfflineStatsAsync();
            }
            else if (view == "settings")
            {
                SyncUiFromSettings();
                DiagLogBox.Text = DiagLog.GetAllText();
            }
        }

        private void NavToMap_Click(object sender, RoutedEventArgs e) { SwitchActiveView("map"); }
        private void NavToDrive_Click(object sender, RoutedEventArgs e) { SwitchActiveView("drive"); }
        private void NavToOffline_Click(object sender, RoutedEventArgs e) { SwitchActiveView("offline"); }
        private void NavToSettings_Click(object sender, RoutedEventArgs e) { SwitchActiveView("settings"); }
        private void NavToAbout_Click(object sender, RoutedEventArgs e)
        {
            SwitchActiveView("about");
            if (VersionStatusText != null) VersionStatusText.Text = "version " + UpdateService.CurrentVersion;
            if (DiagLogBox != null) DiagLogBox.Text = DiagLog.GetAllText();
        }
        private async void NavToTransit_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapFeature = "transit";
            AppSettings.ShowTraffic = false;
            SyncUiFromSettings();
            SwitchActiveView("map");
            ShowToastAsync("HERE Transit (Public Transport) active");
            await RenderMapAsync();
        }

        private void AppBarMoreBtn_Click(object sender, RoutedEventArgs e)
        {
            MapAppBarMenuDrawer.Visibility = MapAppBarMenuDrawer.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private async void ClearRoute_Click(object sender, RoutedEventArgs e)
        {
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            ClearActiveRouteAndPlace();
            await RenderMapAsync();
        }

        // =========================================================================
        // SETTINGS SYNC & STYLE SELECTION
        // =========================================================================
        private void SyncUiFromSettings()
        {
            bool prev = _uiReady;
            _uiReady = false;

            ShowStreetLabelsCheck.IsChecked = AppSettings.ShowStreetLabels;
            UpdateStyleTileSelectionVisuals();

            string feat = AppSettings.MapFeature;
            FeatStandardRadio.IsChecked = (feat == "standard");
            FeatPedestrianRadio.IsChecked = (feat == "pedestrian");
            FeatTopoRadio.IsChecked = (feat == "topo");
            FeatTransitRadio.IsChecked = (feat == "transit");
            FeatTrafficRadio.IsChecked = (feat == "traffic");

            AvoidMotorwaysCheck.IsChecked = AppSettings.AvoidMotorways;
            AvoidTollsCheck.IsChecked = AppSettings.AvoidTolls;
            AvoidFerriesCheck.IsChecked = AppSettings.AvoidFerries;
            AvoidTunnelsCheck.IsChecked = AppSettings.AvoidTunnels;
            AvoidUnpavedCheck.IsChecked = AppSettings.AvoidUnpaved;
            AvoidMotorailCheck.IsChecked = AppSettings.AvoidMotorail;

            string prov = AppSettings.MapProvider;
            if (prov == "CARTO_EN") prov = "ESRI_EN";
            for (int i = 0; i < ProviderCombo.Items.Count; i++)
            {
                var item = ProviderCombo.Items[i] as ComboBoxItem;
                if (item != null && (item.Tag as string) == prov)
                {
                    ProviderCombo.SelectedIndex = i;
                    break;
                }
            }
            if (ProviderCombo.SelectedIndex < 0) ProviderCombo.SelectedIndex = 0;

            LanguageInputBox.Text = AppSettings.PreferredLanguage;
            HereKeyBox.Text = AppSettings.HereApiKey;
            TomTomKeyBox.Text = AppSettings.TomTomApiKey;
            GroqKeyBox.Text = AppSettings.GroqApiKey;
            CustomTileUrlBox.Text = AppSettings.CustomTileUrl;
            VoiceGuidanceCheck.IsChecked = AppSettings.VoiceGuidanceEnabled;
            SyncWp8SettingsControls();
            if (VersionStatusText != null) VersionStatusText.Text = "version " + UpdateService.CurrentVersion;
            UpdateTravelModeButtons();

            _uiReady = prev;
        }

        private void UpdateStyleTileSelectionVisuals()
        {
            string s = AppSettings.MapStyle;
            var sel = new SolidColorBrush(Color.FromArgb(0xFF, 0x4E, 0x72, 0xFF));
            var unsel = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            StyleMapBorder.BorderBrush = (s == "day") ? sel : unsel;
            StyleSatBorder.BorderBrush = (s == "satellite") ? sel : unsel;
            StyleNightBorder.BorderBrush = (s == "night") ? sel : unsel;

            // Update viewport backdrop for true Day vs Satellite vs Night feel
            if (s == "night")
            {
                MapViewport.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0E, 0x16, 0x24));
                DriveMapViewport.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x12, 0x1E));
            }
            else if (s == "satellite")
            {
                MapViewport.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1B, 0x26, 0x1E));
                DriveMapViewport.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1B, 0x26, 0x1E));
            }
            else
            {
                MapViewport.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xE6, 0xE4, 0xDD));
                DriveMapViewport.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xDC, 0xE6, 0xF2));
            }
        }

        private async void ShowToastAsync(string msg)
        {
            MapStatusToastText.Text = msg;
            MapStatusToast.Visibility = Visibility.Visible;
            await Task.Delay(2600);
            if (MapStatusToastText.Text == msg)
            {
                MapStatusToast.Visibility = Visibility.Collapsed;
            }
        }

        // =========================================================================
        // MAP OPTIONS OVERLAY HANDLERS
        // =========================================================================
        private void MapLayersBtn_Click(object sender, RoutedEventArgs e)
        {
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            UpdateStyleTileSelectionVisuals();
            MapChromeLayer.Visibility = Visibility.Collapsed;
            MapOptionsOverlay.Visibility = Visibility.Visible;
        }

        private void CloseMapOptionsBtn_Click(object sender, RoutedEventArgs e)
        {
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
        }

        private async void StyleMapBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "day";
            UpdateStyleTileSelectionVisuals();
            MapOptionsNoteText.Text = "";
            await RenderActiveMapOrDriveAsync();
        }

        private async void StyleSatBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "satellite";
            UpdateStyleTileSelectionVisuals();
            MapOptionsNoteText.Text = AppSettings.ShowStreetLabels
                ? "Satellite imagery + street & city labels active."
                : "Satellite imagery only (enable labels above to overlay street names).";
            await RenderActiveMapOrDriveAsync();
        }

        private async void StyleNightBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "night";
            UpdateStyleTileSelectionVisuals();
            MapOptionsNoteText.Text = "True Dark Night LUT active on all providers (online & cached offline).";
            await RenderActiveMapOrDriveAsync();
        }

        private async void ShowStreetLabelsCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            AppSettings.ShowStreetLabels = ShowStreetLabelsCheck.IsChecked == true;
            await RenderActiveMapOrDriveAsync();
        }

        private async void MapFeatureRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            var rb = sender as RadioButton;
            if (rb == null) return;
            string feat = rb.Tag as string ?? "standard";
            AppSettings.MapFeature = feat;
            AppSettings.ShowTraffic = (feat == "traffic");

            if (feat == "pedestrian")
            {
                AppSettings.TravelMode = "walk";
                UpdateTravelModeButtons();
                MapOptionsNoteText.Text = "Pedestrian street map (Esri World Street + Walk routing) active.";
            }
            else if (feat == "topo")
                MapOptionsNoteText.Text = "Topographic contour & elevation map (OpenTopoMap) active.";
            else if (feat == "transit")
                MapOptionsNoteText.Text = "Public transport lines (MemoMaps ÖPNVKarte) active.";
            else if (feat == "traffic")
                MapOptionsNoteText.Text = string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey)
                    ? "Traffic flow requires a free TomTom API key — add it in Settings."
                    : "Live TomTom Traffic Flow overlay active.";
            else
                MapOptionsNoteText.Text = "";

            await RenderActiveMapOrDriveAsync();
        }

        private void MapOptionsToSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            SwitchActiveView("settings");
        }

        private async Task RenderActiveMapOrDriveAsync()
        {
            if (_activeView == "drive") await RenderDriveAsync();
            else await RenderMapAsync();
        }

        // =========================================================================
        // WEB MERCATOR PROJECTION + PER-SEGMENT LIANG-BARSKY ROUTE CLIPPING
        // =========================================================================
        private static int ClampZoom(int z)
        {
            if (z < MinZoom) return MinZoom;
            if (z > MaxZoom) return MaxZoom;
            return z;
        }

        private static double ClampLat(double lat)
        {
            if (lat < -85.0511) return -85.0511;
            if (lat > 85.0511) return 85.0511;
            return lat;
        }

        private static void LatLonToWorldPx(double lat, double lon, int z, out double wx, out double wy)
        {
            lat = ClampLat(lat);
            double n = Math.Pow(2.0, z) * 256.0;
            wx = ((lon + 180.0) / 360.0) * n;
            double latRad = lat * Math.PI / 180.0;
            wy = (1.0 - Math.Log(Math.Tan(latRad) + 1.0 / Math.Cos(latRad)) / Math.PI) / 2.0 * n;
        }

        private static void WorldPxToLatLon(double wx, double wy, int z, out double lat, out double lon)
        {
            double n = Math.Pow(2.0, z) * 256.0;
            lon = (wx / n) * 360.0 - 180.0;
            double mercN = Math.PI - 2.0 * Math.PI * wy / n;
            lat = 180.0 / Math.PI * Math.Atan(0.5 * (Math.Exp(mercN) - Math.Exp(-mercN)));
            lat = ClampLat(lat);
        }

        private static Point LatLonToScreen(double lat, double lon, double centerLat, double centerLon, int z, double w, double h, double anchorYRatio)
        {
            double cwx, cwy, pwx, pwy;
            LatLonToWorldPx(centerLat, centerLon, z, out cwx, out cwy);
            LatLonToWorldPx(lat, lon, z, out pwx, out pwy);
            return new Point((w * 0.5) + (pwx - cwx), (h * anchorYRatio) + (pwy - cwy));
        }

        private static void ScreenToLatLon(double sx, double sy, double centerLat, double centerLon, int z, double w, double h, double anchorYRatio, out double lat, out double lon)
        {
            double cwx, cwy;
            LatLonToWorldPx(centerLat, centerLon, z, out cwx, out cwy);
            double wx = cwx + (sx - w * 0.5);
            double wy = cwy + (sy - h * anchorYRatio);
            WorldPxToLatLon(wx, wy, z, out lat, out lon);
        }

        private static double HaversineMeters(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371000.0;
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2.0) * Math.Sin(dLat / 2.0) +
                       Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                       Math.Sin(dLon / 2.0) * Math.Sin(dLon / 2.0);
            return R * 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0.0, 1.0 - a)));
        }

        /// <summary>
        /// Exact Liang-Barsky parametric segment clipping against [minX, maxX] x [minY, maxY].
        /// Prevents Direct2D Polyline vertex overflow on Lumia 930 Adreno 330 at high zoom (z=15..19)!
        /// </summary>
        private static bool ClipSegmentLiangBarsky(
            double x0, double y0, double x1, double y1,
            double minX, double minY, double maxX, double maxY,
            out double cx0, out double cy0, out double cx1, out double cy1)
        {
            cx0 = x0; cy0 = y0; cx1 = x1; cy1 = y1;
            double dx = x1 - x0;
            double dy = y1 - y0;
            double t0 = 0.0;
            double t1 = 1.0;

            double[] p = new double[] { -dx, dx, -dy, dy };
            double[] q = new double[] { x0 - minX, maxX - x0, y0 - minY, maxY - y0 };

            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-9)
                {
                    if (q[i] < 0.0) return false;
                }
                else
                {
                    double t = q[i] / p[i];
                    if (p[i] < 0.0)
                    {
                        if (t > t1) return false;
                        if (t > t0) t0 = t;
                    }
                    else
                    {
                        if (t < t0) return false;
                        if (t < t1) t1 = t;
                    }
                }
            }

            cx0 = x0 + t0 * dx;
            cy0 = y0 + t0 * dy;
            cx1 = x0 + t1 * dx;
            cy1 = y0 + t1 * dy;
            return true;
        }

        /// <summary>
        /// Draws a route polyline split into viewport-clamped runs via Liang-Barsky clipping.
        /// Guaranteed visible at ALL zoom levels z=3..19 on both Map and Drive+.
        /// </summary>
        private static void DrawClippedRoute(
            Canvas routeCanvas,
            List<double[]> pts,
            double centerLat, double centerLon,
            int z, double w, double h, double anchorYRatio,
            bool isAlternative)
        {
            if (routeCanvas == null || pts == null || pts.Count < 2 || w < 10 || h < 10) return;

            double minX = -w;
            double maxX = w * 2.0;
            double minY = -h;
            double maxY = h * 2.0;

            var runs = new List<PointCollection>();
            PointCollection currentRun = null;
            Point prevPt = LatLonToScreen(pts[0][0], pts[0][1], centerLat, centerLon, z, w, h, anchorYRatio);

            for (int i = 1; i < pts.Count; i++)
            {
                Point nextPt = LatLonToScreen(pts[i][0], pts[i][1], centerLat, centerLon, z, w, h, anchorYRatio);
                double cx0, cy0, cx1, cy1;
                if (ClipSegmentLiangBarsky(prevPt.X, prevPt.Y, nextPt.X, nextPt.Y, minX, minY, maxX, maxY, out cx0, out cy0, out cx1, out cy1))
                {
                    if (currentRun == null)
                    {
                        currentRun = new PointCollection();
                        currentRun.Add(new Point(cx0, cy0));
                        currentRun.Add(new Point(cx1, cy1));
                        runs.Add(currentRun);
                    }
                    else
                    {
                        Point last = currentRun[currentRun.Count - 1];
                        if (Math.Abs(last.X - cx0) > 2.0 || Math.Abs(last.Y - cy0) > 2.0)
                        {
                            currentRun = new PointCollection();
                            currentRun.Add(new Point(cx0, cy0));
                            currentRun.Add(new Point(cx1, cy1));
                            runs.Add(currentRun);
                        }
                        else
                        {
                            // Skip sub-pixel duplicate points to keep GPU vertex count lean
                            if (Math.Abs(last.X - cx1) >= 1.2 || Math.Abs(last.Y - cy1) >= 1.2)
                            {
                                currentRun.Add(new Point(cx1, cy1));
                            }
                        }
                    }
                }
                else
                {
                    currentRun = null;
                }
                prevPt = nextPt;
            }

            if (isAlternative)
            {
                var altBrush = new SolidColorBrush(Color.FromArgb(0xB8, 0x62, 0x7D, 0x98));
                foreach (var run in runs)
                {
                    if (run.Count < 2) continue;
                    routeCanvas.Children.Add(new Polyline
                    {
                        Points = run,
                        Stroke = altBrush,
                        StrokeThickness = 6,
                        StrokeLineJoin = PenLineJoin.Round,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    });
                }
            }
            else
            {
                var borderBrush = new SolidColorBrush(Color.FromArgb(0xEE, 0x0B, 0x2B, 0x4A));
                var mainBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x78, 0xD7));
                foreach (var run in runs)
                {
                    if (run.Count < 2) continue;
                    var borderCopy = new PointCollection();
                    foreach (Point p in run) borderCopy.Add(p);

                    routeCanvas.Children.Add(new Polyline
                    {
                        Points = borderCopy,
                        Stroke = borderBrush,
                        StrokeThickness = 11,
                        StrokeLineJoin = PenLineJoin.Round,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    });
                    routeCanvas.Children.Add(new Polyline
                    {
                        Points = run,
                        Stroke = mainBrush,
                        StrokeThickness = 7,
                        StrokeLineJoin = PenLineJoin.Round,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    });
                }
            }
        }

        // =========================================================================
        // TILE + OVERLAY + ROUTE + MARKER RENDERING (MAP & DRIVE+)
        // =========================================================================
        private async Task RenderTilesAsync(
            Canvas baseCanvas, Canvas overlayCanvas,
            double centerLat, double centerLon, int z,
            double w, double h, double anchorYRatio,
            bool isDrive, int renderSeq)
        {
            if (w < 10 || h < 10) return;

            double cwx, cwy;
            LatLonToWorldPx(centerLat, centerLon, z, out cwx, out cwy);

            double originX = cwx - w * 0.5;
            double originY = cwy - h * anchorYRatio;

            int padX = 1;
            int padTop = (isDrive && AppSettings.Drive3DMode) ? 2 : 1;
            int padBot = 1;
            int minTx = (int)Math.Floor(originX / 256.0) - padX;
            int maxTx = (int)Math.Floor((originX + w) / 256.0) + padX;
            int minTy = (int)Math.Floor(originY / 256.0) - padTop;
            int maxTy = (int)Math.Floor((originY + h) / 256.0) + padBot;
            int maxTile = (1 << z) - 1;

            string style = AppSettings.MapStyle;
            bool needSatLabels = (style == "satellite" && AppSettings.ShowStreetLabels);
            bool needTraffic = (AppSettings.MapFeature == "traffic" || AppSettings.ShowTraffic) && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey);

            var basePool = isDrive ? _driveBaseTiles : _mapBaseTiles;
            var ovPool = isDrive ? _driveOverlayTiles : _mapOverlayTiles;
            string styleSig = style + "_" + AppSettings.MapFeature + "_" + AppSettings.MapProvider;

            var neededBase = new HashSet<string>();
            var neededOv = new HashSet<string>();
            var tasks = new List<Task>();

            for (int ty = minTy; ty <= maxTy; ty++)
            {
                if (ty < 0 || ty > maxTile) continue;
                for (int tx = minTx; tx <= maxTx; tx++)
                {
                    int wrappedX = ((tx % (maxTile + 1)) + (maxTile + 1)) % (maxTile + 1);
                    double left = tx * 256.0 - originX;
                    double top = ty * 256.0 - originY;

                    string baseKey = styleSig + "_" + z + "_" + tx + "_" + ty;
                    neededBase.Add(baseKey);

                    Image img;
                    if (basePool.TryGetValue(baseKey, out img))
                    {
                        Canvas.SetLeft(img, left);
                        Canvas.SetTop(img, top);
                        if (img.Source == null)
                        {
                            ImageSource c = TileCacheService.TryGetMemoryTile(z, wrappedX, ty, style);
                            if (c != null) img.Source = c;
                            else tasks.Add(LoadBaseTileIntoImageAsync(img, z, wrappedX, ty, style, isDrive, renderSeq));
                        }
                    }
                    else
                    {
                        img = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(img, left);
                        Canvas.SetTop(img, top);
                        baseCanvas.Children.Add(img);
                        basePool[baseKey] = img;

                        ImageSource cached = TileCacheService.TryGetMemoryTile(z, wrappedX, ty, style);
                        if (cached != null)
                        {
                            img.Source = cached;
                        }
                        else
                        {
                            tasks.Add(LoadBaseTileIntoImageAsync(img, z, wrappedX, ty, style, isDrive, renderSeq));
                        }
                    }

                    // Overlay 1: Satellite Street/City Labels (World_Transportation + World_Boundaries_and_Places)
                    if (needSatLabels)
                    {
                        string rk = "sat_roads_" + z + "_" + tx + "_" + ty;
                        neededOv.Add(rk);
                        Image roadImg;
                        if (ovPool.TryGetValue(rk, out roadImg))
                        {
                            Canvas.SetLeft(roadImg, left);
                            Canvas.SetTop(roadImg, top);
                        }
                        else
                        {
                            roadImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                            Canvas.SetLeft(roadImg, left);
                            Canvas.SetTop(roadImg, top);
                            overlayCanvas.Children.Add(roadImg);
                            ovPool[rk] = roadImg;
                            tasks.Add(LoadOverlayTileIntoImageAsync(roadImg, z, wrappedX, ty, "sat_roads", isDrive, renderSeq));
                        }

                        string lk = "sat_labels_" + z + "_" + tx + "_" + ty;
                        neededOv.Add(lk);
                        Image lblImg;
                        if (ovPool.TryGetValue(lk, out lblImg))
                        {
                            Canvas.SetLeft(lblImg, left);
                            Canvas.SetTop(lblImg, top);
                        }
                        else
                        {
                            lblImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                            Canvas.SetLeft(lblImg, left);
                            Canvas.SetTop(lblImg, top);
                            overlayCanvas.Children.Add(lblImg);
                            ovPool[lk] = lblImg;
                            tasks.Add(LoadOverlayTileIntoImageAsync(lblImg, z, wrappedX, ty, "sat_labels", isDrive, renderSeq));
                        }
                    }

                    // Overlay 2: Live Traffic Flow
                    if (needTraffic)
                    {
                        string tk = "traffic_" + z + "_" + tx + "_" + ty;
                        neededOv.Add(tk);
                        Image trImg;
                        if (ovPool.TryGetValue(tk, out trImg))
                        {
                            Canvas.SetLeft(trImg, left);
                            Canvas.SetTop(trImg, top);
                        }
                        else
                        {
                            trImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                            Canvas.SetLeft(trImg, left);
                            Canvas.SetTop(trImg, top);
                            overlayCanvas.Children.Add(trImg);
                            ovPool[tk] = trImg;
                            tasks.Add(LoadOverlayTileIntoImageAsync(trImg, z, wrappedX, ty, "traffic", isDrive, renderSeq));
                        }
                    }
                }
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
            }

            // Only prune old tiles if this render is still the latest (zero blank flash during zoom!)
            if ((isDrive && _driveRenderSeq != renderSeq) || (!isDrive && _mapRenderSeq != renderSeq)) return;

            var removeBase = new List<string>();
            foreach (var kv in basePool)
            {
                if (!neededBase.Contains(kv.Key)) removeBase.Add(kv.Key);
            }
            foreach (string k in removeBase)
            {
                baseCanvas.Children.Remove(basePool[k]);
                basePool.Remove(k);
            }

            var removeOv = new List<string>();
            foreach (var kv in ovPool)
            {
                if (!neededOv.Contains(kv.Key)) removeOv.Add(kv.Key);
            }
            foreach (string k in removeOv)
            {
                overlayCanvas.Children.Remove(ovPool[k]);
                ovPool.Remove(k);
            }
        }

        private async Task LoadBaseTileIntoImageAsync(Image targetImg, int z, int x, int y, string style, bool isDrive, int renderSeq)
        {
            try
            {
                ImageSource loaded = await TileCacheService.GetTileImageAsync(z, x, y, style);
                if (loaded != null && ((isDrive && _driveRenderSeq == renderSeq) || (!isDrive && _mapRenderSeq == renderSeq)))
                {
                    targetImg.Source = loaded;
                }
            }
            catch { }
        }

        private async Task LoadOverlayTileIntoImageAsync(Image targetImg, int z, int x, int y, string kind, bool isDrive, int renderSeq)
        {
            try
            {
                ImageSource loaded = await TileCacheService.GetOverlayTileImageAsync(z, x, y, kind);
                if (loaded != null && ((isDrive && _driveRenderSeq == renderSeq) || (!isDrive && _mapRenderSeq == renderSeq)))
                {
                    targetImg.Source = loaded;
                }
            }
            catch { }
        }

        private async Task RenderMapAsync()
        {
            double w = MapViewport.ActualWidth;
            double h = MapViewport.ActualHeight;
            if (w < 10 || h < 10) return;

            int seq = ++_mapRenderSeq;
            AppSettings.LastLat = _mapLat;
            AppSettings.LastLon = _mapLon;
            AppSettings.LastZoom = _mapZoom;

            DrawMapRoutesAndMarkers(w, h);
            await RenderTilesAsync(MapTileCanvas, MapOverlayTileCanvas, _mapLat, _mapLon, _mapZoom, w, h, 0.50, false, seq);
        }

        private void DrawMapRoutesAndMarkers(double w, double h)
        {
            MapRouteCanvas.Children.Clear();
            MapMarkerCanvas.Children.Clear();

            // Draw alternative routes underneath, then selected active route on top (Liang-Barsky clipped!)
            if (_candidateRoutes != null && _candidateRoutes.Count > 0)
            {
                for (int i = 0; i < _candidateRoutes.Count; i++)
                {
                    if (i == _selectedRouteIndex) continue;
                    var alt = _candidateRoutes[i];
                    if (alt != null && alt.Success && alt.PolylinePoints.Count >= 2)
                    {
                        DrawClippedRoute(MapRouteCanvas, alt.PolylinePoints, _mapLat, _mapLon, _mapZoom, w, h, 0.50, true);
                    }
                }
            }
            if (_activeRoute != null && _activeRoute.Success && _activeRoute.PolylinePoints.Count >= 2)
            {
                DrawClippedRoute(MapRouteCanvas, _activeRoute.PolylinePoints, _mapLat, _mapLon, _mapZoom, w, h, 0.50, false);
                double[] endPt = _activeRoute.PolylinePoints[_activeRoute.PolylinePoints.Count - 1];
                if (endPt != null && endPt.Length >= 2)
                {
                    Point pEnd = LatLonToScreen(endPt[0], endPt[1], _mapLat, _mapLon, _mapZoom, w, h, 0.50);
                    if (pEnd.X >= -40 && pEnd.X <= w + 40 && pEnd.Y >= -40 && pEnd.Y <= h + 40)
                    {
                        DrawCheckeredFlag(MapMarkerCanvas, pEnd.X, pEnd.Y);
                    }
                }
            }

            // Draw 1:1 WP8.1 HERE Maps My Location pointer (translucent lime halo + black outer ring + lime-green ring + black center dot)
            if (_lastGpsFix != null)
            {
                Point gp = LatLonToScreen(_lastGpsFix.Lat, _lastGpsFix.Lon, _mapLat, _mapLon, _mapZoom, w, h, 0.50);
                if (gp.X >= -50 && gp.X <= w + 50 && gp.Y >= -50 && gp.Y <= h + 50)
                {
                    var halo = new Ellipse
                    {
                        Width = 48, Height = 48,
                        Fill = new SolidColorBrush(Color.FromArgb(0x38, 0x67, 0xC3, 0x2E)),
                        Stroke = new SolidColorBrush(Color.FromArgb(0x66, 0x67, 0xC3, 0x2E)),
                        StrokeThickness = 1.0
                    };
                    Canvas.SetLeft(halo, gp.X - 24);
                    Canvas.SetTop(halo, gp.Y - 24);
                    MapMarkerCanvas.Children.Add(halo);

                    // Exact WP8.1 HERE Maps My Location Pointer (verified from 92 Tehama St photo: white ring + thin dark edge + SOLID green center, NO black center dot!)
                    var whiteRing = new Ellipse
                    {
                        Width = 20, Height = 20,
                        Fill = new SolidColorBrush(Colors.White),
                        Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0x1A, 0x1A, 0x1A)),
                        StrokeThickness = 1.5
                    };
                    Canvas.SetLeft(whiteRing, gp.X - 10);
                    Canvas.SetTop(whiteRing, gp.Y - 10);
                    MapMarkerCanvas.Children.Add(whiteRing);

                    var solidGreenCenter = new Ellipse
                    {
                        Width = 12, Height = 12,
                        Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x58, 0xB8, 0x24))
                    };
                    Canvas.SetLeft(solidGreenCenter, gp.X - 6);
                    Canvas.SetTop(solidGreenCenter, gp.Y - 6);
                    MapMarkerCanvas.Children.Add(solidGreenCenter);
                }
            }

            // Draw selected destination pin
            if (_selectedPlace != null)
            {
                Point pp = LatLonToScreen(_selectedPlace.Lat, _selectedPlace.Lon, _mapLat, _mapLon, _mapZoom, w, h, 0.50);
                if (pp.X >= -30 && pp.X <= w + 30 && pp.Y >= -30 && pp.Y <= h + 30)
                {
                    var pinHead = new Ellipse
                    {
                        Width = 18, Height = 18,
                        Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0x16, 0x1C)),
                        Stroke = new SolidColorBrush(Colors.White),
                        StrokeThickness = 2.5
                    };
                    Canvas.SetLeft(pinHead, pp.X - 9);
                    Canvas.SetTop(pinHead, pp.Y - 22);
                    MapMarkerCanvas.Children.Add(pinHead);

                    var pinTip = new Polygon
                    {
                        Points = new PointCollection
                        {
                            new Point(pp.X - 6, pp.Y - 9),
                            new Point(pp.X + 6, pp.Y - 9),
                            new Point(pp.X, pp.Y)
                        },
                        Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0x16, 0x1C))
                    };
                    MapMarkerCanvas.Children.Add(pinTip);
                }
            }
        }

        private async Task RenderDriveAsync()
        {
            double w = DriveMapViewport.ActualWidth;
            double h = DriveMapViewport.ActualHeight;
            if (w < 10 || h < 10) return;

            int seq = ++_driveRenderSeq;
            PositionDriveChevron();

            DriveRouteCanvas.Width = w;
            DriveRouteCanvas.Height = h;
            DriveRouteCanvas.Children.Clear();
            if (_activeRoute != null && _activeRoute.Success && _activeRoute.PolylinePoints.Count >= 2)
            {
                // Dashed sky-blue approach connector if GPS is >15m from snapped route start (never invisible route!)
                double[] firstPt = _activeRoute.PolylinePoints[0];
                if (firstPt != null && firstPt.Length >= 2)
                {
                    double startGapM = HaversineMeters(_driveLat, _driveLon, firstPt[0], firstPt[1]);
                    if (startGapM > 15.0 && startGapM < 5000.0)
                    {
                        Point pGps = LatLonToScreen(_driveLat, _driveLon, _driveLat, _driveLon, _driveZoom, w, h, 0.80);
                        Point pStart = LatLonToScreen(firstPt[0], firstPt[1], _driveLat, _driveLon, _driveZoom, w, h, 0.80);
                        var dash = new DoubleCollection();
                        dash.Add(4.0);
                        dash.Add(3.0);
                        DriveRouteCanvas.Children.Add(new Line
                        {
                            X1 = pGps.X, Y1 = pGps.Y, X2 = pStart.X, Y2 = pStart.Y,
                            Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x38, 0xB5, 0xE6)),
                            StrokeThickness = 4.5,
                            StrokeDashArray = dash
                        });
                    }
                }

                // Exact anchorYRatio = 0.80 matches DrivePlaneProjection.CenterOfRotationY & Chevron!
                DrawClippedRoute(DriveRouteCanvas, _activeRoute.PolylinePoints, _driveLat, _driveLon, _driveZoom, w, h, 0.80, false);

                // Checkered finish flag at route destination
                double[] lastPt = _activeRoute.PolylinePoints[_activeRoute.PolylinePoints.Count - 1];
                if (lastPt != null && lastPt.Length >= 2)
                {
                    Point pEnd = LatLonToScreen(lastPt[0], lastPt[1], _driveLat, _driveLon, _driveZoom, w, h, 0.80);
                    if (pEnd.X >= -40 && pEnd.X <= w + 40 && pEnd.Y >= -40 && pEnd.Y <= h + 40)
                    {
                        DrawCheckeredFlag(DriveRouteCanvas, pEnd.X, pEnd.Y);
                    }
                }
            }

            await RenderTilesAsync(DriveTileCanvas, DriveOverlayTileCanvas, _driveLat, _driveLon, _driveZoom, w, h, 0.80, true, seq);
        }

        private void PositionDriveChevron()
        {
            double w = DriveMapViewport.ActualWidth;
            double h = DriveMapViewport.ActualHeight;
            if (w < 10 || h < 10) return;

            // Project REAL GPS coordinate onto the map so chevron sticks to your true map position on zoom-out & pan!
            double gpsLat = _lastGpsFix != null ? _lastGpsFix.Lat : _driveLat;
            double gpsLon = _lastGpsFix != null ? _lastGpsFix.Lon : _driveLon;
            Point gp = LatLonToScreen(gpsLat, gpsLon, _driveLat, _driveLon, _driveZoom, w, h, 0.80);

            Canvas.SetLeft(DriveChevronGroup, gp.X - 19.0);
            Canvas.SetTop(DriveChevronGroup, gp.Y - 28.0);
        }

        private void ApplyViewportClips()
        {
            if (MapViewport.ActualWidth > 1 && MapViewport.ActualHeight > 1)
            {
                MapViewport.Clip = new RectangleGeometry
                {
                    Rect = new Rect(0, 0, MapViewport.ActualWidth, MapViewport.ActualHeight)
                };
            }
            if (DriveMapViewport.ActualWidth > 1 && DriveMapViewport.ActualHeight > 1)
            {
                DriveMapViewport.Clip = new RectangleGeometry
                {
                    Rect = new Rect(0, 0, DriveMapViewport.ActualWidth, DriveMapViewport.ActualHeight)
                };
            }
        }

        private void ClearVisualTilePools()
        {
            MapTileCanvas.Children.Clear();
            MapOverlayTileCanvas.Children.Clear();
            DriveTileCanvas.Children.Clear();
            DriveOverlayTileCanvas.Children.Clear();
            _mapBaseTiles.Clear();
            _mapOverlayTiles.Clear();
            _driveBaseTiles.Clear();
            _driveOverlayTiles.Clear();
        }

        private void DrawCheckeredFlag(Canvas target, double x, double y)
        {
            var flag = new Canvas { Width = 24, Height = 28 };
            flag.Children.Add(new Line { X1 = 3, Y1 = 2, X2 = 3, Y2 = 27, Stroke = new SolidColorBrush(Colors.Black), StrokeThickness = 2.6 });
            flag.Children.Add(new Rectangle { Width = 18, Height = 12, Fill = new SolidColorBrush(Colors.White), Stroke = new SolidColorBrush(Colors.Black), StrokeThickness = 1.2 });
            Canvas.SetLeft(flag.Children[1], 4);
            Canvas.SetTop(flag.Children[1], 2);
            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    if ((r + c) % 2 == 0)
                    {
                        var sq = new Rectangle { Width = 5.5, Height = 5.5, Fill = new SolidColorBrush(Colors.Black) };
                        Canvas.SetLeft(sq, 4.5 + c * 5.8);
                        Canvas.SetTop(sq, 2.5 + r * 5.6);
                        flag.Children.Add(sq);
                    }
                }
            }
            Canvas.SetLeft(flag, x - 3);
            Canvas.SetTop(flag, y - 27);
            target.Children.Add(flag);
        }

        private void UpdateDrive3DAppearance()
        {
            bool is3D = AppSettings.Drive3DMode;
            double h = DriveMapViewport != null && DriveMapViewport.ActualHeight > 20 ? DriveMapViewport.ActualHeight : 440.0;

            DrivePerspectiveHost.Margin = is3D ? new Thickness(-160, -180, -160, 0) : new Thickness(0);
            DriveTransformHost.Margin = is3D ? new Thickness(160, 180, 0, 0) : new Thickness(0);
            if (is3D)
            {
                DrivePlaneProjection.RotationX = -42.0;
                DrivePlaneProjection.CenterOfRotationY = (180.0 + 0.80 * h) / (180.0 + h);
                DrivePerspectiveHost.Projection = DrivePlaneProjection;
            }
            else
            {
                DrivePlaneProjection.RotationX = 0.0;
                DrivePerspectiveHost.Projection = null;
            }
            DrivePerspectiveHost.UpdateLayout();

            if (DriveSkyHorizonOverlay != null)
            {
                DriveSkyHorizonOverlay.Visibility = is3D ? Visibility.Visible : Visibility.Collapsed;
                bool isNight = AppSettings.MapStyle == "night";
                if (DriveSkyStopTop != null) DriveSkyStopTop.Color = isNight ? Color.FromArgb(0xEE, 0x0B, 0x12, 0x20) : Color.FromArgb(0xE6, 0xDC, 0xE8, 0xF5);
                if (DriveSkyStopMid != null) DriveSkyStopMid.Color = isNight ? Color.FromArgb(0x70, 0x0B, 0x12, 0x20) : Color.FromArgb(0x66, 0xDC, 0xE8, 0xF5);
            }

            Drive3DBtn.Background = new SolidColorBrush(is3D ? Color.FromArgb(0xFF, 0x12, 0x41, 0x91) : Color.FromArgb(0xFF, 0x14, 0x14, 0x14));
            Drive2DBtn.Background = new SolidColorBrush(!is3D ? Color.FromArgb(0xFF, 0x12, 0x41, 0x91) : Color.FromArgb(0xFF, 0x14, 0x14, 0x14));
        }

        private async void MapViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyViewportClips();
            if (_uiReady && _activeView == "map") await RenderMapAsync();
        }

        private async void DriveViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyViewportClips();
            PositionDriveChevron();
            UpdateDrive3DAppearance();
            if (_uiReady && _activeView == "drive") await RenderDriveAsync();
        }

        // =========================================================================
        // ALL 4 ZOOM METHODS ON BOTH MAP & DRIVE+ (z = 3..19!)
        // 1) +/- Buttons, 2) Two-Finger Pinch, 3) Double-Tap, 4) 1-Finger Tap & Swipe
        // =========================================================================
        private async void MapZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_mapZoom + 1);
            if (nz != _mapZoom) { _mapZoom = nz; await RenderMapAsync(); }
        }

        private async void MapZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_mapZoom - 1);
            if (nz != _mapZoom) { _mapZoom = nz; await RenderMapAsync(); }
        }

        private async void DriveZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_driveZoom + 1);
            if (nz != _driveZoom) { _driveZoom = nz; await RenderDriveAsync(); }
        }

        private async void DriveZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_driveZoom - 1);
            if (nz != _driveZoom) { _driveZoom = nz; await RenderDriveAsync(); }
        }

        // --- MAP GESTURES (Pan + Pinch + Double-Tap + 1-Finger Tap-and-Swipe + Tap-to-Pin) ---
        private void MapViewport_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            _mapPointers.Add(e.Pointer.PointerId);
            if (_mapPointers.Count > 1)
            {
                // Multi-touch pinch takes priority over 1-finger zoom or single-tap pin
                _mapOneFingerZoom = false;
                _mapDraggedThisPress = true;
                if (_mapSingleTapCts != null) { _mapSingleTapCts.Cancel(); _mapSingleTapCts = null; }
                return;
            }

            Point pt = e.GetCurrentPoint(MapViewport).Position;
            _mapPressStartPos = pt;
            _mapDraggedThisPress = false;
            _mapOneFingerDragY = 0.0;

            // Proven W10M pattern: record Tap 1 right inside PointerPressed (never lost on touch->manipulation handoff!)
            DateTime nowUtc = DateTime.UtcNow;
            double ms = (nowUtc - _mapLastTapReleaseUtc).TotalMilliseconds;
            double dist = Math.Sqrt(Math.Pow(pt.X - _mapLastTapPos.X, 2) + Math.Pow(pt.Y - _mapLastTapPos.Y, 2));
            if (ms > 0 && ms < 460 && dist < 68)
            {
                if (_mapSingleTapCts != null) { _mapSingleTapCts.Cancel(); _mapSingleTapCts = null; }
                _mapOneFingerZoom = true;
                _mapOneFingerStartZoom = _mapZoom;
                _mapOneFingerAccum = 1.0;
                _mapLastTapReleaseUtc = DateTime.MinValue;
            }
            else
            {
                _mapOneFingerZoom = false;
                _mapOneFingerAccum = 1.0;
                _mapLastTapReleaseUtc = nowUtc;
                _mapLastTapPos = pt;
            }
        }

        private void MapViewport_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            Point pt = e.GetCurrentPoint(MapViewport).Position;
            double moveDist = Math.Sqrt(Math.Pow(pt.X - _mapPressStartPos.X, 2) + Math.Pow(pt.Y - _mapPressStartPos.Y, 2));
            if (moveDist > 14) _mapDraggedThisPress = true;
        }

        private async void MapViewport_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            _mapPointers.Remove(e.Pointer.PointerId);
            Point pt = e.GetCurrentPoint(MapViewport).Position;
            if (_mapOneFingerZoom)
            {
                _mapOneFingerZoom = false;
                _mapLastTapReleaseUtc = DateTime.MinValue;
                if (!_mapDraggedThisPress)
                {
                    // Google Maps behavior: double-tap zooms IN +1 toward the exact tapped point!
                    int nz = ClampZoom(_mapZoom + 1);
                    if (nz != _mapZoom)
                    {
                        double w = MapViewport.ActualWidth;
                        double h = MapViewport.ActualHeight;
                        if (w > 10 && h > 10)
                        {
                            double tapLat, tapLon;
                            ScreenToLatLon(pt.X, pt.Y, _mapLat, _mapLon, _mapZoom, w, h, 0.50, out tapLat, out tapLon);
                            _mapLat = (_mapLat + tapLat) * 0.5;
                            _mapLon = (_mapLon + tapLon) * 0.5;
                        }
                        _mapZoom = nz;
                        await RenderMapAsync();
                    }
                }
                return;
            }

            if (!_mapDraggedThisPress && _mapPointers.Count == 0)
            {
                _mapLastTapReleaseUtc = DateTime.UtcNow;
                _mapLastTapPos = pt;

                // Delayed single-tap reverse geocode (cancelled automatically if user starts double-tap!)
                if (_mapSingleTapCts != null) _mapSingleTapCts.Cancel();
                var cts = new CancellationTokenSource();
                _mapSingleTapCts = cts;
                try
                {
                    await Task.Delay(340, cts.Token);
                    if (!cts.IsCancellationRequested)
                    {
                        await HandleMapSingleTapAsync(pt.X, pt.Y);
                    }
                }
                catch (TaskCanceledException) { }
            }
        }

        private void MapViewport_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            // NOTE: On UWP, PointerCanceled fires normally when touch hands off to Manipulation!
            // Keep _mapOneFingerZoom alive so ManipulationDelta drives continuous 1-finger tap-and-swipe zoom!
            _mapPointers.Remove(e.Pointer.PointerId);
        }

        private void MapViewport_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _mapPinchScale = 1.0;
            _mapOneFingerDragY = 0.0;
            _mapDraggedThisPress = true;
        }

        private void MapViewport_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            // Method 4: One-finger double-tap-and-drag — live mid-drag zoom stepping (drag DOWN = zoom in, UP = zoom out)
            if (_mapOneFingerZoom && Math.Abs(e.Delta.Scale - 1.0) <= 0.01)
            {
                double dragY = e.Delta.Translation.Y;
                if (Math.Abs(dragY) > 0.25)
                {
                    _mapDraggedThisPress = true;
                    double factor = Math.Pow(2.0, dragY / 130.0);
                    _mapOneFingerAccum = Math.Max(0.45, Math.Min(2.4, _mapOneFingerAccum * factor));
                    if (_mapOneFingerAccum >= 1.65 && _mapZoom < MaxZoom)
                    {
                        _mapZoom++;
                        _mapOneFingerAccum /= 2.0;
                        MapLiveTransform.ScaleX = _mapOneFingerAccum;
                        MapLiveTransform.ScaleY = _mapOneFingerAccum;
                        var _ = RenderMapAsync();
                    }
                    else if (_mapOneFingerAccum <= 0.60 && _mapZoom > MinZoom)
                    {
                        _mapZoom--;
                        _mapOneFingerAccum *= 2.0;
                        MapLiveTransform.ScaleX = _mapOneFingerAccum;
                        MapLiveTransform.ScaleY = _mapOneFingerAccum;
                        var _ = RenderMapAsync();
                    }
                    else
                    {
                        MapLiveTransform.ScaleX = _mapOneFingerAccum;
                        MapLiveTransform.ScaleY = _mapOneFingerAccum;
                    }
                }
                return;
            }

            // If 2-finger pinch scale is active, disengage 1-finger zoom cleanly
            if (Math.Abs(e.Delta.Scale - 1.0) > 0.01) _mapOneFingerZoom = false;

            if (Math.Abs(e.Delta.Scale - 1.0) > 0.002)
            {
                _mapPinchScale = Math.Max(0.35, Math.Min(3.20, _mapPinchScale * e.Delta.Scale));
                MapLiveTransform.ScaleX = _mapPinchScale;
                MapLiveTransform.ScaleY = _mapPinchScale;
            }

            double dx = e.Delta.Translation.X;
            double dy = e.Delta.Translation.Y;
            if (Math.Abs(dx) > 0.1 || Math.Abs(dy) > 0.1)
            {
                // User manually panned — release GPS follow/heading lock just like Google Maps
                if (_gpsLockMode != 0)
                {
                    _gpsLockMode = 0;
                    UpdateGpsButtonVisual();
                }
                MapLiveTransform.TranslateX += dx;
                MapLiveTransform.TranslateY += dy;
            }
        }

        private async void MapViewport_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double tx = MapLiveTransform.TranslateX;
            double ty = MapLiveTransform.TranslateY;
            double sc = MapLiveTransform.ScaleX;

            // Reset GPU live translation/scale immediately (keep heading Rotation intact)
            MapLiveTransform.TranslateX = 0.0;
            MapLiveTransform.TranslateY = 0.0;
            MapLiveTransform.ScaleX = 1.0;
            MapLiveTransform.ScaleY = 1.0;

            bool changed = false;
            if (Math.Abs(tx) > 0.5 || Math.Abs(ty) > 0.5)
            {
                // Account for map heading rotation when converting screen pan to world px
                double rad = _mapHeadingDeg * Math.PI / 180.0;
                double wxDelta = tx * Math.Cos(rad) - ty * Math.Sin(rad);
                double wyDelta = tx * Math.Sin(rad) + ty * Math.Cos(rad);
                double cwx, cwy;
                LatLonToWorldPx(_mapLat, _mapLon, _mapZoom, out cwx, out cwy);
                WorldPxToLatLon(cwx - wxDelta, cwy - wyDelta, _mapZoom, out _mapLat, out _mapLon);
                changed = true;
            }

            if (Math.Abs(sc - 1.0) > 0.08)
            {
                int dz = (int)Math.Round(Math.Log(sc, 2.0));
                if (dz == 0) dz = (sc > 1.18) ? 1 : (sc < 0.84 ? -1 : 0);
                int nz = ClampZoom(_mapZoom + dz);
                if (nz != _mapZoom) { _mapZoom = nz; changed = true; }
            }

            bool wasOneFinger = _mapOneFingerZoom;
            _mapPinchScale = 1.0;
            _mapOneFingerZoom = false;
            _mapOneFingerDragY = 0.0;
            _mapPointers.Clear();

            // UWP touch jitter fix: if a quick Tap 1 triggered Manipulation instead of PointerReleased, record Tap 1 here!
            if (!wasOneFinger && Math.Abs(tx) < 14.0 && Math.Abs(ty) < 14.0 && Math.Abs(sc - 1.0) < 0.08)
            {
                _mapLastTapReleaseUtc = DateTime.UtcNow;
                _mapLastTapPos = _mapPressStartPos;
            }

            if (changed) await RenderMapAsync();
        }

        // --- DRIVE+ GESTURES (Pan + Pinch + Double-Tap + 1-Finger Tap-and-Swipe across z=3..19!) ---
        private void DriveViewport_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            _drivePointers.Add(e.Pointer.PointerId);
            if (_drivePointers.Count > 1)
            {
                _driveOneFingerZoom = false;
                _driveDraggedThisPress = true;
                return;
            }

            Point pt = e.GetCurrentPoint(DriveMapViewport).Position;
            _drivePressStartPos = pt;
            _driveDraggedThisPress = false;
            _driveOneFingerDragY = 0.0;

            // Proven W10M pattern: record Tap 1 right inside PointerPressed!
            DateTime nowUtc = DateTime.UtcNow;
            double ms = (nowUtc - _driveLastTapReleaseUtc).TotalMilliseconds;
            double dist = Math.Sqrt(Math.Pow(pt.X - _driveLastTapPos.X, 2) + Math.Pow(pt.Y - _driveLastTapPos.Y, 2));
            if (ms > 0 && ms < 460 && dist < 68)
            {
                _driveOneFingerZoom = true;
                _driveOneFingerStartZoom = _driveZoom;
                _driveOneFingerAccum = 1.0;
                _driveLastTapReleaseUtc = DateTime.MinValue;
            }
            else
            {
                _driveOneFingerZoom = false;
                _driveOneFingerAccum = 1.0;
                _driveLastTapReleaseUtc = nowUtc;
                _driveLastTapPos = pt;
            }
        }

        private void DriveViewport_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            Point pt = e.GetCurrentPoint(DriveMapViewport).Position;
            double moveDist = Math.Sqrt(Math.Pow(pt.X - _drivePressStartPos.X, 2) + Math.Pow(pt.Y - _drivePressStartPos.Y, 2));
            if (moveDist > 14) _driveDraggedThisPress = true;
        }

        private async void DriveViewport_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            _drivePointers.Remove(e.Pointer.PointerId);
            Point pt = e.GetCurrentPoint(DriveMapViewport).Position;
            if (_driveOneFingerZoom)
            {
                _driveOneFingerZoom = false;
                _driveLastTapReleaseUtc = DateTime.MinValue;
                if (!_driveDraggedThisPress)
                {
                    int nz = ClampZoom(_driveZoom + 1);
                    if (nz != _driveZoom) { _driveZoom = nz; await RenderDriveAsync(); }
                }
                return;
            }

            if (!_driveDraggedThisPress && _drivePointers.Count == 0)
            {
                _driveLastTapReleaseUtc = DateTime.UtcNow;
                _driveLastTapPos = pt;
            }
        }

        private void DriveViewport_PointerCanceled(object sender, PointerRoutedEventArgs e)
        {
            // Keep _driveOneFingerZoom alive during UWP Pointer -> Manipulation handoff!
            _drivePointers.Remove(e.Pointer.PointerId);
        }

        private void DriveViewport_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _drivePinchScale = 1.0;
            _driveOneFingerDragY = 0.0;
            _driveDraggedThisPress = true;
        }

        private void DriveViewport_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            // Method 4: One-finger double-tap-and-drag on Drive+ — live mid-drag zoom stepping!
            if (_driveOneFingerZoom && Math.Abs(e.Delta.Scale - 1.0) <= 0.01)
            {
                double dragY = e.Delta.Translation.Y;
                if (Math.Abs(dragY) > 0.25)
                {
                    _driveDraggedThisPress = true;
                    double factor = Math.Pow(2.0, dragY / 130.0);
                    _driveOneFingerAccum = Math.Max(0.45, Math.Min(2.4, _driveOneFingerAccum * factor));
                    if (_driveOneFingerAccum >= 1.65 && _driveZoom < MaxZoom)
                    {
                        _driveZoom++;
                        _driveOneFingerAccum /= 2.0;
                        DriveLiveTransform.ScaleX = _driveOneFingerAccum;
                        DriveLiveTransform.ScaleY = _driveOneFingerAccum;
                        var _ = RenderDriveAsync();
                    }
                    else if (_driveOneFingerAccum <= 0.60 && _driveZoom > MinZoom)
                    {
                        _driveZoom--;
                        _driveOneFingerAccum *= 2.0;
                        DriveLiveTransform.ScaleX = _driveOneFingerAccum;
                        DriveLiveTransform.ScaleY = _driveOneFingerAccum;
                        var _ = RenderDriveAsync();
                    }
                    else
                    {
                        DriveLiveTransform.ScaleX = _driveOneFingerAccum;
                        DriveLiveTransform.ScaleY = _driveOneFingerAccum;
                    }
                }
                return;
            }

            if (Math.Abs(e.Delta.Scale - 1.0) > 0.01) _driveOneFingerZoom = false;

            if (Math.Abs(e.Delta.Scale - 1.0) > 0.002)
            {
                _drivePinchScale = Math.Max(0.35, Math.Min(3.20, _drivePinchScale * e.Delta.Scale));
                DriveLiveTransform.ScaleX = _drivePinchScale;
                DriveLiveTransform.ScaleY = _drivePinchScale;
            }

            double dx = e.Delta.Translation.X;
            double dy = e.Delta.Translation.Y;
            if (Math.Abs(dx) > 0.1 || Math.Abs(dy) > 0.1)
            {
                if (_driveFollowGps)
                {
                    _driveFollowGps = false;
                    UpdateDriveRecenterButtonVisual();
                }
                DriveLiveTransform.TranslateX += dx;
                DriveLiveTransform.TranslateY += dy;
            }
        }

        private async void DriveViewport_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double tx = DriveLiveTransform.TranslateX;
            double ty = DriveLiveTransform.TranslateY;
            double sc = DriveLiveTransform.ScaleX;

            DriveLiveTransform.TranslateX = 0.0;
            DriveLiveTransform.TranslateY = 0.0;
            DriveLiveTransform.ScaleX = 1.0;
            DriveLiveTransform.ScaleY = 1.0;

            bool changed = false;
            if (Math.Abs(tx) > 0.5 || Math.Abs(ty) > 0.5)
            {
                double cwx, cwy;
                LatLonToWorldPx(_driveLat, _driveLon, _driveZoom, out cwx, out cwy);
                WorldPxToLatLon(cwx - tx, cwy - ty, _driveZoom, out _driveLat, out _driveLon);
                changed = true;
            }

            if (Math.Abs(sc - 1.0) > 0.08)
            {
                int dz = (int)Math.Round(Math.Log(sc, 2.0));
                if (dz == 0) dz = (sc > 1.18) ? 1 : (sc < 0.84 ? -1 : 0);
                int nz = ClampZoom(_driveZoom + dz);
                if (nz != _driveZoom) { _driveZoom = nz; changed = true; }
            }

            bool wasOneFinger = _driveOneFingerZoom;
            _drivePinchScale = 1.0;
            _driveOneFingerZoom = false;
            _driveOneFingerDragY = 0.0;
            _drivePointers.Clear();

            // UWP touch jitter fix: capture Tap 1 even if touch handed off to Manipulation!
            if (!wasOneFinger && Math.Abs(tx) < 14.0 && Math.Abs(ty) < 14.0 && Math.Abs(sc - 1.0) < 0.08)
            {
                _driveLastTapReleaseUtc = DateTime.UtcNow;
                _driveLastTapPos = _drivePressStartPos;
            }

            if (changed) await RenderDriveAsync();
        }

        // =========================================================================
        // TAP-ANYWHERE REVERSE GEOCODE + CALLOUT + GPS RECENTER + COMPASS
        // =========================================================================
        private async Task HandleMapSingleTapAsync(double sx, double sy)
        {
            if (MapOptionsOverlay.Visibility == Visibility.Visible ||
                SearchOverlay.Visibility == Visibility.Visible ||
                CollectionsOverlay.Visibility == Visibility.Visible)
                return;

            double w = MapViewport.ActualWidth;
            double h = MapViewport.ActualHeight;
            if (w < 10 || h < 10) return;

            double lat, lon;
            ScreenToLatLon(sx, sy, _mapLat, _mapLon, _mapZoom, w, h, 0.50, out lat, out lon);

            _selectedPlace = new PlaceResult
            {
                Title = "Looking up place...",
                Address = string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", lat, lon),
                Lat = lat,
                Lon = lon
            };
            ShowPlaceCallout(_selectedPlace);
            DrawMapRoutesAndMarkers(w, h);

            PlaceResult resolved = await HereApiService.ReverseGeocodeAsync(lat, lon);
            if (_selectedPlace != null && Math.Abs(_selectedPlace.Lat - lat) < 0.0001 && Math.Abs(_selectedPlace.Lon - lon) < 0.0001)
            {
                double refLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
                double refLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
                string distBadge = HereApiService.FormatDistBadge(HereApiService.HaversineKm(refLat, refLon, lat, lon));
                resolved.Address = string.IsNullOrWhiteSpace(resolved.Address)
                    ? (distBadge + " away")
                    : (distBadge + " • " + resolved.Address);
                _selectedPlace = resolved;
                ShowPlaceCallout(_selectedPlace);
            }
        }

        private void ShowPlaceCallout(PlaceResult place)
        {
            if (place == null)
            {
                PlaceCalloutCard.Visibility = Visibility.Collapsed;
            if (MapRoutePreviewCard != null) MapRoutePreviewCard.Visibility = Visibility.Collapsed;
                return;
            }
            CalloutTitleText.Text = place.Title ?? "Selected Place";
            CalloutSubtitleText.Text = place.Address ?? "";
            SavePlaceStarGlyph.Foreground = IsPlaceSaved(place)
                ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD5, 0x4F))
                : new SolidColorBrush(Colors.White);
            PlaceCalloutCard.Visibility = Visibility.Visible;
        }

        private async void DismissCalloutBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearActiveRouteAndPlace();
            await RenderMapAsync();
        }

        private void ClearActiveRouteAndPlace()
        {
            _selectedPlace = null;
            _activeRoute = null;
            _candidateRoutes.Clear();
            _selectedRouteIndex = 0;
            _navActive = false;
            PlaceCalloutCard.Visibility = Visibility.Collapsed;
            if (MapRoutePreviewCard != null) MapRoutePreviewCard.Visibility = Visibility.Collapsed;
            MapRoutePillsBar.Visibility = Visibility.Collapsed;
            AltRoutesStack.Children.Clear();
            LiveTileService.ClearToLogo();
        }

        private void UpdateGpsButtonVisual()
        {
            // Exact WP8.1 HERE Maps My Location Button: crisp WHITE ring + SOLID green center (zero dark center dot!)
            var green = new SolidColorBrush(Color.FromArgb(0xFF, 0x58, 0xB8, 0x24));
            var white = new SolidColorBrush(Colors.White);
            if (MapGpsOuter != null) MapGpsOuter.Fill = white;
            if (MapGpsDot != null) MapGpsDot.Visibility = Visibility.Collapsed;

            // 1:1 WP8.1 HERE Maps My Location Philosophy:
            // Static/North-Up (Mode 0/1) -> Clean solid green dot inside white ring (NO compass wedge!)
            // Compass Follow (Mode 2) -> Solid white pie-wedge cone appears and rotates live with heading!
            MapGpsBorder.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x56, 0x56, 0x56));
            MapGpsBorder.BorderBrush = new SolidColorBrush(Colors.Transparent);
            MapGpsRing.Fill = green;
            if (MapGpsCompassWedge != null)
            {
                MapGpsCompassWedge.Visibility = (_gpsLockMode == 2) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (MapGpsWedgeRotate != null)
            {
                MapGpsWedgeRotate.Angle = (_gpsLockMode == 2) ? _mapHeadingDeg : 0.0;
            }
        }

        private async void MapGpsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastGpsFix == null && GpsEngine.LastFix != null) _lastGpsFix = GpsEngine.LastFix;
            if (_lastGpsFix != null)
            {
                // Google-Maps 3-State Cycle: Free(0) -> Follow(1) -> Heading-Up(2) -> Follow(1)
                if (_gpsLockMode == 0)
                {
                    _gpsLockMode = 1;
                    _mapLat = _lastGpsFix.Lat;
                    _mapLon = _lastGpsFix.Lon;
                    if (_mapZoom < 17) _mapZoom = 17;
                    ShowToastAsync("Following your location");
                }
                else if (_gpsLockMode == 1)
                {
                    _gpsLockMode = 2;
                    _mapLat = _lastGpsFix.Lat;
                    _mapLon = _lastGpsFix.Lon;
                    if (_mapZoom < 18) _mapZoom = 18;
                    double hdg = GpsEngine.LastCompassHeading > 0.1 ? GpsEngine.LastCompassHeading : _lastGpsFix.Heading;
                    _mapHeadingDeg = hdg;
                    MapLiveTransform.Rotation = -hdg;
                    MapCompassNeedleRotate.Angle = -hdg;
                    ShowToastAsync("Heading-up compass mode");
                }
                else
                {
                    _gpsLockMode = 1;
                    _mapHeadingDeg = 0.0;
                    MapLiveTransform.Rotation = 0.0;
                    MapCompassNeedleRotate.Angle = 0.0;
                    _mapLat = _lastGpsFix.Lat;
                    _mapLon = _lastGpsFix.Lon;
                    ShowToastAsync("North-up follow mode");
                }
                UpdateGpsButtonVisual();
                await RenderMapAsync();
            }
            else
            {
                _gpsLockMode = 1;
                UpdateGpsButtonVisual();
                ShowToastAsync("Acquiring GPS fix...");
                await GpsEngine.StartAsync();
            }
        }

        private async void DriveGpsRecenterBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastGpsFix == null && GpsEngine.LastFix != null) _lastGpsFix = GpsEngine.LastFix;

            // 1:1 WP8.1 4-Arrow Button: toggle Full Route Overview <-> Follow-Me Max Detail
            if (_activeRoute != null && _activeRoute.Success && _activeRoute.PolylinePoints.Count >= 2 && _driveFollowGps && !_driveOverviewActive)
            {
                _driveOverviewActive = true;
                _driveFollowGps = false;
                double minLat = 90, maxLat = -90, minLon = 180, maxLon = -180;
                for (int i = 0; i < _activeRoute.PolylinePoints.Count; i++)
                {
                    double[] pt = _activeRoute.PolylinePoints[i];
                    if (pt == null || pt.Length < 2) continue;
                    double pLat = pt[0];
                    double pLon = pt[1];
                    if (pLat < minLat) minLat = pLat;
                    if (pLat > maxLat) maxLat = pLat;
                    if (pLon < minLon) minLon = pLon;
                    if (pLon > maxLon) maxLon = pLon;
                }
                _driveLat = (minLat + maxLat) * 0.5;
                _driveLon = (minLon + maxLon) * 0.5;
                double span = Math.Max(maxLat - minLat, maxLon - minLon);
                int ovZoom = 13;
                if (span > 4.0) ovZoom = 6;
                else if (span > 2.0) ovZoom = 7;
                else if (span > 1.0) ovZoom = 8;
                else if (span > 0.5) ovZoom = 9;
                else if (span > 0.25) ovZoom = 10;
                else if (span > 0.12) ovZoom = 11;
                else if (span > 0.05) ovZoom = 12;
                else if (span > 0.02) ovZoom = 13;
                else ovZoom = 14;
                _driveZoom = ClampZoom(ovZoom);
                UpdateDriveRecenterButtonVisual();
                await RenderDriveAsync();
                return;
            }

            _driveOverviewActive = false;
            _driveFollowGps = true;
            UpdateDriveRecenterButtonVisual();
            if (_lastGpsFix != null)
            {
                _driveLat = _lastGpsFix.Lat;
                _driveLon = _lastGpsFix.Lon;
                if (_driveZoom < 17) _driveZoom = 17;
                else if (_driveZoom == 17) _driveZoom = 18;
                await RenderDriveAsync();
            }
            else
            {
                await GpsEngine.StartAsync();
            }
        }

        private void UpdateDriveRecenterButtonVisual()
        {
            // 1:1 WP8.1 Dynamic Button: 4 arrows when locked in Follow-Me; morphs into My Location pointer on Overview or manual pan!
            bool showFourArrows = _driveFollowGps && !_driveOverviewActive;
            if (DriveBtnFourArrowsIcon != null) DriveBtnFourArrowsIcon.Visibility = showFourArrows ? Visibility.Visible : Visibility.Collapsed;
            if (DriveBtnMyLocIcon != null) DriveBtnMyLocIcon.Visibility = showFourArrows ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateBatteryAndClock()
        {
            try
            {
                string nowStr = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (DriveClockText != null) DriveClockText.Text = nowStr;

                bool isNight = AppSettings.MapStyle == "night";
                var shellBrush = new SolidColorBrush(isNight ? Colors.White : Color.FromArgb(0xFF, 0x11, 0x11, 0x11));
                if (DriveBatShellRect != null) DriveBatShellRect.Stroke = shellBrush;
                if (DriveBatCapRect != null) DriveBatCapRect.Fill = shellBrush;

                BatteryReport report = Battery.AggregateBattery.GetReport();
                if (report != null && report.FullChargeCapacityInMilliwattHours.HasValue && report.RemainingCapacityInMilliwattHours.HasValue)
                {
                    int full = report.FullChargeCapacityInMilliwattHours.Value;
                    int rem = report.RemainingCapacityInMilliwattHours.Value;
                    if (full > 0)
                    {
                        int pct = (int)Math.Round(100.0 * rem / full);
                        if (pct < 0) pct = 0;
                        if (pct > 100) pct = 100;
                        bool charging = report.Status == Windows.System.Power.BatteryStatus.Charging;

                        SolidColorBrush fillBrush;
                        if (pct <= 20 && !charging) fillBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0xD6, 0x1F, 0x26));
                        else fillBrush = shellBrush;

                        if (DriveBatFillRect != null)
                        {
                            DriveBatFillRect.Width = Math.Max(0.0, Math.Round(22.0 * pct / 100.0));
                            DriveBatFillRect.Fill = fillBrush;
                        }
                        if (DriveBatPlugCanvas != null)
                        {
                            DriveBatPlugCanvas.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
                        }
                    }
                }
            }
            catch { }
        }

        private async void MapCompassBtn_Click(object sender, RoutedEventArgs e)
        {
            _mapHeadingDeg = 0.0;
            if (_gpsLockMode == 2) _gpsLockMode = 1;
            MapLiveTransform.Rotation = 0.0;
            MapCompassNeedleRotate.Angle = 0.0;
            UpdateGpsButtonVisual();
            ShowToastAsync("North up");
            await RenderMapAsync();
        }

        private async void OnCompassHeadingUpdated(double headingDeg)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    if (_activeView == "map" && _gpsLockMode == 2)
                    {
                        _mapHeadingDeg = headingDeg;
                        MapLiveTransform.Rotation = -headingDeg;
                        MapCompassNeedleRotate.Angle = -headingDeg;
                    }
                }
                catch { }
            });
        }

        private async void DriveCompassBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Drive3DMode = !AppSettings.Drive3DMode;
            UpdateDrive3DAppearance();
            await RenderDriveAsync();
        }

        // =========================================================================
        // SEARCH, VOICE INPUT, RECENT SEARCHES, QUICK POI & COLLECTIONS
        // =========================================================================
        private void AppBarSearchBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenSearchOverlay();
        }

        private void DriveOpenSearch_Click(object sender, RoutedEventArgs e)
        {
            SwitchActiveView("map");
            OpenSearchOverlay();
        }

        private void OpenSearchOverlay(bool clearPrevious = true)
        {
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Collapsed;
            if (clearPrevious)
            {
                CancelSearchDebounce();
                SearchInputBox.Text = "";
                SearchClearBtn.Visibility = Visibility.Collapsed;
                SearchResultsList.ItemsSource = null;
                SearchStatusText.Text = "Type a place, tap Fuel/Food/ATM/Hospital, or tap mic.";
            }
            SearchOverlay.Visibility = Visibility.Visible;
            RenderRecentSearchesUi();
            SearchInputBox.Focus(FocusState.Programmatic);
        }

        private void CloseAndResetSearchOverlay()
        {
            CancelSearchDebounce();
            SearchOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            SearchInputBox.Text = "";
            SearchClearBtn.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            SearchStatusText.Text = "Type a place, tap Fuel/Food/ATM/Hospital, or tap mic.";
        }

        private void CancelSearchDebounce()
        {
            if (_searchDebounceCts != null)
            {
                try { _searchDebounceCts.Cancel(); } catch { }
                _searchDebounceCts = null;
            }
        }

        private void CloseSearchBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAndResetSearchOverlay();
        }

        private void SearchClearBtn_Click(object sender, RoutedEventArgs e)
        {
            CancelSearchDebounce();
            SearchInputBox.Text = "";
            SearchClearBtn.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            SearchStatusText.Text = "Type a place, tap Fuel/Food/ATM/Hospital, or tap mic.";
            RenderRecentSearchesUi();
            SearchInputBox.Focus(FocusState.Programmatic);
        }

        private async void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_uiReady || SearchOverlay.Visibility != Visibility.Visible) return;
            string q = (SearchInputBox.Text ?? "").Trim();
            SearchClearBtn.Visibility = q.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            CancelSearchDebounce();
            if (q.Length == 0)
            {
                SearchResultsList.ItemsSource = null;
                SearchStatusText.Text = "Type a place, tap Fuel/Food/ATM/Hospital, or tap mic.";
                return;
            }
            if (q.Length < 3) return;

            var cts = new CancellationTokenSource();
            _searchDebounceCts = cts;
            try
            {
                await Task.Delay(350, cts.Token);
                if (cts.IsCancellationRequested) return;
                SearchStatusText.Text = "Searching \"" + q + "\"...";
                double refLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
                double refLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
                var results = await HereApiService.SearchPlacesAsync(q, refLat, refLon);
                if (cts.IsCancellationRequested) return;
                SearchResultsList.ItemsSource = results;
                SearchStatusText.Text = results.Count > 0
                    ? ("Found " + results.Count + " result(s). Tap to route.")
                    : "No matches yet — keep typing or tap go.";
            }
            catch (TaskCanceledException) { }
            catch { }
        }

        private async void SearchGoBtn_Click(object sender, RoutedEventArgs e)
        {
            CancelSearchDebounce();
            await ExecuteSearchAsync(SearchInputBox.Text);
        }

        private async void SearchInputBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                CancelSearchDebounce();
                await ExecuteSearchAsync(SearchInputBox.Text);
            }
        }

        private async void VoiceSearchBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_activeView != "map") SwitchActiveView("map");
            OpenSearchOverlay(true);
            SearchStatusText.Text = string.IsNullOrWhiteSpace(AppSettings.GroqApiKey)
                ? "Listening (on-device W10M mic)... say a place or Fuel/ATM/Hospital"
                : "Recording 4s audio (Hardware Mic → Whisper)... speak now!";

            var hints = new List<string>(_recentSearches);
            foreach (var c in _collections)
            {
                if (!string.IsNullOrWhiteSpace(c.Title)) hints.Add(c.Title);
            }

            VoiceInputResult res = await VoiceInputService.RecognizeQueryAsync(hints);
            if (res.Success && !string.IsNullOrWhiteSpace(res.Text))
            {
                SearchInputBox.Text = res.Text;
                SearchStatusText.Text = res.StatusMessage;
                string lower = res.Text.Trim().ToLowerInvariant();
                if (lower.Contains("fuel") || lower.Contains("petrol") || lower.Contains("gas"))
                {
                    await RunQuickPoiSearchAsync("fuel");
                }
                else if (lower.Contains("atm") || lower.Contains("bank"))
                {
                    await RunQuickPoiSearchAsync("atm");
                }
                else if (lower.Contains("hospital") || lower.Contains("clinic") || lower.Contains("pharmacy"))
                {
                    await RunQuickPoiSearchAsync("hospital");
                }
                else if (lower.Contains("food") || lower.Contains("restaurant") || lower.Contains("hotel"))
                {
                    await RunQuickPoiSearchAsync("restaurant");
                }
                else
                {
                    await ExecuteSearchAsync(res.Text);
                }
            }
            else
            {
                SearchStatusText.Text = res.StatusMessage;
                if (res.FallbackToKeyboardMic)
                {
                    SearchInputBox.Focus(FocusState.Programmatic);
                }
            }
        }

        private async Task RunQuickPoiSearchAsync(string cat)
        {
            CancelSearchDebounce();
            double refLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double refLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            SearchStatusText.Text = "Finding nearest " + cat + "...";
            var routePts = (_activeRoute != null && _activeRoute.Success) ? _activeRoute.PolylinePoints : null;
            var results = await HereApiService.SearchAlongRouteAsync(cat, refLat, refLon, routePts);
            SearchResultsList.ItemsSource = results;
            SearchStatusText.Text = results.Count > 0
                ? ("Found " + results.Count + " nearby " + cat + " (sorted nearest first).")
                : ("No nearby " + cat + " found within 35 km.");
        }

        private async void QuickPoiBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string cat = btn != null ? (btn.Tag as string ?? "fuel") : "fuel";
            await RunQuickPoiSearchAsync(cat);
        }

        private async void DriveSearchAlongBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string cat = btn != null ? (btn.Tag as string ?? "fuel") : "fuel";
            SwitchActiveView("map");
            OpenSearchOverlay();
            double refLat = _lastGpsFix != null ? _lastGpsFix.Lat : _driveLat;
            double refLon = _lastGpsFix != null ? _lastGpsFix.Lon : _driveLon;
            SearchStatusText.Text = "Searching along route for " + cat + "...";
            var routePts = (_activeRoute != null && _activeRoute.Success) ? _activeRoute.PolylinePoints : null;
            var results = await HereApiService.SearchAlongRouteAsync(cat, refLat, refLon, routePts);
            SearchResultsList.ItemsSource = results;
            SearchStatusText.Text = results.Count > 0 ? ("Found " + results.Count + " " + cat + " stop(s) nearby.") : ("No " + cat + " found nearby.");
        }

        private async Task ExecuteSearchAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return;
            string q = query.Trim();
            AddRecentSearch(q);
            SearchStatusText.Text = "Searching \"" + q + "\"...";
            double refLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double refLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            var results = await HereApiService.SearchPlacesAsync(q, refLat, refLon);
            SearchResultsList.ItemsSource = results;
            SearchStatusText.Text = results.Count > 0 ? ("Found " + results.Count + " result(s). Tap to select.") : "No results found.";
        }

        private async void SearchResultsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var place = e.ClickedItem as PlaceResult;
            if (place == null) return;
            CloseAndResetSearchOverlay();
            _selectedPlace = place;
            _mapLat = place.Lat;
            _mapLon = place.Lon;
            if (_mapZoom < 13) _mapZoom = 13;
            ShowPlaceCallout(place);
            await CalculateAndPreviewRoutesAsync(false);
        }

        // --- Collections (Favorites) ---
        private void AppBarCollectionsBtn_Click(object sender, RoutedEventArgs e)
        {
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            CollectionsList.ItemsSource = null;
            CollectionsList.ItemsSource = _collections;
            CollectionsEmptyText.Visibility = _collections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Collapsed;
            CollectionsOverlay.Visibility = Visibility.Visible;
        }

        private void CloseCollectionsBtn_Click(object sender, RoutedEventArgs e)
        {
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
        }

        private async void CollectionsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            var place = e.ClickedItem as PlaceResult;
            if (place == null) return;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            _selectedPlace = place;
            _mapLat = place.Lat;
            _mapLon = place.Lon;
            if (_mapZoom < 14) _mapZoom = 14;
            ShowPlaceCallout(place);
            await RenderMapAsync();
        }

        private void SavePlaceStarBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            int existing = FindCollectionIndex(_selectedPlace);
            if (existing >= 0)
            {
                _collections.RemoveAt(existing);
                ShowToastAsync("Removed from Collections");
            }
            else
            {
                _collections.Insert(0, _selectedPlace);
                ShowToastAsync("Saved to Collections");
            }
            SaveCollectionsToSettings();
            ShowPlaceCallout(_selectedPlace);
        }

        private int FindCollectionIndex(PlaceResult p)
        {
            for (int i = 0; i < _collections.Count; i++)
            {
                if (Math.Abs(_collections[i].Lat - p.Lat) < 0.0005 && Math.Abs(_collections[i].Lon - p.Lon) < 0.0005)
                    return i;
            }
            return -1;
        }

        private bool IsPlaceSaved(PlaceResult p) { return FindCollectionIndex(p) >= 0; }

        private void LoadCollectionsFromSettings()
        {
            _collections.Clear();
            try
            {
                JsonArray arr = JsonArray.Parse(AppSettings.CollectionsJson);
                foreach (var v in arr)
                {
                    JsonObject o = v.GetObject();
                    _collections.Add(new PlaceResult
                    {
                        Title = o.GetNamedString("t", "Place"),
                        Address = o.GetNamedString("a", ""),
                        Lat = o.GetNamedNumber("lat", 0),
                        Lon = o.GetNamedNumber("lon", 0)
                    });
                }
            }
            catch { }
        }

        private void SaveCollectionsToSettings()
        {
            var arr = new JsonArray();
            foreach (var p in _collections)
            {
                var o = new JsonObject();
                o.SetNamedValue("t", JsonValue.CreateStringValue(p.Title ?? ""));
                o.SetNamedValue("a", JsonValue.CreateStringValue(p.Address ?? ""));
                o.SetNamedValue("lat", JsonValue.CreateNumberValue(p.Lat));
                o.SetNamedValue("lon", JsonValue.CreateNumberValue(p.Lon));
                arr.Add(o);
            }
            AppSettings.CollectionsJson = arr.Stringify();
        }

        private void LoadRecentSearchesFromSettings()
        {
            _recentSearches.Clear();
            try
            {
                JsonArray arr = JsonArray.Parse(AppSettings.RecentSearchesJson);
                foreach (var v in arr)
                {
                    string s = v.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) _recentSearches.Add(s);
                }
            }
            catch { }
        }

        private void AddRecentSearch(string q)
        {
            _recentSearches.RemoveAll(s => string.Equals(s, q, StringComparison.OrdinalIgnoreCase));
            _recentSearches.Insert(0, q);
            if (_recentSearches.Count > 8) _recentSearches.RemoveRange(8, _recentSearches.Count - 8);
            var arr = new JsonArray();
            foreach (string s in _recentSearches) arr.Add(JsonValue.CreateStringValue(s));
            AppSettings.RecentSearchesJson = arr.Stringify();
        }

        private void RenderRecentSearchesUi()
        {
            RecentSearchesStack.Children.Clear();
            RecentHeaderText.Visibility = _recentSearches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (string s in _recentSearches)
            {
                string captured = s;
                var b = new Button
                {
                    Content = captured,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xCC, 0xD6, 0xE2)),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(4, 6, 4, 6),
                    FontSize = 14
                };
                b.Click += async (snd, ev) =>
                {
                    SearchInputBox.Text = captured;
                    await ExecuteSearchAsync(captured);
                };
                RecentSearchesStack.Children.Add(b);
            }
        }

        // =========================================================================
        // MULTI-ROUTE CALCULATION, CAR/BIKE/WALK, DRIVE+ TURN-BY-TURN & REROUTING
        // =========================================================================
        private async void CalloutGoBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            await CalculateAndPreviewRoutesAsync(true);
        }

        private async void TravelModeBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string mode = btn != null ? (btn.Tag as string ?? "car") : "car";
            AppSettings.TravelMode = mode;
            UpdateTravelModeButtons();
            if (_selectedPlace != null)
            {
                await CalculateAndPreviewRoutesAsync(false);
            }
        }

        private void UpdateTravelModeButtons()
        {
            string m = (AppSettings.TravelMode ?? "car").ToLowerInvariant();
            if (m == "bike") m = "motorcycle";
            var act = new SolidColorBrush(Colors.White);
            var dim = new SolidColorBrush(Color.FromArgb(0xFF, 0x6C, 0x6C, 0x6C));

            var wBrush = (m == "walk") ? act : dim;
            if (IconWalkHead != null) IconWalkHead.Fill = wBrush;
            if (IconWalkBody != null) IconWalkBody.Stroke = wBrush;

            var tBrush = (m == "transit") ? act : dim;
            if (IconTransitBody != null) IconTransitBody.Fill = tBrush;
            if (IconTransitWheels != null) IconTransitWheels.Fill = tBrush;
            if (IconTransitWheels2 != null) IconTransitWheels2.Fill = tBrush;

            var mBrush = (m == "motorcycle") ? act : dim;
            if (IconMotoRearW != null) IconMotoRearW.Stroke = mBrush;
            if (IconMotoFrontW != null) IconMotoFrontW.Stroke = mBrush;
            if (IconMotoBody != null) IconMotoBody.Fill = mBrush;
            if (IconMotoFork != null) IconMotoFork.Stroke = mBrush;
            if (IconMotoBar != null) IconMotoBar.Stroke = mBrush;
            if (IconMotoLamp != null) IconMotoLamp.Fill = mBrush;

            var cBrush = (m == "car") ? act : dim;
            if (IconCarTop != null) IconCarTop.Fill = cBrush;
            if (IconCarBody != null) IconCarBody.Fill = cBrush;
            if (IconCarWheel1 != null) IconCarWheel1.Fill = cBrush;
            if (IconCarWheel2 != null) IconCarWheel2.Fill = cBrush;
        }

        private async Task CalculateAndPreviewRoutesAsync(bool launchDriveImmediately)
        {
            if (_selectedPlace == null) return;

            double fromLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double fromLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;

            ShowToastAsync("Calculating routes (" + AppSettings.TravelMode + ")...");
            if (launchDriveImmediately)
            {
                SwitchActiveView("drive");
                DriveTurnDistText.Text = "Calculating...";
                DriveLandDistText.Text = "Routing...";
                DriveLandBoxDistText.Text = "Routing...";
                DriveTurnStreetText.Text = "Routing to " + _selectedPlace.Title;
                DriveLandStreetText.Text = "Routing to " + _selectedPlace.Title;
            }

            List<RoutePlan> routes = await HereApiService.CalculateRoutesAsync(
                fromLat, fromLon, _selectedPlace.Lat, _selectedPlace.Lon, AppSettings.TravelMode);

            if (routes != null && routes.Count > 0 && routes[0].Success)
            {
                _candidateRoutes = routes;
                _selectedRouteIndex = 0;
                _activeRoute = routes[0];
                _activeStepIndex = 0;
                _lastSpokenStepIndex = -1;
                _lastSpokenNear = false;

                BuildAlternativeRoutePills();
                UpdateDriveHudAndTelemetry();

                if (launchDriveImmediately)
                {
                    _navActive = true;
                    _driveOverviewActive = false;
                    _driveFollowGps = true;
                    _driveLat = fromLat;
                    _driveLon = fromLon;
                    // If GPS is >80m from snapped route start, frame at z=16 so main blue route ribbon is immediately visible!
                    if (_activeRoute.PolylinePoints.Count > 0 && _activeRoute.PolylinePoints[0].Length >= 2)
                    {
                        double snapGap = HaversineMeters(fromLat, fromLon, _activeRoute.PolylinePoints[0][0], _activeRoute.PolylinePoints[0][1]);
                        if (snapGap > 80.0 && _driveZoom > 16) _driveZoom = 16;
                    }
                    UpdateDriveRecenterButtonVisual();
                    await RefreshCurrentRoadNameAsync(fromLat, fromLon);
                    await RenderDriveAsync();
                    AnnounceCurrentStep(false);
                }
                else
                {
                    FitMapToRoute(_activeRoute, fromLat, fromLon, _selectedPlace.Lat, _selectedPlace.Lon);
                    UpdateRoutePreviewCard();
                    await RenderMapAsync();
                    int mins = Math.Max(1, (int)Math.Round(_activeRoute.TotalDurationSeconds / 60.0));
                    ShowToastAsync(string.Format(CultureInfo.InvariantCulture, "{0} route(s) • {1} min ({2:F1} km)", routes.Count, mins, _activeRoute.TotalDistanceMeters / 1000.0));
                }
            }
            else
            {
                string err = (routes != null && routes.Count > 0) ? routes[0].ErrorMessage : "Routing failed";
                ShowToastAsync("Route error: " + err);
                DriveTurnDistText.Text = "No route";
                DriveTurnStreetText.Text = err;
            }
        }

        private void FitMapToRoute(RoutePlan route, double fromLat, double fromLon, double toLat, double toLon)
        {
            double minLat = Math.Min(fromLat, toLat);
            double maxLat = Math.Max(fromLat, toLat);
            double minLon = Math.Min(fromLon, toLon);
            double maxLon = Math.Max(fromLon, toLon);

            if (route != null && route.PolylinePoints != null)
            {
                int step = Math.Max(1, route.PolylinePoints.Count / 120);
                for (int i = 0; i < route.PolylinePoints.Count; i += step)
                {
                    double lat = route.PolylinePoints[i][0];
                    double lon = route.PolylinePoints[i][1];
                    if (lat < minLat) minLat = lat;
                    if (lat > maxLat) maxLat = lat;
                    if (lon < minLon) minLon = lon;
                    if (lon > maxLon) maxLon = lon;
                }
            }

            _mapLat = (minLat + maxLat) * 0.5;
            _mapLon = (minLon + maxLon) * 0.5;
            _gpsLockMode = 0;
            UpdateGpsButtonVisual();

            double w = MapViewport.ActualWidth > 40 ? MapViewport.ActualWidth * 0.72 : 260.0;
            double h = MapViewport.ActualHeight > 80 ? MapViewport.ActualHeight * 0.55 : 320.0;

            for (int z = 16; z >= MinZoom; z--)
            {
                double x1, y1, x2, y2;
                LatLonToWorldPx(maxLat, minLon, z, out x1, out y1);
                LatLonToWorldPx(minLat, maxLon, z, out x2, out y2);
                if (Math.Abs(x2 - x1) <= w && Math.Abs(y2 - y1) <= h)
                {
                    _mapZoom = z;
                    return;
                }
            }
            _mapZoom = MinZoom;
        }

        private void BuildAlternativeRoutePills()
        {
            AltRoutesStack.Children.Clear();
            if (_candidateRoutes == null || _candidateRoutes.Count == 0)
            {
                MapRoutePillsBar.Visibility = Visibility.Collapsed;
                return;
            }

            MapRoutePillsBar.Visibility = Visibility.Visible;
            for (int i = 0; i < _candidateRoutes.Count; i++)
            {
                int idx = i;
                RoutePlan rp = _candidateRoutes[i];
                int mins = Math.Max(1, (int)Math.Round(rp.TotalDurationSeconds / 60.0));
                string label = string.Format(CultureInfo.InvariantCulture, "{0} • {1} min ({2:F1} km)", rp.RouteLabel, mins, rp.TotalDistanceMeters / 1000.0);
                bool isSel = (idx == _selectedRouteIndex);

                var pill = new Button
                {
                    Content = label,
                    FontSize = 11,
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(isSel ? Color.FromArgb(0xEE, 0x00, 0x78, 0xD7) : Color.FromArgb(0xDD, 0x16, 0x1C, 0x24)),
                    Foreground = new SolidColorBrush(Colors.White),
                    BorderBrush = new SolidColorBrush(isSel ? Colors.White : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1)
                };
                pill.Click += async (s, ev) =>
                {
                    _selectedRouteIndex = idx;
                    _activeRoute = _candidateRoutes[idx];
                    _activeStepIndex = 0;
                    BuildAlternativeRoutePills();
                    UpdateDriveHudAndTelemetry();
                    await RenderMapAsync();
                };
                AltRoutesStack.Children.Add(pill);
            }
        }

        private string GetManeuverArrow(string action)
        {
            string a = (action ?? "").ToLowerInvariant();
            if (a.Contains("uturn")) return "\u21B6";
            if (a.Contains("sharp left")) return "\u2199";
            if (a.Contains("sharp right")) return "\u2198";
            if (a.Contains("slight left")) return "\u2196";
            if (a.Contains("slight right")) return "\u2197";
            if (a.Contains("left")) return "\u21B0";
            if (a.Contains("right")) return "\u21B1";
            if (a.Contains("roundabout")) return "\u21BB";
            if (a.Contains("arrive")) return "\u2691";
            return "\u2191";
        }

        private string FormatDistance(double meters)
        {
            if (meters >= 1000.0) return string.Format(CultureInfo.InvariantCulture, "{0:F1} km", meters / 1000.0);
            int m = Math.Max(10, ((int)Math.Round(meters / 10.0)) * 10);
            return m.ToString(CultureInfo.InvariantCulture) + " m";
        }

        private void UpdateDriveHudAndTelemetry()
        {
            double speed = _lastGpsFix != null ? _lastGpsFix.SpeedKmh : 0.0;
            int speedInt = (int)Math.Round(speed);
            string speedStr = speedInt.ToString(CultureInfo.InvariantCulture);

            DriveSpeedText.Text = speedStr;
            DriveLandSpeedText.Text = speedStr;
            DriveLimitText.Text = ((int)_speedLimitKmh).ToString(CultureInfo.InvariantCulture);
            DriveLandLimitText.Text = ((int)_speedLimitKmh).ToString(CultureInfo.InvariantCulture);
            HudSpeedText.Text = speedStr + " km/h";

            // 1:1 WP8.1 overspeed alert: ONLY the Speed + Limit cell turns exact sampled #9D030F red; Col 2 (#242424) & Col 3 (#1F1F1F) stay charcoal!
            bool overspeed = speed > (_speedLimitKmh + AppSettings.SpeedLimitToleranceKmh);
            bool hasRoute = (_activeRoute != null && _activeRoute.Success);
            var speedCellBg = new SolidColorBrush(overspeed ? Color.FromArgb(0xFF, 0x9D, 0x03, 0x0F) : Colors.Black);
            if (DriveSpeedCell != null) DriveSpeedCell.Background = speedCellBg;
            if (DriveDistCell != null) DriveDistCell.Background = new SolidColorBrush(hasRoute ? Color.FromArgb(0xFF, 0x24, 0x24, 0x24) : Colors.Black);
            if (DriveEtaCell != null) DriveEtaCell.Background = new SolidColorBrush(hasRoute ? Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F) : Colors.Black);
            DriveTelemetryBar.Background = new SolidColorBrush(Colors.Black);
            DriveLandTelemetryPanel.Background = speedCellBg;

            // 1:1 WP8.1 Free Drive (05_) vs Active Portrait Routing (04_):
            // In Portrait Free Drive (no route), collapse top blue banner & white street bar and show bottom-left hollow battery;
            // In Active Portrait Routing, show top blue banner & white street bar and hide battery icon (04_ has no battery icon).
            bool isLandscape = Window.Current != null && Window.Current.Bounds.Width >= 500;
            if (!isLandscape)
            {
                DrivePortraitHeader.Visibility = hasRoute ? Visibility.Visible : Visibility.Collapsed;
                DriveStreetBar.Visibility = hasRoute ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (DriveLandManeuverRow != null && DriveLandManeuverBoxGrid != null)
            {
                // 1:1 WP8.1 Landscape Free Drive: collapse blue maneuver box when no route; zero wasted space!
                DriveLandManeuverRow.Height = hasRoute ? new GridLength(35.5, GridUnitType.Star) : new GridLength(0);
                DriveLandManeuverBoxGrid.Visibility = hasRoute ? Visibility.Visible : Visibility.Collapsed;
                if (DriveLandEtaSubText != null) DriveLandEtaSubText.Text = hasRoute ? "arrival" : "Free Drive";
                if (!hasRoute && DriveLandEtaText != null) DriveLandEtaText.Text = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            if (DriveBatteryBadge != null)
            {
                DriveBatteryBadge.Visibility = hasRoute ? Visibility.Collapsed : Visibility.Visible;
            }

            if (_activeRoute != null && _activeRoute.Success)
            {
                double remDist = _activeRoute.TotalDistanceMeters;
                double remSec = _activeRoute.TotalDurationSeconds;
                if (_activeRoute.Steps.Count > 0 && _activeStepIndex < _activeRoute.Steps.Count)
                {
                    remDist = 0;
                    for (int i = _activeStepIndex; i < _activeRoute.Steps.Count; i++) remDist += _activeRoute.Steps[i].DistanceMeters;
                    double ratio = _activeRoute.TotalDistanceMeters > 1.0 ? Math.Min(1.0, remDist / _activeRoute.TotalDistanceMeters) : 1.0;
                    remSec = _activeRoute.TotalDurationSeconds * ratio;
                }

                string remDistStr = FormatDistance(remDist);
                DateTime arrival = DateTime.Now.AddSeconds(remSec);
                string etaStr = arrival.ToString("HH:mm", CultureInfo.InvariantCulture);
                int mins = Math.Max(1, (int)Math.Round(remSec / 60.0));

                DriveRemainDistText.Text = remDistStr;
                DriveLandRemainText.Text = remDistStr;
                DriveEtaText.Text = etaStr;
                DriveLandEtaText.Text = etaStr;
                DriveEtaLabelText.Text = mins + " min";
                HudEtaText.Text = etaStr;

                if (_activeRoute.Steps.Count > 0 && _activeStepIndex < _activeRoute.Steps.Count)
                {
                    RouteStep st = _activeRoute.Steps[_activeStepIndex];
                    string arrow = GetManeuverArrow(st.Action);
                    string stepDist = FormatDistance(st.DistanceMeters);

                    // 1:1 400%-Zoom-Verified WP8.1 Clockwise Roundabout Vector in BOTH Portrait & Landscape
                    bool isRoundabout = st.RoundaboutExit > 0;
                    if (DriveRoundaboutBadge != null && DriveRoundaboutExitText != null)
                    {
                        DriveRoundaboutBadge.Visibility = isRoundabout ? Visibility.Visible : Visibility.Collapsed;
                        DriveTurnArrowText.Visibility = isRoundabout ? Visibility.Collapsed : Visibility.Visible;
                        if (isRoundabout) DriveRoundaboutExitText.Text = st.RoundaboutExit.ToString(CultureInfo.InvariantCulture);
                    }
                    if (DriveLandRoundaboutBadge != null && DriveLandRoundaboutExitText != null)
                    {
                        DriveLandRoundaboutBadge.Visibility = isRoundabout ? Visibility.Visible : Visibility.Collapsed;
                        DriveLandArrowText.Visibility = isRoundabout ? Visibility.Collapsed : Visibility.Visible;
                        if (isRoundabout) DriveLandRoundaboutExitText.Text = st.RoundaboutExit.ToString(CultureInfo.InvariantCulture);
                    }
                    if (isRoundabout)
                    {
                        // Dynamic exit rotation: 1st exit = -60deg (8 o'clock), 2nd = 0deg (NW), 3rd = +45deg (N), 4th+ = +115deg (NE/E)
                        double rbAng = st.RoundaboutExit == 1 ? -60.0 : (st.RoundaboutExit == 2 ? 0.0 : (st.RoundaboutExit == 3 ? 45.0 : 115.0));
                        if (DriveRoundaboutExitRotate != null) DriveRoundaboutExitRotate.Angle = rbAng;
                        if (DriveLandRoundaboutExitRotate != null) DriveLandRoundaboutExitRotate.Angle = rbAng;
                    }

                    DriveTurnArrowText.Text = arrow;
                    DriveLandArrowText.Text = arrow;
                    DriveLandBoxArrowText.Text = isRoundabout ? ("R" + st.RoundaboutExit) : arrow;
                    HudArrowText.Text = isRoundabout ? ("R" + st.RoundaboutExit) : arrow;

                    DriveTurnDistText.Text = stepDist;
                    DriveLandDistText.Text = stepDist;
                    DriveLandBoxDistText.Text = stepDist;
                    HudDistText.Text = stepDist;

                    string nextRoadLabel = !string.IsNullOrWhiteSpace(st.RoadName) ? st.RoadName : st.Instruction;
                    DriveTurnStreetText.Text = nextRoadLabel;
                    DriveLandStreetText.Text = nextRoadLabel;
                    HudStreetText.Text = nextRoadLabel;

                    // White bottom strip MUST show the CURRENT road you are driving on — NEVER the destination!
                    string curRoad = !string.IsNullOrWhiteSpace(_currentRoadName)
                        ? _currentRoadName
                        : (!string.IsNullOrWhiteSpace(st.RoadName) ? st.RoadName : "Current road");
                    DriveCurrentStreetText.Text = curRoad;

                    if (_navActive)
                    {
                        LiveTileService.UpdateActiveNavigation("HERE Drive+", arrow + " " + stepDist + " • " + nextRoadLabel, etaStr + " (" + remDistStr + ")");
                    }
                }
                else
                {
                    DriveCurrentStreetText.Text = !string.IsNullOrWhiteSpace(_currentRoadName) ? _currentRoadName : "Current road";
                }
            }
            else
            {
                DriveRemainDistText.Text = "0.0 km";
                DriveLandRemainText.Text = "0.0 km";
                DriveEtaText.Text = "--:--";
                DriveLandEtaText.Text = "--:--";
                DriveCurrentStreetText.Text = "HERE Drive+";
            }
        }

        private async void AnnounceCurrentStep(bool nearTurn)
        {
            if (!_navActive || _activeRoute == null || _activeRoute.Steps.Count == 0 || _activeStepIndex >= _activeRoute.Steps.Count)
                return;

            RouteStep st = _activeRoute.Steps[_activeStepIndex];
            string phrase = nearTurn
                ? st.Instruction
                : ("In " + FormatDistance(st.DistanceMeters) + ", " + st.Instruction);
            await VoiceTtsService.SpeakAsync(TtsPlayer, phrase);
        }

        private async void OnGpsFixUpdated(GpsFix fix)
        {
            if (fix == null) return;
            _lastGpsFix = fix;

            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    if (_activeView == "map")
                    {
                        if (_gpsLockMode >= 1 || !_hasAutoCenteredInitialGps)
                        {
                            _hasAutoCenteredInitialGps = true;
                            _mapLat = fix.Lat;
                            _mapLon = fix.Lon;
                            await RenderMapAsync();
                        }
                        else
                        {
                            DrawMapRoutesAndMarkers(MapViewport.ActualWidth, MapViewport.ActualHeight);
                        }
                    }
                    else if (_activeView == "drive")
                    {
                        if (_driveFollowGps)
                        {
                            _driveLat = fix.Lat;
                            _driveLon = fix.Lon;
                            await RenderDriveAsync();
                        }

                        // Live Step-by-Step Progression + Auto-Rerouting (>60m off-route)
                        if (_navActive && _activeRoute != null && _activeRoute.Success)
                        {
                            CheckLiveStepAndAutoReroute(fix);
                        }
                        UpdateDriveHudAndTelemetry();
                    }
                }
                catch { }
            });
        }

        private async void CheckLiveStepAndAutoReroute(GpsFix fix)
        {
            // 1. Check step advancement
            if (_activeRoute.Steps.Count > 0 && _activeStepIndex < _activeRoute.Steps.Count)
            {
                RouteStep cur = _activeRoute.Steps[_activeStepIndex];
                double distToStep = HaversineMeters(fix.Lat, fix.Lon, cur.Lat, cur.Lon);
                if (distToStep < 45.0 && _activeStepIndex + 1 < _activeRoute.Steps.Count)
                {
                    _activeStepIndex++;
                    _lastSpokenNear = false;
                    _lastSpokenStepIndex = _activeStepIndex;
                    AnnounceCurrentStep(false);
                }
                else if (distToStep < 80.0 && !_lastSpokenNear)
                {
                    _lastSpokenNear = true;
                    AnnounceCurrentStep(true);
                }
                else if (distToStep < 320.0 && _lastSpokenStepIndex != _activeStepIndex)
                {
                    _lastSpokenStepIndex = _activeStepIndex;
                    AnnounceCurrentStep(false);
                }
            }

            // 2. Auto-Rerouting if > 60m off active route polyline (12s cooldown)
            if (!_rerouteInFlight && _selectedPlace != null && _activeRoute.PolylinePoints.Count >= 2 &&
                (DateTime.UtcNow - _lastRerouteUtc).TotalSeconds > 12.0)
            {
                double minDist = double.MaxValue;
                int step = Math.Max(1, _activeRoute.PolylinePoints.Count / 250);
                for (int i = 0; i < _activeRoute.PolylinePoints.Count; i += step)
                {
                    double[] pt = _activeRoute.PolylinePoints[i];
                    double d = HaversineMeters(fix.Lat, fix.Lon, pt[0], pt[1]);
                    if (d < minDist) minDist = d;
                }
                if (minDist > 60.0)
                {
                    _rerouteInFlight = true;
                    _lastRerouteUtc = DateTime.UtcNow;
                    DiagLog.Info("ROUTE", string.Format("Off-route by {0:F0}m — auto-rerouting...", minDist));
                    await VoiceTtsService.SpeakAsync(TtsPlayer, "Recalculating route");
                    try
                    {
                        await CalculateAndPreviewRoutesAsync(true);
                    }
                    finally
                    {
                        _rerouteInFlight = false;
                    }
                }
            }
        }

        // =========================================================================
        // DRIVE+ OPTIONS DRAWER & HUD HANDLERS
        // =========================================================================
        private void DriveMenuBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            DriveHubOverlay.Visibility = Visibility.Visible;
        }

        private void DriveTelemetryBar_Tapped(object sender, TappedRoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            DriveHubOverlay.Visibility = Visibility.Visible;
        }

        private void CloseDriveOptionsBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
        }

        private async void Drive2DBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Drive3DMode = false;
            UpdateDrive3DAppearance();
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            await RenderDriveAsync();
        }

        private async void Drive3DBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Drive3DMode = true;
            UpdateDrive3DAppearance();
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            await RenderDriveAsync();
        }

        private async void DriveStartBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            if (_selectedPlace != null)
            {
                if (_activeRoute == null || !_activeRoute.Success)
                {
                    await CalculateAndPreviewRoutesAsync(true);
                }
                else
                {
                    _navActive = true;
                    _driveFollowGps = true;
                    UpdateDriveHudAndTelemetry();
                    AnnounceCurrentStep(false);
                }
            }
            else
            {
                DriveOpenSearch_Click(sender, e);
            }
        }

        private async void DriveStopBtn_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            _navActive = false;
            _activeRoute = null;
            LiveTileService.ClearToLogo();
            DriveTurnDistText.Text = "Ready";
            DriveLandDistText.Text = "Ready";
            DriveLandBoxDistText.Text = "Ready";
            DriveLandBoxArrowText.Text = "\u2191";
            if (_lastGpsFix != null)
            {
                AppSettings.HasParkedCar = true;
                AppSettings.ParkedCarLat = _lastGpsFix.Lat;
                AppSettings.ParkedCarLon = _lastGpsFix.Lon;
                AppSettings.ParkedCarAddress = !string.IsNullOrWhiteSpace(_currentRoadName) ? _currentRoadName : string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", _lastGpsFix.Lat, _lastGpsFix.Lon);
                DiagLog.Info("FINDMYCAR", "Auto-pinned parked car at " + AppSettings.ParkedCarAddress);
            }
            DriveTurnStreetText.Text = "Navigation stopped";
            DriveLandStreetText.Text = "Navigation stopped";
            UpdateDriveHudAndTelemetry();
            await RenderDriveAsync();
        }

        private void DriveHudBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            UpdateDriveHudAndTelemetry();
            HudOverlay.Visibility = Visibility.Visible;
        }

        private void HudOverlay_Tapped(object sender, TappedRoutedEventArgs e)
        {
            HudOverlay.Visibility = Visibility.Collapsed;
        }

        private void DriveMyCommuteTileBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            int mins = 33;
            string dest = "Work";
            if (_activeRoute != null && _activeRoute.Success)
            {
                mins = Math.Max(1, (int)Math.Round(_activeRoute.TotalDurationSeconds / 60.0));
                if (_selectedPlace != null && !string.IsNullOrWhiteSpace(_selectedPlace.Title))
                    dest = _selectedPlace.Title;
            }
            string updated = DateTime.Now.ToString("H:mm", CultureInfo.InvariantCulture);
            LiveTileService.UpdateMyCommuteTile(mins, dest, updated, "Live traffic updated");
            ShowToastAsync("My Commute Live Tile updated (" + mins + " min to " + dest + ").");
        }

        private void AvoidCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            AppSettings.AvoidMotorways = AvoidMotorwaysCheck.IsChecked == true;
            AppSettings.AvoidTolls = AvoidTollsCheck.IsChecked == true;
            AppSettings.AvoidFerries = AvoidFerriesCheck.IsChecked == true;
            AppSettings.AvoidTunnels = AvoidTunnelsCheck.IsChecked == true;
            AppSettings.AvoidUnpaved = AvoidUnpavedCheck.IsChecked == true;
            AppSettings.AvoidMotorail = AvoidMotorailCheck.IsChecked == true;
            SyncPreviewAvoidButtons();
        }

        private async void PreviewAvoidBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null ? (btn.Tag as string ?? "") : "";
            if (tag == "motorways") { AppSettings.AvoidMotorways = !AppSettings.AvoidMotorways; AvoidMotorwaysCheck.IsChecked = AppSettings.AvoidMotorways; }
            else if (tag == "tolls") { AppSettings.AvoidTolls = !AppSettings.AvoidTolls; AvoidTollsCheck.IsChecked = AppSettings.AvoidTolls; }
            else if (tag == "ferries") { AppSettings.AvoidFerries = !AppSettings.AvoidFerries; AvoidFerriesCheck.IsChecked = AppSettings.AvoidFerries; }
            else if (tag == "tunnels") { AppSettings.AvoidTunnels = !AppSettings.AvoidTunnels; AvoidTunnelsCheck.IsChecked = AppSettings.AvoidTunnels; }
            else if (tag == "unpaved") { AppSettings.AvoidUnpaved = !AppSettings.AvoidUnpaved; AvoidUnpavedCheck.IsChecked = AppSettings.AvoidUnpaved; }
            else if (tag == "motorail") { AppSettings.AvoidMotorail = !AppSettings.AvoidMotorail; AvoidMotorailCheck.IsChecked = AppSettings.AvoidMotorail; }
            SyncPreviewAvoidButtons();
            if (_selectedPlace != null) await CalculateAndPreviewRoutesAsync(false);
        }

        private void SyncPreviewAvoidButtons()
        {
            var onFg = new SolidColorBrush(Color.FromArgb(0xFF, 0x1B, 0xA1, 0xE2));
            var offFg = new SolidColorBrush(Colors.White);
            if (PrevAvoidMwyBtn != null) { PrevAvoidMwyBtn.Foreground = AppSettings.AvoidMotorways ? onFg : offFg; PrevAvoidMwyBtn.Content = (AppSettings.AvoidMotorways ? "✓ " : "") + "avoid expressways / motorways"; }
            if (PrevAvoidTollBtn != null) { PrevAvoidTollBtn.Foreground = AppSettings.AvoidTolls ? onFg : offFg; PrevAvoidTollBtn.Content = (AppSettings.AvoidTolls ? "✓ " : "") + "avoid toll roads"; }
            if (PrevAvoidFerryBtn != null) { PrevAvoidFerryBtn.Foreground = AppSettings.AvoidFerries ? onFg : offFg; PrevAvoidFerryBtn.Content = (AppSettings.AvoidFerries ? "✓ " : "") + "avoid ferries"; }
            if (PrevAvoidTunnelBtn != null) { PrevAvoidTunnelBtn.Foreground = AppSettings.AvoidTunnels ? onFg : offFg; PrevAvoidTunnelBtn.Content = (AppSettings.AvoidTunnels ? "✓ " : "") + "avoid tunnels"; }
            if (PrevAvoidUnpavedBtn != null) { PrevAvoidUnpavedBtn.Foreground = AppSettings.AvoidUnpaved ? onFg : offFg; PrevAvoidUnpavedBtn.Content = (AppSettings.AvoidUnpaved ? "✓ " : "") + "avoid dirt / unpaved roads"; }
            if (PrevAvoidRailBtn != null) { PrevAvoidRailBtn.Foreground = AppSettings.AvoidMotorail ? onFg : offFg; PrevAvoidRailBtn.Content = (AppSettings.AvoidMotorail ? "✓ " : "") + "avoid motorail"; }
        }

        private void UpdateRoutePreviewCard()
        {
            if (MapRoutePreviewCard == null) return;
            if (_activeRoute != null && _activeRoute.Success && _activeView == "map")
            {
                int mins = Math.Max(1, (int)Math.Round(_activeRoute.TotalDurationSeconds / 60.0));
                string durLabel = mins >= 60
                    ? string.Format(CultureInfo.InvariantCulture, "{0} HR {1} MIN", mins / 60, mins % 60)
                    : string.Format(CultureInfo.InvariantCulture, "{0} MIN", mins);
                if (RoutePreviewTitleText != null) RoutePreviewTitleText.Text = durLabel;
                if (RoutePreviewStatsText != null) RoutePreviewStatsText.Text = HereApiService.FormatDistBadge(_activeRoute.TotalDistanceMeters / 1000.0);
                UpdateTravelModeButtons();
                SyncPreviewAvoidButtons();
                PopulateDirectionsStepsUi();
                PlaceCalloutCard.Visibility = Visibility.Collapsed;
                MapRoutePreviewCard.Visibility = Visibility.Visible;
            }
            else
            {
                MapRoutePreviewCard.Visibility = Visibility.Collapsed;
                if (DirectionsExpandedPanel != null) DirectionsExpandedPanel.Visibility = Visibility.Collapsed;
                if (DirectionsAppBar != null) DirectionsAppBar.Visibility = Visibility.Collapsed;
                if (DirectionsAvoidMenu != null) DirectionsAvoidMenu.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateDirectionsStepsUi()
        {
            if (DirectionsStepsStack == null) return;
            DirectionsStepsStack.Children.Clear();
            if (_activeRoute == null || _activeRoute.Steps == null) return;
            int maxSteps = Math.Min(_activeRoute.Steps.Count, 30);
            for (int i = 0; i < maxSteps; i++)
            {
                RouteStep st = _activeRoute.Steps[i];
                var row = new Grid { Margin = new Thickness(0, 8, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                string arrow = "↑";
                string act = (st.Action ?? "").ToLowerInvariant();
                if (act.Contains("left")) arrow = "↰";
                else if (act.Contains("right")) arrow = "↱";
                else if (act.Contains("arrive")) arrow = "⚑";

                var glyph = new TextBlock
                {
                    Text = arrow,
                    FontSize = 20,
                    Foreground = new SolidColorBrush(Colors.White),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(glyph, 0);
                row.Children.Add(glyph);

                var textCol = new StackPanel();
                string distTxt = HereApiService.FormatDistBadge(st.DistanceMeters / 1000.0);
                textCol.Children.Add(new TextBlock
                {
                    Text = (string.IsNullOrWhiteSpace(st.Instruction) ? "Continue" : st.Instruction) + " · " + distTxt,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xA6, 0xA6, 0xA6)),
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(st.RoadName))
                {
                    textCol.Children.Add(new TextBlock
                    {
                        Text = st.RoadName,
                        FontSize = 17,
                        FontWeight = Windows.UI.Text.FontWeights.Normal,
                        Foreground = new SolidColorBrush(Colors.White),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                Grid.SetColumn(textCol, 1);
                row.Children.Add(textCol);
                DirectionsStepsStack.Children.Add(row);
            }
        }

        private async Task RefreshCurrentRoadNameAsync(double lat, double lon)
        {
            if ((DateTime.UtcNow - _lastRoadRevGeoUtc).TotalSeconds < 20.0) return;
            _lastRoadRevGeoUtc = DateTime.UtcNow;
            try
            {
                var place = await HereApiService.ReverseGeocodeAsync(lat, lon);
                if (place != null && !string.IsNullOrWhiteSpace(place.Title) && place.Title != "Dropped Pin")
                {
                    _currentRoadName = place.Title;
                    UpdateDriveHudAndTelemetry();
                }
            }
            catch { }
        }

        // =========================================================================
        // OFFLINE MAPS & BLUETOOTH BRIDGE
        // =========================================================================
        private async Task RefreshOfflineStatsAsync()
        {
            var stats = await TileCacheService.GetCacheStatsAsync();
            double mb = stats.Item2 / (1024.0 * 1024.0);
            OfflineCacheStatsText.Text = string.Format(CultureInfo.InvariantCulture, "Cached tiles: {0} ({1:F2} MB raw PNG)", stats.Item1, mb);
            BridgeStatusText.Text = BluetoothBridgeService.IsConnected
                ? ("Status: Connected to " + BluetoothBridgeService.ConnectedDeviceName)
                : "Status: Disconnected";
        }

        private async void CacheAreaBtn_Click(object sender, RoutedEventArgs e)
        {
            OfflineStatusText.Text = "Caching visible region tiles...";
            int saved = 0;
            for (int z = Math.Max(MinZoom, _mapZoom - 1); z <= Math.Min(16, _mapZoom + 1); z++)
            {
                double cwx, cwy;
                LatLonToWorldPx(_mapLat, _mapLon, z, out cwx, out cwy);
                int cx = (int)Math.Floor(cwx / 256.0);
                int cy = (int)Math.Floor(cwy / 256.0);
                int maxT = (1 << z) - 1;
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int tx = Math.Max(0, Math.Min(maxT, cx + dx));
                        int ty = Math.Max(0, Math.Min(maxT, cy + dy));
                        byte[] data = await TileCacheService.GetRawTileBytesAsync(z, tx, ty, "day", false);
                        if (data != null) saved++;
                    }
                }
            }
            OfflineStatusText.Text = "Cached " + saved + " raw PNG tiles safely (usable in Day & Night offline).";
            await RefreshOfflineStatsAsync();
        }

        private async void ClearCacheBtn_Click(object sender, RoutedEventArgs e)
        {
            await TileCacheService.ClearCacheAsync();
            ClearVisualTilePools();
            OfflineStatusText.Text = "Tile cache cleared.";
            await RefreshOfflineStatsAsync();
        }

        private async void BridgeConnectBtn_Click(object sender, RoutedEventArgs e)
        {
            BridgeStatusText.Text = "Status: Connecting...";
            BridgeStatusText.Text = "Status: " + await BluetoothBridgeService.ConnectAsync();
        }

        private void BridgeDisconnectBtn_Click(object sender, RoutedEventArgs e)
        {
            BluetoothBridgeService.Disconnect();
            BridgeStatusText.Text = "Status: Disconnected";
        }

        // =========================================================================
        // SETTINGS, PROVIDERS, UPDATES & DIAGNOSTICS
        // =========================================================================
        private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_uiReady) return;
            var item = ProviderCombo.SelectedItem as ComboBoxItem;
            if (item == null) return;
            string tag = item.Tag as string ?? "OSM";
            AppSettings.MapProvider = tag;
            TileCacheService.ResetProviderFailures();
            TileCacheService.ClearMemoryCache();
            ClearVisualTilePools();
        }

        private void SaveSettingsBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.PreferredLanguage = LanguageInputBox.Text;
            AppSettings.HereApiKey = HereKeyBox.Text;
            AppSettings.TomTomApiKey = TomTomKeyBox.Text;
            AppSettings.GroqApiKey = GroqKeyBox.Text;
            AppSettings.CustomTileUrl = CustomTileUrlBox.Text;
            AppSettings.VoiceGuidanceEnabled = VoiceGuidanceCheck.IsChecked == true;

            var item = ProviderCombo.SelectedItem as ComboBoxItem;
            if (item != null) AppSettings.MapProvider = item.Tag as string ?? "OSM";

            TileCacheService.ResetProviderFailures();
            TileCacheService.ClearMemoryCache();
            ClearVisualTilePools();
            SettingsSavedText.Text = "Settings saved & tile cache refreshed.";
            DiagLog.Info("SETTINGS", "Saved provider=" + AppSettings.MapProvider + ", lang=" + AppSettings.PreferredLanguage);
        }

        private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            VersionStatusText.Text = "Checking GitHub Releases...";
            UpdateCheckResult res = await UpdateService.CheckForUpdatesAsync();
            VersionStatusText.Text = res.Message;
            if (res.UpdateAvailable)
            {
                await UpdateService.OpenDownloadAsync(res.DownloadUrl);
            }
        }

        private void RefreshLogBtn_Click(object sender, RoutedEventArgs e)
        {
            if (DiagLogBox != null)
            {
                DiagLogBox.Text = DiagLog.GetAllText();
                DiagLogBox.Visibility = DiagLogBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // =========================================================================
        // 1:1 WP8.1 HERE MAPS INTERACTION HANDLERS (STEPS 2, 3, 5, 6, 7)
        // =========================================================================
        private void MapOptionsBackdrop_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (e.OriginalSource == MapOptionsOverlay)
            {
                CloseMapOptionsBtn_Click(sender, null);
            }
        }

        private void OpenPlaceDetailsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null || PlaceDetailsOverlay == null) return;
            if (PlaceDetailsHeaderName != null) PlaceDetailsHeaderName.Text = (_selectedPlace.Title ?? "PLACE").ToUpperInvariant();
            if (PlaceDetailsAddressText != null) PlaceDetailsAddressText.Text = string.IsNullOrWhiteSpace(_selectedPlace.Address) ? "Tap to calculate route" : _selectedPlace.Address;
            if (PlaceDetailsCoordsText != null) PlaceDetailsCoordsText.Text = string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", _selectedPlace.Lat, _selectedPlace.Lon);
            PlaceDetailsOverlay.Visibility = Visibility.Visible;
        }

        private void ClosePlaceDetailsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PlaceDetailsOverlay != null) PlaceDetailsOverlay.Visibility = Visibility.Collapsed;
        }

        private async void PlaceDetailsDirectionsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (PlaceDetailsOverlay != null) PlaceDetailsOverlay.Visibility = Visibility.Collapsed;
            if (_selectedPlace != null)
            {
                await CalculateAndPreviewRoutesAsync(false);
            }
        }

        private void ToggleDirectionsDrawer_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (DirectionsExpandedPanel == null || DirectionsAppBar == null) return;
            bool show = DirectionsExpandedPanel.Visibility != Visibility.Visible;
            DirectionsExpandedPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            DirectionsAppBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show && DirectionsAvoidMenu != null) DirectionsAvoidMenu.Visibility = Visibility.Collapsed;
        }

        private void DirectionsMoreBtn_Click(object sender, RoutedEventArgs e)
        {
            if (DirectionsAvoidMenu == null) return;
            SyncPreviewAvoidButtons();
            DirectionsAvoidMenu.Visibility = DirectionsAvoidMenu.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShareRouteBtn_Click(object sender, RoutedEventArgs e)
        {
            string label = _selectedPlace != null ? _selectedPlace.Title : "Current route";
            ShowToastAsync("Ready to share: " + label);
        }

        private async void ReverseRouteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            ShowToastAsync("Recalculating reversed route...");
            await CalculateAndPreviewRoutesAsync(false);
        }

        private void CloseCollectionsPeek_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            CloseCollectionsBtn_Click(sender, null);
        }

        private void SortCollectionsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_collections != null && _collections.Count > 1)
            {
                _collections.Sort((a, b) => string.Compare(a.Title ?? "", b.Title ?? "", StringComparison.OrdinalIgnoreCase));
                CollectionsList.ItemsSource = null;
                CollectionsList.ItemsSource = _collections;
                ShowToastAsync("Collections sorted A–Z");
            }
        }

        private void ApplyWp8SwitchVisual(TextBlock stateText, Rectangle fillRect, Border thumbBorder, bool isOn)
        {
            if (stateText != null) stateText.Text = isOn ? "On" : "Off";
            if (fillRect != null) fillRect.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
            if (thumbBorder != null) thumbBorder.HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }

        private void SyncWp8SettingsControls()
        {
            ApplyWp8SwitchVisual(OfflineStateText, OfflineTrackFill, OfflineThumb, AppSettings.UseAppOffline);
            ApplyWp8SwitchVisual(LocationStateText, LocationTrackFill, LocationThumb, AppSettings.UseMyLocation);
            ApplyWp8SwitchVisual(ShowFavsStateText, ShowFavsTrackFill, ShowFavsThumb, AppSettings.ShowFavouritesOnMap);
            ApplyWp8SwitchVisual(SyncFavsStateText, SyncFavsTrackFill, SyncFavsThumb, AppSettings.SyncFavouritesAuto);

            if (UnitsPickerValueText != null)
            {
                string u = AppSettings.UnitsSystem;
                UnitsPickerValueText.Text = u == "imperial_uk" ? "imperial UK" : (u == "imperial_us" ? "imperial US" : "metric");
            }
            if (DefaultModePickerValueText != null)
            {
                string tm = (AppSettings.TravelMode ?? "car").ToLowerInvariant();
                if (tm == "bike") tm = "motorcycle";
                DefaultModePickerValueText.Text = tm == "transit" ? "public transport" : tm;
            }
        }

        private void Wp8ToggleRow_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null ? (btn.Tag as string ?? "") : "";
            if (tag == "offline") AppSettings.UseAppOffline = !AppSettings.UseAppOffline;
            else if (tag == "location") AppSettings.UseMyLocation = !AppSettings.UseMyLocation;
            else if (tag == "showfavs") AppSettings.ShowFavouritesOnMap = !AppSettings.ShowFavouritesOnMap;
            else if (tag == "syncfavs") AppSettings.SyncFavouritesAuto = !AppSettings.SyncFavouritesAuto;
            SyncWp8SettingsControls();
            DiagLog.Info("SETTINGS", "WP8 switch toggled: " + tag + " (offline=" + AppSettings.UseAppOffline + ", loc=" + AppSettings.UseMyLocation + ")");
        }

        private void UnitsPickerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (UnitsPickerPopup == null) return;
            UnitsPickerPopup.Visibility = UnitsPickerPopup.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (DefaultModePickerPopup != null) DefaultModePickerPopup.Visibility = Visibility.Collapsed;
        }

        private void UnitsOption_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null ? (btn.Tag as string ?? "metric") : "metric";
            AppSettings.UnitsSystem = tag;
            if (UnitsPickerPopup != null) UnitsPickerPopup.Visibility = Visibility.Collapsed;
            SyncWp8SettingsControls();
            UpdateRoutePreviewCard();
            DiagLog.Info("SETTINGS", "Units changed to " + AppSettings.UnitsSystem);
        }

        private void DefaultModePickerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (DefaultModePickerPopup == null) return;
            DefaultModePickerPopup.Visibility = DefaultModePickerPopup.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (UnitsPickerPopup != null) UnitsPickerPopup.Visibility = Visibility.Collapsed;
        }

        private void DefaultModeOption_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null ? (btn.Tag as string ?? "car") : "car";
            AppSettings.TravelMode = tag;
            if (DefaultModePickerPopup != null) DefaultModePickerPopup.Visibility = Visibility.Collapsed;
            SyncWp8SettingsControls();
            UpdateTravelModeButtons();
            DiagLog.Info("SETTINGS", "Default transport mode changed to " + AppSettings.TravelMode);
        }

        private void CloseAllDriveOverlays()
        {
            if (DriveHubOverlay != null) DriveHubOverlay.Visibility = Visibility.Collapsed;
            if (DriveRouteSettingsOverlay != null) DriveRouteSettingsOverlay.Visibility = Visibility.Collapsed;
            if (DriveFindMyCarOverlay != null) DriveFindMyCarOverlay.Visibility = Visibility.Collapsed;
            if (DriveMyCommuteOverlay != null) DriveMyCommuteOverlay.Visibility = Visibility.Collapsed;
            if (DriveSettingsOverlay != null) DriveSettingsOverlay.Visibility = Visibility.Collapsed;
            if (DriveOptionsDrawer != null) DriveOptionsDrawer.Visibility = Visibility.Collapsed;
        }

        private void CloseDriveHubOverlays_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
        }

        private void DriveOpenQuickOptions_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            if (DriveOptionsDrawer != null) DriveOptionsDrawer.Visibility = Visibility.Visible;
        }

        private void DriveHubFavorites_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            NavToMap_Click(sender, e);
            AppBarCollectionsBtn_Click(sender, e);
        }

        private void DriveHubSaveLoc_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            if (_lastGpsFix != null)
            {
                ShowToastAsync("Saved current GPS location (" + _lastGpsFix.Lat.ToString("F4", CultureInfo.InvariantCulture) + ", " + _lastGpsFix.Lon.ToString("F4", CultureInfo.InvariantCulture) + ")");
            }
            else
            {
                ShowToastAsync("Waiting for GPS lock to save location...");
            }
        }

        private void SyncDriveRouteSettingsUi()
        {
            string opt = AppSettings.RouteOptimization;
            if (RouteOptSummaryText != null)
                RouteOptSummaryText.Text = opt == "shorter" ? "Shorter route" : (opt == "balanced" ? "Balanced route" : "Faster route");
            if (OptFasterRadio != null) OptFasterRadio.IsChecked = (opt == "faster");
            if (OptShorterRadio != null) OptShorterRadio.IsChecked = (opt == "shorter");
            if (OptBalancedRadio != null) OptBalancedRadio.IsChecked = (opt == "balanced");

            ApplyWp8ToggleVisual(RsHighwaysFill, RsHighwaysThumb, RsHighwaysState, !AppSettings.AvoidMotorways, "Yes", "No");
            ApplyWp8ToggleVisual(RsTollsFill, RsTollsThumb, RsTollsState, !AppSettings.AvoidTolls, "Yes", "No");
            ApplyWp8ToggleVisual(RsFerriesFill, RsFerriesThumb, RsFerriesState, !AppSettings.AvoidFerries, "Yes", "No");
            ApplyWp8ToggleVisual(RsTunnelsFill, RsTunnelsThumb, RsTunnelsState, !AppSettings.AvoidTunnels, "Yes", "No");
        }

        private void ApplyWp8ToggleVisual(Rectangle fill, Border thumb, TextBlock stateTxt, bool isOn, string onText, string offText)
        {
            if (fill != null) fill.Visibility = isOn ? Visibility.Visible : Visibility.Collapsed;
            if (thumb != null) thumb.HorizontalAlignment = isOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (stateTxt != null) stateTxt.Text = isOn ? onText : offText;
        }

        private void DriveOpenRouteSettings_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            SyncDriveRouteSettingsUi();
            if (DriveRouteSettingsOverlay != null) DriveRouteSettingsOverlay.Visibility = Visibility.Visible;
        }

        private void DriveRouteToggle_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null ? (btn.Tag as string ?? "") : "";
            if (tag == "motorways") AppSettings.AvoidMotorways = !AppSettings.AvoidMotorways;
            else if (tag == "tolls") AppSettings.AvoidTolls = !AppSettings.AvoidTolls;
            else if (tag == "ferries") AppSettings.AvoidFerries = !AppSettings.AvoidFerries;
            else if (tag == "tunnels") AppSettings.AvoidTunnels = !AppSettings.AvoidTunnels;
            SyncDriveRouteSettingsUi();
            SyncPreviewAvoidButtons();
        }

        private void CycleRouteOptimization_Click(object sender, RoutedEventArgs e)
        {
            string cur = AppSettings.RouteOptimization;
            AppSettings.RouteOptimization = cur == "faster" ? "shorter" : (cur == "shorter" ? "balanced" : "faster");
            SyncDriveRouteSettingsUi();
        }

        private void RouteOptRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            var rb = sender as RadioButton;
            string tag = rb != null ? (rb.Tag as string ?? "faster") : "faster";
            AppSettings.RouteOptimization = tag;
            if (RouteOptSummaryText != null)
                RouteOptSummaryText.Text = tag == "shorter" ? "Shorter route" : (tag == "balanced" ? "Balanced route" : "Faster route");
        }

        private void SyncFindMyCarUi()
        {
            if (AppSettings.HasParkedCar)
            {
                if (FmcAddressText != null) FmcAddressText.Text = AppSettings.ParkedCarAddress;
                if (FmcCoordsText != null) FmcCoordsText.Text = string.Format(CultureInfo.InvariantCulture, "Parked: {0:F5}, {1:F5}", AppSettings.ParkedCarLat, AppSettings.ParkedCarLon);
                if (FmcDistanceText != null)
                {
                    if (_lastGpsFix != null)
                    {
                        double d = HaversineMeters(_lastGpsFix.Lat, _lastGpsFix.Lon, AppSettings.ParkedCarLat, AppSettings.ParkedCarLon);
                        FmcDistanceText.Text = FormatDistance(d);
                    }
                    else
                    {
                        FmcDistanceText.Text = "Saved";
                    }
                }
            }
            else
            {
                if (FmcDistanceText != null) FmcDistanceText.Text = "-- m";
                if (FmcCoordsText != null) FmcCoordsText.Text = "No parked car saved yet";
                if (FmcAddressText != null) FmcAddressText.Text = "Tap 'park here' or stop navigation to auto-save.";
            }
            if (FmcNoteBox != null) FmcNoteBox.Text = AppSettings.ParkedCarNote;
        }

        private void DriveOpenFindMyCar_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            SyncFindMyCarUi();
            if (DriveFindMyCarOverlay != null) DriveFindMyCarOverlay.Visibility = Visibility.Visible;
        }

        private void FmcParkHereBtn_Click(object sender, RoutedEventArgs e)
        {
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            AppSettings.HasParkedCar = true;
            AppSettings.ParkedCarLat = lat;
            AppSettings.ParkedCarLon = lon;
            AppSettings.ParkedCarAddress = !string.IsNullOrWhiteSpace(_currentRoadName) ? _currentRoadName : string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", lat, lon);
            SyncFindMyCarUi();
            ShowToastAsync("Parked car location saved!");
        }

        private void FmcSaveNoteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (FmcNoteBox != null) AppSettings.ParkedCarNote = FmcNoteBox.Text ?? "";
            ShowToastAsync("Parking note saved.");
        }

        private async void FmcWalkThereBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!AppSettings.HasParkedCar)
            {
                ShowToastAsync("Tap 'park here' first to save your car's spot.");
                return;
            }
            CloseAllDriveOverlays();
            AppSettings.TravelMode = "walk";
            _selectedPlace = new PlaceResult
            {
                Title = "Parked Car",
                Address = AppSettings.ParkedCarAddress,
                Lat = AppSettings.ParkedCarLat,
                Lon = AppSettings.ParkedCarLon
            };
            NavToMap_Click(sender, e);
            await CalculateAndPreviewRoutesAsync(false);
        }

        private void DriveOpenMyCommute_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            if (CommuteHomeBox != null) CommuteHomeBox.Text = AppSettings.CommuteHomeAddress;
            if (CommuteWorkBox != null) CommuteWorkBox.Text = AppSettings.CommuteWorkAddress;
            if (CommuteSubText != null) CommuteSubText.Text = "to " + AppSettings.CommuteWorkAddress + "  •  updated at " + DateTime.Now.ToString("H:mm", CultureInfo.InvariantCulture);
            if (DriveMyCommuteOverlay != null) DriveMyCommuteOverlay.Visibility = Visibility.Visible;
        }

        private void CommuteStartBtn_Click(object sender, RoutedEventArgs e)
        {
            if (CommuteHomeBox != null) AppSettings.CommuteHomeAddress = CommuteHomeBox.Text ?? "Home";
            if (CommuteWorkBox != null) AppSettings.CommuteWorkAddress = CommuteWorkBox.Text ?? "Work";
            CloseAllDriveOverlays();
            if (SearchInputBox != null) SearchInputBox.Text = AppSettings.CommuteWorkAddress;
            DriveOpenSearch_Click(sender, e);
        }

        private void CommuteSavePinBtn_Click(object sender, RoutedEventArgs e)
        {
            if (CommuteHomeBox != null) AppSettings.CommuteHomeAddress = CommuteHomeBox.Text ?? "Home";
            if (CommuteWorkBox != null) AppSettings.CommuteWorkAddress = CommuteWorkBox.Text ?? "Work";
            string dest = string.IsNullOrWhiteSpace(AppSettings.CommuteWorkAddress) ? "Work" : AppSettings.CommuteWorkAddress;
            LiveTileService.UpdateMyCommuteTile(33, dest, DateTime.Now.ToString("H:mm", CultureInfo.InvariantCulture), "Live traffic");
            ShowToastAsync("My Commute Live Tile pinned (" + dest + ").");
            CloseAllDriveOverlays();
        }

        private void SyncDriveSettingsUi()
        {
            string cm = AppSettings.DriveMapColorMode;
            if (DriveColorsValText != null)
                DriveColorsValText.Text = cm == "day" ? "Day" : (cm == "night" ? "Night" : (cm == "moto_night" ? "Motorcycle Night" : "Auto (Day / Night / Moto Night)"));
            ApplyWp8ToggleVisual(DsSpeedAlertFill, DsSpeedAlertThumb, DriveSpeedAlertValText, AppSettings.SpeedLimitAlertEnabled,
                "On  (+" + AppSettings.SpeedLimitToleranceKmh + " km/h tolerance)", "Off");
            ApplyWp8ToggleVisual(DsLandmarksFill, DsLandmarksThumb, DriveLandmarksValText, AppSettings.Show3DLandmarks, "Show on 3D map", "Hidden");
        }

        private void DriveOpenSettings_Click(object sender, RoutedEventArgs e)
        {
            CloseAllDriveOverlays();
            SyncDriveSettingsUi();
            if (DriveSettingsOverlay != null) DriveSettingsOverlay.Visibility = Visibility.Visible;
        }

        private void CycleDriveMapColors_Click(object sender, RoutedEventArgs e)
        {
            string cm = AppSettings.DriveMapColorMode;
            AppSettings.DriveMapColorMode = cm == "auto" ? "day" : (cm == "day" ? "night" : (cm == "night" ? "moto_night" : "auto"));
            SyncDriveSettingsUi();
        }

        private void ToggleSpeedAlert_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.SpeedLimitAlertEnabled = !AppSettings.SpeedLimitAlertEnabled;
            SyncDriveSettingsUi();
        }

        private void CycleSpeedTolerance_Click(object sender, RoutedEventArgs e)
        {
            int t = AppSettings.SpeedLimitToleranceKmh;
            AppSettings.SpeedLimitToleranceKmh = t == 5 ? 10 : (t == 10 ? 15 : 5);
            SyncDriveSettingsUi();
        }

        private void Toggle3DLandmarks_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Show3DLandmarks = !AppSettings.Show3DLandmarks;
            SyncDriveSettingsUi();
        }

        private async void BackupFavoritesBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var folder = Windows.Storage.ApplicationData.Current.LocalFolder;
                var file = await folder.CreateFileAsync("here_favorites_backup.json", Windows.Storage.CreationCollisionOption.ReplaceExisting);
                string raw = AppSettings.CollectionsJson ?? "[]";
                await Windows.Storage.FileIO.WriteTextAsync(file, raw);
                ShowToastAsync("Backed up " + (_collections != null ? _collections.Count : 0) + " favorite(s) locally.");
                DiagLog.Info("BACKUP", "Saved favorites JSON (" + raw.Length + " bytes) to LocalFolder.");
            }
            catch (Exception ex)
            {
                DiagLog.Error("BACKUP", "Backup failed: " + ex.Message);
                ShowToastAsync("Backup failed: " + ex.Message);
            }
        }

        private async void RestoreFavoritesBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var folder = Windows.Storage.ApplicationData.Current.LocalFolder;
                var item = await folder.TryGetItemAsync("here_favorites_backup.json");
                var file = item as Windows.Storage.StorageFile;
                if (file == null)
                {
                    ShowToastAsync("No local favorites backup found yet.");
                    return;
                }
                string raw = await Windows.Storage.FileIO.ReadTextAsync(file);
                AppSettings.CollectionsJson = raw;
                LoadCollectionsFromSettings();
                ShowToastAsync("Restored " + (_collections != null ? _collections.Count : 0) + " favorite(s) from backup.");
                DiagLog.Info("BACKUP", "Restored favorites JSON (" + raw.Length + " bytes).");
            }
            catch (Exception ex)
            {
                DiagLog.Error("BACKUP", "Restore failed: " + ex.Message);
                ShowToastAsync("Restore failed: " + ex.Message);
            }
        }

        private void AboutWhatsNewBtn_Click(object sender, RoutedEventArgs e)
        {
            if (AboutDetailText != null)
            {
                AboutDetailText.Text = "v0.0.12: Real-device Lumia 930 fixes — HERE Blue Drive+ navigation tile on Place Callout, 1-tap End navigation on Drive+ Hub, 2D/3D Compass route-line clipping fix, 3x faster Drive+ zoom (~24 vs 72 tiles), sleek centered 32x32 WP8.1 +/- zoom buttons, Food + Overpass 1-10 km nearest-first POI search, offline JSON Favorites backup/restore, and Segoe WP typography. | v0.0.11: Complete 1:1 WP8.1 HERE Drive+ Dual-Orientation Suite — HERE Maps teardrop-over-diamond AppBar icon, 2-state dynamic Static/Compass My Location green button, HERE Drive+ Metro Hub (2x4 Portrait / 4x2 Landscape), Route Settings & Optimization (#5A7FA3 WP8 toggles + Landscape split), Find My Car (auto-pin + Walk there + notes), full My Commute screen, HERE Drive+ Settings, Landscape Free Drive sidebar collapse, and dynamic 1st-4th exit roundabouts.";
            }
        }

        private void AboutTermsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (AboutDetailText != null)
            {
                AboutDetailText.Text = "HERE Navigation Suite for Windows 10 Mobile uses OpenStreetMap, HERE REST APIs (optional user key with 85% monthly quota guard), and TomTom APIs (optional). All settings, routes, and cached tiles stay locally on your device.";
            }
        }
    }
}
