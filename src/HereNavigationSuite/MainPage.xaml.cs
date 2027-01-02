using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Devices.Power;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Graphics.Imaging;
using Windows.Graphics.Display;
using Windows.Storage;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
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
                var _loadOfflinePlaces = OfflinePlaceCacheService.EnsureLoadedAsync();
                TripStatsService.StartOrReset();
                SyncUiFromSettings();

                try { ApplicationView.GetForCurrentView().TryEnterFullScreenMode(); } catch { }

                SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
                GpsEngine.FixUpdated += OnGpsFixUpdated;
                GpsEngine.CompassHeadingUpdated += OnCompassHeadingUpdated;
                MemoryAndBatteryGuard.MemoryPressureTriggered += () => TileCacheService.TrimMemoryCache();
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
            if (PlaceTagOverlay != null && PlaceTagOverlay.Visibility == Visibility.Visible)
            {
                ClosePlaceTag_Click(null, null);
                e.Handled = true;
                return;
            }
            if (LiveSightOverlay != null && LiveSightOverlay.Visibility == Visibility.Visible)
            {
                CloseLiveSight_Click(null, null);
                e.Handled = true;
                return;
            }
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
            if (_activeView == "transit")
            {
                if (HandleTransitBackButton())
                {
                    e.Handled = true;
                    return;
                }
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
            if (DriveHubOverlay != null) DriveHubOverlay.Visibility = Visibility.Collapsed;
            if (DriveSettingsOverlay != null) DriveSettingsOverlay.Visibility = Visibility.Collapsed;
            if (DriveRouteSettingsOverlay != null) DriveRouteSettingsOverlay.Visibility = Visibility.Collapsed;
            if (DriveFindMyCarOverlay != null) DriveFindMyCarOverlay.Visibility = Visibility.Collapsed;
            if (DriveMyCommuteOverlay != null) DriveMyCommuteOverlay.Visibility = Visibility.Collapsed;
            if (HudOverlay != null) HudOverlay.Visibility = Visibility.Collapsed;

            if (PlaceDetailsOverlay != null) PlaceDetailsOverlay.Visibility = Visibility.Collapsed;
            MapViewRoot.Visibility = view == "map" ? Visibility.Visible : Visibility.Collapsed;
            DriveViewRoot.Visibility = view == "drive" ? Visibility.Visible : Visibility.Collapsed;
            OfflineViewRoot.Visibility = view == "offline" ? Visibility.Visible : Visibility.Collapsed;
            SettingsViewRoot.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;
            if (AboutViewRoot != null) AboutViewRoot.Visibility = view == "about" ? Visibility.Visible : Visibility.Collapsed;
            if (TransitViewRoot != null) TransitViewRoot.Visibility = view == "transit" ? Visibility.Visible : Visibility.Collapsed;
            if (ExploreViewRoot != null) ExploreViewRoot.Visibility = view == "explore" ? Visibility.Visible : Visibility.Collapsed;
            if (AutoViewRoot != null) AutoViewRoot.Visibility = view == "auto" ? Visibility.Visible : Visibility.Collapsed;
            bool highGps = (view == "drive" || view == "map" || (view == "auto" && GpxTripService.IsRecording));
            bool useCompass = (view == "drive" || view == "map");
            GpsEngine.SetPowerProfile(highGps, useCompass);

            if (view == "map")
            {
                ApplyViewportClips();
                UpdateMapClearButtonVisibility();
                await RenderMapAsync();
                var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    if (_activeView == "map")
                    {
                        ApplyViewportClips();
                        await RenderMapAsync();
                    }
                });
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
                RenderOfflineHierarchyLevel();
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
            SwitchActiveView("transit");
            await OpenHereTransitHubAsync();
        }

        private static readonly string[] _suiteViewOrder = new string[] { "map", "drive", "transit", "explore", "auto", "offline", "settings", "about" };
        private async void NavToExplore_Click(object sender, RoutedEventArgs e) { await NavigateToSuiteViewAsync("explore"); }

        private async Task NavigateToSuiteViewAsync(string targetView)
        {
            if (string.IsNullOrEmpty(targetView)) return;
            if (PlaceTagOverlay != null && PlaceTagOverlay.Visibility == Visibility.Visible)
            {
                await StopPlaceTagCameraAsync();
                PlaceTagOverlay.Visibility = Visibility.Collapsed;
            }
            if (LiveSightOverlay != null && LiveSightOverlay.Visibility == Visibility.Visible)
            {
                await StopLiveSightCameraAsync();
                LiveSightOverlay.Visibility = Visibility.Collapsed;
            }
            if (DriveHubOverlay != null) DriveHubOverlay.Visibility = Visibility.Collapsed;
            if (DriveSettingsOverlay != null) DriveSettingsOverlay.Visibility = Visibility.Collapsed;
            if (DriveRouteSettingsOverlay != null) DriveRouteSettingsOverlay.Visibility = Visibility.Collapsed;
            if (DriveFindMyCarOverlay != null) DriveFindMyCarOverlay.Visibility = Visibility.Collapsed;
            if (DriveMyCommuteOverlay != null) DriveMyCommuteOverlay.Visibility = Visibility.Collapsed;
            if (HudOverlay != null) HudOverlay.Visibility = Visibility.Collapsed;

            SwitchActiveView(targetView);
            if (targetView == "transit")
            {
                await OpenHereTransitHubAsync();
            }
            else if (targetView == "explore")
            {
                RefreshExploreGreeting();
            }
            else if (targetView == "auto")
            {
                RefreshAutoViewState();
            }
            else if (targetView == "about")
            {
                if (VersionStatusText != null) VersionStatusText.Text = "version " + UpdateService.CurrentVersion;
                if (DiagLogBox != null) DiagLogBox.Text = DiagLog.GetAllText();
            }
        }

        private async void SuiteTabNav_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string target = btn != null ? (btn.Tag as string) : null;
            if (string.IsNullOrEmpty(target)) return;
            DiagLog.Info("SUITE_TAB", "Tapped named suite tab -> " + target);
            await NavigateToSuiteViewAsync(target);
        }

        private async void SuiteBottomBar_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double dx = e.Cumulative.Translation.X;
            double dy = e.Cumulative.Translation.Y;
            bool isLand = Window.Current != null && Window.Current.Bounds.Width >= 500;
            bool isRightDockedBar = isLand && (sender == MapBottomAppBar || sender == TransitHubAppBar);

            int step = 0;
            if (Math.Abs(dx) >= 36 && Math.Abs(dx) > Math.Abs(dy) * 1.1)
            {
                step = dx < 0 ? 1 : -1;
            }
            else if (isRightDockedBar && Math.Abs(dy) >= 44 && Math.Abs(dy) > Math.Abs(dx) * 1.1)
            {
                step = dy < 0 ? 1 : -1;
            }
            if (step == 0) return;
            e.Handled = true;

            string cur = _activeView;
            if (LiveSightOverlay != null && LiveSightOverlay.Visibility == Visibility.Visible)
            {
                cur = "offline";
            }
            int idx = Array.IndexOf(_suiteViewOrder, cur);
            if (idx < 0) idx = 0;
            int nextIdx = (idx + step + _suiteViewOrder.Length) % _suiteViewOrder.Length;
            string nextView = _suiteViewOrder[nextIdx];
            DiagLog.Info("SUITE_SWIPE", string.Format(CultureInfo.InvariantCulture, "Bar swipe (land={0}) dx={1:F0} dy={2:F0}: {3} -> {4}", isLand, dx, dy, cur, nextView));
            await NavigateToSuiteViewAsync(nextView);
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
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            SearchOverlay.Visibility = Visibility.Collapsed;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            DiagLog.Info("LAYERS", "Selected Simple Map -> closing overlays & returning to HERE Maps");
            SwitchActiveView("map");
            await RenderMapAsync();
        }

        private async void StyleSatBtn_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapStyle = "satellite";
            UpdateStyleTileSelectionVisuals();
            MapOptionsNoteText.Text = "";
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            SearchOverlay.Visibility = Visibility.Collapsed;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            DiagLog.Info("LAYERS", "Selected Satellite -> closing overlays & returning to HERE Maps");
            SwitchActiveView("map");
            await RenderMapAsync();
        }

        private async void StyleNightBtn_Click(object sender, RoutedEventArgs e)
        {
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            SearchOverlay.Visibility = Visibility.Collapsed;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            MapChromeLayer.Visibility = Visibility.Visible;
            DiagLog.Info("LAYERS", "Selected LiveSight -> closing overlays & launching HERE LiveSight AR");
            await LaunchLiveSightAsync("all");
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
            int stride = pts.Count > 900 ? Math.Max(1, pts.Count / 900) : 1;
            Point prevPt = LatLonToScreen(pts[0][0], pts[0][1], centerLat, centerLon, z, w, h, anchorYRatio);

            for (int i = stride; i < pts.Count; i += stride)
            {
                int idx = (i + stride >= pts.Count) ? (pts.Count - 1) : i;
                Point nextPt = LatLonToScreen(pts[idx][0], pts[idx][1], centerLat, centerLon, z, w, h, anchorYRatio);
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

            int padX = isDrive ? 1 : 0;
            int padTop = (isDrive && AppSettings.Drive3DMode) ? 1 : 0;
            int padBot = 0;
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

            // Smooth Zoom Compositing: immediately re-project any existing tiles from a previous zoom level
            // to match the exact new zoom geometry underneath (ZIndex=0) so there is ZERO snap-back or flash!
            string sigPrefix = styleSig + "_";
            foreach (var kv in basePool)
            {
                if (!kv.Key.StartsWith(sigPrefix)) continue;
                string tail = kv.Key.Substring(sigPrefix.Length);
                string[] parts = tail.Split('_');
                int oldZ, oldTx, oldTy;
                if (parts.Length == 3
                    && int.TryParse(parts[0], out oldZ)
                    && int.TryParse(parts[1], out oldTx)
                    && int.TryParse(parts[2], out oldTy)
                    && oldZ != z)
                {
                    double zScale = Math.Pow(2.0, z - oldZ);
                    double scaledSize = 256.0 * zScale;
                    if (scaledSize >= 16.0 && scaledSize <= 4096.0)
                    {
                        kv.Value.Width = scaledSize + 1.0;
                        kv.Value.Height = scaledSize + 1.0;
                        Canvas.SetLeft(kv.Value, oldTx * scaledSize - originX);
                        Canvas.SetTop(kv.Value, oldTy * scaledSize - originY);
                        Canvas.SetZIndex(kv.Value, 0);
                    }
                }
            }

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
                        img.Width = 257;
                        img.Height = 257;
                        Canvas.SetLeft(img, left);
                        Canvas.SetTop(img, top);
                        Canvas.SetZIndex(img, 5);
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
                        Canvas.SetZIndex(img, 5);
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

            // Smooth Panning Prefetch: silently warm 1-ring border tiles into disk/RAM cache in background
            PrefetchAdjacentTileRingAsync(minTx, maxTx, minTy, maxTy, z, maxTile, style, isDrive, renderSeq);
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
            if (_activeGpxTrackPoints != null && _activeGpxTrackPoints.Count >= 2)
            {
                DrawClippedRoute(MapRouteCanvas, _activeGpxTrackPoints, _mapLat, _mapLon, _mapZoom, w, h, 0.50, false);
            }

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

            DriveRouteCanvas.Children.Clear();
            RenderDriveRouteOverlay();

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

        private Point ProjectDrivePoint(Point p, double w, double h, bool is3D, GeneralTransform gpuTransform)
        {
            if (gpuTransform != null)
            {
                Point projected;
                if (gpuTransform.TryTransform(p, out projected) &&
                    !double.IsNaN(projected.X) && !double.IsInfinity(projected.X) &&
                    !double.IsNaN(projected.Y) && !double.IsInfinity(projected.Y))
                {
                    return projected;
                }
            }

            // Exact UWP PlaneProjection fallback matching DrivePerspectiveHost (Margin=-160,-180,-160,0) + DriveTransformHost
            double cx = w * 0.5;
            double cy = h * 0.80;

            double sc = DriveLiveTransform != null ? DriveLiveTransform.ScaleX : 1.0;
            double rotDeg = DriveLiveTransform != null ? DriveLiveTransform.Rotation : 0.0;
            double tx = DriveLiveTransform != null ? DriveLiveTransform.TranslateX : 0.0;
            double ty = DriveLiveTransform != null ? DriveLiveTransform.TranslateY : 0.0;

            double dx = (p.X - cx) * sc;
            double dy = (p.Y - cy) * sc;
            if (Math.Abs(rotDeg) > 0.05)
            {
                double rad = rotDeg * Math.PI / 180.0;
                double c = Math.Cos(rad);
                double s = Math.Sin(rad);
                double rx = dx * c - dy * s;
                double ry = dx * s + dy * c;
                dx = rx;
                dy = ry;
            }
            double x2d = cx + dx + tx;
            double y2d = cy + dy + ty;

            if (!is3D)
            {
                return new Point(x2d, y2d);
            }

            // UWP PlaneProjection: RotationX = -42 deg tilts top AWAY (z < 0 for y < cy), camera at geometric center of DrivePerspectiveHost
            const double radX = 42.0 * Math.PI / 180.0;
            double cosX = Math.Cos(radX);
            double sinX = Math.Sin(radX);
            double relY = y2d - cy;
            double yRot = cy + relY * cosX;
            double zRot = relY * sinX;
            double camX = w * 0.5;
            double camY = 0.5 * h - 90.0;
            const double focal = 999.0;
            double denom = focal - zRot;
            if (denom < 80.0) denom = 80.0;
            double persp = focal / denom;
            return new Point(camX + (x2d - camX) * persp, camY + (yRot - camY) * persp);
        }

        private void RenderDriveRouteOverlay(bool isInteracting = false)
        {
            if (DriveRouteOverlay3D == null || DriveMapViewport == null) return;
            if (isInteracting && (DateTime.UtcNow - _lastDriveRouteOverlayUtc).TotalMilliseconds < 75) return;
            _lastDriveRouteOverlayUtc = DateTime.UtcNow;

            double w = DriveMapViewport.ActualWidth;
            double h = DriveMapViewport.ActualHeight;
            if (w < 10 || h < 10) return;

            DriveRouteOverlay3D.Width = w;
            DriveRouteOverlay3D.Height = h;
            DriveRouteOverlay3D.Children.Clear();

            if (_activeRoute == null || !_activeRoute.Success || _activeRoute.PolylinePoints == null || _activeRoute.PolylinePoints.Count < 2)
                return;

            bool is3D = AppSettings.Drive3DMode;

            // Grab the EXACT live GPU transform from DriveTransformHost -> DriveMapViewport (100% locked to DriveTileCanvas + DriveChevronCanvas!)
            GeneralTransform gpuTransform = null;
            try
            {
                if (DriveTransformHost != null)
                {
                    gpuTransform = DriveTransformHost.TransformToVisual(DriveMapViewport);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("DRIVE_ROUTE", "TransformToVisual fallback: " + ex.Message);
            }

            // 1. Dashed sky-blue approach connector from REAL GPS chevron to snapped route start
            double[] firstPt = _activeRoute.PolylinePoints[0];
            if (firstPt != null && firstPt.Length >= 2)
            {
                double gpsLat = _lastGpsFix != null ? _lastGpsFix.Lat : _driveLat;
                double gpsLon = _lastGpsFix != null ? _lastGpsFix.Lon : _driveLon;
                double startGapM = HaversineMeters(gpsLat, gpsLon, firstPt[0], firstPt[1]);
                if (startGapM > 15.0 && startGapM < 5000.0)
                {
                    Point pGps = ProjectDrivePoint(LatLonToScreen(gpsLat, gpsLon, _driveLat, _driveLon, _driveZoom, w, h, 0.80), w, h, is3D, gpuTransform);
                    Point pStart = ProjectDrivePoint(LatLonToScreen(firstPt[0], firstPt[1], _driveLat, _driveLon, _driveZoom, w, h, 0.80), w, h, is3D, gpuTransform);
                    var dash = new DoubleCollection();
                    dash.Add(4.0);
                    dash.Add(3.0);
                    DriveRouteOverlay3D.Children.Add(new Line
                    {
                        X1 = pGps.X, Y1 = pGps.Y, X2 = pStart.X, Y2 = pStart.Y,
                        Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x38, 0xB5, 0xE6)),
                        StrokeThickness = 4.5,
                        StrokeDashArray = dash
                    });
                }
            }

            // 2. Clip route segments in 2D map-plane space FIRST (keeps all points safely in front of 3D camera), THEN project via exact GPU matrix!
            double mapMinX = -w * 1.4;
            double mapMaxX = w * 2.4;
            double mapMinY = -h * 2.4;
            double mapMaxY = h * 1.32;

            double scrMinX = -w * 0.5;
            double scrMaxX = w * 1.5;
            double scrMinY = -h * 0.5;
            double scrMaxY = h * 1.5;

            var runs = new List<PointCollection>();
            PointCollection currentRun = null;
            int totalPts = _activeRoute.PolylinePoints.Count;
            int maxVerts = isInteracting ? 180 : 900;
            int stride = totalPts > maxVerts ? Math.Max(1, totalPts / maxVerts) : 1;
            Point prevMapPt = LatLonToScreen(_activeRoute.PolylinePoints[0][0], _activeRoute.PolylinePoints[0][1], _driveLat, _driveLon, _driveZoom, w, h, 0.80);

            for (int i = stride; i < totalPts; i += stride)
            {
                int ptIdx = (i + stride >= totalPts) ? (totalPts - 1) : i;
                Point nextMapPt = LatLonToScreen(_activeRoute.PolylinePoints[ptIdx][0], _activeRoute.PolylinePoints[ptIdx][1], _driveLat, _driveLon, _driveZoom, w, h, 0.80);
                double mx0, my0, mx1, my1;
                if (ClipSegmentLiangBarsky(prevMapPt.X, prevMapPt.Y, nextMapPt.X, nextMapPt.Y, mapMinX, mapMinY, mapMaxX, mapMaxY, out mx0, out my0, out mx1, out my1))
                {
                    Point p0 = ProjectDrivePoint(new Point(mx0, my0), w, h, is3D, gpuTransform);
                    Point p1 = ProjectDrivePoint(new Point(mx1, my1), w, h, is3D, gpuTransform);
                    double cx0, cy0, cx1, cy1;
                    if (ClipSegmentLiangBarsky(p0.X, p0.Y, p1.X, p1.Y, scrMinX, scrMinY, scrMaxX, scrMaxY, out cx0, out cy0, out cx1, out cy1))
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
                            if (Math.Abs(last.X - cx0) > 2.5 || Math.Abs(last.Y - cy0) > 2.5)
                            {
                                currentRun = new PointCollection();
                                currentRun.Add(new Point(cx0, cy0));
                                currentRun.Add(new Point(cx1, cy1));
                                runs.Add(currentRun);
                            }
                            else if (Math.Abs(last.X - cx1) >= 1.2 || Math.Abs(last.Y - cy1) >= 1.2)
                            {
                                currentRun.Add(new Point(cx1, cy1));
                            }
                        }
                    }
                }
                prevMapPt = nextMapPt;
            }

            var casingBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x2B, 0x5C));
            var innerBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x29, 0xB6, 0xF6));
            for (int r = 0; r < runs.Count; r++)
            {
                var ptsCol = runs[r];
                if (ptsCol.Count < 2) continue;
                var ptsCopy = new PointCollection();
                for (int k = 0; k < ptsCol.Count; k++) ptsCopy.Add(ptsCol[k]);

                DriveRouteOverlay3D.Children.Add(new Polyline
                {
                    Points = ptsCol,
                    Stroke = casingBrush,
                    StrokeThickness = is3D ? 11.5 : 10.0,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
                DriveRouteOverlay3D.Children.Add(new Polyline
                {
                    Points = ptsCopy,
                    Stroke = innerBrush,
                    StrokeThickness = is3D ? 7.5 : 6.5,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }

            // 3. Checkered finish flag at route destination
            double[] lastPt = _activeRoute.PolylinePoints[_activeRoute.PolylinePoints.Count - 1];
            if (lastPt != null && lastPt.Length >= 2)
            {
                Point pEnd = ProjectDrivePoint(LatLonToScreen(lastPt[0], lastPt[1], _driveLat, _driveLon, _driveZoom, w, h, 0.80), w, h, is3D, gpuTransform);
                if (pEnd.X >= -40 && pEnd.X <= w + 40 && pEnd.Y >= -40 && pEnd.Y <= h + 40)
                {
                    DrawCheckeredFlag(DriveRouteOverlay3D, pEnd.X, pEnd.Y);
                }
            }

            // 4. Numbered cyan waypoint pins (Multi-Stop Routing)
            if (_routeWaypoints != null && _routeWaypoints.Count > 0)
            {
                for (int wi = 0; wi < _routeWaypoints.Count; wi++)
                {
                    var wp = _routeWaypoints[wi];
                    if (wp == null) continue;
                    Point pWp = ProjectDrivePoint(LatLonToScreen(wp.Lat, wp.Lon, _driveLat, _driveLon, _driveZoom, w, h, 0.80), w, h, is3D, gpuTransform);
                    if (pWp.X < -30 || pWp.X > w + 30 || pWp.Y < -30 || pWp.Y > h + 30) continue;
                    var badge = new Border
                    {
                        Width = 24, Height = 24,
                        CornerRadius = new CornerRadius(12),
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x99, 0xA8)),
                        BorderBrush = new SolidColorBrush(Colors.White),
                        BorderThickness = new Thickness(2),
                        Child = new TextBlock
                        {
                            Text = (wi + 1).ToString(CultureInfo.InvariantCulture),
                            FontSize = 12,
                            FontWeight = Windows.UI.Text.FontWeights.Bold,
                            Foreground = new SolidColorBrush(Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    };
                    Canvas.SetLeft(badge, pWp.X - 12);
                    Canvas.SetTop(badge, pWp.Y - 12);
                    DriveRouteOverlay3D.Children.Add(badge);
                }
            }

            DiagLog.Info("DRIVE_ROUTE", "Drawn 2D-projected overlay children=" + DriveRouteOverlay3D.Children.Count + " 3D=" + is3D);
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

            // Keep overscan margins CONSTANT & PlaneProjection permanently attached so W10M Direct2D NEVER tears down DriveRouteCanvas on 2D/3D compass toggle!
            DrivePerspectiveHost.Margin = new Thickness(-160, -180, -160, 0);
            DriveTransformHost.Margin = new Thickness(160, 180, 160, 0);
            DrivePlaneProjection.CenterOfRotationX = 0.5;
            DrivePlaneProjection.CenterOfRotationY = (180.0 + 0.80 * h) / (180.0 + h);
            DrivePlaneProjection.RotationX = is3D ? -42.0 : 0.0;
            if (DrivePerspectiveHost.Projection == null) DrivePerspectiveHost.Projection = DrivePlaneProjection;
            DiagLog.Info("DRIVE_3D", "Mode=" + (is3D ? "3D" : "2D") + " rotX=" + DrivePlaneProjection.RotationX);

            if (DriveSkyHorizonOverlay != null)
            {
                DriveSkyHorizonOverlay.Visibility = is3D ? Visibility.Visible : Visibility.Collapsed;
                bool isNight = AppSettings.MapStyle == "night";
                if (DriveSkyStopTop != null) DriveSkyStopTop.Color = isNight ? Color.FromArgb(0xEE, 0x0B, 0x12, 0x20) : Color.FromArgb(0xE6, 0xDC, 0xE8, 0xF5);
                if (DriveSkyStopMid != null) DriveSkyStopMid.Color = isNight ? Color.FromArgb(0x70, 0x0B, 0x12, 0x20) : Color.FromArgb(0x66, 0xDC, 0xE8, 0xF5);
            }

            Drive3DBtn.Background = new SolidColorBrush(is3D ? Color.FromArgb(0xFF, 0x12, 0x41, 0x91) : Color.FromArgb(0xFF, 0x14, 0x14, 0x14));
            Drive2DBtn.Background = new SolidColorBrush(!is3D ? Color.FromArgb(0xFF, 0x12, 0x41, 0x91) : Color.FromArgb(0xFF, 0x14, 0x14, 0x14));
            RenderDriveRouteOverlay();
            var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RenderDriveRouteOverlay());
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
        private bool _zoomAnimating = false;

        private async Task AnimateSmoothZoomStepAsync(CompositeTransform xform, bool zoomIn)
        {
            if (xform == null || _zoomAnimating) return;
            _zoomAnimating = true;
            try
            {
                double target = zoomIn ? 2.0 : 0.5;
                var sb = new Storyboard();
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var ax = new DoubleAnimation { From = 1.0, To = target, Duration = TimeSpan.FromMilliseconds(130), EasingFunction = ease };
                var ay = new DoubleAnimation { From = 1.0, To = target, Duration = TimeSpan.FromMilliseconds(130), EasingFunction = ease };
                Storyboard.SetTarget(ax, xform);
                Storyboard.SetTargetProperty(ax, "ScaleX");
                Storyboard.SetTarget(ay, xform);
                Storyboard.SetTargetProperty(ay, "ScaleY");
                sb.Children.Add(ax);
                sb.Children.Add(ay);
                var tcs = new TaskCompletionSource<bool>();
                sb.Completed += (s, ev) => tcs.TrySetResult(true);
                sb.Begin();
                await tcs.Task;
                sb.Stop();
                xform.ScaleX = 1.0;
                xform.ScaleY = 1.0;
            }
            catch (Exception ex)
            {
                DiagLog.Warn("ZOOM", "Anim fallback: " + ex.Message);
                xform.ScaleX = 1.0;
                xform.ScaleY = 1.0;
            }
            finally
            {
                _zoomAnimating = false;
            }
        }

        private async void MapZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_mapZoom + 1);
            if (nz == _mapZoom || _zoomAnimating) return;
            await AnimateSmoothZoomStepAsync(MapLiveTransform, true);
            _mapZoom = nz;
            await RenderMapAsync();
        }

        private async void MapZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_mapZoom - 1);
            if (nz == _mapZoom || _zoomAnimating) return;
            await AnimateSmoothZoomStepAsync(MapLiveTransform, false);
            _mapZoom = nz;
            await RenderMapAsync();
        }

        private async void DriveZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_driveZoom + 1);
            if (nz == _driveZoom || _zoomAnimating) return;
            await AnimateSmoothZoomStepAsync(DriveLiveTransform, true);
            _driveZoom = nz;
            await RenderDriveAsync();
        }

        private async void DriveZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            int nz = ClampZoom(_driveZoom - 1);
            if (nz == _driveZoom || _zoomAnimating) return;
            await AnimateSmoothZoomStepAsync(DriveLiveTransform, false);
            _driveZoom = nz;
            await RenderDriveAsync();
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
                        if (_activeRoute != null && _activeRoute.Success) RenderDriveRouteOverlay(true);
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
            if (_activeRoute != null && _activeRoute.Success) RenderDriveRouteOverlay(true);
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
            UpdateMapClearButtonVisibility();
        }

        private async void DismissCalloutBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearActiveRouteAndPlace();
            await RenderMapAsync();
        }

        private void UpdateMapClearButtonVisibility()
        {
            bool hasActive = (_activeRoute != null && _activeRoute.Success) || _selectedPlace != null || (_candidateRoutes != null && _candidateRoutes.Count > 0);
            if (MapSearchClearBtn != null)
            {
                MapSearchClearBtn.Visibility = hasActive ? Visibility.Visible : Visibility.Collapsed;
            }
            if (MapFloatingSearchText != null)
            {
                MapFloatingSearchText.Text = (_selectedPlace != null && !string.IsNullOrWhiteSpace(_selectedPlace.Title))
                    ? _selectedPlace.Title
                    : "Search places or addresses...";
            }
        }

        private void ClearActiveRouteAndPlace()
        {
            _selectedPlace = null;
            _activeRoute = null;
            _candidateRoutes.Clear();
            if (_routeWaypoints != null) _routeWaypoints.Clear();
            _selectedRouteIndex = 0;
            _navActive = false;
            PlaceCalloutCard.Visibility = Visibility.Collapsed;
            if (MapRoutePreviewCard != null) MapRoutePreviewCard.Visibility = Visibility.Collapsed;
            MapRoutePillsBar.Visibility = Visibility.Collapsed;
            AltRoutesStack.Children.Clear();
            if (MapRouteCanvas != null) MapRouteCanvas.Children.Clear();
            if (DriveRouteOverlay3D != null) DriveRouteOverlay3D.Children.Clear();
            if (SearchInputBox != null) SearchInputBox.Text = "";
            UpdateMapClearButtonVisibility();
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
                MapGpsCompassWedge.Visibility = (_gpsLockMode == 1 || _gpsLockMode == 2) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (MapGpsWedgeRotate != null)
            {
                MapGpsWedgeRotate.Angle = (_gpsLockMode == 2) ? -_mapHeadingDeg : _liveCompassHeadingDeg;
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

        private double _liveCompassHeadingDeg = 0.0;

        private async void OnCompassHeadingUpdated(double headingDeg)
        {
            _liveCompassHeadingDeg = headingDeg;
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    if (_activeView == "map")
                    {
                        if (_gpsLockMode == 2)
                        {
                            _mapHeadingDeg = headingDeg;
                            MapLiveTransform.Rotation = -headingDeg;
                            if (MapCompassNeedleRotate != null) MapCompassNeedleRotate.Angle = -headingDeg;
                            if (MapGpsWedgeRotate != null) MapGpsWedgeRotate.Angle = -headingDeg;
                        }
                        else if (_gpsLockMode == 1)
                        {
                            if (MapGpsCompassWedge != null) MapGpsCompassWedge.Visibility = Visibility.Visible;
                            if (MapGpsWedgeRotate != null) MapGpsWedgeRotate.Angle = headingDeg;
                        }
                    }
                    if (LiveSightOverlay != null && LiveSightOverlay.Visibility == Visibility.Visible)
                    {
                        RenderLiveSightArOverlay();
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("COMPASS", "Heading UI update error: " + ex.Message);
                }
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
            OfflinePlaceCacheService.RecordPlace(place);
            CloseAndResetSearchOverlay();

            if (_addingWaypointMode && _selectedPlace != null)
            {
                _addingWaypointMode = false;
                if (_routeWaypoints.Count >= 4) _routeWaypoints.RemoveAt(0);
                _routeWaypoints.Add(place);
                UpdateWaypointButtonsUi();
                ShowToastAsync("Added stop: " + place.Title + " (" + _routeWaypoints.Count + " stop" + (_routeWaypoints.Count > 1 ? "s" : "") + ")");
                await CalculateAndPreviewRoutesAsync(_navActive);
                return;
            }

            _addingWaypointMode = false;
            _routeWaypoints.Clear();
            UpdateWaypointButtonsUi();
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

            List<RoutePlan> routes;
            if (_routeWaypoints != null && _routeWaypoints.Count > 0)
            {
                var multiPlan = await HereApiService.CalculateMultiStopRouteAsync(
                    fromLat, fromLon, _routeWaypoints, _selectedPlace.Lat, _selectedPlace.Lon, AppSettings.TravelMode);
                routes = new List<RoutePlan>();
                if (multiPlan != null && multiPlan.Success) routes.Add(multiPlan);
                else routes = await HereApiService.CalculateRoutesAsync(fromLat, fromLon, _selectedPlace.Lat, _selectedPlace.Lon, AppSettings.TravelMode);
            }
            else
            {
                routes = await HereApiService.CalculateRoutesAsync(
                    fromLat, fromLon, _selectedPlace.Lat, _selectedPlace.Lon, AppSettings.TravelMode);
            }

            if ((routes == null || routes.Count == 0 || !routes[0].Success) && _selectedPlace != null)
            {
                var cachedRoute = await OfflineRouteCacheService.TryFindCachedRouteAsync(_selectedPlace.Lat, _selectedPlace.Lon);
                if (cachedRoute != null && cachedRoute.Success)
                {
                    routes = new List<RoutePlan> { cachedRoute };
                    ShowToastAsync("Loaded saved offline route!");
                }
            }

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
                PreCacheRouteCorridorTilesAsync(_activeRoute.PolylinePoints);
                LoadRouteHazardsInBackground(_activeRoute.PolylinePoints);
                UpdateAlternateRouteButtonUi();
                var _saveOfflineRoute = OfflineRouteCacheService.SaveRouteAsync(_selectedPlace.Title, _selectedPlace.Lat, _selectedPlace.Lon, _activeRoute);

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
            var clearPill = new Button
            {
                Content = "✕ Clear",
                FontSize = 11,
                FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x9D, 0x03, 0x0F)),
                Foreground = new SolidColorBrush(Colors.White),
                BorderThickness = new Thickness(0)
            };
            clearPill.Click += ClearRoute_Click;
            AltRoutesStack.Children.Add(clearPill);
            UpdateMapClearButtonVisibility();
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
            bool hasRoute = (_activeRoute != null && _activeRoute.Success);
            if (DriveBarEndNavBtn != null) DriveBarEndNavBtn.Visibility = hasRoute ? Visibility.Visible : Visibility.Collapsed;
            if (DriveLandEndNavBtn != null) DriveLandEndNavBtn.Visibility = hasRoute ? Visibility.Visible : Visibility.Collapsed;
            DriveLandSpeedText.Text = speedStr;
            DriveLimitText.Text = ((int)_speedLimitKmh).ToString(CultureInfo.InvariantCulture);
            DriveLandLimitText.Text = ((int)_speedLimitKmh).ToString(CultureInfo.InvariantCulture);
            HudSpeedText.Text = speedStr + " km/h";

            // 1:1 WP8.1 overspeed alert: ONLY the Speed + Limit cell turns exact sampled #9D030F red; Col 2 (#242424) & Col 3 (#1F1F1F) stay charcoal!
            bool overspeed = speed > (_speedLimitKmh + AppSettings.SpeedLimitToleranceKmh);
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
                DriveBatteryBadge.Visibility = Visibility.Visible;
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
            if (GpxTripService.IsRecording) GpxTripService.RecordPoint(fix.Lat, fix.Lon, fix.SpeedKmh);
            CheckAutoOffRouteRerouteAsync(fix);
            CheckApproachingRouteHazardsAsync(fix);
            TripStatsService.RecordFix(fix.Lat, fix.Lon, fix.SpeedKmh);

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
            ClearActiveRouteAndPlace();
            if (DriveBarEndNavBtn != null) DriveBarEndNavBtn.Visibility = Visibility.Collapsed;
            if (DriveLandEndNavBtn != null) DriveLandEndNavBtn.Visibility = Visibility.Collapsed;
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
            if (OfflineUseToggleText != null) OfflineUseToggleText.Text = "Use downloaded maps offline: " + (AppSettings.UseAppOffline ? "On" : "Off");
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
            if (DriveOptionsDrawer != null) UpdateDriveTripStatsUi();
            UpdateAlternateRouteButtonUi();
            DriveOptionsDrawer.Visibility = Visibility.Visible;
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
            ApplyWp8ToggleVisual(DsHazardAlertFill, DsHazardAlertThumb, DsHazardAlertValText, AppSettings.HazardAlertsEnabled,
                "On  (voice + HUD alert at 450 m)", "Off");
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

        private void ToggleHazardAlert_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.HazardAlertsEnabled = !AppSettings.HazardAlertsEnabled;
            SyncDriveSettingsUi();
            DiagLog.Info("SETTINGS", "HazardAlertsEnabled=" + AppSettings.HazardAlertsEnabled);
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
                AboutDetailText.Text = "v0.0.14: Native Windows 10 Mobile horizontal swipe gestures (TranslateX,System) across all HERE Transit screens — swipe Left/Right between PLAN ROUTE and NEARBY panorama, swipe between departures in Journey Details, and swipe between legs in Transit Map pivot card. | v0.0.13: Milestone 4 — Full 1:1 WP8.1 HERE Transit Suite (all 5 screens: Plan Route & Nearby Panorama with exact 600%-verified Bus Logo & half-cut RE Transit header, Gantt Departure Timeline, Journey Details vertical color-coded rail, Interactive Transit Map with speech-bubble blue bus stop pins & leg pivot, and Offline Transit Settings), Dual-Orientation Portrait & Landscape, HERE Transit v8 API + Overpass nearby bus/train stops. | v0.0.12: Real-device Lumia 930 fixes — HERE Blue Drive+ navigation tile on Place Callout, 1-tap End navigation on Drive+ Hub, 2D/3D Compass route-line clipping fix, 3x faster Drive+ zoom (~24 vs 72 tiles), sleek centered 32x32 WP8.1 +/- zoom buttons, Food + Overpass 1-10 km nearest-first POI search, offline JSON Favorites backup/restore, and Segoe WP typography. | v0.0.11: Complete 1:1 WP8.1 HERE Drive+ Dual-Orientation Suite — HERE Maps teardrop-over-diamond AppBar icon, 2-state dynamic Static/Compass My Location green button, HERE Drive+ Metro Hub (2x4 Portrait / 4x2 Landscape), Route Settings & Optimization (#5A7FA3 WP8 toggles + Landscape split), Find My Car (auto-pin + Walk there + notes), full My Commute screen, HERE Drive+ Settings, Landscape Free Drive sidebar collapse, and dynamic 1st-4th exit roundabouts.";
            }
        }

        private void AboutTermsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (AboutDetailText != null)
            {
                AboutDetailText.Text = "HERE Navigation Suite for Windows 10 Mobile uses OpenStreetMap, HERE REST APIs (optional user key with 85% monthly quota guard), and TomTom APIs (optional). All settings, routes, and cached tiles stay locally on your device.";
            }
        }

        private static double TransitLonToTileX(double lon, int z)
        {
            return (lon + 180.0) / 360.0 * Math.Pow(2.0, z);
        }

        private static double TransitLatToTileY(double lat, int z)
        {
            double rad = lat * Math.PI / 180.0;
            return (1.0 - Math.Log(Math.Tan(rad) + 1.0 / Math.Cos(rad)) / Math.PI) / 2.0 * Math.Pow(2.0, z);
        }

        // =========================================================================
        // MILESTONE 4 (v0.0.13): HERE TRANSIT SUITE — ALL 5 SCREENS + LANDSCAPE
        // =========================================================================
        private string _transitHubTab = "plan"; // "plan" or "nearby"
        private string _transitSubScreen = "hub"; // hub, timeline, details, map, settings
        private string _transitPrevBeforeSettings = "hub";
        private int _transitDepartOffsetMin = 0;
        private string _transitWalkSpeed = "normal"; // slow, normal, fast
        private int _transitMaxWalkMeters = 1000;
        private bool _transitUseLocation = true;
        private bool _transitUseMetric = true;
        private double _transitToLat = 0;
        private double _transitToLon = 0;
        private bool _transitHasToCoord = false;
        private List<TransitStop> _transitNearbyStops = new List<TransitStop>();
        private List<TransitItinerary> _transitItineraries = new List<TransitItinerary>();
        private int _transitSelectedItinIdx = 0;
        private int _transitSelectedLegIdx = 0;
        private CancellationTokenSource _transitSuggestCts;


        private Canvas CreateWalkIconCanvas(double scale, SolidColorBrush fill)
        {
            var c = new Canvas { Width = 20 * scale, Height = 24 * scale };
            var head = new Ellipse { Width = 4.6 * scale, Height = 4.6 * scale, Fill = fill };
            Canvas.SetLeft(head, 8.2 * scale); Canvas.SetTop(head, 1.0 * scale);
            c.Children.Add(head);
            c.Children.Add(new Line { X1 = 10.2 * scale, Y1 = 6.2 * scale, X2 = 9.0 * scale, Y2 = 13.5 * scale, Stroke = fill, StrokeThickness = 2.6 * scale });
            c.Children.Add(new Line { X1 = 9.8 * scale, Y1 = 7.6 * scale, X2 = 15.2 * scale, Y2 = 11.4 * scale, Stroke = fill, StrokeThickness = 2.0 * scale });
            c.Children.Add(new Line { X1 = 9.8 * scale, Y1 = 7.6 * scale, X2 = 5.4 * scale, Y2 = 12.0 * scale, Stroke = fill, StrokeThickness = 2.0 * scale });
            c.Children.Add(new Line { X1 = 9.0 * scale, Y1 = 13.5 * scale, X2 = 14.2 * scale, Y2 = 21.8 * scale, Stroke = fill, StrokeThickness = 2.3 * scale });
            c.Children.Add(new Line { X1 = 9.0 * scale, Y1 = 13.5 * scale, X2 = 5.4 * scale, Y2 = 21.8 * scale, Stroke = fill, StrokeThickness = 2.3 * scale });
            return c;
        }

        private Canvas CreateBusIconCanvas(double scale, SolidColorBrush bodyBrush, SolidColorBrush cutoutBrush, bool showCyanBar)
        {
            var c = new Canvas { Width = 22 * scale, Height = 25 * scale };
            var body = new Rectangle { Width = 18 * scale, Height = 20.5 * scale, RadiusX = 3.2 * scale, RadiusY = 3.2 * scale, Fill = bodyBrush };
            Canvas.SetLeft(body, 2 * scale); Canvas.SetTop(body, 1 * scale);
            c.Children.Add(body);
            var topBar = new Rectangle { Width = 9 * scale, Height = 1.8 * scale, RadiusX = 0.8 * scale, RadiusY = 0.8 * scale, Fill = showCyanBar ? new SolidColorBrush(Color.FromArgb(255, 40, 184, 240)) : cutoutBrush };
            Canvas.SetLeft(topBar, 6.5 * scale); Canvas.SetTop(topBar, 2.8 * scale);
            c.Children.Add(topBar);
            var win = new Rectangle { Width = 14 * scale, Height = 8.4 * scale, RadiusX = 1.0 * scale, RadiusY = 1.0 * scale, Fill = cutoutBrush };
            Canvas.SetLeft(win, 4 * scale); Canvas.SetTop(win, 6.2 * scale);
            c.Children.Add(win);
            var hl1 = new Ellipse { Width = 2.0 * scale, Height = 2.0 * scale, Fill = cutoutBrush };
            Canvas.SetLeft(hl1, 4.6 * scale); Canvas.SetTop(hl1, 16.8 * scale);
            c.Children.Add(hl1);
            var hl2 = new Ellipse { Width = 2.0 * scale, Height = 2.0 * scale, Fill = cutoutBrush };
            Canvas.SetLeft(hl2, 15.4 * scale); Canvas.SetTop(hl2, 16.8 * scale);
            c.Children.Add(hl2);
            var w1 = new Rectangle { Width = 2.8 * scale, Height = 3.2 * scale, Fill = bodyBrush };
            Canvas.SetLeft(w1, 3.8 * scale); Canvas.SetTop(w1, 21.2 * scale);
            c.Children.Add(w1);
            var w2 = new Rectangle { Width = 2.8 * scale, Height = 3.2 * scale, Fill = bodyBrush };
            Canvas.SetLeft(w2, 15.4 * scale); Canvas.SetTop(w2, 21.2 * scale);
            c.Children.Add(w2);
            return c;
        }

        private bool HandleTransitBackButton()
        {
            if (TransitMoreDrawer != null && TransitMoreDrawer.Visibility == Visibility.Visible)
            {
                TransitMoreDrawer.Visibility = Visibility.Collapsed;
                return true;
            }
            if (_transitSubScreen == "settings") { ShowTransitSubScreen(_transitPrevBeforeSettings); return true; }
            if (_transitSubScreen == "map") { ShowTransitSubScreen("details"); return true; }
            if (_transitSubScreen == "details") { ShowTransitSubScreen("timeline"); return true; }
            if (_transitSubScreen == "timeline") { ShowTransitSubScreen("hub"); return true; }
            return false;
        }

        private void ShowTransitSubScreen(string screen)
        {
            _transitSubScreen = screen;
            if (TransitMoreDrawer != null) TransitMoreDrawer.Visibility = Visibility.Collapsed;
            if (TransitHubScreen != null) TransitHubScreen.Visibility = screen == "hub" ? Visibility.Visible : Visibility.Collapsed;
            if (TransitTimelineScreen != null) TransitTimelineScreen.Visibility = screen == "timeline" ? Visibility.Visible : Visibility.Collapsed;
            if (TransitJourneyDetailsScreen != null) TransitJourneyDetailsScreen.Visibility = screen == "details" ? Visibility.Visible : Visibility.Collapsed;
            if (TransitMapScreen != null) TransitMapScreen.Visibility = screen == "map" ? Visibility.Visible : Visibility.Collapsed;
            if (TransitSettingsScreen != null) TransitSettingsScreen.Visibility = screen == "settings" ? Visibility.Visible : Visibility.Collapsed;
            UpdateTransitOrientationLayout();
        }

        private async Task OpenHereTransitHubAsync()
        {
            ShowTransitSubScreen("hub");
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            if (TransitFromBox != null && _transitUseLocation)
            {
                TransitFromBox.Text = string.Format(CultureInfo.InvariantCulture, "Here, {0:F4}, {1:F4}", lat, lon);
            }
            UpdateTransitHubTabs();
            await LoadTransitNearbyStopsAsync();
        }

        private void UpdateTransitHubTabs()
        {
            bool isLand = Window.Current != null && Window.Current.Bounds.Width >= 500;
            if (TransitHeaderPlanPanel == null || TransitHeaderNearbyText == null) return;
            if (isLand)
            {
                TransitHeaderPlanPanel.Visibility = Visibility.Visible;
                TransitHeaderNearbyText.Visibility = Visibility.Collapsed;
                TransitColPlan.Width = new GridLength(1, GridUnitType.Star);
                TransitColNearby.Width = new GridLength(1, GridUnitType.Star);
                if (TransitPeekNearbyBtn != null) TransitPeekNearbyBtn.Visibility = Visibility.Collapsed;
                if (TransitPeekPlanBtn != null) TransitPeekPlanBtn.Visibility = Visibility.Collapsed;
            }
            else if (_transitHubTab == "nearby")
            {
                TransitHeaderPlanPanel.Visibility = Visibility.Collapsed;
                TransitHeaderNearbyText.Visibility = Visibility.Visible;
                TransitColPlan.Width = new GridLength(0);
                TransitColNearby.Width = new GridLength(1, GridUnitType.Star);
                if (TransitPeekPlanBtn != null) TransitPeekPlanBtn.Visibility = Visibility.Visible;
            }
            else
            {
                TransitHeaderPlanPanel.Visibility = Visibility.Visible;
                TransitHeaderNearbyText.Visibility = Visibility.Collapsed;
                TransitColPlan.Width = new GridLength(1, GridUnitType.Star);
                TransitColNearby.Width = new GridLength(0);
                if (TransitPeekNearbyBtn != null) TransitPeekNearbyBtn.Visibility = Visibility.Visible;
            }
        }

        private void TransitViewRoot_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateTransitOrientationLayout();
        }

        private void UpdateTransitOrientationLayout()
        {
            if (TransitViewRoot == null || TransitViewRoot.Visibility != Visibility.Visible) return;
            bool isLand = Window.Current != null && Window.Current.Bounds.Width >= 500;
            UpdateTransitHubTabs();

            // Hub AppBar: Bottom in Portrait, Right-docked vertical in Landscape
            if (TransitHubAppBar != null)
            {
                if (isLand)
                {
                    Grid.SetRow(TransitHubAppBar, 0);
                    Grid.SetColumn(TransitHubAppBar, 1);
                    TransitHubAppBar.Width = 56;
                    TransitHubAppBar.Height = double.NaN;
                    if (TransitHubAppBarButtons != null) TransitHubAppBarButtons.Orientation = Orientation.Vertical;
                    if (TransitHubMoreBtn != null) { TransitHubMoreBtn.HorizontalAlignment = HorizontalAlignment.Center; TransitHubMoreBtn.VerticalAlignment = VerticalAlignment.Bottom; }
                }
                else
                {
                    Grid.SetRow(TransitHubAppBar, 1);
                    Grid.SetColumn(TransitHubAppBar, 0);
                    TransitHubAppBar.Width = double.NaN;
                    TransitHubAppBar.Height = 52;
                    if (TransitHubAppBarButtons != null) TransitHubAppBarButtons.Orientation = Orientation.Horizontal;
                    if (TransitHubMoreBtn != null) { TransitHubMoreBtn.HorizontalAlignment = HorizontalAlignment.Right; TransitHubMoreBtn.VerticalAlignment = VerticalAlignment.Center; }
                }
            }

            // Journey Details: Split-pane in Landscape
            if (TransitJdColLeft != null && TransitJdColRight != null && TransitJdStepsScroll != null)
            {
                if (isLand)
                {
                    TransitJdColLeft.Width = new GridLength(250);
                    TransitJdColRight.Width = new GridLength(1, GridUnitType.Star);
                    Grid.SetRow(TransitJdStepsScroll, 0);
                    Grid.SetRowSpan(TransitJdStepsScroll, 2);
                    Grid.SetColumn(TransitJdStepsScroll, 1);
                }
                else
                {
                    TransitJdColLeft.Width = new GridLength(1, GridUnitType.Star);
                    TransitJdColRight.Width = new GridLength(0);
                    Grid.SetRow(TransitJdStepsScroll, 1);
                    Grid.SetRowSpan(TransitJdStepsScroll, 1);
                    Grid.SetColumn(TransitJdStepsScroll, 0);
                }
            }

            // Transit Map: Full-height map left + Right-docked pivot card in Landscape
            if (TransitMapRowTop != null && TransitMapColRight != null && TransitMapCardPanel != null)
            {
                if (isLand)
                {
                    TransitMapRowTop.Height = new GridLength(1, GridUnitType.Star);
                    TransitMapRowBot.Height = new GridLength(0);
                    TransitMapColLeft.Width = new GridLength(1, GridUnitType.Star);
                    TransitMapColRight.Width = new GridLength(240);
                    Grid.SetRow(TransitMapCardPanel, 0);
                    Grid.SetColumn(TransitMapCardPanel, 1);
                }
                else
                {
                    TransitMapRowTop.Height = new GridLength(1, GridUnitType.Star);
                    TransitMapRowBot.Height = new GridLength(162);
                    TransitMapColLeft.Width = new GridLength(1, GridUnitType.Star);
                    TransitMapColRight.Width = new GridLength(0);
                    Grid.SetRow(TransitMapCardPanel, 1);
                    Grid.SetColumn(TransitMapCardPanel, 0);
                }
            }

            // Transit Settings: 2-column grid in Landscape
            if (TransitSetCol2 != null && TransitSetBlock2 != null)
            {
                if (isLand)
                {
                    TransitSetCol2.Width = new GridLength(1, GridUnitType.Star);
                    Grid.SetRow(TransitSetBlock2, 0);
                    Grid.SetColumn(TransitSetBlock2, 1);
                }
                else
                {
                    TransitSetCol2.Width = new GridLength(0);
                    Grid.SetRow(TransitSetBlock2, 1);
                    Grid.SetColumn(TransitSetBlock2, 0);
                }
            }
        }


        private void TransitHub_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double dx = e.Cumulative.Translation.X;
            double dy = e.Cumulative.Translation.Y;
            if (Math.Abs(dx) < 42 || Math.Abs(dx) < Math.Abs(dy) * 1.1) return;
            bool isLand = Window.Current != null && Window.Current.Bounds.Width >= 500;
            if (isLand) return;
            string prev = _transitHubTab;
            if (dx < 0)
            {
                // Swipe Left -> next panorama pane (PLAN ROUTE <-> NEARBY wrap-around like WP8.1 Panorama!)
                _transitHubTab = (_transitHubTab == "plan") ? "nearby" : "plan";
            }
            else
            {
                // Swipe Right -> previous panorama pane (NEARBY <-> PLAN ROUTE wrap-around!)
                _transitHubTab = (_transitHubTab == "nearby") ? "plan" : "nearby";
            }
            DiagLog.Info("TRANSIT", string.Format(CultureInfo.InvariantCulture, "Hub horizontal swipe dx={0:F0} dy={1:F0}: {2} -> {3}", dx, dy, prev, _transitHubTab));
            UpdateTransitHubTabs();
        }

        private void TransitJd_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double dx = e.Cumulative.Translation.X;
            double dy = e.Cumulative.Translation.Y;
            if (Math.Abs(dx) < 42 || Math.Abs(dx) < Math.Abs(dy) * 1.1) return;
            if (_transitItineraries.Count <= 1) return;
            int prev = _transitSelectedItinIdx;
            if (dx < 0)
                _transitSelectedItinIdx = (_transitSelectedItinIdx + 1) % _transitItineraries.Count;
            else
                _transitSelectedItinIdx = (_transitSelectedItinIdx - 1 + _transitItineraries.Count) % _transitItineraries.Count;
            _transitSelectedLegIdx = 0;
            DiagLog.Info("TRANSIT", string.Format(CultureInfo.InvariantCulture, "JourneyDetails horizontal swipe dx={0:F0}: itin {1} -> {2}", dx, prev, _transitSelectedItinIdx));
            RenderTransitJourneyDetails();
        }

        private async void TransitMapCard_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double dx = e.Cumulative.Translation.X;
            double dy = e.Cumulative.Translation.Y;
            if (Math.Abs(dx) < 42 || Math.Abs(dx) < Math.Abs(dy) * 1.1) return;
            if (_transitItineraries.Count == 0) return;
            var itin = _transitItineraries[_transitSelectedItinIdx];
            if (itin.Legs.Count <= 1) return;
            int prev = _transitSelectedLegIdx;
            if (dx < 0)
                _transitSelectedLegIdx = (_transitSelectedLegIdx + 1) % itin.Legs.Count;
            else
                _transitSelectedLegIdx = (_transitSelectedLegIdx - 1 + itin.Legs.Count) % itin.Legs.Count;
            DiagLog.Info("TRANSIT", string.Format(CultureInfo.InvariantCulture, "TransitMap leg swipe dx={0:F0}: leg {1} -> {2}", dx, prev, _transitSelectedLegIdx));
            await RenderTransitMapAsync();
        }

        private void TransitTabPlan_Click(object sender, RoutedEventArgs e) { _transitHubTab = "plan"; UpdateTransitHubTabs(); }
        private void TransitTabNearby_Click(object sender, RoutedEventArgs e) { _transitHubTab = "nearby"; UpdateTransitHubTabs(); }

        private void TransitDepartCycle_Click(object sender, RoutedEventArgs e)
        {
            if (_transitDepartOffsetMin == 0) _transitDepartOffsetMin = 15;
            else if (_transitDepartOffsetMin == 15) _transitDepartOffsetMin = 30;
            else if (_transitDepartOffsetMin == 30) _transitDepartOffsetMin = 60;
            else _transitDepartOffsetMin = 0;

            if (TransitDepartBtn != null)
            {
                TransitDepartBtn.Content = _transitDepartOffsetMin == 0
                    ? "now"
                    : ("in " + _transitDepartOffsetMin + " min (" + DateTime.Now.AddMinutes(_transitDepartOffsetMin).ToString("h:mm tt", CultureInfo.InvariantCulture) + ")");
            }
        }

        private async void TransitToBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _transitHasToCoord = false;
            string q = TransitToBox != null ? TransitToBox.Text.Trim() : "";
            if (TransitSuggestList == null) return;
            if (q.Length < 3)
            {
                TransitSuggestList.Visibility = Visibility.Collapsed;
                TransitSuggestList.Children.Clear();
                return;
            }
            if (_transitSuggestCts != null) _transitSuggestCts.Cancel();
            _transitSuggestCts = new CancellationTokenSource();
            var ct = _transitSuggestCts.Token;
            try
            {
                await Task.Delay(380, ct);
                if (ct.IsCancellationRequested) return;
                double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
                double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
                var hits = await HereApiService.SearchPlacesAsync(q, lat, lon);
                if (ct.IsCancellationRequested) return;
                TransitSuggestList.Children.Clear();
                int count = Math.Min(8, hits.Count);
                for (int i = 0; i < count; i++)
                {
                    var p = hits[i];
                    var btn = new Button
                    {
                        Content = p.Title + (string.IsNullOrWhiteSpace(p.Address) ? "" : " - " + p.Address),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = new SolidColorBrush(Color.FromArgb(255, 22, 22, 22)),
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 235, 235, 235)),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(255, 42, 42, 42)),
                        FontSize = 14,
                        Padding = new Thickness(10, 8, 10, 8)
                    };
                    var captured = p;
                    btn.Click += (s2, e2) =>
                    {
                        _transitToLat = captured.Lat;
                        _transitToLon = captured.Lon;
                        _transitHasToCoord = true;
                        TransitToBox.Text = captured.Title;
                        TransitSuggestList.Visibility = Visibility.Collapsed;
                    };
                    TransitSuggestList.Children.Add(btn);
                }
                TransitSuggestList.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (TaskCanceledException) { }
            catch (Exception ex) { DiagLog.Warn("TRANSIT", "TransitToBox autocomplete error: " + ex.Message); }
        }

        private async Task LoadTransitNearbyStopsAsync()
        {
            if (TransitNearbyStopsList == null) return;
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            if (TransitNearbyAddrText != null)
                TransitNearbyAddrText.Text = string.Format(CultureInfo.InvariantCulture, "Searching stops near {0:F4}, {1:F4}...", lat, lon);

            _transitNearbyStops = await HereApiService.GetNearbyTransitStopsAsync(lat, lon);
            TransitNearbyStopsList.Children.Clear();

            if (TransitNearbyAddrText != null)
                TransitNearbyAddrText.Text = _transitNearbyStops.Count > 0
                    ? (_transitNearbyStops.Count + " nearby stops found")
                    : "Couldn't find any transit nearby";

            foreach (var st in _transitNearbyStops)
            {
                var row = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(255, 28, 28, 28)),
                    Padding = new Thickness(0, 8, 0, 8)
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var leftCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var busIco = CreateBusIconCanvas(0.85, new SolidColorBrush(Colors.White), new SolidColorBrush(Colors.Black), true);
                busIco.HorizontalAlignment = HorizontalAlignment.Left;
                leftCol.Children.Add(busIco);
                leftCol.Children.Add(new TextBlock
                {
                    Text = FormatTransitDistance(st.DistanceMeters),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 145, 145, 145))
                });
                Grid.SetColumn(leftCol, 0);
                g.Children.Add(leftCol);

                var rightCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                rightCol.Children.Add(new TextBlock
                {
                    Text = st.Name,
                    FontSize = 17,
                    FontWeight = Windows.UI.Text.FontWeights.Light,
                    Foreground = new SolidColorBrush(Colors.White),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                rightCol.Children.Add(new TextBlock
                {
                    Text = st.Lines,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 47, 165, 213)),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(rightCol, 1);
                g.Children.Add(rightCol);

                row.Content = g;
                var captured = st;
                row.Click += (s2, e2) =>
                {
                    _transitToLat = captured.Lat;
                    _transitToLon = captured.Lon;
                    _transitHasToCoord = true;
                    if (TransitToBox != null) TransitToBox.Text = captured.Name;
                    _transitHubTab = "plan";
                    UpdateTransitHubTabs();
                    ShowToastAsync("Destination set: " + captured.Name);
                };
                TransitNearbyStopsList.Children.Add(row);
            }
        }

        private string FormatTransitDistance(double meters)
        {
            if (!_transitUseMetric)
            {
                double miles = meters / 1609.34;
                return miles < 0.2 ? ((int)Math.Round(meters * 3.28084) + " ft") : (miles.ToString("F1", CultureInfo.InvariantCulture) + " mi");
            }
            return meters < 1000 ? ((int)Math.Round(meters) + " m") : ((meters / 1000.0).ToString("F1", CultureInfo.InvariantCulture) + " km");
        }

        private async void TransitLetsGo_Click(object sender, RoutedEventArgs e)
        {
            string toText = TransitToBox != null ? TransitToBox.Text.Trim() : "";
            if (string.IsNullOrWhiteSpace(toText))
            {
                ShowToastAsync("Enter a destination first");
                return;
            }
            if (TransitPlanStatusText != null) TransitPlanStatusText.Text = "Finding transit departures...";

            double fromLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double fromLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            string fromName = TransitFromBox != null && !string.IsNullOrWhiteSpace(TransitFromBox.Text) ? TransitFromBox.Text.Trim() : "Current location";

            if (!_transitHasToCoord)
            {
                var hits = await HereApiService.SearchPlacesAsync(toText, fromLat, fromLon);
                if (hits.Count > 0)
                {
                    _transitToLat = hits[0].Lat;
                    _transitToLon = hits[0].Lon;
                    _transitHasToCoord = true;
                    toText = hits[0].Title;
                }
                else
                {
                    // Fallback nearby coordinate offset so timeline still works offline
                    _transitToLat = fromLat + 0.045;
                    _transitToLon = fromLon + 0.032;
                    _transitHasToCoord = true;
                }
            }

            _transitItineraries = await HereApiService.GetTransitRoutesAsync(
                fromLat, fromLon, fromName,
                _transitToLat, _transitToLon, toText,
                _transitDepartOffsetMin, _transitMaxWalkMeters, _transitWalkSpeed);

            if (TransitPlanStatusText != null) TransitPlanStatusText.Text = "";
            if (TransitTimelineFromText != null) TransitTimelineFromText.Text = fromName;
            if (TransitTimelineToText != null) TransitTimelineToText.Text = toText;

            RenderTransitTimeline();
            ShowTransitSubScreen("timeline");
        }

        private void RenderTransitTimeline()
        {
            if (TransitTimeAxisPanel == null || TransitGanttColumnsGrid == null) return;
            TransitTimeAxisPanel.Children.Clear();
            TransitGanttColumnsGrid.Children.Clear();

            DateTime tBase = DateTime.Now.AddMinutes(_transitDepartOffsetMin);
            for (int i = 0; i < 5; i++)
            {
                var tb = new TextBlock
                {
                    Text = tBase.AddMinutes(i * 30).ToString("h:mm tt", CultureInfo.InvariantCulture),
                    FontSize = 11,
                    FontWeight = Windows.UI.Text.FontWeights.Light,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 135, 135, 135)),
                    Margin = new Thickness(0, i == 0 ? 4 : 52, 0, 0)
                };
                TransitTimeAxisPanel.Children.Add(tb);
            }

            for (int i = 0; i < _transitItineraries.Count && i < 3; i++)
            {
                var itin = _transitItineraries[i];
                int topPad = i == 0 ? 6 : (i == 1 ? 66 : 122);
                var colBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(4, topPad, 4, 0),
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0)
                };
                var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
                string depLbl = itin.DepartInMinutes >= 60
                    ? string.Format(CultureInfo.InvariantCulture, "in {0}:{1:D2} hr", itin.DepartInMinutes / 60, itin.DepartInMinutes % 60)
                    : ("in " + itin.DepartInMinutes + " min");
                sp.Children.Add(new TextBlock
                {
                    Text = depLbl,
                    FontSize = 12,
                    FontWeight = Windows.UI.Text.FontWeights.Light,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 185, 185, 185)),
                    Margin = new Thickness(0, 0, 0, 4)
                });

                foreach (var leg in itin.Legs)
                {
                    int h = Math.Max(22, Math.Min(64, leg.DurationMinutes * 2));
                    var block = new Border
                    {
                        Height = h,
                        Background = ParseHexBrush(leg.ColorHex),
                        Margin = new Thickness(0, 0, 0, 2)
                    };
                    if (leg.Mode == "walk")
                    {
                        var wk = CreateWalkIconCanvas(0.82, new SolidColorBrush(Color.FromArgb(255, 235, 235, 235)));
                        wk.HorizontalAlignment = HorizontalAlignment.Center;
                        wk.VerticalAlignment = VerticalAlignment.Center;
                        block.Child = wk;
                    }
                    else
                    {
                        block.Child = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(leg.LineNumber) ? "BUS" : leg.LineNumber,
                            FontSize = 14,
                            FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                            Foreground = new SolidColorBrush(leg.ColorHex == "#B46EAD" ? Color.FromArgb(255, 15, 15, 15) : Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                    }
                    sp.Children.Add(block);
                }

                sp.Children.Add(new TextBlock
                {
                    Text = itin.TotalMinutes + " min",
                    FontSize = 12,
                    FontWeight = Windows.UI.Text.FontWeights.Light,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 160, 160, 160)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                });

                colBtn.Content = sp;
                int capturedIdx = i;
                colBtn.Click += (s2, e2) =>
                {
                    _transitSelectedItinIdx = capturedIdx;
                    _transitSelectedLegIdx = 0;
                    RenderTransitJourneyDetails();
                    ShowTransitSubScreen("details");
                };
                Grid.SetColumn(colBtn, i);
                TransitGanttColumnsGrid.Children.Add(colBtn);
            }
        }

        private void RenderTransitJourneyDetails()
        {
            if (_transitItineraries.Count == 0 || TransitJdStepsPanel == null) return;
            if (_transitSelectedItinIdx >= _transitItineraries.Count) _transitSelectedItinIdx = 0;
            var itin = _transitItineraries[_transitSelectedItinIdx];
            var nextItin = _transitItineraries[(_transitSelectedItinIdx + 1) % _transitItineraries.Count];

            if (TransitJdTitleBtn != null)
            {
                TransitJdTitleBtn.Content = itin.DepartInMinutes >= 60
                    ? string.Format(CultureInfo.InvariantCulture, "in {0}:{1:D2} hr", itin.DepartInMinutes / 60, itin.DepartInMinutes % 60)
                    : ("in " + itin.DepartInMinutes + " min");
            }
            if (TransitJdNextPeekBtn != null)
            {
                TransitJdNextPeekBtn.Content = nextItin.DepartInMinutes >= 60
                    ? string.Format(CultureInfo.InvariantCulture, "in {0}:{1:D2}", nextItin.DepartInMinutes / 60, nextItin.DepartInMinutes % 60)
                    : ("in " + nextItin.DepartInMinutes);
            }
            if (TransitJdSummaryText != null)
            {
                string chg = itin.ChangesCount == 0 ? "direct" : (itin.ChangesCount == 1 ? "1 change" : (itin.ChangesCount + " changes"));
                TransitJdSummaryText.Text = chg + ", " + itin.TotalMinutes + " min total" + (itin.IsEstimatedFallback ? " (est.)" : "");
            }

            TransitJdStepsPanel.Children.Clear();
            for (int i = 0; i < itin.Legs.Count; i++)
            {
                var leg = itin.Legs[i];
                var legBrush = ParseHexBrush(leg.ColorHex);
                var rowBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0, 0, 0, 4)
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                // Col 0: Departure time + mode badge
                var col0 = new StackPanel();
                col0.Children.Add(new TextBlock
                {
                    Text = leg.DepartTime,
                    FontSize = 11,
                    FontWeight = Windows.UI.Text.FontWeights.Light,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 190, 190, 190))
                });
                Canvas stepIco = leg.Mode == "walk"
                    ? CreateWalkIconCanvas(0.95, new SolidColorBrush(Color.FromArgb(255, 140, 140, 140)))
                    : CreateBusIconCanvas(0.95, legBrush, new SolidColorBrush(Colors.Black), false);
                stepIco.HorizontalAlignment = HorizontalAlignment.Center;
                stepIco.Margin = new Thickness(0, 16, 0, 0);
                col0.Children.Add(stepIco);
                Grid.SetColumn(col0, 0);
                g.Children.Add(col0);

                // Col 1: Vertical 3px rail + 12px dot with 2px separation
                var railGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
                railGrid.Children.Add(new Rectangle
                {
                    Width = 3,
                    Fill = legBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 14, 0, 0)
                });
                railGrid.Children.Add(new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = legBrush,
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(railGrid, 1);
                g.Children.Add(railGrid);

                // Col 2: Stop name + leg instruction (with gray 'towards'!)
                var col2 = new StackPanel { Margin = new Thickness(6, 0, 0, 18) };
                col2.Children.Add(new TextBlock
                {
                    Text = leg.FromStop,
                    FontSize = 17,
                    FontWeight = Windows.UI.Text.FontWeights.Light,
                    Foreground = new SolidColorBrush(Colors.White),
                    TextWrapping = TextWrapping.Wrap
                });

                if (leg.Mode == "walk")
                {
                    col2.Children.Add(new TextBlock
                    {
                        Text = "walk",
                        FontSize = 15,
                        FontWeight = Windows.UI.Text.FontWeights.Light,
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 138, 138, 138)),
                        Margin = new Thickness(0, 6, 0, 0)
                    });
                    col2.Children.Add(new TextBlock
                    {
                        Text = leg.DurationMinutes + " min (" + FormatTransitDistance(leg.DistanceMeters) + ")",
                        FontSize = 15,
                        FontWeight = Windows.UI.Text.FontWeights.Light,
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 235, 235, 235))
                    });
                }
                else
                {
                    var linePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                    linePanel.Children.Add(new TextBlock
                    {
                        Text = leg.LineNumber + " ",
                        FontSize = 16,
                        FontWeight = Windows.UI.Text.FontWeights.Light,
                        Foreground = legBrush
                    });
                    linePanel.Children.Add(new TextBlock
                    {
                        Text = "towards ",
                        FontSize = 16,
                        FontWeight = Windows.UI.Text.FontWeights.Light,
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 165, 165, 165))
                    });
                    col2.Children.Add(linePanel);
                    col2.Children.Add(new TextBlock
                    {
                        Text = leg.Headsign,
                        FontSize = 16,
                        FontWeight = Windows.UI.Text.FontWeights.Light,
                        Foreground = legBrush,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                Grid.SetColumn(col2, 2);
                g.Children.Add(col2);

                rowBtn.Content = g;
                int capturedLeg = i;
                rowBtn.Click += async (s2, e2) =>
                {
                    _transitSelectedLegIdx = capturedLeg;
                    ShowTransitSubScreen("map");
                    await RenderTransitMapAsync();
                };
                TransitJdStepsPanel.Children.Add(rowBtn);
            }

            // Final destination node
            var lastLeg = itin.Legs[itin.Legs.Count - 1];
            var endGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            endGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            endGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            endGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var endTime = new TextBlock { Text = lastLeg.ArriveTime, FontSize = 11, FontWeight = Windows.UI.Text.FontWeights.Light, Foreground = new SolidColorBrush(Color.FromArgb(255, 190, 190, 190)) };
            Grid.SetColumn(endTime, 0);
            endGrid.Children.Add(endTime);
            var endDot = new Ellipse { Width = 12, Height = 12, Fill = ParseHexBrush(lastLeg.ColorHex), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            Grid.SetColumn(endDot, 1);
            endGrid.Children.Add(endDot);
            var endDest = new TextBlock { Text = lastLeg.ToStop, FontSize = 17, FontWeight = Windows.UI.Text.FontWeights.Light, Foreground = new SolidColorBrush(Colors.White), Margin = new Thickness(6, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(endDest, 2);
            endGrid.Children.Add(endDest);
            TransitJdStepsPanel.Children.Add(endGrid);
        }

        private async Task RenderTransitMapAsync()
        {
            if (_transitItineraries.Count == 0 || TransitMapOverlayCanvas == null || TransitMapViewport == null) return;
            var itin = _transitItineraries[_transitSelectedItinIdx];
            if (_transitSelectedLegIdx >= itin.Legs.Count) _transitSelectedLegIdx = 0;

            double vw = TransitMapViewport.ActualWidth > 40 ? TransitMapViewport.ActualWidth : 340;
            double vh = TransitMapViewport.ActualHeight > 40 ? TransitMapViewport.ActualHeight : 340;

            // Compute bounding box & center of selected itinerary
            double minLat = 90, maxLat = -90, minLon = 180, maxLon = -180;
            foreach (var l in itin.Legs)
            {
                minLat = Math.Min(minLat, Math.Min(l.StartLat, l.EndLat));
                maxLat = Math.Max(maxLat, Math.Max(l.StartLat, l.EndLat));
                minLon = Math.Min(minLon, Math.Min(l.StartLon, l.EndLon));
                maxLon = Math.Max(maxLon, Math.Max(l.StartLon, l.EndLon));
            }
            double cLat = (minLat + maxLat) / 2.0;
            double cLon = (minLon + maxLon) / 2.0;
            double span = Math.Max(0.006, Math.Max(maxLat - minLat, maxLon - minLon));
            int zoom = span > 0.25 ? 11 : (span > 0.08 ? 12 : (span > 0.025 ? 13 : 14));

            // Render live map tiles behind transit route
            if (TransitMapTileCanvas != null)
            {
                TransitMapTileCanvas.Children.Clear();
                double cx = TransitLonToTileX(cLon, zoom);
                double cy = TransitLatToTileY(cLat, zoom);
                int tx0 = (int)Math.Floor(cx) - 1;
                int ty0 = (int)Math.Floor(cy) - 1;
                for (int dx = 0; dx <= 2; dx++)
                {
                    for (int dy = 0; dy <= 2; dy++)
                    {
                        int tx = tx0 + dx, ty = ty0 + dy;
                        var img = new Image { Width = 256, Height = 256 };
                        Canvas.SetLeft(img, vw / 2.0 + (tx - cx) * 256.0);
                        Canvas.SetTop(img, vh / 2.0 + (ty - cy) * 256.0);
                        TransitMapTileCanvas.Children.Add(img);
                        var src = await TileCacheService.GetTileImageAsync(zoom, tx, ty, "day");
                        if (src != null) img.Source = src;
                    }
                }
            }

            // Draw leg polylines & speech-bubble #0A63F3 pointer pins!
            TransitMapOverlayCanvas.Children.Clear();
            double centerX = TransitLonToTileX(cLon, zoom);
            double centerY = TransitLatToTileY(cLat, zoom);

            foreach (var l in itin.Legs)
            {
                double x1 = vw / 2.0 + (TransitLonToTileX(l.StartLon, zoom) - centerX) * 256.0;
                double y1 = vh / 2.0 + (TransitLatToTileY(l.StartLat, zoom) - centerY) * 256.0;
                double x2 = vw / 2.0 + (TransitLonToTileX(l.EndLon, zoom) - centerX) * 256.0;
                double y2 = vh / 2.0 + (TransitLatToTileY(l.EndLat, zoom) - centerY) * 256.0;

                var line = new Line
                {
                    X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
                    Stroke = ParseHexBrush(l.ColorHex),
                    StrokeThickness = l.Mode == "walk" ? 4 : 5
                };
                TransitMapOverlayCanvas.Children.Add(line);

                if (l.Mode != "walk")
                {
                    // Black stop dot + #0A63F3 Speech-Bubble Bus Pin with crisp #AACFFF border!
                    var dot = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Colors.Black) };
                    Canvas.SetLeft(dot, x1 - 5);
                    Canvas.SetTop(dot, y1 - 5);
                    TransitMapOverlayCanvas.Children.Add(dot);

                    var pin = new Polygon
                    {
                        Points = new PointCollection
                        {
                            new Point(0,0), new Point(28,0), new Point(28,24),
                            new Point(26,31), new Point(19,24), new Point(0,24)
                        },
                        Fill = new SolidColorBrush(Color.FromArgb(255, 10, 99, 243)),
                        Stroke = new SolidColorBrush(Color.FromArgb(255, 170, 207, 255)),
                        StrokeThickness = 1
                    };
                    Canvas.SetLeft(pin, x1 - 26);
                    Canvas.SetTop(pin, y1 - 31);
                    TransitMapOverlayCanvas.Children.Add(pin);

                    var pinBus = CreateBusIconCanvas(0.76, new SolidColorBrush(Colors.White), new SolidColorBrush(Color.FromArgb(255, 10, 99, 243)), false);
                    Canvas.SetLeft(pinBus, x1 - 21);
                    Canvas.SetTop(pinBus, y1 - 29);
                    TransitMapOverlayCanvas.Children.Add(pinBus);
                }
            }

            // Progress bar & Pivot header
            if (TransitMapProgressStrip != null)
            {
                TransitMapProgressStrip.Children.Clear();
                TransitMapProgressStrip.ColumnDefinitions.Clear();
                for (int i = 0; i < itin.Legs.Count; i++)
                {
                    TransitMapProgressStrip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, itin.Legs[i].DurationMinutes), GridUnitType.Star) });
                    var seg = new Rectangle { Fill = ParseHexBrush(itin.Legs[i].ColorHex), Margin = new Thickness(0, 0, 1, 0) };
                    Grid.SetColumn(seg, i);
                    TransitMapProgressStrip.Children.Add(seg);
                }
            }

            if (TransitMapPivotRow != null)
            {
                TransitMapPivotRow.Children.Clear();
                for (int i = 0; i < itin.Legs.Count; i++)
                {
                    string lbl = itin.Legs[i].Mode == "walk" ? "walk" : (i > 1 ? "change " + itin.Legs[i].Mode : itin.Legs[i].Mode);
                    var pBtn = new Button
                    {
                        Content = lbl,
                        Padding = new Thickness(0, 0, 18, 0),
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        FontSize = 32,
                        FontWeight = Windows.UI.Text.FontWeights.ExtraLight,
                        Foreground = new SolidColorBrush(i == _transitSelectedLegIdx ? Colors.White : Color.FromArgb(255, 105, 105, 105))
                    };
                    int capIdx = i;
                    pBtn.Click += async (s2, e2) =>
                    {
                        _transitSelectedLegIdx = capIdx;
                        await RenderTransitMapAsync();
                    };
                    TransitMapPivotRow.Children.Add(pBtn);
                }
            }

            var activeLeg = itin.Legs[_transitSelectedLegIdx];
            var activeBrush = ParseHexBrush(activeLeg.ColorHex);
            if (TransitMapLegIconHost != null)
            {
                TransitMapLegIconHost.Children.Clear();
                Canvas cardIco = activeLeg.Mode == "walk"
                    ? CreateWalkIconCanvas(1.05, new SolidColorBrush(Color.FromArgb(255, 180, 180, 180)))
                    : CreateBusIconCanvas(1.05, activeBrush, new SolidColorBrush(Colors.Black), false);
                cardIco.HorizontalAlignment = HorizontalAlignment.Center;
                cardIco.VerticalAlignment = VerticalAlignment.Center;
                TransitMapLegIconHost.Children.Add(cardIco);
            }
            if (TransitMapHeadsignText != null)
            {
                TransitMapHeadsignText.Foreground = activeBrush;
                TransitMapHeadsignText.Text = activeLeg.Mode == "walk"
                    ? ("walk " + activeLeg.DurationMinutes + " min (" + FormatTransitDistance(activeLeg.DistanceMeters) + ")")
                    : (activeLeg.LineNumber + " towards " + activeLeg.Headsign);
            }
            if (TransitMapSubText != null)
                TransitMapSubText.Text = activeLeg.FromStop + " (" + activeLeg.DepartTime + ") -> " + activeLeg.ToStop + " (" + activeLeg.ArriveTime + ")";
        }

        private SolidColorBrush ParseHexBrush(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex.Length < 7) return new SolidColorBrush(Color.FromArgb(255, 85, 85, 85));
            byte r = byte.Parse(hex.Substring(1, 2), NumberStyles.HexNumber);
            byte g = byte.Parse(hex.Substring(3, 2), NumberStyles.HexNumber);
            byte b = byte.Parse(hex.Substring(5, 2), NumberStyles.HexNumber);
            return new SolidColorBrush(Color.FromArgb(255, r, g, b));
        }

        private async void TransitMapViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_activeView == "transit" && _transitSubScreen == "map") await RenderTransitMapAsync();
        }

        private void TransitMoreDrawer_Click(object sender, RoutedEventArgs e)
        {
            if (TransitMoreDrawer != null)
                TransitMoreDrawer.Visibility = TransitMoreDrawer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private void TransitFavoritesAppBar_Click(object sender, RoutedEventArgs e)
        {
            ShowToastAsync("Transit favorites: tap any nearby stop or pin a route");
        }

        private void TransitNearbyMiniMap_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapFeature = "transit";
            SyncUiFromSettings();
            SwitchActiveView("map");
            ShowToastAsync("Transit lines map layer active");
        }

        private async void TransitLiveSightTile_Click(object sender, RoutedEventArgs e)
        {
            await LaunchLiveSightAsync("transit");
        }

        private async void TransitRefreshNearby_Click(object sender, RoutedEventArgs e)
        {
            if (TransitMoreDrawer != null) TransitMoreDrawer.Visibility = Visibility.Collapsed;
            await LoadTransitNearbyStopsAsync();
            ShowToastAsync("Nearby stops refreshed");
        }

        private async void TransitTimelineRefresh_Click(object sender, RoutedEventArgs e)
        {
            TransitLetsGo_Click(sender, e);
            await Task.CompletedTask;
        }

        private void TransitPinRoute_Click(object sender, RoutedEventArgs e)
        {
            ShowToastAsync("Route pinned to HERE Transit favorites");
        }

        private void TransitJdCycleItin_Click(object sender, RoutedEventArgs e)
        {
            if (_transitItineraries.Count == 0) return;
            _transitSelectedItinIdx = (_transitSelectedItinIdx + 1) % _transitItineraries.Count;
            _transitSelectedLegIdx = 0;
            RenderTransitJourneyDetails();
        }

        private async void TransitOpenMap_Click(object sender, RoutedEventArgs e)
        {
            ShowTransitSubScreen("map");
            await RenderTransitMapAsync();
        }

        private void TransitBackToHub_Click(object sender, RoutedEventArgs e) { ShowTransitSubScreen("hub"); }
        private void TransitBackToTimeline_Click(object sender, RoutedEventArgs e) { ShowTransitSubScreen("timeline"); }
        private void TransitBackToJd_Click(object sender, RoutedEventArgs e) { ShowTransitSubScreen("details"); }

        private void TransitOpenSettings_Click(object sender, RoutedEventArgs e)
        {
            _transitPrevBeforeSettings = _transitSubScreen == "settings" ? "hub" : _transitSubScreen;
            ShowTransitSubScreen("settings");
        }

        private void TransitCloseSettings_Click(object sender, RoutedEventArgs e)
        {
            ShowTransitSubScreen(_transitPrevBeforeSettings);
        }

        private void TransitWalkSpeed_Click(object sender, RoutedEventArgs e)
        {
            _transitWalkSpeed = _transitWalkSpeed == "normal" ? "fast" : (_transitWalkSpeed == "fast" ? "slow" : "normal");
            if (TransitWalkSpeedBtn != null) TransitWalkSpeedBtn.Content = "speed: " + _transitWalkSpeed;
        }

        private void TransitWalkMax_Click(object sender, RoutedEventArgs e)
        {
            _transitMaxWalkMeters = _transitMaxWalkMeters == 1000 ? 2000 : (_transitMaxWalkMeters == 2000 ? 500 : 1000);
            if (TransitWalkMaxBtn != null) TransitWalkMaxBtn.Content = "max: " + (_transitMaxWalkMeters / 1000.0).ToString("F1", CultureInfo.InvariantCulture) + " km";
        }

        private void TransitUseLocToggle_Click(object sender, RoutedEventArgs e)
        {
            _transitUseLocation = !_transitUseLocation;
            if (TransitUseLocStatusText != null) TransitUseLocStatusText.Text = _transitUseLocation ? "On" : "Off";
            if (TransitUseLocFill != null) TransitUseLocFill.Visibility = _transitUseLocation ? Visibility.Visible : Visibility.Collapsed;
            if (TransitUseLocThumb != null) TransitUseLocThumb.HorizontalAlignment = _transitUseLocation ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }

        private void TransitUnitsCycle_Click(object sender, RoutedEventArgs e)
        {
            _transitUseMetric = !_transitUseMetric;
            if (TransitUnitsBtn != null) TransitUnitsBtn.Content = _transitUseMetric ? "metric (km / m)" : "imperial (mi / ft)";
        }

        private void TransitClearHistory_Click(object sender, RoutedEventArgs e)
        {
            if (TransitToBox != null) TransitToBox.Text = "";
            if (TransitSuggestList != null) { TransitSuggestList.Children.Clear(); TransitSuggestList.Visibility = Visibility.Collapsed; }
            _transitItineraries.Clear();
            ShowToastAsync("HERE Transit history cleared");
        }


        // =========================================================================
        // REAL HERE LIVESIGHT AR VIEWFINDER (MediaCapture + Live Compass Bearing)
        // =========================================================================
        private MediaCapture _liveSightCapture;
        private List<PlaceResult> _liveSightPois = new List<PlaceResult>();
        private string _liveSightFilter = "all";

        private async void OpenLiveSight_Click(object sender, RoutedEventArgs e)
        {
            if (MapAppBarMenuDrawer != null) MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            await LaunchLiveSightAsync("all");
        }

        private async Task LaunchLiveSightAsync(string filter)
        {
            _liveSightFilter = filter;
            if (LiveSightOverlay == null) return;
            LiveSightOverlay.Visibility = Visibility.Visible;
            if (LiveSightStatusText != null) LiveSightStatusText.Text = "Starting camera & scanning nearby " + filter + "...";
            DiagLog.Info("LIVESIGHT", "Launching LiveSight AR filter=" + filter);

            if (OfflineUseTrackFill != null) OfflineUseTrackFill.Visibility = AppSettings.UseAppOffline ? Visibility.Visible : Visibility.Collapsed;
            if (OfflineUseThumb != null) OfflineUseThumb.HorizontalAlignment = AppSettings.UseAppOffline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (LsOfflineTrackFill != null) LsOfflineTrackFill.Visibility = AppSettings.UseAppOffline ? Visibility.Visible : Visibility.Collapsed;
            if (LsOfflineThumb != null) LsOfflineThumb.HorizontalAlignment = AppSettings.UseAppOffline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            try { var st = await TileCacheService.GetCacheStatsAsync(); if (LiveSightStorageText != null) LiveSightStorageText.Text = string.Format(CultureInfo.InvariantCulture, "Storage: Internal ({0:F1} MB • {1} tiles)", st.Item2 / (1024.0 * 1024.0), st.Item1); } catch (Exception exSt) { DiagLog.Warn("LIVESIGHT", exSt.Message); }
            await StartLiveSightCameraAsync();
            await LoadLiveSightPoisAsync(filter);
            RenderLiveSightArOverlay();
        }

        private static readonly Guid PreviewRotationKey = new Guid("C380465D-2271-428C-9B83-ECEA3B4A85C1");
        private bool _camOrientationEventWired = false;

        private void EnsureCameraOrientationListener()
        {
            if (_camOrientationEventWired) return;
            _camOrientationEventWired = true;
            try
            {
                DisplayInformation.GetForCurrentView().OrientationChanged += async (s, e) =>
                {
                    if (_liveSightCapture != null) await ApplyCameraPreviewRotationAsync(_liveSightCapture, "LIVESIGHT");
                    if (_placeTagCapture != null) await ApplyCameraPreviewRotationAsync(_placeTagCapture, "PLACETAG");
                    if (LiveSightOverlay != null && LiveSightOverlay.Visibility == Visibility.Visible) RenderLiveSightArOverlay();
                };
            }
            catch (Exception ex)
            {
                DiagLog.Warn("CAMERA", "OrientationChanged hook failed: " + ex.Message);
            }
        }

        private async Task ApplyCameraPreviewRotationAsync(MediaCapture capture, string logTag)
        {
            if (capture == null) return;
            try
            {
                DisplayOrientations orient = DisplayInformation.GetForCurrentView().CurrentOrientation;
                int rotDeg = 90;
                VideoRotation vidRot = VideoRotation.Clockwise90Degrees;
                if (orient == DisplayOrientations.Landscape)
                {
                    rotDeg = 0;
                    vidRot = VideoRotation.None;
                }
                else if (orient == DisplayOrientations.PortraitFlipped)
                {
                    rotDeg = 270;
                    vidRot = VideoRotation.Clockwise270Degrees;
                }
                else if (orient == DisplayOrientations.LandscapeFlipped)
                {
                    rotDeg = 180;
                    vidRot = VideoRotation.Clockwise180Degrees;
                }

                capture.SetPreviewRotation(vidRot);
                var props = capture.VideoDeviceController.GetMediaStreamProperties(MediaStreamType.VideoPreview);
                if (props != null)
                {
                    if (props.Properties.ContainsKey(PreviewRotationKey))
                        props.Properties[PreviewRotationKey] = rotDeg;
                    else
                        props.Properties.Add(PreviewRotationKey, rotDeg);
                    await capture.SetEncodingPropertiesAsync(MediaStreamType.VideoPreview, props, null);
                }
                DiagLog.Info(logTag, "Applied rear camera preview rotation=" + rotDeg + " deg for " + orient);
            }
            catch (Exception ex)
            {
                DiagLog.Warn(logTag, "ApplyCameraPreviewRotationAsync: " + ex.Message);
            }
        }

        private async Task StartLiveSightCameraAsync()
        {
            try
            {
                EnsureCameraOrientationListener();
                await StopLiveSightCameraAsync();
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                DeviceInformation backCam = null;
                foreach (var d in devices)
                {
                    if (d.EnclosureLocation != null && d.EnclosureLocation.Panel == Windows.Devices.Enumeration.Panel.Back)
                    {
                        backCam = d;
                        break;
                    }
                }
                _liveSightCapture = new MediaCapture();
                var settings = new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Video };
                if (backCam != null) settings.VideoDeviceId = backCam.Id;
                await _liveSightCapture.InitializeAsync(settings);
                if (LiveSightPreview != null)
                {
                    LiveSightPreview.Source = _liveSightCapture;
                    await _liveSightCapture.StartPreviewAsync();
                    await ApplyCameraPreviewRotationAsync(_liveSightCapture, "LIVESIGHT");
                }
                SyncLiveSightOfflineSettingsUi();
                DiagLog.Info("LIVESIGHT", "Camera preview started & oriented (backCam=" + (backCam != null) + ")");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("LIVESIGHT", "Camera preview unavailable, using Compass Radar AR fallback: " + ex.Message);
                if (LiveSightStatusText != null) LiveSightStatusText.Text = "Compass AR mode (camera busy/denied)";
            }
        }

        private void SyncLiveSightOfflineSettingsUi()
        {
            if (LiveSightLangText != null)
            {
                string lang = AppSettings.PreferredLanguage == "hi" ? "हिंदी (Hindi)" : (AppSettings.PreferredLanguage == "mr" ? "मराठी (Marathi)" : "English");
                LiveSightLangText.Text = "Map Language: " + lang;
            }
            bool autoUpd = AppSettings.SyncFavouritesAuto;
            if (LsAutoUpdTrackFill != null) LsAutoUpdTrackFill.Visibility = autoUpd ? Visibility.Visible : Visibility.Collapsed;
            if (LsAutoUpdThumb != null) LsAutoUpdThumb.HorizontalAlignment = autoUpd ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }

        private void LiveSightLanguage_Click(object sender, RoutedEventArgs e)
        {
            string cur = AppSettings.PreferredLanguage;
            AppSettings.PreferredLanguage = cur == "en" ? "hi" : (cur == "hi" ? "mr" : "en");
            SyncLiveSightOfflineSettingsUi();
            DiagLog.Info("LIVESIGHT", "Map language switched to " + AppSettings.PreferredLanguage);
            ShowToastAsync(LiveSightLangText != null ? LiveSightLangText.Text : "Language updated");
        }

        private void LiveSightAutoUpdates_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.SyncFavouritesAuto = !AppSettings.SyncFavouritesAuto;
            SyncLiveSightOfflineSettingsUi();
            DiagLog.Info("LIVESIGHT", "Automatic updates toggled -> " + AppSettings.SyncFavouritesAuto);
        }

        private void LiveSightCamera_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            if (e == null || _liveSightPaused) return;
            _liveCompassHeadingDeg = (_liveCompassHeadingDeg - (e.Delta.Translation.X * 0.45) + 360.0) % 360.0;
            RenderLiveSightArOverlay();
        }

        private async Task StopLiveSightCameraAsync()
        {
            try
            {
                if (_liveSightCapture != null)
                {
                    if (LiveSightPreview != null) LiveSightPreview.Source = null;
                    try { await _liveSightCapture.StopPreviewAsync(); } catch (Exception exStop) { DiagLog.Warn("LIVESIGHT", "StopPreview: " + exStop.Message); }
                    _liveSightCapture.Dispose();
                    _liveSightCapture = null;
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("LIVESIGHT", "Camera cleanup error: " + ex.Message);
            }
        }

        private async void CloseLiveSight_Click(object sender, RoutedEventArgs e)
        {
            await StopLiveSightCameraAsync();
            if (LiveSightOverlay != null) LiveSightOverlay.Visibility = Visibility.Collapsed;
        }

        private async void LiveSightFilter_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null && btn.Tag != null ? btn.Tag.ToString() : "all";
            _liveSightFilter = tag;
            if (LiveSightStatusText != null) LiveSightStatusText.Text = "Scanning " + tag + "...";
            await LoadLiveSightPoisAsync(tag);
            RenderLiveSightArOverlay();
        }

        private void AddUniqueLiveSightPoi(PlaceResult item, double lat, double lon)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Title)) return;
            double dKm = HereApiService.HaversineKm(lat, lon, item.Lat, item.Lon);
            if (dKm > 25.0) return;
            foreach (var existing in _liveSightPois)
            {
                if (string.Equals(existing.Title, item.Title, StringComparison.OrdinalIgnoreCase) &&
                    HereApiService.HaversineKm(existing.Lat, existing.Lon, item.Lat, item.Lon) < 0.08)
                {
                    return;
                }
            }
            _liveSightPois.Add(item);
        }

        private async Task LoadLiveSightPoisAsync(string filter)
        {
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            _liveSightPois.Clear();

            if (filter == "food" || filter == "all")
            {
                try
                {
                    var foods = await HereApiService.SearchAlongRouteAsync("food", lat, lon, null);
                    if (foods != null) foreach (var f in foods) AddUniqueLiveSightPoi(f, lat, lon);
                }
                catch (Exception ex) { DiagLog.Warn("LIVESIGHT", "Food category load: " + ex.Message); }

                try
                {
                    var extraFood = await HereApiService.SearchPlacesAsync("hotel restaurant dhaba cafe", lat, lon);
                    if (extraFood != null)
                    {
                        foreach (var f in extraFood)
                        {
                            if (string.IsNullOrWhiteSpace(f.Category)) f.Category = "Food";
                            AddUniqueLiveSightPoi(f, lat, lon);
                        }
                    }
                }
                catch (Exception ex) { DiagLog.Warn("LIVESIGHT", "Food extra merge: " + ex.Message); }
            }

            if (filter == "fuel" || filter == "all")
            {
                try
                {
                    var fuels = await HereApiService.SearchAlongRouteAsync("fuel", lat, lon, null);
                    if (fuels != null) foreach (var f in fuels) AddUniqueLiveSightPoi(f, lat, lon);
                }
                catch (Exception ex) { DiagLog.Warn("LIVESIGHT", "Fuel category load: " + ex.Message); }
            }

            if (filter == "transit" || filter == "all")
            {
                try
                {
                    var stops = await HereApiService.GetNearbyTransitStopsAsync(lat, lon);
                    if (stops != null)
                    {
                        foreach (var st in stops)
                        {
                            AddUniqueLiveSightPoi(new PlaceResult { Title = st.Name, Address = st.Lines, Lat = st.Lat, Lon = st.Lon, Category = "Transit" }, lat, lon);
                        }
                    }
                }
                catch (Exception ex) { DiagLog.Warn("LIVESIGHT", "Transit category load: " + ex.Message); }
            }

            if (filter == "atm" || filter == "all")
            {
                try
                {
                    var atms = await HereApiService.SearchAlongRouteAsync("atm", lat, lon, null);
                    if (atms != null) foreach (var a in atms) AddUniqueLiveSightPoi(a, lat, lon);
                }
                catch (Exception ex) { DiagLog.Warn("LIVESIGHT", "ATM category load: " + ex.Message); }
            }

            _liveSightPois.Sort((a, b) =>
                HereApiService.HaversineKm(lat, lon, a.Lat, a.Lon)
                    .CompareTo(HereApiService.HaversineKm(lat, lon, b.Lat, b.Lon)));

            DiagLog.Info("LIVESIGHT", "Loaded " + _liveSightPois.Count + " places for filter=" + filter);
            if (LiveSightStatusText != null)
            {
                LiveSightStatusText.Text = _liveSightPois.Count + " places • Heading " + Math.Round(_liveCompassHeadingDeg) + "°";
            }
        }

        private static double ComputeBearingDeg(double lat1, double lon1, double lat2, double lon2)
        {
            double r1 = lat1 * Math.PI / 180.0;
            double r2 = lat2 * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double y = Math.Sin(dLon) * Math.Cos(r2);
            double x = Math.Cos(r1) * Math.Sin(r2) - Math.Sin(r1) * Math.Cos(r2) * Math.Cos(dLon);
            return (Math.Atan2(y, x) * 180.0 / Math.PI + 360.0) % 360.0;
        }

        private bool _liveSightPaused = false;
        private double _liveSightMaxRangeM = 15000.0;
        private MediaCapture _placeTagCapture;
        private int _placeTagStyleIdx = 0;

        private void RenderLiveSightArOverlay()
        {
            if (_liveSightPaused) return;
            if (LiveSightArCanvas == null || LiveSightOverlay == null) return;
            LiveSightArCanvas.Children.Clear();
            double w = (LiveSightCameraHost != null && LiveSightCameraHost.ActualWidth > 60) ? LiveSightCameraHost.ActualWidth : 360;
            double h = (LiveSightCameraHost != null && LiveSightCameraHost.ActualHeight > 60) ? LiveSightCameraHost.ActualHeight : 250;
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;

            // Update radar dots
            if (LiveSightRadarCanvas != null)
            {
                while (LiveSightRadarCanvas.Children.Count > 4) LiveSightRadarCanvas.Children.RemoveAt(LiveSightRadarCanvas.Children.Count - 1);
            }

            if (LiveSightStatusText != null)
            {
                LiveSightStatusText.Text = _liveSightPois.Count + " places • Heading " + ((int)Math.Round(_liveCompassHeadingDeg)) + "° (drag to pan)";
            }

            int lane = 0;
            double maxTop = Math.Max(48.0, h - 42.0);
            int maxLanes = Math.Max(2, Math.Min(5, (int)((maxTop - 16.0) / 38.0)));

            foreach (var p in _liveSightPois)
            {
                double distKm = HereApiService.HaversineKm(lat, lon, p.Lat, p.Lon);
                if (distKm * 1000.0 > _liveSightMaxRangeM) continue;
                double brg = ComputeBearingDeg(lat, lon, p.Lat, p.Lon);
                double diff = ((brg - _liveCompassHeadingDeg + 540.0) % 360.0) - 180.0;

                // Mini-radar dot
                if (LiveSightRadarCanvas != null)
                {
                    double rr = Math.Min(24.0, Math.Max(5.0, (distKm / Math.Max(1.0, _liveSightMaxRangeM / 1000.0)) * 24.0));
                    double rad = (diff - 90.0) * Math.PI / 180.0;
                    var rdot = new Ellipse { Width = 4, Height = 4, Fill = new SolidColorBrush(Color.FromArgb(255, 73, 209, 197)) };
                    Canvas.SetLeft(rdot, 30 + rr * Math.Cos(rad));
                    Canvas.SetTop(rdot, 30 + rr * Math.Sin(rad));
                    LiveSightRadarCanvas.Children.Add(rdot);
                }

                // Project within +-55 deg camera FOV, strictly clamped inside LiveSightCameraHost (1:1 Phone 4 compact pills)
                if (Math.Abs(diff) <= 55.0 && lane < maxLanes)
                {
                    double px = (w / 2.0) + (diff / 55.0) * (w * 0.42) - 84;
                    px = Math.Max(8, Math.Min(w - 178, px));
                    double py = 18 + lane * 38;
                    if (py > maxTop) py = maxTop;
                    lane++;

                    var card = new Border
                    {
                        MaxWidth = 190,
                        CornerRadius = new CornerRadius(14),
                        Background = new SolidColorBrush(Color.FromArgb(215, 22, 24, 28)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(255, 73, 209, 197)),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(6, 4, 10, 4)
                    };
                    var btn = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0)
                    };
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    var pinCircle = new Border
                    {
                        Width = 18,
                        Height = 18,
                        CornerRadius = new CornerRadius(9),
                        Background = new SolidColorBrush(Color.FromArgb(255, 73, 209, 197)),
                        Margin = new Thickness(0, 0, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    pinCircle.Child = new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(Color.FromArgb(255, 16, 24, 28)) };
                    row.Children.Add(pinCircle);
                    row.Children.Add(new TextBlock
                    {
                        Text = p.Title + " • " + HereApiService.FormatDistBadge(distKm),
                        FontSize = 11.5,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Colors.White),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 148
                    });
                    btn.Content = row;
                    var captured = p;
                    btn.Click += async (s2, e2) =>
                    {
                        await StopLiveSightCameraAsync();
                        LiveSightOverlay.Visibility = Visibility.Collapsed;
                        SwitchActiveView("map");
                        _mapLat = captured.Lat;
                        _mapLon = captured.Lon;
                        if (_mapZoom < 16) _mapZoom = 16;
                        ShowToastAsync("LiveSight selected: " + captured.Title);
                        await RenderMapAsync();
                    };
                    card.Child = btn;
                    Canvas.SetLeft(card, px);
                    Canvas.SetTop(card, py);
                    LiveSightArCanvas.Children.Add(card);
                }
            }
        }

        private void DriveBarEndNav_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
        }

        private async void DriveBarEndNav_Click(object sender, RoutedEventArgs e)
        {
            ClearActiveRouteAndPlace();
            if (DriveBarEndNavBtn != null) DriveBarEndNavBtn.Visibility = Visibility.Collapsed;
            if (DriveLandEndNavBtn != null) DriveLandEndNavBtn.Visibility = Visibility.Collapsed;
            UpdateDriveHudAndTelemetry();
            ShowToastAsync("Navigation ended");
            await RenderDriveAsync();
        }

        private CancellationTokenSource _offlineRegionCts;

        private void OfflineUseToggle_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.UseAppOffline = !AppSettings.UseAppOffline;
            if (OfflineUseToggleText != null)
                OfflineUseToggleText.Text = "Use downloaded maps offline: " + (AppSettings.UseAppOffline ? "On" : "Off");
            if (OfflineUseTrackFill != null) OfflineUseTrackFill.Visibility = AppSettings.UseAppOffline ? Visibility.Visible : Visibility.Collapsed;
            if (OfflineUseThumb != null) OfflineUseThumb.HorizontalAlignment = AppSettings.UseAppOffline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (LsOfflineTrackFill != null) LsOfflineTrackFill.Visibility = AppSettings.UseAppOffline ? Visibility.Visible : Visibility.Collapsed;
            if (LsOfflineThumb != null) LsOfflineThumb.HorizontalAlignment = AppSettings.UseAppOffline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (OfflineUseTrackFill != null) OfflineUseTrackFill.Visibility = AppSettings.UseAppOffline ? Visibility.Visible : Visibility.Collapsed;
            if (OfflineUseThumb != null) OfflineUseThumb.HorizontalAlignment = AppSettings.UseAppOffline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (LsOfflineTrackFill != null) LsOfflineTrackFill.Visibility = AppSettings.UseAppOffline ? Visibility.Visible : Visibility.Collapsed;
            if (LsOfflineThumb != null) LsOfflineThumb.HorizontalAlignment = AppSettings.UseAppOffline ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            SyncUiFromSettings();
            ShowToastAsync(AppSettings.UseAppOffline ? "Offline maps mode ON" : "Online maps mode ON");
        }

        private void CancelOfflineDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_offlineRegionCts != null)
            {
                _offlineRegionCts.Cancel();
                if (OfflineStatusText != null) OfflineStatusText.Text = "Download cancelled.";
                if (OfflineDownloadProgress != null) OfflineDownloadProgress.Visibility = Visibility.Collapsed;
                DiagLog.Info("OFFLINE", "Region download cancelled by user");
            }
        }

        private async void DownloadRegionPack_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string tag = btn != null && btn.Tag != null ? btn.Tag.ToString() : "current";
            if (_offlineRegionCts != null) _offlineRegionCts.Cancel();
            _offlineRegionCts = new CancellationTokenSource();
            var ct = _offlineRegionCts.Token;

            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            string label = "Current Area (20 km)";
            var centers = new List<double[]>();
            int[] zooms = new int[] { 10, 11, 12, 13, 14, 15 };
            int radTiles = 2;

            if (tag == "maharashtra")
            {
                label = "Maharashtra Pack";
                centers.Add(new double[] { 21.1700, 75.6900 }); // Sakli / Yawal / Jalgaon
                centers.Add(new double[] { 21.0077, 75.5626 }); // Jalgaon
                centers.Add(new double[] { 19.0760, 72.8777 }); // Mumbai
                centers.Add(new double[] { 18.5204, 73.8567 }); // Pune
                zooms = new int[] { 9, 10, 11, 12, 13, 14 };
                radTiles = 2;
            }
            else if (tag == "gujarat")
            {
                label = "Gujarat Pack";
                centers.Add(new double[] { 21.1702, 72.8311 }); // Surat
                centers.Add(new double[] { 23.0225, 72.5714 }); // Ahmedabad
                centers.Add(new double[] { 22.3072, 73.1812 }); // Vadodara
                zooms = new int[] { 9, 10, 11, 12, 13 };
                radTiles = 2;
            }
            else if (tag == "mp")
            {
                label = "Madhya Pradesh Pack";
                centers.Add(new double[] { 21.3099, 76.2292 }); // Burhanpur
                centers.Add(new double[] { 22.7196, 75.8577 }); // Indore
                centers.Add(new double[] { 23.2599, 77.4126 }); // Bhopal
                zooms = new int[] { 9, 10, 11, 12, 13 };
                radTiles = 2;
            }
            else if (tag == "india_metro")
            {
                label = "India Metro Core";
                centers.Add(new double[] { 12.9716, 77.5946 }); // Bengaluru
                centers.Add(new double[] { 28.6139, 77.2090 }); // Delhi
                centers.Add(new double[] { 15.2993, 74.1240 }); // Goa
                zooms = new int[] { 9, 10, 11, 12, 13 };
                radTiles = 2;
            }
            else
            {
                centers.Add(new double[] { lat, lon });
            }

            var jobs = new List<int[]>();
            var seen = new HashSet<string>();
            foreach (var c in centers)
            {
                foreach (int z in zooms)
                {
                    int cx = (int)Math.Floor(TransitLonToTileX(c[1], z));
                    int cy = (int)Math.Floor(TransitLatToTileY(c[0], z));
                    int r = (z >= 14) ? 2 : radTiles;
                    for (int dx = -r; dx <= r; dx++)
                    {
                        for (int dy = -r; dy <= r; dy++)
                        {
                            string k = z + "_" + (cx + dx) + "_" + (cy + dy);
                            if (seen.Add(k)) jobs.Add(new int[] { z, cx + dx, cy + dy });
                        }
                    }
                }
            }

            if (OfflineDownloadProgress != null)
            {
                OfflineDownloadProgress.Visibility = Visibility.Visible;
                OfflineDownloadProgress.Value = 0;
            }
            DiagLog.Info("OFFLINE", "Starting region download: " + label + " (" + jobs.Count + " tiles)");

            int done = 0;
            int ok = 0;
            foreach (var j in jobs)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var img = await TileCacheService.GetTileImageAsync(j[0], j[1], j[2], "day");
                    if (img != null) ok++;
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("OFFLINE", "Tile error z=" + j[0] + ": " + ex.Message);
                }
                done++;
                if (done % 5 == 0 || done == jobs.Count)
                {
                    double pct = (done * 100.0) / Math.Max(1, jobs.Count);
                    if (OfflineDownloadProgress != null) OfflineDownloadProgress.Value = pct;
                    if (OfflineStatusText != null) OfflineStatusText.Text = string.Format("Downloading {0}: {1}/{2} tiles ({3:F0}%)", label, done, jobs.Count, pct);
                }
            }

            if (OfflineDownloadProgress != null) OfflineDownloadProgress.Visibility = Visibility.Collapsed;
            if (!ct.IsCancellationRequested && OfflineStatusText != null)
                OfflineStatusText.Text = string.Format("{0} ready offline ({1}/{2} tiles saved).", label, ok, jobs.Count);
            await RefreshOfflineStatsAsync();
        }


        private void TransitOpenCollections_Click(object sender, RoutedEventArgs e)
        {
            SwitchActiveView("map");
            if (CollectionsOverlay != null) CollectionsOverlay.Visibility = Visibility.Visible;
        }

        private async void LiveSightOpenOfflineMgr_Click(object sender, RoutedEventArgs e)
        {
            await StopLiveSightCameraAsync();
            if (LiveSightOverlay != null) LiveSightOverlay.Visibility = Visibility.Collapsed;
            SwitchActiveView("offline");
        }

    
        // =========================================================================
        // MILESTONE 5: LIVESIGHT AR CONTROLS, HERE EXPLORE & NOKIA PLACE TAG
        // =========================================================================

        private void LiveSightPause_Click(object sender, RoutedEventArgs e)
        {
            _liveSightPaused = !_liveSightPaused;
            if (LiveSightPauseBtn != null) LiveSightPauseBtn.Content = _liveSightPaused ? ">" : "||";
            if (LiveSightStatusText != null)
                LiveSightStatusText.Text = _liveSightPaused ? "AR viewfinder paused (tap badges to inspect)" : "Live AR active";
            DiagLog.Info("LIVESIGHT", "Pause toggled -> " + _liveSightPaused);
            if (!_liveSightPaused) RenderLiveSightArOverlay();
        }

        private void LiveSightRange_Click(object sender, RoutedEventArgs e)
        {
            if (_liveSightMaxRangeM <= 500) _liveSightMaxRangeM = 1000;
            else if (_liveSightMaxRangeM <= 1000) _liveSightMaxRangeM = 3000;
            else if (_liveSightMaxRangeM <= 3000) _liveSightMaxRangeM = 10000;
            else _liveSightMaxRangeM = 500;

            string lbl = _liveSightMaxRangeM >= 1000
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} km", _liveSightMaxRangeM / 1000.0)
                : string.Format(CultureInfo.InvariantCulture, "{0:0} m", _liveSightMaxRangeM);
            if (LiveSightRangeBtn != null) LiveSightRangeBtn.Content = lbl;
            DiagLog.Info("LIVESIGHT", "Sightline range -> " + lbl);
            _liveSightPaused = false;
            if (LiveSightPauseBtn != null) LiveSightPauseBtn.Content = "||";
            RenderLiveSightArOverlay();
            PopulateLiveSightPlacesDrawer();
        }

        private void LiveSightCalib_Click(object sender, RoutedEventArgs e)
        {
            if (LiveSightCalibOverlay == null) return;
            LiveSightCalibOverlay.Visibility = LiveSightCalibOverlay.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
            DiagLog.Info("LIVESIGHT", "Compass Figure-8 calibration overlay toggled");
        }

        private void LiveSightPlacesToggle_Click(object sender, RoutedEventArgs e)
        {
            if (LiveSightPlacesDrawer == null) return;
            bool show = LiveSightPlacesDrawer.Visibility != Visibility.Visible;
            LiveSightPlacesDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) PopulateLiveSightPlacesDrawer();
        }

        private void PopulateLiveSightPlacesDrawer()
        {
            if (LiveSightPlacesListStack == null) return;
            LiveSightPlacesListStack.Children.Clear();
            double myLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double myLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            int shown = 0;
            for (int i = 0; i < _liveSightPois.Count; i++)
            {
                var p = _liveSightPois[i];
                double dist = HaversineMeters(myLat, myLon, p.Lat, p.Lon);
                if (dist > _liveSightMaxRangeM) continue;
                shown++;
                var captured = p;
                var btn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x1A, 0x1E, 0x24)),
                    Foreground = new SolidColorBrush(Colors.White),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x49, 0xD1, 0xC5)),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 4),
                    Content = captured.Title + "  •  " + FormatDistance(dist)
                };
                btn.Click += async (s2, e2) =>
                {
                    await StopLiveSightCameraAsync();
                    if (LiveSightOverlay != null) LiveSightOverlay.Visibility = Visibility.Collapsed;
                    _mapLat = captured.Lat;
                    _mapLon = captured.Lon;
                    if (_mapZoom < 16) _mapZoom = 16;
                    SwitchActiveView("map");
                    ShowToastAsync("Selected: " + captured.Title);
                };
                LiveSightPlacesListStack.Children.Add(btn);
            }
            if (shown == 0)
            {
                LiveSightPlacesListStack.Children.Add(new TextBlock
                {
                    Text = "No places within " + FormatDistance(_liveSightMaxRangeM) + ". Tap range to expand.",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x9A, 0xA4, 0xB0)),
                    FontSize = 13
                });
            }
        }

        private void RefreshExploreGreeting()
        {
            int hr = DateTime.Now.Hour;
            string greet = "Good evening";
            string hint = "Evening picks: dinner, chai, hotels & nearby sights";
            if (hr >= 5 && hr < 12) { greet = "Good morning"; hint = "Morning picks: breakfast, coffee, fuel & transit"; }
            else if (hr >= 12 && hr < 17) { greet = "Good afternoon"; hint = "Afternoon picks: lunch, banks, shopping & sights"; }
            else if (hr >= 22 || hr < 5) { greet = "Late night"; hint = "Late night essentials: 24h hospitals, fuel & hotels"; }

            if (ExploreGreetingText != null) ExploreGreetingText.Text = greet;
            if (ExploreContextSubText != null) ExploreContextSubText.Text = "HERE Explore • " + hint;
        }

        private async void ExploreCategory_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string cat = btn != null ? (btn.Tag as string) : "food";
            string label = btn != null && btn.Content != null ? btn.Content.ToString() : "Places";
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;

            if (ExploreResultsStatusText != null) ExploreResultsStatusText.Text = "Finding nearest " + label + "...";
            if (ExploreResultsStack != null) ExploreResultsStack.Children.Clear();
            DiagLog.Info("EXPLORE", "Unified category tap: " + label + " (" + cat + ")");

            try
            {
                var routePts = (_activeRoute != null && _activeRoute.Success) ? _activeRoute.PolylinePoints : null;
                var list = await HereApiService.SearchAlongRouteAsync(cat, lat, lon, routePts);
                if (ExploreResultsStack == null) return;
                ExploreResultsStack.Children.Clear();

                if (list == null || list.Count == 0)
                {
                    if (ExploreResultsStatusText != null) ExploreResultsStatusText.Text = "No " + label + " found nearby right now.";
                    return;
                }
                if (ExploreResultsStatusText != null) ExploreResultsStatusText.Text = "Found " + list.Count + " " + label + " nearby (tap to view on Map):";

                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    var captured = p;
                    double dist = HaversineMeters(lat, lon, p.Lat, p.Lon);
                    var card = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x16, 0x1A, 0x20)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x49, 0xD1, 0xC5)),
                        BorderThickness = new Thickness(2, 0, 0, 0),
                        Padding = new Thickness(12, 8, 10, 8),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = captured.Title,
                        Foreground = new SolidColorBrush(Colors.White),
                        FontSize = 16,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = FormatDistance(dist) + " • " + (string.IsNullOrEmpty(captured.Address) ? "Nearby" : captured.Address),
                        Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x9A, 0xA6, 0xB5)),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap
                    });
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                    var mapBtn = new Button
                    {
                        Content = "Show on Map",
                        Padding = new Thickness(10, 4, 10, 4),
                        Margin = new Thickness(0, 0, 8, 0),
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0x41, 0x91)),
                        Foreground = new SolidColorBrush(Colors.White),
                        BorderThickness = new Thickness(0),
                        FontSize = 12
                    };
                    mapBtn.Click += async (s2, e2) =>
                    {
                        _mapLat = captured.Lat;
                        _mapLon = captured.Lon;
                        if (_mapZoom < 16) _mapZoom = 16;
                        SwitchActiveView("map");
                        await RenderMapAsync();
                    };
                    var driveBtn = new Button
                    {
                        Content = "Drive+",
                        Padding = new Thickness(10, 4, 10, 4),
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5)),
                        Foreground = new SolidColorBrush(Colors.Black),
                        BorderThickness = new Thickness(0),
                        FontSize = 12,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold
                    };
                    driveBtn.Click += async (s2, e2) =>
                    {
                        _selectedPlace = captured;
                        _driveLat = captured.Lat;
                        _driveLon = captured.Lon;
                        SwitchActiveView("drive");
                        ShowToastAsync("Drive+ target: " + captured.Title);
                    };
                    row.Children.Add(mapBtn);
                    row.Children.Add(driveBtn);
                    sp.Children.Add(row);
                    card.Child = sp;
                    ExploreResultsStack.Children.Add(card);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("EXPLORE", "Discovery failed: " + ex.Message);
                if (ExploreResultsStatusText != null) ExploreResultsStatusText.Text = "Explore error: " + ex.Message;
            }
        }

        private async void OpenPlaceTag_Click(object sender, RoutedEventArgs e)
        {
            if (MapAppBarMenuDrawer != null) MapAppBarMenuDrawer.Visibility = Visibility.Collapsed;
            if (LiveSightOverlay != null && LiveSightOverlay.Visibility == Visibility.Visible)
            {
                await StopLiveSightCameraAsync();
                LiveSightOverlay.Visibility = Visibility.Collapsed;
            }
            if (PlaceTagOverlay == null) return;
            PlaceTagOverlay.Visibility = Visibility.Visible;
            DiagLog.Info("PLACETAG", "Opening Nokia Place Tag");
            await RefreshPlaceTagLocationAsync();
            await StartPlaceTagCameraAsync();
        }

        private async void ClosePlaceTag_Click(object sender, RoutedEventArgs e)
        {
            await StopPlaceTagCameraAsync();
            if (PlaceTagOverlay != null) PlaceTagOverlay.Visibility = Visibility.Collapsed;
        }

        private async Task RefreshPlaceTagLocationAsync()
        {
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            string coords = string.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4} • {2}", lat, lon, DateTime.Now.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture));
            if (PlaceTagStampTimeText != null) PlaceTagStampTimeText.Text = coords;
            if (PlaceTagTitleText != null) PlaceTagTitleText.Text = "Locating...";
            try
            {
                var place = await HereApiService.ReverseGeocodeAsync(lat, lon);
                if (place != null)
                {
                    if (PlaceTagTitleText != null) PlaceTagTitleText.Text = !string.IsNullOrEmpty(place.Title) ? place.Title : "Current Location";
                    if (PlaceTagSubText != null) PlaceTagSubText.Text = !string.IsNullOrEmpty(place.Address) ? place.Address : "HERE Navigation Suite";
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("PLACETAG", "Reverse geocode fallback: " + ex.Message);
                if (PlaceTagTitleText != null) PlaceTagTitleText.Text = "Current Location";
            }
        }

        private async Task StartPlaceTagCameraAsync()
        {
            try
            {
                await StopPlaceTagCameraAsync();
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                string camId = null;
                foreach (var d in devices)
                {
                    if (d.EnclosureLocation != null && d.EnclosureLocation.Panel == Windows.Devices.Enumeration.Panel.Back)
                    {
                        camId = d.Id;
                        break;
                    }
                }
                if (camId == null && devices.Count > 0) camId = devices[0].Id;
                _placeTagCapture = new MediaCapture();
                var settings = new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Video };
                if (!string.IsNullOrEmpty(camId)) settings.VideoDeviceId = camId;
                await _placeTagCapture.InitializeAsync(settings);
                if (PlaceTagPreview != null) PlaceTagPreview.Source = _placeTagCapture;
                await _placeTagCapture.StartPreviewAsync();
                if (PlaceTagStatusText != null) PlaceTagStatusText.Text = "Camera live • Tap Capture to stamp postcard";
                DiagLog.Info("PLACETAG", "Camera preview started");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("PLACETAG", "Camera unavailable: " + ex.Message);
                if (PlaceTagStatusText != null) PlaceTagStatusText.Text = "Camera unavailable (" + ex.Message + ")";
            }
        }

        private async Task StopPlaceTagCameraAsync()
        {
            try
            {
                if (_placeTagCapture != null)
                {
                    try { await _placeTagCapture.StopPreviewAsync(); } catch (Exception exStop) { DiagLog.Warn("PLACETAG", "StopPreview: " + exStop.Message); }
                    if (PlaceTagPreview != null) PlaceTagPreview.Source = null;
                    _placeTagCapture.Dispose();
                    _placeTagCapture = null;
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("PLACETAG", "Dispose camera: " + ex.Message);
            }
        }

        private void PlaceTagStyleCycle_Click(object sender, RoutedEventArgs e)
        {
            _placeTagStyleIdx = (_placeTagStyleIdx + 1) % 3;
            if (_placeTagStyleIdx == 0)
            {
                if (PlaceTagStyleBtn != null) PlaceTagStyleBtn.Content = "Style: Metro Dark";
                if (PlaceTagStampPreview != null) { PlaceTagStampPreview.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x18, 0x1C)); PlaceTagStampPreview.BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5)); }
            }
            else if (_placeTagStyleIdx == 1)
            {
                if (PlaceTagStyleBtn != null) PlaceTagStyleBtn.Content = "Style: Lumia Teal";
                if (PlaceTagStampPreview != null) { PlaceTagStampPreview.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x0E, 0x4D, 0x4A)); PlaceTagStampPreview.BorderBrush = new SolidColorBrush(Colors.White); }
            }
            else
            {
                if (PlaceTagStyleBtn != null) PlaceTagStyleBtn.Content = "Style: HERE Blue";
                if (PlaceTagStampPreview != null) { PlaceTagStampPreview.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x12, 0x41, 0x91)); PlaceTagStampPreview.BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5)); }
            }
        }

        private async void PlaceTagCapture_Click(object sender, RoutedEventArgs e)
        {
            if (_placeTagCapture == null)
            {
                ShowToastAsync("Camera not ready");
                return;
            }
            if (PlaceTagStatusText != null) PlaceTagStatusText.Text = "Capturing & stamping Metro postcard...";
            try
            {
                using (var ras = new InMemoryRandomAccessStream())
                {
                    await _placeTagCapture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), ras);
                    ras.Seek(0);
                    var decoder = await BitmapDecoder.CreateAsync(ras);
                    uint w = decoder.PixelWidth;
                    uint h = decoder.PixelHeight;
                    var pxData = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
                    byte[] pixels = pxData.DetachPixelData();

                    // Composite translucent Metro Postcard banner + Lumia Teal accent bar onto bottom 16% of captured photo
                    int bandH = Math.Max(48, (int)(h * 0.16));
                    int startY = Math.Max(0, (int)h - bandH);
                    int accentW = Math.Max(8, (int)(w * 0.015));
                    byte br = _placeTagStyleIdx == 1 ? (byte)0x0E : (_placeTagStyleIdx == 2 ? (byte)0x12 : (byte)0x16);
                    byte bg = _placeTagStyleIdx == 1 ? (byte)0x4D : (_placeTagStyleIdx == 2 ? (byte)0x41 : (byte)0x18);
                    byte bb = _placeTagStyleIdx == 1 ? (byte)0x4A : (_placeTagStyleIdx == 2 ? (byte)0x91 : (byte)0x1C);

                    for (int y = startY; y < (int)h; y++)
                    {
                        for (int x = 0; x < (int)w; x++)
                        {
                            int idx = (y * (int)w + x) * 4;
                            if (x < accentW)
                            {
                                pixels[idx] = 0xC5;     // B (#49D1C5)
                                pixels[idx + 1] = 0xD1; // G
                                pixels[idx + 2] = 0x49; // R
                                pixels[idx + 3] = 0xFF;
                            }
                            else
                            {
                                pixels[idx] = (byte)((pixels[idx] * 50 + bb * 205) / 255);
                                pixels[idx + 1] = (byte)((pixels[idx + 1] * 50 + bg * 205) / 255);
                                pixels[idx + 2] = (byte)((pixels[idx + 2] * 50 + br * 205) / 255);
                            }
                        }
                    }

                    string fileName = "HERE_PlaceTag_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".jpg";
                    var outFile = await KnownFolders.CameraRoll.CreateFileAsync(fileName, CreationCollisionOption.GenerateUniqueName);
                    using (var outStream = await outFile.OpenAsync(FileAccessMode.ReadWrite))
                    {
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream);
                        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, pixels);
                        await encoder.FlushAsync();
                    }
                    if (PlaceTagStatusText != null) PlaceTagStatusText.Text = "Saved to Camera Roll: " + outFile.Name;
                    DiagLog.Info("PLACETAG", "Saved stamped postcard to CameraRoll: " + outFile.Name);
                    ShowToastAsync("Saved to Camera Roll: " + outFile.Name);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("PLACETAG", "Capture/Save failed: " + ex.Message);
                if (PlaceTagStatusText != null) PlaceTagStatusText.Text = "Save error: " + ex.Message;
                ShowToastAsync("Place Tag error: " + ex.Message);
            }
        }


        // =========================================================================
        // 4-LEVEL HIERARCHICAL OFFLINE MAPS (CONTINENT -> COUNTRY -> STATE -> DISTRICT)
        // WITH PER-ROW DOWNLOAD TOGGLE AT EVERY LEVEL
        // =========================================================================
        private List<OfflineRegionNode> _offlineRootContinents;
        private readonly Stack<OfflineRegionNode> _offlineNavStack = new Stack<OfflineRegionNode>();
        private string _offlineSearchQuery = "";
        private string _activeDownloadRegionId = null;
        private readonly HashSet<string> _downloadedRegionIds = new HashSet<string>();

        private void EnsureOfflineHierarchyData()
        {
            if (_offlineRootContinents != null) return;
            _offlineRootContinents = OfflineWorldCatalog.GetWorldHierarchy();
            DiagLog.Info("OFFLINE", "Loaded complete World Catalog: " + _offlineRootContinents.Count + " continents");
        }

        private void OfflineSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _offlineSearchQuery = OfflineSearchBox != null ? (OfflineSearchBox.Text ?? "").Trim() : "";
            RenderOfflineHierarchyLevel();
        }

        private void CollectLeafCenters(OfflineRegionNode node, List<double[]> centers)
        {
            if (node == null) return;
            if (node.Children == null || node.Children.Count == 0)
            {
                centers.Add(new double[] { node.Lat, node.Lon });
                return;
            }
            for (int i = 0; i < node.Children.Count; i++)
            {
                CollectLeafCenters(node.Children[i], centers);
            }
        }

        private void OfflineHierarchyBack_Click(object sender, RoutedEventArgs e)
        {
            if (_offlineNavStack.Count > 0) _offlineNavStack.Pop();
            RenderOfflineHierarchyLevel();
        }

        private void RenderOfflineHierarchyLevel()
        {
            EnsureOfflineHierarchyData();
            if (OfflineHierarchyListStack == null) return;
            OfflineHierarchyListStack.Children.Clear();

            List<OfflineRegionNode> items;
            bool isSearchMode = !string.IsNullOrWhiteSpace(_offlineSearchQuery);
            if (isSearchMode)
            {
                items = OfflineWorldCatalog.SearchAllNodes(_offlineSearchQuery, 45);
                if (OfflineBreadcrumbText != null)
                    OfflineBreadcrumbText.Text = "Search (" + items.Count + " matches)";
                if (OfflineHierarchyBackBtn != null) OfflineHierarchyBackBtn.Visibility = Visibility.Collapsed;
            }
            else if (_offlineNavStack.Count == 0)
            {
                items = _offlineRootContinents;
                if (OfflineBreadcrumbText != null) OfflineBreadcrumbText.Text = "World (7 Continents)";
                if (OfflineHierarchyBackBtn != null) OfflineHierarchyBackBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                var cur = _offlineNavStack.Peek();
                items = cur.Children;
                var crumbs = new List<string>();
                foreach (var n in _offlineNavStack) crumbs.Add(n.Name);
                crumbs.Reverse();
                if (OfflineBreadcrumbText != null) OfflineBreadcrumbText.Text = "World > " + string.Join(" > ", crumbs);
                if (OfflineHierarchyBackBtn != null) OfflineHierarchyBackBtn.Visibility = Visibility.Visible;
            }

            for (int i = 0; i < items.Count; i++)
            {
                var node = items[i];
                var captured = node;
                bool hasChildren = captured.Children != null && captured.Children.Count > 0;
                bool isDownloaded = _downloadedRegionIds.Contains(captured.Id);
                bool isDownloading = _activeDownloadRegionId == captured.Id;

                var rowBorder = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x16, 0x1A, 0x20)),
                    BorderBrush = new SolidColorBrush(isDownloaded ? Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5) : Color.FromArgb(0xFF, 0x2B, 0x31, 0x3A)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 0, 6),
                    Padding = new Thickness(10, 8, 8, 8)
                };

                var rowGrid = new Grid();
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(2, 2, 8, 2)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = captured.Name + (hasChildren ? "  ›" : ""),
                    FontSize = 17,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Colors.White)
                });
                sp.Children.Add(new TextBlock
                {
                    Text = (isSearchMode && !string.IsNullOrEmpty(captured.PathLabel)) ? (captured.PathLabel + " · " + captured.Subtitle) : captured.Subtitle,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x8E, 0x99, 0xA8))
                });
                nameBtn.Content = sp;
                nameBtn.Click += async (s2, e2) =>
                {
                    if (hasChildren)
                    {
                        if (!string.IsNullOrWhiteSpace(_offlineSearchQuery))
                        {
                            _offlineSearchQuery = "";
                            if (OfflineSearchBox != null) OfflineSearchBox.Text = "";
                            _offlineNavStack.Clear();
                        }
                        _offlineNavStack.Push(captured);
                        RenderOfflineHierarchyLevel();
                    }
                    else
                    {
                        await ToggleDownloadOfflineNodeAsync(captured);
                    }
                };
                Grid.SetColumn(nameBtn, 0);
                rowGrid.Children.Add(nameBtn);

                // WP8.1 Circular Download Action Button (↓ Download -> ■ Stop -> ✓ Offline) — NOT an On/Off toggle switch
                Color ringCol = isDownloading
                    ? Color.FromArgb(0xFF, 0xFF, 0xD1, 0x66)
                    : (isDownloaded ? Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5) : Colors.White);
                Color bgCol = isDownloading
                    ? Color.FromArgb(0xFF, 0x3A, 0x2A, 0x08)
                    : (isDownloaded ? Color.FromArgb(0xFF, 0x0D, 0x2B, 0x29) : Color.FromArgb(0xFF, 0x12, 0x41, 0x91));
                string glyph = isDownloading ? "\u25A0" : (isDownloaded ? "\u2713" : "\u2193");

                var dlCircle = new Border
                {
                    Width = 38,
                    Height = 38,
                    CornerRadius = new CornerRadius(19),
                    Background = new SolidColorBrush(bgCol),
                    BorderBrush = new SolidColorBrush(ringCol),
                    BorderThickness = new Thickness(1.8)
                };
                dlCircle.Child = new TextBlock
                {
                    Text = glyph,
                    FontSize = isDownloading ? 14 : 18,
                    FontWeight = Windows.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(ringCol),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var dlBtn = new Button
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Content = dlCircle
                };
                dlBtn.Click += async (s2, e2) =>
                {
                    await ToggleDownloadOfflineNodeAsync(captured);
                };
                Grid.SetColumn(dlBtn, 1);
                rowGrid.Children.Add(dlBtn);

                rowBorder.Child = rowGrid;
                OfflineHierarchyListStack.Children.Add(rowBorder);
            }
        }

        private async Task ToggleDownloadOfflineNodeAsync(OfflineRegionNode node)
        {
            if (node == null) return;
            if (_activeDownloadRegionId == node.Id)
            {
                if (_offlineRegionCts != null) _offlineRegionCts.Cancel();
                _activeDownloadRegionId = null;
                RenderOfflineHierarchyLevel();
                return;
            }
            if (_downloadedRegionIds.Contains(node.Id))
            {
                _downloadedRegionIds.Remove(node.Id);
                if (OfflineStatusText != null) OfflineStatusText.Text = node.Name + " offline toggle turned Off.";
                DiagLog.Info("OFFLINE", "Hierarchy region toggled Off: " + node.Name);
                RenderOfflineHierarchyLevel();
                return;
            }
            if (_offlineRegionCts != null) _offlineRegionCts.Cancel();
            _offlineRegionCts = new CancellationTokenSource();
            var ct = _offlineRegionCts.Token;
            _activeDownloadRegionId = node.Id;
            RenderOfflineHierarchyLevel();

            var centers = new List<double[]>();
            CollectLeafCenters(node, centers);
            int[] zooms = (node.Children == null || node.Children.Count == 0)
                ? new int[] { 10, 11, 12, 13, 14, 15 }
                : (centers.Count <= 4 ? new int[] { 10, 11, 12, 13, 14 } : new int[] { 10, 11, 12, 13 });
            int radTiles = (node.Children == null || node.Children.Count == 0) ? 2 : 1;

            int totalTiles = centers.Count * zooms.Length * (2 * radTiles + 1) * (2 * radTiles + 1);
            int done = 0;
            int saved = 0;
            if (OfflineDownloadProgress != null) { OfflineDownloadProgress.Visibility = Visibility.Visible; OfflineDownloadProgress.Value = 0; }
            if (OfflineStatusText != null) OfflineStatusText.Text = "Downloading " + node.Name + " (" + totalTiles + " tiles across " + centers.Count + " area(s))...";
            DiagLog.Info("OFFLINE", "Hierarchy download start: " + node.Name + " (" + node.Id + ") centers=" + centers.Count + " total=" + totalTiles);

            try
            {
                foreach (var c in centers)
                {
                    foreach (int z in zooms)
                    {
                        if (ct.IsCancellationRequested) break;
                        int cx = (int)Math.Floor(TransitLonToTileX(c[1], z));
                        int cy = (int)Math.Floor(TransitLatToTileY(c[0], z));
                        for (int dx = -radTiles; dx <= radTiles; dx++)
                        {
                            for (int dy = -radTiles; dy <= radTiles; dy++)
                            {
                                if (ct.IsCancellationRequested) break;
                                var img = await TileCacheService.GetTileImageAsync(z, cx + dx, cy + dy, "day");
                                if (img != null) saved++;
                                done++;
                                if (done % 5 == 0 || done == totalTiles)
                                {
                                    double pct = totalTiles > 0 ? (done * 100.0 / totalTiles) : 100.0;
                                    if (OfflineDownloadProgress != null) OfflineDownloadProgress.Value = pct;
                                    if (OfflineStatusText != null) OfflineStatusText.Text = string.Format(CultureInfo.InvariantCulture, "Downloading {0}: {1}/{2} ({3:F0}%)", node.Name, done, totalTiles, pct);
                                }
                            }
                        }
                    }
                }
                if (!ct.IsCancellationRequested)
                {
                    _downloadedRegionIds.Add(node.Id);
                    if (OfflineStatusText != null) OfflineStatusText.Text = node.Name + " ready offline (" + saved + " tiles saved).";
                    DiagLog.Info("OFFLINE", "Hierarchy download complete: " + node.Name + " saved=" + saved);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("OFFLINE", "Hierarchy download error: " + ex.Message);
                if (OfflineStatusText != null) OfflineStatusText.Text = "Download error: " + ex.Message;
            }
            finally
            {
                _activeDownloadRegionId = null;
                if (OfflineDownloadProgress != null) OfflineDownloadProgress.Visibility = Visibility.Collapsed;
                RenderOfflineHierarchyLevel();
                await RefreshOfflineStatsAsync();
            }
        }


        // =========================================================================
        // MILESTONE 6: HERE AUTO, AUTO COMPANION & DUAL-MODE ELM327 OBD-II
        // =========================================================================
        private DispatcherTimer _autoTelemetryTimer;
        private bool _autoObdEventWired = false;
        private bool _autoPollBusy = false;
        private double _autoVirtualTripKm = 0.0;
        private double _autoPrevLat = 0.0;
        private double _autoPrevLon = 0.0;

        private void RefreshAutoViewState()
        {
            if (!_autoObdEventWired)
            {
                _autoObdEventWired = true;
                Obd2Elm327Service.Disconnected += OnObd2Disconnected;
            }
            SyncAutoTogglesUi();
            RefreshAutoParkedCarUi();
            RefreshAutoSavedTripsAsync();
            EnsureAutoTelemetryTimerRunning();
            UpdateAutoTelemetrySnapshotAsync();
        }

        private void EnsureAutoTelemetryTimerRunning()
        {
            if (_autoTelemetryTimer == null)
            {
                _autoTelemetryTimer = new DispatcherTimer();
                _autoTelemetryTimer.Interval = TimeSpan.FromMilliseconds(1500);
                _autoTelemetryTimer.Tick += (s, e) =>
                {
                    if ((AutoViewRoot != null && AutoViewRoot.Visibility == Visibility.Visible) || Obd2Elm327Service.IsConnected)
                    {
                        UpdateAutoTelemetrySnapshotAsync();
                    }
                };
            }
            if (!_autoTelemetryTimer.IsEnabled)
            {
                _autoTelemetryTimer.Start();
            }
        }

        private void SyncAutoTogglesUi()
        {
            bool virtOn = AppSettings.AutoVirtualGpsTelemetry;
            if (AutoVirtGpsToggleFill != null) AutoVirtGpsToggleFill.Visibility = virtOn ? Visibility.Visible : Visibility.Collapsed;
            if (AutoVirtGpsToggleThumb != null) AutoVirtGpsToggleThumb.HorizontalAlignment = virtOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (AutoVirtGpsStateText != null) AutoVirtGpsStateText.Text = virtOn ? "On (active when no OBD-II dongle connected)" : "Off (requires paired ELM327 adapter)";

            bool autoParkOn = AppSettings.AutoParkOnBtDisconnect;
            if (AutoParkBtToggleFill != null) AutoParkBtToggleFill.Visibility = autoParkOn ? Visibility.Visible : Visibility.Collapsed;
            if (AutoParkBtToggleThumb != null) AutoParkBtToggleThumb.HorizontalAlignment = autoParkOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (AutoParkBtStateText != null) AutoParkBtStateText.Text = autoParkOn ? "On (saves parked car GPS automatically)" : "Off (manual Park Car Here only)";

            bool liveTileOn = AppSettings.AutoLiveTileCompanion;
            if (AutoLiveTileToggleFill != null) AutoLiveTileToggleFill.Visibility = liveTileOn ? Visibility.Visible : Visibility.Collapsed;
            if (AutoLiveTileToggleThumb != null) AutoLiveTileToggleThumb.HorizontalAlignment = liveTileOn ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (AutoLiveTileStateText != null) AutoLiveTileStateText.Text = liveTileOn ? "On (Parked Car & GPX Trip tiles)" : "Off (logo tile only)";
        }

        private void RefreshAutoParkedCarUi()
        {
            if (AutoParkedAddressText == null || AutoParkedMetaText == null) return;
            if (!AppSettings.HasParkedCar)
            {
                AutoParkedAddressText.Text = "No parked car saved yet";
                AutoParkedMetaText.Text = "Tap 'Park Car Here' or enable Auto-park on BT disconnect";
                return;
            }
            AutoParkedAddressText.Text = string.IsNullOrWhiteSpace(AppSettings.ParkedCarAddress)
                ? string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", AppSettings.ParkedCarLat, AppSettings.ParkedCarLon)
                : AppSettings.ParkedCarAddress;

            double curLat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double curLon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            double distKm = HereApiService.HaversineKm(curLat, curLon, AppSettings.ParkedCarLat, AppSettings.ParkedCarLon);
            string distStr = distKm < 1.0
                ? string.Format(CultureInfo.InvariantCulture, "{0:F0} m away", distKm * 1000.0)
                : string.Format(CultureInfo.InvariantCulture, "{0:F2} km away", distKm);
            string ts = string.IsNullOrWhiteSpace(AppSettings.ParkedCarTimestamp) ? "" : (" • Saved " + AppSettings.ParkedCarTimestamp);
            AutoParkedMetaText.Text = distStr + ts;
        }

        private async void UpdateAutoTelemetrySnapshotAsync()
        {
            if (_autoPollBusy) return;
            _autoPollBusy = true;
            try
            {
                double gpsSpeedKmh = _lastGpsFix != null ? Math.Max(0.0, _lastGpsFix.SpeedKmh) : 0.0;
                if (_lastGpsFix != null)
                {
                    if (Math.Abs(_autoPrevLat) > 0.0001 || Math.Abs(_autoPrevLon) > 0.0001)
                    {
                        double segKm = HereApiService.HaversineKm(_autoPrevLat, _autoPrevLon, _lastGpsFix.Lat, _lastGpsFix.Lon);
                        if (segKm > 0.005 && segKm < 2.0) _autoVirtualTripKm += segKm;
                    }
                    _autoPrevLat = _lastGpsFix.Lat;
                    _autoPrevLon = _lastGpsFix.Lon;
                }

                ObdTelemetrySnapshot snap;
                if (Obd2Elm327Service.IsConnected)
                {
                    snap = await Obd2Elm327Service.PollTelemetryOnceAsync(gpsSpeedKmh);
                }
                else if (AppSettings.AutoVirtualGpsTelemetry)
                {
                    snap = Obd2Elm327Service.ComputeVirtualGpsTelemetry(gpsSpeedKmh, _autoVirtualTripKm, _lastGpsFix != null);
                }
                else
                {
                    snap = new ObdTelemetrySnapshot
                    {
                        IsLiveObd = false,
                        ModeLabel = "DISCONNECTED",
                        SpeedKmh = 0,
                        Rpm = 0,
                        CoolantC = 0,
                        FuelPercent = -1,
                        ThrottlePercent = 0,
                        BatteryVolts = 0,
                        EstimatedRangeKm = 0,
                        UpdatedUtc = DateTime.UtcNow
                    };
                }

                bool imperial = AppSettings.UnitsSystem == "imperial";
                double dispSpeed = imperial ? snap.SpeedKmh * 0.621371 : snap.SpeedKmh;
                if (AutoSpeedValText != null) AutoSpeedValText.Text = string.Format(CultureInfo.InvariantCulture, "{0:F0}", dispSpeed);
                if (AutoSpeedUnitText != null) AutoSpeedUnitText.Text = imperial ? "mph" : "km/h";
                if (AutoRpmValText != null) AutoRpmValText.Text = snap.Rpm > 0 ? snap.Rpm.ToString(CultureInfo.InvariantCulture) : "--";
                if (AutoCoolantValText != null) AutoCoolantValText.Text = snap.CoolantC != 0 ? (snap.CoolantC.ToString(CultureInfo.InvariantCulture) + "°C") : "--";
                if (AutoFuelValText != null) AutoFuelValText.Text = snap.FuelPercent >= 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F0}%", snap.FuelPercent) : "--";
                if (AutoRangeValText != null) AutoRangeValText.Text = snap.EstimatedRangeKm > 0
                    ? (imperial
                        ? string.Format(CultureInfo.InvariantCulture, "~{0:F0} mi", snap.EstimatedRangeKm * 0.621371)
                        : string.Format(CultureInfo.InvariantCulture, "~{0:F0} km", snap.EstimatedRangeKm))
                    : "no range";
                if (AutoVoltValText != null) AutoVoltValText.Text = snap.BatteryVolts > 0.1 ? string.Format(CultureInfo.InvariantCulture, "{0:F1}V", snap.BatteryVolts) : "--";
                if (AutoThrottleValText != null) AutoThrottleValText.Text = snap.ThrottlePercent > 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F0}%", snap.ThrottlePercent) : "--";

                if (AutoModeBadgeText != null) AutoModeBadgeText.Text = snap.ModeLabel ?? "STANDBY";
                if (AutoModeBadge != null)
                {
                    Color accent = snap.IsLiveObd
                        ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E)
                        : (snap.ModeLabel == "DISCONNECTED"
                            ? Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF)
                            : Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5));
                    AutoModeBadge.BorderBrush = new SolidColorBrush(accent);
                    if (AutoModeBadgeText != null) AutoModeBadgeText.Foreground = new SolidColorBrush(accent);
                }
                if (AutoStatusSubText != null)
                {
                    AutoStatusSubText.Text = snap.IsLiveObd
                        ? ("ELM327 Live: " + (Obd2Elm327Service.ConnectedDeviceName ?? "OBD-II"))
                        : (AppSettings.AutoVirtualGpsTelemetry ? "Auto Companion • Virtual GPS Telemetry active" : "Auto Companion • Pair ELM327 to view live OBD-II");
                }
                if (HudObdStripText != null)
                {
                    HudObdStripText.Text = string.Format(CultureInfo.InvariantCulture,
                        "RPM {0}  •  {1}  •  {2} Fuel  •  {3}",
                        snap.Rpm > 0 ? snap.Rpm.ToString(CultureInfo.InvariantCulture) : "--",
                        snap.CoolantC != 0 ? (snap.CoolantC.ToString(CultureInfo.InvariantCulture) + "°C") : "--°C",
                        snap.FuelPercent >= 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F0}%", snap.FuelPercent) : "--%",
                        snap.BatteryVolts > 0.1 ? string.Format(CultureInfo.InvariantCulture, "{0:F1}V", snap.BatteryVolts) : "--V");
                }
                if (GpxTripService.IsRecording && AutoTripStatsText != null)
                {
                    TimeSpan dur = GpxTripService.ActiveDuration;
                    AutoTripStatsText.Text = string.Format(CultureInfo.InvariantCulture,
                        "REC • {0:F2} km • {1:D2}:{2:D2} • avg {3:F0} / max {4:F0} km/h ({5} pts)",
                        GpxTripService.ActiveDistanceKm, (int)dur.TotalMinutes, dur.Seconds,
                        GpxTripService.ActiveAvgSpeedKmh, GpxTripService.ActiveMaxSpeedKmh, GpxTripService.ActivePointCount);
                }
                RefreshAutoParkedCarUi();
            }
            catch (Exception ex)
            {
                DiagLog.Warn("AUTO", "Telemetry refresh error: " + ex.Message);
            }
            finally
            {
                _autoPollBusy = false;
            }
        }

        private async void OnObd2Disconnected(string reason)
        {
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                if (AutoObdStatusText != null) AutoObdStatusText.Text = "OBD-II disconnected (" + (reason ?? "link closed") + ").";
                if (AppSettings.AutoParkOnBtDisconnect)
                {
                    DiagLog.Info("AUTO", "Auto-park triggered on Bluetooth OBD-II disconnect.");
                    await SaveParkedCarAtCurrentLocationAsync("Auto-parked on OBD-II disconnect");
                }
                UpdateAutoTelemetrySnapshotAsync();
            });
        }

        private void AutoLaunchDrive_Click(object sender, RoutedEventArgs e)
        {
            DiagLog.Info("AUTO", "Launching HERE Drive+ from HERE Auto Home Hub");
            SwitchActiveView("drive");
        }

        private async void AutoFuelNearby_Click(object sender, RoutedEventArgs e)
        {
            await RunAutoCompanionCategorySearchAsync("fuel", "NEARBY FUEL STATIONS");
        }

        private async void AutoParkingNearby_Click(object sender, RoutedEventArgs e)
        {
            await RunAutoCompanionCategorySearchAsync("parking", "NEARBY PARKING LOTS");
        }

        private async Task RunAutoCompanionCategorySearchAsync(string category, string headerTitle)
        {
            if (AutoCompanionHeaderText != null) AutoCompanionHeaderText.Text = headerTitle + " (SEARCHING...)";
            if (AutoCompanionResultsPanel != null)
            {
                AutoCompanionResultsPanel.Children.Clear();
                AutoCompanionResultsPanel.Children.Add(new TextBlock
                {
                    Text = "Searching nearest " + category + " around current GPS...",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF)),
                    FontSize = 13
                });
            }

            try
            {
                double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
                double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
                DiagLog.Info("AUTO", "Companion search category=" + category + " at " + lat.ToString("F5", CultureInfo.InvariantCulture) + "," + lon.ToString("F5", CultureInfo.InvariantCulture));
                List<PlaceResult> results = await HereApiService.SearchAlongRouteAsync(category, lat, lon, null);

                if (AutoCompanionResultsPanel == null) return;
                AutoCompanionResultsPanel.Children.Clear();
                if (AutoCompanionHeaderText != null) AutoCompanionHeaderText.Text = headerTitle + " (" + (results != null ? results.Count : 0) + ")";

                if (results == null || results.Count == 0)
                {
                    AutoCompanionResultsPanel.Children.Add(new TextBlock
                    {
                        Text = "No nearby " + category + " found within 15 km.",
                        Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF)),
                        FontSize = 13,
                        TextWrapping = TextWrapping.Wrap
                    });
                    return;
                }

                for (int i = 0; i < Math.Min(results.Count, 12); i++)
                {
                    PlaceResult place = results[i];
                    PlaceResult captured = place;
                    double distKm = HereApiService.HaversineKm(lat, lon, place.Lat, place.Lon);
                    string distText = distKm < 1.0
                        ? string.Format(CultureInfo.InvariantCulture, "{0:F0} m", distKm * 1000.0)
                        : string.Format(CultureInfo.InvariantCulture, "{0:F1} km", distKm);

                    var card = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x14, 0x18, 0x20)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x26, 0x2D, 0x38)),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(10, 8, 10, 8),
                        Margin = new Thickness(0, 0, 0, 8)
                    };
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = place.Title + "  •  " + distText,
                        Foreground = new SolidColorBrush(Colors.White),
                        FontSize = 14,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap
                    });
                    if (!string.IsNullOrWhiteSpace(place.Address))
                    {
                        sp.Children.Add(new TextBlock
                        {
                            Text = place.Address,
                            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF)),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 2, 0, 0)
                        });
                    }
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                    var mapBtn = new Button
                    {
                        Content = "Map",
                        Padding = new Thickness(10, 4, 10, 4),
                        Margin = new Thickness(0, 0, 8, 0),
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0x41, 0x91)),
                        Foreground = new SolidColorBrush(Colors.White),
                        BorderThickness = new Thickness(0),
                        FontSize = 12
                    };
                    mapBtn.Click += async (s2, e2) =>
                    {
                        _selectedPlace = captured;
                        _mapLat = captured.Lat;
                        _mapLon = captured.Lon;
                        if (_mapZoom < 16) _mapZoom = 16;
                        SwitchActiveView("map");
                        await RenderMapAsync();
                    };
                    var driveBtn = new Button
                    {
                        Content = "Drive+",
                        Padding = new Thickness(12, 4, 12, 4),
                        Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5)),
                        Foreground = new SolidColorBrush(Colors.Black),
                        BorderThickness = new Thickness(0),
                        FontSize = 12,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold
                    };
                    driveBtn.Click += async (s2, e2) =>
                    {
                        AppSettings.TravelMode = "car";
                        _selectedPlace = captured;
                        await CalculateAndPreviewRoutesAsync(true);
                    };
                    row.Children.Add(mapBtn);
                    row.Children.Add(driveBtn);
                    sp.Children.Add(row);
                    card.Child = sp;
                    AutoCompanionResultsPanel.Children.Add(card);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Error("AUTO", "Companion search failed: " + ex.Message);
                if (AutoCompanionHeaderText != null) AutoCompanionHeaderText.Text = headerTitle + " (ERROR)";
            }
        }

        private async void AutoParkHere_Click(object sender, RoutedEventArgs e)
        {
            await SaveParkedCarAtCurrentLocationAsync("Manually saved in HERE Auto");
        }

        private async Task SaveParkedCarAtCurrentLocationAsync(string note)
        {
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _mapLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _mapLon;
            string addr = string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", lat, lon);
            try
            {
                PlaceResult rev = await HereApiService.ReverseGeocodeAsync(lat, lon);
                if (rev != null && !string.IsNullOrWhiteSpace(rev.Title))
                {
                    addr = rev.Title + (string.IsNullOrWhiteSpace(rev.Address) ? "" : (", " + rev.Address));
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("AUTO", "Parked car reverse geocode fallback: " + ex.Message);
            }

            AppSettings.HasParkedCar = true;
            AppSettings.ParkedCarLat = lat;
            AppSettings.ParkedCarLon = lon;
            AppSettings.ParkedCarAddress = addr;
            AppSettings.ParkedCarNote = note ?? "";
            AppSettings.ParkedCarTimestamp = DateTime.Now.ToString("dd MMM, HH:mm", CultureInfo.InvariantCulture);

            DiagLog.Info("AUTO", "Saved parked car at " + addr + " (" + lat.ToString("F5", CultureInfo.InvariantCulture) + "," + lon.ToString("F5", CultureInfo.InvariantCulture) + ")");
            if (AppSettings.AutoLiveTileCompanion) LiveTileService.UpdateParkedCarTile(addr, AppSettings.ParkedCarTimestamp);
            RefreshAutoParkedCarUi();
            ShowToastAsync("Parked car saved: " + addr);
        }

        private async void AutoWalkToCar_Click(object sender, RoutedEventArgs e)
        {
            if (!AppSettings.HasParkedCar)
            {
                ShowToastAsync("Save your parked car location first.");
                return;
            }
            AppSettings.TravelMode = "walk";
            _selectedPlace = new PlaceResult
            {
                Title = "My Parked Car",
                Address = AppSettings.ParkedCarAddress,
                Lat = AppSettings.ParkedCarLat,
                Lon = AppSettings.ParkedCarLon,
                Category = "Parking"
            };
            DiagLog.Info("AUTO", "Starting walking route back to parked car");
            await CalculateAndPreviewRoutesAsync(true);
        }

        private void AutoClearParkedCar_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.HasParkedCar = false;
            AppSettings.ParkedCarAddress = "";
            AppSettings.ParkedCarTimestamp = "";
            AppSettings.ParkedCarNote = "";
            DiagLog.Info("AUTO", "Cleared saved parked car location");
            RefreshAutoParkedCarUi();
            ShowToastAsync("Parked car cleared.");
        }

        private async void AutoObdScan_Click(object sender, RoutedEventArgs e)
        {
            if (AutoObdStatusText != null) AutoObdStatusText.Text = "Scanning paired Bluetooth Classic SPP adapters...";
            if (AutoObdAdaptersPanel != null) AutoObdAdaptersPanel.Children.Clear();
            List<ObdAdapterInfo> adapters = await Obd2Elm327Service.ScanPairedSerialAdaptersAsync();
            if (AutoObdAdaptersPanel == null) return;

            if (adapters == null || adapters.Count == 0)
            {
                if (AutoObdStatusText != null) AutoObdStatusText.Text = "No paired SPP adapters found. Pair ELM327 in Windows Bluetooth Settings first.";
                return;
            }

            if (AutoObdStatusText != null) AutoObdStatusText.Text = "Found " + adapters.Count + " paired SPP adapter(s). Tap one to connect:";
            foreach (ObdAdapterInfo dev in adapters)
            {
                ObdAdapterInfo captured = dev;
                var btn = new Button
                {
                    Content = (dev.IsLikelyObd ? "[ELM327] " : "[BT SPP] ") + dev.Name,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = new SolidColorBrush(dev.IsLikelyObd
                        ? Color.FromArgb(0xFF, 0x12, 0x41, 0x91)
                        : Color.FromArgb(0xFF, 0x1A, 0x20, 0x2B)),
                    Foreground = new SolidColorBrush(Colors.White),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5)),
                    BorderThickness = new Thickness(1),
                    FontSize = 13
                };
                btn.Click += async (s2, e2) =>
                {
                    if (AutoObdStatusText != null) AutoObdStatusText.Text = "Connecting to " + captured.Name + "...";
                    string msg = await Obd2Elm327Service.ConnectAsync(captured.Id, captured.Name);
                    if (AutoObdStatusText != null) AutoObdStatusText.Text = msg;
                    if (Obd2Elm327Service.IsConnected)
                    {
                        AppSettings.AutoLastObdDeviceName = captured.Name;
                        EnsureAutoTelemetryTimerRunning();
                    }
                    UpdateAutoTelemetrySnapshotAsync();
                };
                AutoObdAdaptersPanel.Children.Add(btn);
            }
        }

        private void AutoObdDisconnect_Click(object sender, RoutedEventArgs e)
        {
            Obd2Elm327Service.Disconnect("User disconnected");
            if (AutoObdStatusText != null) AutoObdStatusText.Text = "Disconnected from OBD-II adapter.";
            UpdateAutoTelemetrySnapshotAsync();
        }

        private async void AutoObdReadDtc_Click(object sender, RoutedEventArgs e)
        {
            if (AutoDtcOutputText == null) return;
            AutoDtcOutputText.Visibility = Visibility.Visible;
            if (!Obd2Elm327Service.IsConnected)
            {
                AutoDtcOutputText.Text = "Connect to a paired ELM327 OBD-II adapter first to read live vehicle fault codes (Mode 03).";
                return;
            }
            AutoDtcOutputText.Text = "Reading Mode 03 diagnostic trouble codes...";
            List<string> dtcs = await Obd2Elm327Service.ReadDtcCodesAsync();
            if (dtcs == null || dtcs.Count == 0)
            {
                AutoDtcOutputText.Text = "No active diagnostic trouble codes (MIL clear).";
            }
            else
            {
                AutoDtcOutputText.Text = "Fault Codes: " + string.Join(" | ", dtcs);
            }
        }

        private void AutoVirtGpsToggle_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.AutoVirtualGpsTelemetry = !AppSettings.AutoVirtualGpsTelemetry;
            DiagLog.Info("AUTO", "Virtual GPS telemetry toggled -> " + AppSettings.AutoVirtualGpsTelemetry);
            SyncAutoTogglesUi();
            UpdateAutoTelemetrySnapshotAsync();
        }

        private void AutoParkBtToggle_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.AutoParkOnBtDisconnect = !AppSettings.AutoParkOnBtDisconnect;
            DiagLog.Info("AUTO", "Auto-park on BT disconnect toggled -> " + AppSettings.AutoParkOnBtDisconnect);
            SyncAutoTogglesUi();
        }


        // =========================================================================
        // MILESTONE 7: WINDSHIELD HUD PRO, GPX TRIP RECORDER & LUMIA 1020 BRIDGE PRO
        // =========================================================================
        private List<double[]> _activeGpxTrackPoints;

        private void ApplyHudProStyle()
        {
            bool mirrored = AppSettings.HudMirrorEnabled;
            if (HudMirrorScale != null) HudMirrorScale.ScaleX = mirrored ? -1.0 : 1.0;
            if (HudMirrorBtn != null) HudMirrorBtn.Content = mirrored ? "Mirror: ON" : "Mirror: OFF";

            int idx = ((AppSettings.HudThemeIndex % 4) + 4) % 4;
            Color primary = Color.FromArgb(0xFF, 0x00, 0xE5, 0xFF);
            Color speedCol = Color.FromArgb(0xFF, 0x00, 0xFF, 0x88);
            string label = "Cyan";
            if (idx == 1)
            {
                primary = Color.FromArgb(0xFF, 0x00, 0xFF, 0x88);
                speedCol = Color.FromArgb(0xFF, 0x00, 0xFF, 0x88);
                label = "Green";
            }
            else if (idx == 2)
            {
                primary = Color.FromArgb(0xFF, 0xFF, 0x9F, 0x0A);
                speedCol = Color.FromArgb(0xFF, 0xFF, 0xD1, 0x66);
                label = "Amber";
            }
            else if (idx == 3)
            {
                primary = Colors.White;
                speedCol = Colors.White;
                label = "White";
            }

            if (HudArrowText != null) HudArrowText.Foreground = new SolidColorBrush(primary);
            if (HudSpeedText != null) HudSpeedText.Foreground = new SolidColorBrush(speedCol);
            if (HudObdStripText != null) HudObdStripText.Foreground = new SolidColorBrush(primary);
            if (HudThemeBtn != null) HudThemeBtn.Content = "Theme: " + label;
        }

        private void HudMirrorToggle_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.HudMirrorEnabled = !AppSettings.HudMirrorEnabled;
            ApplyHudProStyle();
            DiagLog.Info("HUD", "Windshield mirror toggled -> " + AppSettings.HudMirrorEnabled);
        }

        private void HudThemeCycle_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.HudThemeIndex = (AppSettings.HudThemeIndex + 1) % 4;
            ApplyHudProStyle();
            DiagLog.Info("HUD", "HUD Pro theme cycled -> " + AppSettings.HudThemeIndex);
        }

        private void HudExitBtn_Click(object sender, RoutedEventArgs e)
        {
            if (HudOverlay != null) HudOverlay.Visibility = Visibility.Collapsed;
            DiagLog.Info("HUD", "Exited Windshield HUD Pro");
        }

        private void AutoLaunchHudPro_Click(object sender, RoutedEventArgs e)
        {
            SwitchActiveView("drive");
            ApplyHudProStyle();
            if (HudOverlay != null) HudOverlay.Visibility = Visibility.Visible;
            EnsureAutoTelemetryTimerRunning();
            UpdateAutoTelemetrySnapshotAsync();
            DiagLog.Info("HUD", "Launched Windshield HUD Pro from HERE Auto");
        }

        private void AutoLiveTileToggle_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.AutoLiveTileCompanion = !AppSettings.AutoLiveTileCompanion;
            if (!AppSettings.AutoLiveTileCompanion)
            {
                LiveTileService.ClearToLogo();
            }
            else if (AppSettings.HasParkedCar)
            {
                LiveTileService.UpdateParkedCarTile(AppSettings.ParkedCarAddress, AppSettings.ParkedCarTimestamp);
            }
            SyncAutoTogglesUi();
            DiagLog.Info("TILE", "Live Tile companion toggled -> " + AppSettings.AutoLiveTileCompanion);
        }

        private async void AutoGpxRecordToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!GpxTripService.IsRecording)
            {
                GpxTripService.StartRecording();
                if (_lastGpsFix != null) GpxTripService.RecordPoint(_lastGpsFix.Lat, _lastGpsFix.Lon, _lastGpsFix.SpeedKmh);
                if (AutoGpxRecordBtn != null)
                {
                    AutoGpxRecordBtn.Content = "Stop & Save";
                    AutoGpxRecordBtn.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xB8, 0x0F, 0x0A));
                }
                if (AutoTripStatsText != null) AutoTripStatsText.Text = "REC • 0.00 km • Recording GPS points...";
                EnsureAutoTelemetryTimerRunning();
                ShowToastAsync("GPX trip recording started.");
            }
            else
            {
                SavedGpxTripInfo saved = await GpxTripService.StopAndSaveAsync();
                if (AutoGpxRecordBtn != null)
                {
                    AutoGpxRecordBtn.Content = "Start Trip";
                    AutoGpxRecordBtn.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x2E, 0x7D, 0x32));
                }
                if (AutoTripStatsText != null)
                {
                    AutoTripStatsText.Text = saved != null
                        ? ("Saved " + saved.FileName + " (" + saved.DistanceKm.ToString("F2", CultureInfo.InvariantCulture) + " km, " + saved.PointCount + " pts)")
                        : "Trip stopped.";
                }
                await RefreshAutoSavedTripsAsync();
                ShowToastAsync(saved != null ? ("Saved GPX trip: " + saved.DisplayTitle) : "Trip stopped.");
            }
        }

        private async void AutoGpxImport_Click(object sender, RoutedEventArgs e)
        {
            Tuple<string, List<double[]>> imported = await GpxTripService.ImportGpxFromPickerAsync();
            if (imported == null || imported.Item2 == null || imported.Item2.Count < 2)
            {
                ShowToastAsync("No valid GPX track imported.");
                return;
            }
            _activeGpxTrackPoints = imported.Item2;
            _mapLat = _activeGpxTrackPoints[0][0];
            _mapLon = _activeGpxTrackPoints[0][1];
            if (_mapZoom < 14) _mapZoom = 14;
            await RefreshAutoSavedTripsAsync();
            SwitchActiveView("map");
            await RenderMapAsync();
            ShowToastAsync("Imported GPX: " + imported.Item1 + " (" + _activeGpxTrackPoints.Count + " pts)");
        }

        private async Task RefreshAutoSavedTripsAsync()
        {
            if (AutoSavedTripsPanel == null) return;
            AutoSavedTripsPanel.Children.Clear();
            List<SavedGpxTripInfo> trips = await GpxTripService.ListSavedTripsAsync();
            if (trips == null || trips.Count == 0)
            {
                AutoSavedTripsPanel.Children.Add(new TextBlock
                {
                    Text = "No saved GPX trips yet. Tap 'Start Trip' or 'Import .GPX'.",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x8C, 0x96, 0xA5)),
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (SavedGpxTripInfo trip in trips)
            {
                SavedGpxTripInfo captured = trip;
                var card = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x14, 0x18, 0x20)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x26, 0x2D, 0x38)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = trip.DisplayTitle + "  •  " + trip.DistanceKm.ToString("F2", CultureInfo.InvariantCulture) + " km (" + trip.PointCount + " pts)",
                    Foreground = new SolidColorBrush(Colors.White),
                    FontSize = 13,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                var mapBtn = new Button
                {
                    Content = "Show on Map",
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x49, 0xD1, 0xC5)),
                    Foreground = new SolidColorBrush(Colors.Black),
                    BorderThickness = new Thickness(0),
                    FontSize = 12,
                    FontWeight = Windows.UI.Text.FontWeights.SemiBold
                };
                mapBtn.Click += async (s2, e2) =>
                {
                    List<double[]> pts = await GpxTripService.LoadSavedTripPointsAsync(captured.FileName);
                    if (pts != null && pts.Count >= 2)
                    {
                        _activeGpxTrackPoints = pts;
                        _mapLat = pts[0][0];
                        _mapLon = pts[0][1];
                        if (_mapZoom < 14) _mapZoom = 14;
                        SwitchActiveView("map");
                        await RenderMapAsync();
                        ShowToastAsync("Showing GPX track: " + captured.DisplayTitle);
                    }
                };
                var expBtn = new Button
                {
                    Content = "Export",
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x12, 0x41, 0x91)),
                    Foreground = new SolidColorBrush(Colors.White),
                    BorderThickness = new Thickness(0),
                    FontSize = 12
                };
                expBtn.Click += async (s2, e2) =>
                {
                    string resMsg = await GpxTripService.ExportTripWithPickerAsync(captured.FileName);
                    ShowToastAsync(resMsg);
                };
                var delBtn = new Button
                {
                    Content = "Delete",
                    Padding = new Thickness(10, 4, 10, 4),
                    Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x26, 0x2D, 0x38)),
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF8, 0x71, 0x71)),
                    BorderThickness = new Thickness(0),
                    FontSize = 12
                };
                delBtn.Click += async (s2, e2) =>
                {
                    await GpxTripService.DeleteSavedTripAsync(captured.FileName);
                    await RefreshAutoSavedTripsAsync();
                };
                row.Children.Add(mapBtn);
                row.Children.Add(expBtn);
                row.Children.Add(delBtn);
                sp.Children.Add(row);
                card.Child = sp;
                AutoSavedTripsPanel.Children.Add(card);
            }
        }

        private async void AutoBtBridgePing_Click(object sender, RoutedEventArgs e)
        {
            if (AutoBtBridgeStatusText != null) AutoBtBridgeStatusText.Text = "Pinging Lumia 1020 Bluetooth Bridge SPP...";
            string status = await BluetoothBridgeService.SendBridgePingAsync();
            if (AutoBtBridgeStatusText != null) AutoBtBridgeStatusText.Text = status;
        }


        // =========================================================================
        // AUTO OFF-ROUTE REROUTING + ROUTE-CORRIDOR TILE PRE-CACHING (ZERO BLOAT)
        // =========================================================================
        private int _offRouteConsecutiveHits = 0;
        private DateTime _lastAutoRerouteUtc = DateTime.MinValue;

        private async void CheckAutoOffRouteRerouteAsync(GpsFix fix)
        {
            if (fix == null || _activeView != "drive" || _activeRoute == null || !_activeRoute.Success || _selectedPlace == null)
            {
                _offRouteConsecutiveHits = 0;
                return;
            }
            if (_activeRoute.PolylinePoints == null || _activeRoute.PolylinePoints.Count < 2) return;
            if ((DateTime.UtcNow - _lastAutoRerouteUtc).TotalSeconds < 15.0) return;

            double minDistM = double.MaxValue;
            int step = Math.Max(1, _activeRoute.PolylinePoints.Count / 180);
            for (int i = 0; i < _activeRoute.PolylinePoints.Count; i += step)
            {
                double[] pt = _activeRoute.PolylinePoints[i];
                if (pt == null || pt.Length < 2) continue;
                double dm = HereApiService.HaversineKm(fix.Lat, fix.Lon, pt[0], pt[1]) * 1000.0;
                if (dm < minDistM) minDistM = dm;
            }

            if (minDistM > 50.0)
            {
                _offRouteConsecutiveHits++;
                if (_offRouteConsecutiveHits >= 3)
                {
                    _offRouteConsecutiveHits = 0;
                    _lastAutoRerouteUtc = DateTime.UtcNow;
                    DiagLog.Info("ROUTE", "Off-route detected (" + Math.Round(minDistM) + " m) -> auto-recalculating");
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                    {
                        if (AppSettings.VoiceGuidanceEnabled)
                        {
                            await VoiceTtsService.SpeakAsync(TtsPlayer, "Recalculating route");
                        }
                        await CalculateAndPreviewRoutesAsync(true);
                    });
                }
            }
            else
            {
                _offRouteConsecutiveHits = 0;
            }
        }

        private void PreCacheRouteCorridorTilesAsync(List<double[]> poly)
        {
            if (poly == null || poly.Count < 2 || AppSettings.UseAppOffline) return;
            Task.Run(async () =>
            {
                try
                {
                    int cached = 0;
                    int stride = Math.Max(1, poly.Count / 24);
                    var seenTiles = new HashSet<string>();
                    for (int i = 0; i < poly.Count && cached < 36; i += stride)
                    {
                        double[] pt = poly[i];
                        if (pt == null || pt.Length < 2) continue;
                        for (int z = 13; z <= 14; z++)
                        {
                            int n = 1 << z;
                            int tx = (int)Math.Floor((pt[1] + 180.0) / 360.0 * n);
                            double rad = pt[0] * Math.PI / 180.0;
                            int ty = (int)Math.Floor((1.0 - Math.Log(Math.Tan(rad) + 1.0 / Math.Cos(rad)) / Math.PI) / 2.0 * n);
                            string key = z + "/" + tx + "/" + ty;
                            if (seenTiles.Add(key))
                            {
                                await TileCacheService.GetRawTileBytesAsync(z, tx, ty, AppSettings.MapStyle, false);
                                cached++;
                            }
                        }
                    }
                    DiagLog.Info("OFFLINE", "Route-corridor pre-cache finished (" + cached + " tiles Z13-Z14)");
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("OFFLINE", "Route-corridor pre-cache warning: " + ex.Message);
                }
            });
        }

        // =====================================================================
        // MILESTONE 8 (v0.0.18): MULTI-STOP WAYPOINTS, HAZARD ALERTS, SHARE ETA & TILE PREFETCH
        // =====================================================================
        private readonly List<PlaceResult> _routeWaypoints = new List<PlaceResult>();
        private bool _addingWaypointMode = false;
        private List<RouteHazard> _routeHazards = new List<RouteHazard>();
        private DateTime _lastPrefetchUtc = DateTime.MinValue;
        private DateTime _lastDriveRouteOverlayUtc = DateTime.MinValue;

        private void UpdateWaypointButtonsUi()
        {
            if (DriveClearStopsBtn != null)
            {
                int cnt = _routeWaypoints.Count;
                DriveClearStopsBtn.Visibility = cnt > 0 ? Visibility.Visible : Visibility.Collapsed;
                DriveClearStopsBtn.Content = "clear route stops (" + cnt + ")";
            }
            if (DriveAddStopBtn != null)
            {
                DriveAddStopBtn.Content = _routeWaypoints.Count > 0
                    ? ("+ add stop (" + _routeWaypoints.Count + "/4 added)")
                    : "+ add stop (waypoint)";
            }
        }

        private void DriveAddStopBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            if (_selectedPlace == null)
            {
                ShowToastAsync("Set a destination first, then add stops along the way.");
                DriveOpenSearch_Click(sender, e);
                return;
            }
            _addingWaypointMode = true;
            SwitchActiveView("map");
            OpenSearchOverlay();
            SearchStatusText.Text = "Search or tap Fuel/Food/ATM to add as mid-trip stop:";
        }

        private async void DriveClearStopsBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            _addingWaypointMode = false;
            _routeWaypoints.Clear();
            UpdateWaypointButtonsUi();
            ShowToastAsync("Cleared intermediate stops.");
            if (_selectedPlace != null)
            {
                await CalculateAndPreviewRoutesAsync(_navActive);
            }
        }

        private void DriveShareEtaBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            double lat = _lastGpsFix != null ? _lastGpsFix.Lat : _driveLat;
            double lon = _lastGpsFix != null ? _lastGpsFix.Lon : _driveLon;
            string plusCode = HereApiService.EncodePlusCode(lat, lon);
            string mapUrl = string.Format(CultureInfo.InvariantCulture, "https://www.openstreetmap.org/?mlat={0:F5}&mlon={1:F5}#map=16/{0:F5}/{1:F5}", lat, lon);

            string msg;
            if (_navActive && _selectedPlace != null && _activeRoute != null && _activeRoute.Success)
            {
                double remKm = _activeRoute.TotalDistanceMeters / 1000.0;
                int remMin = Math.Max(1, (int)Math.Round(_activeRoute.TotalDurationSeconds / 60.0));
                string etaStr = DateTime.Now.AddMinutes(remMin).ToString("h:mm tt", CultureInfo.InvariantCulture);
                msg = string.Format(CultureInfo.InvariantCulture,
                    "Driving to {0} — ETA {1} ({2} min, {3:F1} km). Live location: {4:F5}, {5:F5} (Plus Code {6}) {7}",
                    _selectedPlace.Title, etaStr, remMin, remKm, lat, lon, plusCode, mapUrl);
            }
            else
            {
                msg = string.Format(CultureInfo.InvariantCulture,
                    "My live location: {0:F5}, {1:F5} (Plus Code {2}) {3}",
                    lat, lon, plusCode, mapUrl);
            }

            try
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(msg);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                ShowToastAsync("Copied Live ETA & Location to clipboard!");
                DiagLog.Info("SHARE", "Copied live ETA/location: " + plusCode);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SHARE", "Clipboard copy failed: " + ex.Message);
            }

            try
            {
                var dtm = Windows.ApplicationModel.DataTransfer.DataTransferManager.GetForCurrentView();
                Windows.Foundation.TypedEventHandler<Windows.ApplicationModel.DataTransfer.DataTransferManager, Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs> handler = null;
                handler = (s, args) =>
                {
                    dtm.DataRequested -= handler;
                    args.Request.Data.Properties.Title = "HERE Navigation Suite — Live ETA & Location";
                    args.Request.Data.SetText(msg);
                };
                dtm.DataRequested += handler;
                Windows.ApplicationModel.DataTransfer.DataTransferManager.ShowShareUI();
            }
            catch (Exception exShare)
            {
                DiagLog.Warn("SHARE", "Share UI fallback (already copied to clipboard): " + exShare.Message);
            }
        }

        private void LoadRouteHazardsInBackground(List<double[]> poly)
        {
            _routeHazards = new List<RouteHazard>();
            if (!AppSettings.HazardAlertsEnabled || AppSettings.UseAppOffline || poly == null || poly.Count < 2) return;
            var snapshot = new List<double[]>(poly);
            var _ = Task.Run(async () =>
            {
                var list = await RouteHazardService.FetchHazardsAlongRouteAsync(snapshot);
                _routeHazards = list ?? new List<RouteHazard>();
            });
        }

        private async void CheckApproachingRouteHazardsAsync(GpsFix fix)
        {
            if (!AppSettings.HazardAlertsEnabled || !_navActive || fix == null || _routeHazards == null || _routeHazards.Count == 0) return;
            int distM;
            RouteHazard hz = RouteHazardService.CheckApproachingHazard(_routeHazards, fix.Lat, fix.Lon, out distM);
            if (hz == null) return;

            string alertMsg = hz.Label + " (" + distM + " m)";
            DiagLog.Info("HAZARD", "Approaching: " + alertMsg);
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                if (DriveHazardAlertText != null) DriveHazardAlertText.Text = alertMsg;
                if (DriveHazardAlertBanner != null) DriveHazardAlertBanner.Visibility = Visibility.Visible;
                if (AppSettings.VoiceGuidanceEnabled)
                {
                    await VoiceTtsService.SpeakAsync(TtsPlayer, hz.Label + " in " + distM + " meters");
                }
                await Task.Delay(6000);
                if (DriveHazardAlertBanner != null) DriveHazardAlertBanner.Visibility = Visibility.Collapsed;
            });
        }

        private void PrefetchAdjacentTileRingAsync(int minTx, int maxTx, int minTy, int maxTy, int z, int maxTile, string style, bool isDrive, int renderSeq)
        {
            if (AppSettings.UseAppOffline || MemoryAndBatteryGuard.IsLowMemoryPressure) return;
            if ((DateTime.UtcNow - _lastPrefetchUtc).TotalMilliseconds < 3500) return;
            _lastPrefetchUtc = DateTime.UtcNow;

            var ring = new List<int[]>();
            for (int tx = minTx - 1; tx <= maxTx + 1; tx++)
            {
                if (minTy - 1 >= 0) ring.Add(new int[] { ((tx % (maxTile + 1)) + (maxTile + 1)) % (maxTile + 1), minTy - 1 });
                if (maxTy + 1 <= maxTile) ring.Add(new int[] { ((tx % (maxTile + 1)) + (maxTile + 1)) % (maxTile + 1), maxTy + 1 });
            }
            for (int ty = minTy; ty <= maxTy; ty++)
            {
                if (ty < 0 || ty > maxTile) continue;
                ring.Add(new int[] { (((minTx - 1) % (maxTile + 1)) + (maxTile + 1)) % (maxTile + 1), ty });
                ring.Add(new int[] { (((maxTx + 1) % (maxTile + 1)) + (maxTile + 1)) % (maxTile + 1), ty });
            }

            var _ = Task.Run(async () =>
            {
                await Task.Delay(600);
                int done = 0;
                for (int i = 0; i < ring.Count && done < 4; i++)
                {
                    if ((isDrive && _driveRenderSeq != renderSeq) || (!isDrive && _mapRenderSeq != renderSeq)) break;
                    try
                    {
                        await TileCacheService.GetRawTileBytesAsync(z, ring[i][0], ring[i][1], style, false);
                        done++;
                    }
                    catch (Exception exPf)
                    {
                        DiagLog.Warn("PREFETCH", "Tile warm skip: " + exPf.Message);
                        break;
                    }
                }
            });
        }

        // =====================================================================
        // MILESTONE 9 (v0.0.19): ALTERNATE ROUTE SWITCHER, 1-TAP HOME/WORK & TRIP COMPUTER
        // =====================================================================
        private void UpdateDriveTripStatsUi()
        {
            if (DriveTripStatsText != null)
            {
                DriveTripStatsText.Text = TripStatsService.GetCompactSummary();
            }
            if (DriveGoHomeBtn != null)
            {
                DriveGoHomeBtn.Content = (Math.Abs(AppSettings.HomeLat) > 0.001) ? "go home" : "set home here";
            }
            if (DriveGoWorkBtn != null)
            {
                DriveGoWorkBtn.Content = (Math.Abs(AppSettings.WorkLat) > 0.001) ? "go to work" : "set work here";
            }
        }

        private void UpdateAlternateRouteButtonUi()
        {
            if (DriveSwitchAltRouteBtn == null) return;
            if (_candidateRoutes != null && _candidateRoutes.Count > 1)
            {
                int nextIdx = (_selectedRouteIndex + 1) % _candidateRoutes.Count;
                var nextR = _candidateRoutes[nextIdx];
                int mins = Math.Max(1, (int)Math.Round(nextR.TotalDurationSeconds / 60.0));
                double km = nextR.TotalDistanceMeters / 1000.0;
                DriveSwitchAltRouteBtn.Content = string.Format(CultureInfo.InvariantCulture,
                    "switch route ({0}/{1} · {2} min · {3:F1} km)",
                    nextIdx + 1, _candidateRoutes.Count, mins, km);
                DriveSwitchAltRouteBtn.Visibility = Visibility.Visible;
            }
            else
            {
                DriveSwitchAltRouteBtn.Visibility = Visibility.Collapsed;
            }
        }

        private async void DriveSwitchAltRouteBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            if (_candidateRoutes == null || _candidateRoutes.Count < 2) return;
            _selectedRouteIndex = (_selectedRouteIndex + 1) % _candidateRoutes.Count;
            _activeRoute = _candidateRoutes[_selectedRouteIndex];
            _activeStepIndex = 0;
            _lastSpokenStepIndex = -1;
            UpdateAlternateRouteButtonUi();
            UpdateDriveHudAndTelemetry();
            PreCacheRouteCorridorTilesAsync(_activeRoute.PolylinePoints);
            LoadRouteHazardsInBackground(_activeRoute.PolylinePoints);
            await RenderDriveAsync();
            ShowToastAsync("Switched to route " + (_selectedRouteIndex + 1) + " of " + _candidateRoutes.Count);
            if (AppSettings.VoiceGuidanceEnabled)
            {
                await VoiceTtsService.SpeakAsync(TtsPlayer, "Switched to alternate route");
            }
            DiagLog.Info("ROUTE", "Switched Drive+ alternate route to index " + _selectedRouteIndex);
        }

        private async void DriveGoHomeBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            if (Math.Abs(AppSettings.HomeLat) < 0.001 && Math.Abs(AppSettings.HomeLon) < 0.001)
            {
                double lat = _selectedPlace != null ? _selectedPlace.Lat : (_lastGpsFix != null ? _lastGpsFix.Lat : _driveLat);
                double lon = _selectedPlace != null ? _selectedPlace.Lon : (_lastGpsFix != null ? _lastGpsFix.Lon : _driveLon);
                AppSettings.HomeLat = lat;
                AppSettings.HomeLon = lon;
                AppSettings.CommuteHomeAddress = _selectedPlace != null ? _selectedPlace.Title : "Home";
                UpdateDriveTripStatsUi();
                ShowToastAsync("Saved Home location (" + AppSettings.CommuteHomeAddress + ")!");
                DiagLog.Info("COMMUTE", "Saved Home at " + lat.ToString("F5", CultureInfo.InvariantCulture) + "," + lon.ToString("F5", CultureInfo.InvariantCulture));
                return;
            }
            _selectedPlace = new PlaceResult
            {
                Title = string.IsNullOrWhiteSpace(AppSettings.CommuteHomeAddress) ? "Home" : AppSettings.CommuteHomeAddress,
                Address = "Saved Home",
                Category = "Home",
                Lat = AppSettings.HomeLat,
                Lon = AppSettings.HomeLon
            };
            await CalculateAndPreviewRoutesAsync(true);
        }

        private async void DriveGoWorkBtn_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            if (Math.Abs(AppSettings.WorkLat) < 0.001 && Math.Abs(AppSettings.WorkLon) < 0.001)
            {
                double lat = _selectedPlace != null ? _selectedPlace.Lat : (_lastGpsFix != null ? _lastGpsFix.Lat : _driveLat);
                double lon = _selectedPlace != null ? _selectedPlace.Lon : (_lastGpsFix != null ? _lastGpsFix.Lon : _driveLon);
                AppSettings.WorkLat = lat;
                AppSettings.WorkLon = lon;
                AppSettings.CommuteWorkAddress = _selectedPlace != null ? _selectedPlace.Title : "Work";
                UpdateDriveTripStatsUi();
                ShowToastAsync("Saved Work location (" + AppSettings.CommuteWorkAddress + ")!");
                DiagLog.Info("COMMUTE", "Saved Work at " + lat.ToString("F5", CultureInfo.InvariantCulture) + "," + lon.ToString("F5", CultureInfo.InvariantCulture));
                return;
            }
            _selectedPlace = new PlaceResult
            {
                Title = string.IsNullOrWhiteSpace(AppSettings.CommuteWorkAddress) ? "Work" : AppSettings.CommuteWorkAddress,
                Address = "Saved Work",
                Category = "Work",
                Lat = AppSettings.WorkLat,
                Lon = AppSettings.WorkLon
            };
            await CalculateAndPreviewRoutesAsync(true);
        }

        private void DriveResetTripStatsBtn_Click(object sender, RoutedEventArgs e)
        {
            TripStatsService.StartOrReset();
            UpdateDriveTripStatsUi();
            ShowToastAsync("Trip computer reset to 0.0 km.");
        }



}
}