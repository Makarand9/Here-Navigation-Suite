using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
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
        private double _centerLat;
        private double _centerLon;
        private int _zoom;
        private int _driveZoom = 16;
        private FrameworkElement _pivotHeaderClipper;
        private string _mapStyle;
        private bool _gpsFollow = true;
        private bool _headingUp = false;
        private bool _isNavigating = false;
        private bool _hudMirrored = false;

        private PlaceResult _selectedPlace;
        private RoutePlan _activeRoute;
        private List<PlaceResult> _collections = new List<PlaceResult>();

        private double _panAccumX;
        private double _panAccumY;
        private double _pinchAccumScale = 1.0;
        private int _renderEpoch = 0;
        private bool _uiReady = false;

        public MainPage()
        {
            this.InitializeComponent();
            _centerLat = AppSettings.LastLat;
            _centerLon = AppSettings.LastLon;
            _zoom = AppSettings.LastZoom;
            _mapStyle = AppSettings.MapStyle;

            DiagLog.LogAdded += OnDiagLogAppended;
            GpsEngine.FixUpdated += OnGpsFixUpdated;

            LoadSavedSettingsToUi();
            LoadCollections();
            RefreshDiagLogText();
            UpdateStyleSelectionVisuals();
            UpdateProviderSelectionVisuals();
            UpdateDrive3DVisuals();

            _uiReady = true;
            Loaded += MainPage_Loaded;
        }

        private async void MainPage_Loaded(object sender, RoutedEventArgs e)
        {
            LiveTileService.ClearToLogo();
            await RenderMapTilesSmoothAsync(false);
            await RefreshCacheStatsAsync();
            await GpsEngine.StartAsync();
            UpdateGpsLockVisuals();
            UpdateMapOverlays();
        }

        private void LoadSavedSettingsToUi()
        {
            HereKeyBox.Text = AppSettings.HereApiKey;
            TomTomKeyBox.Text = AppSettings.TomTomApiKey;
            LangCodeBox.Text = AppSettings.PreferredLanguage;
            ChkStreetLabels.IsChecked = AppSettings.ShowStreetLabels;
            string mf = AppSettings.MapFeature;
            if (RadFeatStandard != null) RadFeatStandard.IsChecked = (mf == "standard" || string.IsNullOrEmpty(mf));
            if (RadFeatPedestrian != null) RadFeatPedestrian.IsChecked = (mf == "pedestrian");
            if (RadFeatTransit != null) RadFeatTransit.IsChecked = (mf == "transit");
            if (RadFeatTraffic != null) RadFeatTraffic.IsChecked = (mf == "traffic");

            ChkAvoidMotorways.IsChecked = AppSettings.AvoidMotorways;
            ChkAvoidTolls.IsChecked = AppSettings.AvoidTolls;
            ChkAvoidFerries.IsChecked = AppSettings.AvoidFerries;
            ChkAvoidTunnels.IsChecked = AppSettings.AvoidTunnels;
            ChkAvoidUnpaved.IsChecked = AppSettings.AvoidUnpaved;
            ChkAvoidMotorail.IsChecked = AppSettings.AvoidMotorail;

            RefreshQuotaAndRamUi();
        }

        private void RefreshQuotaAndRamUi()
        {
            QuotaSummaryText.Text = string.Format(
                "Tiles: {0}/{1} | Geocode: {2}/{3} | Route: {4}/{5} ({6:F0}% cap)",
                AppSettings.GetQuotaUsed("Tiles"), AppSettings.GetQuotaHardCap("Tiles"),
                AppSettings.GetQuotaUsed("Geocode"), AppSettings.GetQuotaHardCap("Geocode"),
                AppSettings.GetQuotaUsed("Route"), AppSettings.GetQuotaHardCap("Route"),
                AppSettings.QuotaCapPercent);
            RamSummaryText.Text = MemoryAndBatteryGuard.GetRamSummary();
            ActiveMapMetaText.Text = string.Format(CultureInfo.InvariantCulture,
                "Z{0} | {1:F4}, {2:F4} | {3} ({4})", _zoom, _centerLat, _centerLon, AppSettings.MapProvider, _mapStyle);
        }

        private void OnDiagLogAppended(string line)
        {
            var ignore = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () => RefreshDiagLogText());
        }

        private void RefreshDiagLogText()
        {
            DiagLogText.Text = DiagLog.GetAllText();
        }

        private void MainPivot_Loaded(object sender, RoutedEventArgs e)
        {
            _pivotHeaderClipper = FindChildByName(MainPivot, "HeaderClipper");
            UpdatePivotHeaderVisibility();
        }

        private static FrameworkElement FindChildByName(DependencyObject parent, string name)
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var fe = child as FrameworkElement;
                if (fe != null && fe.Name == name) return fe;
                var nested = FindChildByName(child, name);
                if (nested != null) return nested;
            }
            return null;
        }

        private void UpdatePivotHeaderVisibility()
        {
            if (_pivotHeaderClipper != null)
            {
                _pivotHeaderClipper.Visibility = Visibility.Visible;
            }
        }

        private async void MainPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePivotHeaderVisibility();
            if (!_uiReady || MainPivot == null) return;
            int idx = MainPivot.SelectedIndex;
            if (idx == 0)
            {
                await RenderMapTilesSmoothAsync(false);
                UpdateMapOverlays();
            }
            else if (idx == 1)
            {
                await RenderDriveMapAsync();
            }
            else if (idx == 2)
            {
                await RefreshCacheStatsAsync();
            }
            else if (idx == 3)
            {
                RefreshQuotaAndRamUi();
                RefreshDiagLogText();
            }
        }

        // ==================== WEB MERCATOR PROJECTION ====================
        private static double LonToWorldX(double lon, int z)
        {
            return ((lon + 180.0) / 360.0) * (256.0 * Math.Pow(2.0, z));
        }

        private static double LatToWorldY(double lat, int z)
        {
            double cl = Math.Max(-85.05112878, Math.Min(85.05112878, lat));
            double rad = cl * Math.PI / 180.0;
            double n = Math.Pow(2.0, z);
            return (1.0 - Math.Log(Math.Tan(rad) + 1.0 / Math.Cos(rad)) / Math.PI) / 2.0 * (256.0 * n);
        }

        private static double WorldXToLon(double wx, int z)
        {
            return (wx / (256.0 * Math.Pow(2.0, z))) * 360.0 - 180.0;
        }

        private static double WorldYToLat(double wy, int z)
        {
            double n = Math.PI - 2.0 * Math.PI * (wy / (256.0 * Math.Pow(2.0, z)));
            return 180.0 / Math.PI * Math.Atan(0.5 * (Math.Exp(n) - Math.Exp(-n)));
        }

        private Point LatLonToViewport(double lat, double lon, double viewW, double viewH, double centerLat, double centerLon, int z, double anchorYRatio = 0.5)
        {
            double cwx = LonToWorldX(centerLon, z);
            double cwy = LatToWorldY(centerLat, z);
            double wx = LonToWorldX(lon, z);
            double wy = LatToWorldY(lat, z);
            return new Point((viewW / 2.0) + (wx - cwx), (viewH * anchorYRatio) + (wy - cwy));
        }

        // ==================== ZERO-FLICKER DUAL-LAYER MAP ENGINE ====================
        private async Task RenderMapTilesSmoothAsync(bool preserveBackdrop)
        {
            if (MapViewportGrid.ActualWidth > 1 && MapViewportGrid.ActualHeight > 1)
            {
                MapViewportGrid.Clip = new RectangleGeometry { Rect = new Rect(0, 0, MapViewportGrid.ActualWidth, MapViewportGrid.ActualHeight) };
            }
            double w = MapViewportGrid.ActualWidth > 40 ? MapViewportGrid.ActualWidth : 480;
            double h = MapViewportGrid.ActualHeight > 40 ? MapViewportGrid.ActualHeight : 480;

            int epoch = ++_renderEpoch;

            // Keep existing tiles as a scaled backdrop while new zoom tiles load (zero flash/blank!)
            if (preserveBackdrop && MapTileCanvas.Children.Count > 0)
            {
                MapBackdropCanvas.Children.Clear();
                while (MapTileCanvas.Children.Count > 0)
                {
                    UIElement child = MapTileCanvas.Children[0];
                    MapTileCanvas.Children.RemoveAt(0);
                    MapBackdropCanvas.Children.Add(child);
                }
                MapBackdropTransform.TranslateX = MapTileTransform.TranslateX;
                MapBackdropTransform.TranslateY = MapTileTransform.TranslateY;
                MapBackdropTransform.ScaleX = 1.0;
                MapBackdropTransform.ScaleY = 1.0;
            }
            else
            {
                MapTileCanvas.Children.Clear();
            }

            MapTileTransform.TranslateX = 0;
            MapTileTransform.TranslateY = 0;
            MapTileTransform.ScaleX = 1.0;
            MapTileTransform.ScaleY = 1.0;
            MapOverlayTileTransform.TranslateX = 0;
            MapOverlayTileTransform.TranslateY = 0;
            MapOverlayTileTransform.ScaleX = 1.0;
            MapOverlayTileTransform.ScaleY = 1.0;
            MapRouteTransform.TranslateX = 0;
            MapRouteTransform.TranslateY = 0;
            MapOverlayTileCanvas.Children.Clear();

            double centerWx = LonToWorldX(_centerLon, _zoom);
            double centerWy = LatToWorldY(_centerLat, _zoom);

            int maxTile = (1 << _zoom) - 1;
            int minTx = Math.Max(0, (int)Math.Floor((centerWx - w / 2.0) / 256.0) - 1);
            int maxTx = Math.Min(maxTile, (int)Math.Floor((centerWx + w / 2.0) / 256.0) + 1);
            int minTy = Math.Max(0, (int)Math.Floor((centerWy - h / 2.0) / 256.0) - 1);
            int maxTy = Math.Min(maxTile, (int)Math.Floor((centerWy + h / 2.0) / 256.0) + 1);

            var tasks = new List<Task>();
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                for (int ty = minTy; ty <= maxTy; ty++)
                {
                    int cx = tx;
                    int cy = ty;
                    double left = Math.Floor((cx * 256.0) - (centerWx - w / 2.0));
                    double top = Math.Floor((cy * 256.0) - (centerWy - h / 2.0));

                    var img = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                    Canvas.SetLeft(img, left);
                    Canvas.SetTop(img, top);
                    MapTileCanvas.Children.Add(img);

                    var memBmp = TileCacheService.TryGetMemoryTile(_zoom, cx, cy, _mapStyle);
                    if (memBmp != null)
                    {
                        img.Source = memBmp;
                    }
                    else
                    {
                        tasks.Add(LoadSingleTileIntoImageAsync(img, _zoom, cx, cy, _mapStyle, epoch));
                    }

                    // Overlay Layer 1: Satellite road + street/place labels (free Esri Reference layers)
                    if (_mapStyle == "satellite" && AppSettings.ShowStreetLabels)
                    {
                        var roadImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(roadImg, left);
                        Canvas.SetTop(roadImg, top);
                        MapOverlayTileCanvas.Children.Add(roadImg);
                        tasks.Add(LoadOverlayTileIntoImageAsync(roadImg, _zoom, cx, cy, "sat_roads", epoch));

                        var lblImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(lblImg, left);
                        Canvas.SetTop(lblImg, top);
                        MapOverlayTileCanvas.Children.Add(lblImg);
                        tasks.Add(LoadOverlayTileIntoImageAsync(lblImg, _zoom, cx, cy, "sat_labels", epoch));
                    }

                    // Overlay Layer 2: Live TomTom Traffic Flow
                    if (AppSettings.MapFeature == "traffic" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
                    {
                        var trImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(trImg, left);
                        Canvas.SetTop(trImg, top);
                        MapOverlayTileCanvas.Children.Add(trImg);
                        tasks.Add(LoadOverlayTileIntoImageAsync(trImg, _zoom, cx, cy, "traffic", epoch));
                    }
                }
            }

            UpdateMapOverlays();
            AppSettings.LastLat = _centerLat;
            AppSettings.LastLon = _centerLon;
            AppSettings.LastZoom = _zoom;
            RefreshQuotaAndRamUi();

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
            }

            if (epoch == _renderEpoch)
            {
                MapBackdropCanvas.Children.Clear();
            }
        }

        private async Task LoadSingleTileIntoImageAsync(Image target, int z, int x, int y, string style, int epoch)
        {
            var bmp = await TileCacheService.GetTileImageAsync(z, x, y, style);
            if (bmp != null && epoch == _renderEpoch)
            {
                target.Source = bmp;
            }
        }

        private async Task LoadOverlayTileIntoImageAsync(Image target, int z, int x, int y, string overlayKind, int epoch)
        {
            var bmp = await TileCacheService.GetOverlayTileImageAsync(z, x, y, overlayKind);
            if (bmp != null && epoch == _renderEpoch)
            {
                target.Source = bmp;
            }
        }

        private void UpdateMapOverlays()
        {
            double w = MapViewportGrid.ActualWidth;
            double h = MapViewportGrid.ActualHeight;
            if (w <= 10 || h <= 10) return;

            // 1. Real Projected GPS Location Pointer (anchored to live GPS lat/lon!)
            if (GpsEngine.LastFix != null)
            {
                Point p = LatLonToViewport(GpsEngine.LastFix.Lat, GpsEngine.LastFix.Lon, w, h, _centerLat, _centerLon, _zoom);
                Canvas.SetLeft(GpsPointerRoot, p.X - 22 + MapTileTransform.TranslateX);
                Canvas.SetTop(GpsPointerRoot, p.Y - 22 + MapTileTransform.TranslateY);
                GpsHeadingRotate.Angle = GpsEngine.LastFix.Heading;
                GpsPointerRoot.Visibility = Visibility.Visible;
            }

            // 2. Destination Pin
            if (_selectedPlace != null)
            {
                Point dp = LatLonToViewport(_selectedPlace.Lat, _selectedPlace.Lon, w, h, _centerLat, _centerLon, _zoom);
                Canvas.SetLeft(DestPinRoot, dp.X - 14 + MapTileTransform.TranslateX);
                Canvas.SetTop(DestPinRoot, dp.Y - 34 + MapTileTransform.TranslateY);
                DestPinRoot.Visibility = Visibility.Visible;
            }
            else
            {
                DestPinRoot.Visibility = Visibility.Collapsed;
            }

            // 3. Active Route Polyline Ribbon on Map
            DrawRoutePolyline(MapRouteCanvas, w, h, _centerLat, _centerLon, _zoom);
        }

        private void DrawRoutePolyline(Canvas targetCanvas, double w, double h, double cLat, double cLon, int z, double anchorYRatio = 0.5)
        {
            targetCanvas.Children.Clear();
            if (_activeRoute == null || !_activeRoute.Success || _activeRoute.PolylinePoints.Count < 2) return;

            var outerPts = new PointCollection();
            var innerPts = new PointCollection();
            foreach (double[] coord in _activeRoute.PolylinePoints)
            {
                Point pt = LatLonToViewport(coord[0], coord[1], w, h, cLat, cLon, z, anchorYRatio);
                outerPts.Add(pt);
                innerPts.Add(pt);
            }

            var casing = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromArgb(255, 11, 44, 102)),
                StrokeThickness = 11,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Points = outerPts
            };
            var core = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromArgb(255, 0, 122, 255)),
                StrokeThickness = 6.5,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Points = innerPts
            };
            targetCanvas.Children.Add(casing);
            targetCanvas.Children.Add(core);
        }

        // ==================== SMOOTH PAN & PINCH GESTURES ====================
        private void MapViewport_ManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
        {
            _panAccumX = 0;
            _panAccumY = 0;
            _pinchAccumScale = 1.0;
        }

        private void MapViewport_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
        {
            _gpsFollow = false;
            UpdateGpsLockVisuals();

            _panAccumX += e.Delta.Translation.X;
            _panAccumY += e.Delta.Translation.Y;
            _pinchAccumScale = Math.Max(0.45, Math.Min(2.4, _pinchAccumScale * e.Delta.Scale));

            double cx = MapViewportGrid.ActualWidth / 2.0;
            double cy = MapViewportGrid.ActualHeight / 2.0;
            MapTileTransform.CenterX = cx;
            MapTileTransform.CenterY = cy;
            MapTileTransform.ScaleX = _pinchAccumScale;
            MapTileTransform.ScaleY = _pinchAccumScale;
            MapTileTransform.TranslateX = _panAccumX;
            MapTileTransform.TranslateY = _panAccumY;

            MapOverlayTileTransform.CenterX = cx;
            MapOverlayTileTransform.CenterY = cy;
            MapOverlayTileTransform.ScaleX = _pinchAccumScale;
            MapOverlayTileTransform.ScaleY = _pinchAccumScale;
            MapOverlayTileTransform.TranslateX = _panAccumX;
            MapOverlayTileTransform.TranslateY = _panAccumY;

            MapRouteTransform.CenterX = cx;
            MapRouteTransform.CenterY = cy;
            MapRouteTransform.ScaleX = _pinchAccumScale;
            MapRouteTransform.ScaleY = _pinchAccumScale;
            MapRouteTransform.TranslateX = _panAccumX;
            MapRouteTransform.TranslateY = _panAccumY;

            UpdatePinPositionsOnly();
        }

        private void UpdatePinPositionsOnly()
        {
            double w = MapViewportGrid.ActualWidth;
            double h = MapViewportGrid.ActualHeight;
            if (w <= 10 || h <= 10) return;
            double cx = w / 2.0;
            double cy = h / 2.0;
            double sc = _pinchAccumScale;
            if (GpsEngine.LastFix != null)
            {
                Point p = LatLonToViewport(GpsEngine.LastFix.Lat, GpsEngine.LastFix.Lon, w, h, _centerLat, _centerLon, _zoom);
                double sx = cx + (p.X - cx) * sc + MapTileTransform.TranslateX;
                double sy = cy + (p.Y - cy) * sc + MapTileTransform.TranslateY;
                Canvas.SetLeft(GpsPointerRoot, sx - 22);
                Canvas.SetTop(GpsPointerRoot, sy - 22);
            }
            if (_selectedPlace != null)
            {
                Point dp = LatLonToViewport(_selectedPlace.Lat, _selectedPlace.Lon, w, h, _centerLat, _centerLon, _zoom);
                double sx = cx + (dp.X - cx) * sc + MapTileTransform.TranslateX;
                double sy = cy + (dp.Y - cy) * sc + MapTileTransform.TranslateY;
                Canvas.SetLeft(DestPinRoot, sx - 14);
                Canvas.SetTop(DestPinRoot, sy - 34);
            }
        }

        private async void MapViewport_ManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
        {
            double cwx = LonToWorldX(_centerLon, _zoom) - _panAccumX;
            double cwy = LatToWorldY(_centerLat, _zoom) - _panAccumY;
            _centerLon = WorldXToLon(cwx, _zoom);
            _centerLat = WorldYToLat(cwy, _zoom);

            bool zoomChanged = false;
            if (_pinchAccumScale > 1.25 && _zoom < 18) { _zoom++; zoomChanged = true; }
            else if (_pinchAccumScale < 0.78 && _zoom > 3) { _zoom--; zoomChanged = true; }

            _panAccumX = 0;
            _panAccumY = 0;
            _pinchAccumScale = 1.0;
            MapTileTransform.ScaleX = 1.0;
            MapTileTransform.ScaleY = 1.0;
            MapOverlayTileTransform.ScaleX = 1.0;
            MapOverlayTileTransform.ScaleY = 1.0;
            MapRouteTransform.ScaleX = 1.0;
            MapRouteTransform.ScaleY = 1.0;

            await RenderMapTilesSmoothAsync(zoomChanged);
        }

        private async void MapViewport_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (_zoom < 18)
            {
                _zoom++;
                await RenderMapTilesSmoothAsync(true);
            }
        }

        private async void MapViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width > 1 && e.NewSize.Height > 1)
            {
                MapViewportGrid.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            }
            await RenderMapTilesSmoothAsync(false);
        }

        private async void ZoomIn_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_zoom < 18)
            {
                _zoom++;
                await RenderMapTilesSmoothAsync(true);
            }
        }

        private async void ZoomOut_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_zoom > 3)
            {
                _zoom--;
                await RenderMapTilesSmoothAsync(true);
            }
        }

        // ==================== FLOATING WP8.1 GPS, COMPASS & LAYERS ====================
        private async void GpsLocateFloatBtn_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_gpsFollow)
            {
                _headingUp = !_headingUp;
            }
            else
            {
                _gpsFollow = true;
            }
            UpdateGpsLockVisuals();

            if (!GpsEngine.IsRunning)
            {
                await GpsEngine.StartAsync();
            }

            if (GpsEngine.LastFix != null)
            {
                _centerLat = GpsEngine.LastFix.Lat;
                _centerLon = GpsEngine.LastFix.Lon;
                if (_zoom < 14) _zoom = 15;
                await RenderMapTilesSmoothAsync(true);
            }
        }

        private void CompassFloatBtn_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            _headingUp = false;
            MapTileTransform.Rotation = 0;
            MapRouteTransform.Rotation = 0;
            UpdateGpsLockVisuals();
            DiagLog.Info("MAP", "Compass snapped to True North.");
        }

        private void UpdateGpsLockVisuals()
        {
            SolidColorBrush brush;
            if (GpsEngine.LastFix != null && _gpsFollow)
                brush = new SolidColorBrush(Color.FromArgb(255, 34, 197, 94));
            else if (GpsEngine.LastFix != null)
                brush = new SolidColorBrush(Color.FromArgb(255, 56, 181, 230));
            else
                brush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));

            GpsLockCenterDot.Fill = brush;
            if (DriveGpsLockDot != null) DriveGpsLockDot.Fill = brush;
        }

        private void LayersFloatBtn_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            UpdateStyleSelectionVisuals();
            UpdateProviderSelectionVisuals();
            RefreshQuotaAndRamUi();
            MapOptionsOverlay.Visibility = MapOptionsOverlay.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private void CloseMapOptions_Click(object sender, RoutedEventArgs e)
        {
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
        }

        private async void StyleDay_Tapped(object sender, TappedRoutedEventArgs e)
        {
            _mapStyle = "day";
            AppSettings.MapStyle = _mapStyle;
            UpdateStyleSelectionVisuals();
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        private async void StyleSat_Tapped(object sender, TappedRoutedEventArgs e)
        {
            _mapStyle = "satellite";
            AppSettings.MapStyle = _mapStyle;
            UpdateStyleSelectionVisuals();
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        private async void StyleNight_Tapped(object sender, TappedRoutedEventArgs e)
        {
            _mapStyle = "night";
            AppSettings.MapStyle = _mapStyle;
            UpdateStyleSelectionVisuals();
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        private void UpdateStyleSelectionVisuals()
        {
            var active = new SolidColorBrush(Color.FromArgb(255, 56, 181, 230));
            var idle = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255));
            TileStyleDay.BorderBrush = _mapStyle == "day" ? active : idle;
            TileStyleSatellite.BorderBrush = _mapStyle == "satellite" ? active : idle;
            TileStyleNight.BorderBrush = _mapStyle == "night" ? active : idle;

            bool useOsmNightTint = (_mapStyle == "night" && (AppSettings.MapProvider == "OSM" || AppSettings.MapProvider == "ESRI_EN" || AppSettings.MapProvider == "CARTO_EN"));
            if (MapNightTintOverlay != null)
            {
                MapNightTintOverlay.Visibility = useOsmNightTint ? Visibility.Visible : Visibility.Collapsed;
            }
            if (DriveNightTintOverlay != null)
            {
                DriveNightTintOverlay.Visibility = useOsmNightTint ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void UpdateProviderSelectionVisuals()
        {
            string p = AppSettings.MapProvider;
            var active = new SolidColorBrush(Color.FromArgb(255, 18, 65, 145));
            var idle = new SolidColorBrush(Colors.Transparent);
            if (BtnProviderOsm != null) BtnProviderOsm.Background = p == "OSM" ? active : idle;
            if (BtnProviderCarto != null) BtnProviderCarto.Background = (p == "ESRI_EN" || p == "CARTO_EN") ? active : idle;
            if (BtnProviderTomTom != null) BtnProviderTomTom.Background = p == "TOMTOM" ? active : idle;
            if (BtnProviderHere != null) BtnProviderHere.Background = p == "HERE_V3" ? active : idle;
        }

        private async void StreetLabels_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || ChkStreetLabels == null) return;
            AppSettings.ShowStreetLabels = ChkStreetLabels.IsChecked == true;
            await RenderMapTilesSmoothAsync(false);
        }

        private async void MapFeature_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            string mode = "standard";
            if (RadFeatPedestrian != null && RadFeatPedestrian.IsChecked == true) mode = "pedestrian";
            else if (RadFeatTransit != null && RadFeatTransit.IsChecked == true) mode = "transit";
            else if (RadFeatTraffic != null && RadFeatTraffic.IsChecked == true) mode = "traffic";

            AppSettings.MapFeature = mode;
            AppSettings.ShowTraffic = (mode == "traffic");
            TileCacheService.ClearMemoryCache();
            DiagLog.Info("MAP", "Map feature layer set to: " + mode);
            RefreshQuotaAndRamUi();
            if (mode == "traffic" && string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                ActiveMapMetaText.Text = "Traffic needs your free TomTom API key in settings";
            }
            await RenderMapTilesSmoothAsync(false);
        }

        private async void ProviderCarto_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapProvider = "ESRI_EN";
            TileCacheService.ResetProviderFailures();
            TileCacheService.ClearMemoryCache();
            UpdateProviderSelectionVisuals();
            UpdateStyleSelectionVisuals();
            RefreshQuotaAndRamUi();
            DiagLog.Info("PROVIDER", "Switched map provider to ESRI_EN (Free English World Street Map)");
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        private async void ProviderOsm_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.MapProvider = "OSM";
            TileCacheService.ResetProviderFailures();
            UpdateProviderSelectionVisuals();
            UpdateStyleSelectionVisuals();
            RefreshQuotaAndRamUi();
            DiagLog.Info("PROVIDER", "Switched map provider to OSM");
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        private async void ProviderTomTom_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                DiagLog.Warn("PROVIDER", "Enter your TomTom API Key in settings first.");
                ActiveMapMetaText.Text = "Add TomTom API Key in settings first";
                return;
            }
            AppSettings.MapProvider = "TOMTOM";
            TileCacheService.ResetProviderFailures();
            UpdateProviderSelectionVisuals();
            UpdateStyleSelectionVisuals();
            RefreshQuotaAndRamUi();
            DiagLog.Info("PROVIDER", "Switched map provider to TOMTOM");
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        private async void ProviderHere_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(AppSettings.HereApiKey))
            {
                DiagLog.Warn("PROVIDER", "Enter your HERE API Key in settings first.");
                ActiveMapMetaText.Text = "Add HERE API Key in settings first";
                return;
            }
            AppSettings.MapProvider = "HERE_V3";
            TileCacheService.ResetProviderFailures();
            UpdateProviderSelectionVisuals();
            UpdateStyleSelectionVisuals();
            RefreshQuotaAndRamUi();
            DiagLog.Info("PROVIDER", "Switched map provider to HERE_V3");
            MapOptionsOverlay.Visibility = Visibility.Collapsed;
            await RenderMapTilesSmoothAsync(false);
        }

        // ==================== BOTTOM METRO APP BAR ====================
        private void AppBarSearch_Tapped(object sender, TappedRoutedEventArgs e)
        {
            SearchOverlayPanel.Visibility = SearchOverlayPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
            if (SearchOverlayPanel.Visibility == Visibility.Visible)
            {
                SearchBox.Focus(FocusState.Programmatic);
            }
        }

        private void CloseSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchOverlayPanel.Visibility = Visibility.Collapsed;
            SearchResultsList.Visibility = Visibility.Collapsed;
        }

        private void AppBarDrive_Tapped(object sender, TappedRoutedEventArgs e)
        {
            MainPivot.SelectedIndex = 1;
        }

        private void AppBarCollections_Tapped(object sender, TappedRoutedEventArgs e)
        {
            CollectionsList.ItemsSource = null;
            CollectionsList.ItemsSource = _collections;
            CollectionsOverlay.Visibility = Visibility.Visible;
        }

        private void CloseCollections_Click(object sender, RoutedEventArgs e)
        {
            CollectionsOverlay.Visibility = Visibility.Collapsed;
        }

        private async void CollectionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var place = CollectionsList.SelectedItem as PlaceResult;
            if (place == null) return;
            CollectionsOverlay.Visibility = Visibility.Collapsed;
            SelectPlaceOnMap(place);
            await RenderMapTilesSmoothAsync(true);
        }

        private void AppBarOverflow_Click(object sender, RoutedEventArgs e)
        {
            MainPivot.SelectedIndex = 3;
        }

        // ==================== SEARCH & PLACE CALLOUT ====================
        private async void SearchGo_Click(object sender, RoutedEventArgs e)
        {
            await RunSearchAsync();
        }

        private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                await RunSearchAsync();
            }
        }

        private async Task RunSearchAsync()
        {
            string q = (SearchBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(q)) return;

            var results = await HereApiService.SearchPlacesAsync(q, _centerLat, _centerLon);
            if (results.Count > 0)
            {
                SearchResultsList.ItemsSource = results;
                SearchResultsList.Visibility = Visibility.Visible;
            }
            else
            {
                SearchResultsList.Visibility = Visibility.Collapsed;
            }
        }

        private async void SearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var place = SearchResultsList.SelectedItem as PlaceResult;
            if (place == null) return;
            SearchOverlayPanel.Visibility = Visibility.Collapsed;
            SearchResultsList.Visibility = Visibility.Collapsed;
            SelectPlaceOnMap(place);
            await RenderMapTilesSmoothAsync(true);
        }

        private void SelectPlaceOnMap(PlaceResult place)
        {
            _selectedPlace = place;
            _gpsFollow = false;
            _centerLat = place.Lat;
            _centerLon = place.Lon;
            if (_zoom < 14) _zoom = 14;
            CalloutTitleText.Text = place.Title;
            CalloutSubtitleText.Text = place.Address;
            PlaceCalloutPanel.Visibility = Visibility.Visible;
            UpdateGpsLockVisuals();
            UpdateMapOverlays();
        }

        private void DismissPlaceCallout_Click(object sender, RoutedEventArgs e)
        {
            _selectedPlace = null;
            PlaceCalloutPanel.Visibility = Visibility.Collapsed;
            DestPinRoot.Visibility = Visibility.Collapsed;
            if (!_isNavigating)
            {
                _activeRoute = null;
                MapRouteCanvas.Children.Clear();
            }
        }

        private void SavePlace_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            _collections.Add(_selectedPlace);
            SaveCollections();
            DiagLog.Info("COLLECTIONS", "Saved place: " + _selectedPlace.Title);
        }

        private void LoadCollections()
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
                        Title = o.GetNamedString("title", ""),
                        Address = o.GetNamedString("address", ""),
                        Lat = o.GetNamedNumber("lat", 0),
                        Lon = o.GetNamedNumber("lon", 0),
                        Category = "Saved"
                    });
                }
            }
            catch { }
        }

        private void SaveCollections()
        {
            try
            {
                var arr = new JsonArray();
                foreach (var p in _collections)
                {
                    var o = new JsonObject();
                    o.SetNamedValue("title", JsonValue.CreateStringValue(p.Title ?? ""));
                    o.SetNamedValue("address", JsonValue.CreateStringValue(p.Address ?? ""));
                    o.SetNamedValue("lat", JsonValue.CreateNumberValue(p.Lat));
                    o.SetNamedValue("lon", JsonValue.CreateNumberValue(p.Lon));
                    arr.Add(o);
                }
                AppSettings.CollectionsJson = arr.Stringify();
            }
            catch { }
        }

        private async void RouteToPlace_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPlace == null) return;
            MainPivot.SelectedIndex = 1;
            await StartRouteToSelectedPlaceAsync();
        }

        // ==================== FULL-BLEED 3D HERE DRIVE+ ====================
        private async Task RenderDriveMapAsync()
        {
            if (DriveMapViewport.ActualWidth > 1 && DriveMapViewport.ActualHeight > 1)
            {
                DriveMapViewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, DriveMapViewport.ActualWidth, DriveMapViewport.ActualHeight) };
            }
            double w = DriveMapViewport.ActualWidth > 40 ? DriveMapViewport.ActualWidth : 480;
            double h = DriveMapViewport.ActualHeight > 40 ? DriveMapViewport.ActualHeight : 360;

            double dLat = GpsEngine.LastFix != null ? GpsEngine.LastFix.Lat : _centerLat;
            double dLon = GpsEngine.LastFix != null ? GpsEngine.LastFix.Lon : _centerLon;
            int dz = _driveZoom;

            const double driveAnchorY = 0.80;
            DriveTileCanvas.Children.Clear();
            DriveOverlayTileCanvas.Children.Clear();
            double centerWx = LonToWorldX(dLon, dz);
            double centerWy = LatToWorldY(dLat, dz);
            int maxTile = (1 << dz) - 1;
            int minTx = Math.Max(0, (int)Math.Floor((centerWx - w / 2.0) / 256.0) - 1);
            int maxTx = Math.Min(maxTile, (int)Math.Floor((centerWx + w / 2.0) / 256.0) + 1);
            int minTy = Math.Max(0, (int)Math.Floor((centerWy - h * driveAnchorY) / 256.0) - 1);
            int maxTy = Math.Min(maxTile, (int)Math.Floor((centerWy + h * (1.0 - driveAnchorY)) / 256.0) + 1);

            for (int tx = minTx; tx <= maxTx; tx++)
            {
                for (int ty = minTy; ty <= maxTy; ty++)
                {
                    int cx = tx;
                    int cy = ty;
                    double left = Math.Floor((cx * 256.0) - (centerWx - w / 2.0));
                    double top = Math.Floor((cy * 256.0) - (centerWy - h * driveAnchorY));
                    var img = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                    Canvas.SetLeft(img, left);
                    Canvas.SetTop(img, top);
                    DriveTileCanvas.Children.Add(img);

                    var memBmp = TileCacheService.TryGetMemoryTile(dz, cx, cy, _mapStyle);
                    if (memBmp != null) img.Source = memBmp;
                    else
                    {
                        var ignore = LoadDriveTileAsync(img, dz, cx, cy, _mapStyle);
                    }

                    if (_mapStyle == "satellite" && AppSettings.ShowStreetLabels)
                    {
                        var rImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(rImg, left);
                        Canvas.SetTop(rImg, top);
                        DriveOverlayTileCanvas.Children.Add(rImg);
                        var ig1 = LoadDriveOverlayTileAsync(rImg, dz, cx, cy, "sat_roads");

                        var lImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(lImg, left);
                        Canvas.SetTop(lImg, top);
                        DriveOverlayTileCanvas.Children.Add(lImg);
                        var ig2 = LoadDriveOverlayTileAsync(lImg, dz, cx, cy, "sat_labels");
                    }
                    if (AppSettings.MapFeature == "traffic" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
                    {
                        var tImg = new Image { Width = 257, Height = 257, Stretch = Stretch.Fill };
                        Canvas.SetLeft(tImg, left);
                        Canvas.SetTop(tImg, top);
                        DriveOverlayTileCanvas.Children.Add(tImg);
                        var ig3 = LoadDriveOverlayTileAsync(tImg, dz, cx, cy, "traffic");
                    }
                }
            }

            DrawRoutePolyline(DriveRouteCanvas, w, h, dLat, dLon, dz, driveAnchorY);
        }

        private async Task LoadDriveTileAsync(Image img, int z, int x, int y, string style)
        {
            var bmp = await TileCacheService.GetTileImageAsync(z, x, y, style);
            if (bmp != null) img.Source = bmp;
        }

        private async Task LoadDriveOverlayTileAsync(Image img, int z, int x, int y, string overlayKind)
        {
            var bmp = await TileCacheService.GetOverlayTileImageAsync(z, x, y, overlayKind);
            if (bmp != null) img.Source = bmp;
        }

        private async void DriveGpsLocateBtn_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            _gpsFollow = true;
            UpdateGpsLockVisuals();
            if (!GpsEngine.IsRunning)
            {
                await GpsEngine.StartAsync();
            }
            if (GpsEngine.LastFix != null)
            {
                _centerLat = GpsEngine.LastFix.Lat;
                _centerLon = GpsEngine.LastFix.Lon;
            }
            await RenderDriveMapAsync();
        }

        private void DriveSearch_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            MainPivot.SelectedIndex = 0;
            SearchOverlayPanel.Visibility = Visibility.Visible;
            SearchBox.Focus(FocusState.Programmatic);
        }

        
        private void DriveRootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_uiReady || DriveRootGrid == null) return;
            bool isLandscape = DriveRootGrid.ActualWidth > DriveRootGrid.ActualHeight && DriveRootGrid.ActualWidth >= 480;
            if (isLandscape)
            {
                DriveLeftCol.Width = GridLength.Auto;
                DriveLandscapeSidebar.Visibility = Visibility.Visible;
                DrivePortraitTelemetry.Visibility = Visibility.Collapsed;
                DriveArrowText.Visibility = Visibility.Collapsed;
                DriveBannerArrowCol.Width = new GridLength(0);
                DriveDistToTurnText.Visibility = Visibility.Collapsed;
                DriveTopMenuBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                DriveLeftCol.Width = new GridLength(0);
                DriveLandscapeSidebar.Visibility = Visibility.Collapsed;
                DrivePortraitTelemetry.Visibility = Visibility.Visible;
                DriveArrowText.Visibility = Visibility.Visible;
                DriveBannerArrowCol.Width = new GridLength(42);
                DriveDistToTurnText.Visibility = Visibility.Visible;
                DriveTopMenuBtn.Visibility = Visibility.Visible;
            }
        }

        private async void DriveMapViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width > 1 && e.NewSize.Height > 1)
            {
                DriveMapViewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            }
            if (MainPivot.SelectedIndex == 1)
            {
                await RenderDriveMapAsync();
            }
        }

        private void DriveMenuToggle_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = DriveOptionsDrawer.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private void DriveMenuToggle_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            DriveOptionsDrawer.Visibility = DriveOptionsDrawer.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BackToMap_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            MainPivot.SelectedIndex = 0;
        }

        private void DriveToggle3D_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            AppSettings.Drive3DMode = !AppSettings.Drive3DMode;
            UpdateDrive3DVisuals();
        }

        private async void DriveZoomIn_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_driveZoom < 18)
            {
                _driveZoom++;
                await RenderDriveMapAsync();
            }
        }

        private async void DriveZoomOut_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_driveZoom > 10)
            {
                _driveZoom--;
                await RenderDriveMapAsync();
            }
        }

        private void DriveSet2D_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Drive3DMode = false;
            UpdateDrive3DVisuals();
        }

        private void DriveSet3D_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.Drive3DMode = true;
            UpdateDrive3DVisuals();
        }

        private void UpdateDrive3DVisuals()
        {
            bool is3D = AppSettings.Drive3DMode;
            DriveMapProjection.RotationX = is3D ? -38.0 : 0.0;
            Drive3DBadgeText.Text = is3D ? "3D" : "2D";
            BtnDrive3D.Background = new SolidColorBrush(is3D ? Color.FromArgb(255, 18, 65, 145) : Color.FromArgb(255, 30, 41, 59));
            BtnDrive2D.Background = new SolidColorBrush(!is3D ? Color.FromArgb(255, 18, 65, 145) : Color.FromArgb(255, 30, 41, 59));
        }

        private async void StartNav_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            await StartRouteToSelectedPlaceAsync();
        }

        private async Task StartRouteToSelectedPlaceAsync()
        {
            if (_selectedPlace == null)
            {
                DriveInstructionText.Text = "Search a place on Map first.";
                return;
            }

            double fromLat = GpsEngine.LastFix != null ? GpsEngine.LastFix.Lat : _centerLat;
            double fromLon = GpsEngine.LastFix != null ? GpsEngine.LastFix.Lon : _centerLon;

            DriveDistToTurnText.Text = "Calculating...";
            DriveInstructionText.Text = "Routing to " + _selectedPlace.Title;

            _activeRoute = await HereApiService.CalculateRouteAsync(fromLat, fromLon, _selectedPlace.Lat, _selectedPlace.Lon);
            if (!_activeRoute.Success)
            {
                DriveDistToTurnText.Text = "Route failed";
                DriveInstructionText.Text = _activeRoute.ErrorMessage ?? "Check diagnostic log in settings.";
                return;
            }

            _isNavigating = true;
            string kmStr = string.Format(CultureInfo.InvariantCulture, "{0:F1} km", _activeRoute.TotalDistanceMeters / 1000.0);
            int mins = Math.Max(1, (int)Math.Round(_activeRoute.TotalDurationSeconds / 60.0));
            DriveRemDistText.Text = kmStr;
            DriveEtaText.Text = mins + " min";
            DriveLandRemDistText.Text = kmStr;
            DriveLandEtaText.Text = mins + " min";
            DriveCurrentStreetText.Text = _selectedPlace.Title;

            string firstInstr = _activeRoute.Steps.Count > 0 ? _activeRoute.Steps[0].Instruction : ("Proceed to " + _selectedPlace.Title);
            string firstDist = _activeRoute.Steps.Count > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0:F0} m", _activeRoute.Steps[0].DistanceMeters)
                : kmStr;

            DriveDistToTurnText.Text = firstDist;
            DriveLandDistText.Text = firstDist;
            DriveInstructionText.Text = firstInstr;
            HudDistText.Text = firstDist;
            HudStreetText.Text = firstInstr;

            BtnDriveDismissNav.Visibility = Visibility.Visible;
            LiveTileService.UpdateActiveNavigation("HERE Drive+", firstDist + " · " + firstInstr, kmStr + " · " + mins + " min");
            await RenderDriveMapAsync();
            await VoiceTtsService.SpeakAsync(VoicePlayer, firstInstr);
        }

        private void StopNav_Click(object sender, RoutedEventArgs e)
        {
            _isNavigating = false;
            _activeRoute = null;
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            BtnDriveDismissNav.Visibility = Visibility.Collapsed;
            DriveDistToTurnText.Text = "Driving";
            DriveLandDistText.Text = "Driving";
            DriveInstructionText.Text = "Tap Search on map to set a destination";
            DriveCurrentStreetText.Text = "Current road";
            DriveRemDistText.Text = "-- km";
            DriveEtaText.Text = "-- min";
            DriveLandRemDistText.Text = "-- km";
            DriveLandEtaText.Text = "-- min";
            DriveRouteCanvas.Children.Clear();
            MapRouteCanvas.Children.Clear();
            LiveTileService.ClearToLogo();
        }

        private void AvoidOption_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || ChkAvoidMotorways == null) return;
            AppSettings.AvoidMotorways = ChkAvoidMotorways.IsChecked == true;
            AppSettings.AvoidTolls = ChkAvoidTolls.IsChecked == true;
            AppSettings.AvoidFerries = ChkAvoidFerries.IsChecked == true;
            AppSettings.AvoidTunnels = ChkAvoidTunnels.IsChecked == true;
            AppSettings.AvoidUnpaved = ChkAvoidUnpaved.IsChecked == true;
            AppSettings.AvoidMotorail = ChkAvoidMotorail.IsChecked == true;
        }

        private void OnGpsFixUpdated(GpsFix fix)
        {
            var ignore = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                int kmh = (int)Math.Round(fix.SpeedKmh);
                string kmhStr = kmh.ToString(CultureInfo.InvariantCulture);
                DriveSpeedText.Text = kmhStr;
                DriveLandSpeedText.Text = kmhStr;

                int speedLimit = 60;
                bool overspeed = kmh > (speedLimit + AppSettings.SpeedLimitToleranceKmh);
                var speedBg = new SolidColorBrush(overspeed ? Color.FromArgb(255, 200, 16, 16) : Color.FromArgb(255, 0, 0, 0));
                DriveSpeedCell.Background = speedBg;
                DriveLandSpeedCell.Background = speedBg;

                HudSpeedEtaText.Text = kmh + " km/h  |  ETA " + DriveEtaText.Text;
                UpdateGpsLockVisuals();

                if (_gpsFollow && MainPivot.SelectedIndex == 0)
                {
                    _centerLat = fix.Lat;
                    _centerLon = fix.Lon;
                    await RenderMapTilesSmoothAsync(false);
                }
                else
                {
                    UpdateMapOverlays();
                }

                if (MainPivot.SelectedIndex == 1)
                {
                    await RenderDriveMapAsync();
                }
            });
        }

        // ==================== OLED WINDSHIELD HUD (VERTICAL MIRROR ScaleY = -1.0) ====================
        private void OpenHud_Click(object sender, RoutedEventArgs e)
        {
            DriveOptionsDrawer.Visibility = Visibility.Collapsed;
            OledHudOverlay.Visibility = Visibility.Visible;
        }

        private void CloseHud_Click(object sender, RoutedEventArgs e)
        {
            OledHudOverlay.Visibility = Visibility.Collapsed;
        }

        private void ToggleHudMirror_Click(object sender, RoutedEventArgs e)
        {
            _hudMirrored = !_hudMirrored;
            HudMirrorTransform.ScaleY = _hudMirrored ? -1.0 : 1.0;
        }

        // ==================== OFFLINE CACHE & BLUETOOTH BRIDGE ====================
        private async Task RefreshCacheStatsAsync()
        {
            var stats = await TileCacheService.GetCacheStatsAsync();
            double mb = stats.Item2 / (1024.0 * 1024.0);
            CacheStatsText.Text = string.Format(CultureInfo.InvariantCulture, "Cached tiles: {0} ({1:F2} MB raw PNG)", stats.Item1, mb);
        }

        private async void DownloadAreaCache_Click(object sender, RoutedEventArgs e)
        {
            CacheStatusText.Text = "Caching viewport tiles (z11–z13)...";
            int saved = 0;
            for (int z = 11; z <= 13; z++)
            {
                int cx = (int)Math.Floor(LonToWorldX(_centerLon, z) / 256.0);
                int cy = (int)Math.Floor(LatToWorldY(_centerLat, z) / 256.0);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        byte[] b = await TileCacheService.GetRawTileBytesAsync(z, cx + dx, cy + dy, _mapStyle, false);
                        if (b != null) saved++;
                    }
                }
            }
            CacheStatusText.Text = "Cached " + saved + " raw PNG tiles safely.";
            await RefreshCacheStatsAsync();
        }

        private async void ClearCache_Click(object sender, RoutedEventArgs e)
        {
            await TileCacheService.ClearCacheAsync();
            CacheStatusText.Text = "Cache cleared.";
            await RefreshCacheStatsAsync();
        }

        private async void ConnectBtBridge_Click(object sender, RoutedEventArgs e)
        {
            BtBridgeStatusText.Text = "Status: Connecting...";
            BtBridgeStatusText.Text = "Status: " + await BluetoothBridgeService.ConnectAsync();
        }

        private void DisconnectBtBridge_Click(object sender, RoutedEventArgs e)
        {
            BluetoothBridgeService.Disconnect();
            BtBridgeStatusText.Text = "Status: Disconnected";
        }

        // ==================== SETTINGS, UPDATER & LOGS ====================
        private async void SaveKeys_Click(object sender, RoutedEventArgs e)
        {
            AppSettings.HereApiKey = HereKeyBox.Text;
            AppSettings.TomTomApiKey = TomTomKeyBox.Text;
            AppSettings.PreferredLanguage = LangCodeBox.Text;
            TileCacheService.ClearMemoryCache();
            TileCacheService.ResetProviderFailures();
            RefreshQuotaAndRamUi();
            UpdateProviderSelectionVisuals();
            UpdateStyleSelectionVisuals();
            DiagLog.Info("SETTINGS", "Saved keys & language (" + AppSettings.PreferredLanguage + "). Provider: " + AppSettings.MapProvider);
            await RenderMapTilesSmoothAsync(false);
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            UpdateStatusText.Text = "Checking GitHub Releases...";
            var res = await UpdateService.CheckForUpdatesAsync();
            UpdateStatusText.Text = res.Message;
            if (res.Success && res.UpdateAvailable)
            {
                await UpdateService.OpenDownloadAsync(res.DownloadUrl);
            }
        }

        private async void ExportLog_Click(object sender, RoutedEventArgs e)
        {
            string path = await DiagLog.ExportToLocalFolderAsync();
            UpdateStatusText.Text = "Log saved: " + path;
        }
    }
}
