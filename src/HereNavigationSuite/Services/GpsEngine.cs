using System;
using System.Threading.Tasks;
using Windows.Devices.Geolocation;
using Windows.Devices.Sensors;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public class GpsFix
    {
        public double Lat { get; set; }
        public double Lon { get; set; }
        public double SpeedKmh { get; set; }
        public double AccuracyMeters { get; set; }
        public double Heading { get; set; }
    }

    public static class GpsEngine
    {
        private static Geolocator _locator;
        private static Compass _compass;
        private static double _smoothedCompass = 0.0;
        public static bool IsRunning { get; private set; }
        public static GpsFix LastFix { get; private set; }
        public static double LastCompassHeading { get { return _smoothedCompass; } }

        public static event Action<GpsFix> FixUpdated;
        public static event Action<double> CompassHeadingUpdated;
        private static bool _highFreqProfile = true;
        private static bool _compassActiveProfile = true;

        public static void SetPowerProfile(bool highFreqGps, bool enableCompass)
        {
            if (_highFreqProfile == highFreqGps && _compassActiveProfile == enableCompass) return;
            _highFreqProfile = highFreqGps;
            _compassActiveProfile = enableCompass;
            try
            {
                if (_locator != null)
                {
                    _locator.ReportInterval = highFreqGps ? 1000u : 5000u;
                    _locator.MovementThreshold = highFreqGps ? 0.0 : 15.0;
                }
                if (_compass != null)
                {
                    if (enableCompass)
                    {
                        _compass.ReportInterval = Math.Max(_compass.MinimumReportInterval, 120u);
                    }
                    else
                    {
                        _compass.ReportInterval = 0u;
                    }
                }
                DiagLog.Info("POWER", "GPS profile -> highFreq=" + highFreqGps + ", compass=" + enableCompass);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("POWER", "SetPowerProfile: " + ex.Message);
            }
        }


        public static async Task<string> StartAsync()
        {
            try
            {
                var access = await Geolocator.RequestAccessAsync();
                if (access != GeolocationAccessStatus.Allowed)
                {
                    DiagLog.Warn("GPS", "Location access status: " + access);
                    return "Location permission denied (" + access + ").";
                }

                if (_locator == null)
                {
                    _locator = new Geolocator
                    {
                        DesiredAccuracy = PositionAccuracy.High,
                        DesiredAccuracyInMeters = 5,
                        ReportInterval = 1000,
                        MovementThreshold = 0
                    };
                    _locator.PositionChanged += OnPositionChanged;
                }

                // Wire live hardware Compass sensor (graceful no-op on compass-less devices)
                try
                {
                    if (_compass == null)
                    {
                        _compass = Compass.GetDefault();
                        if (_compass != null)
                        {
                            _compass.ReportInterval = Math.Max(_compass.MinimumReportInterval, 120u);
                            _compass.ReadingChanged += OnCompassReadingChanged;
                        }
                    }
                }
                catch { }

                IsRunning = true;
                DiagLog.Info("GPS", "High-accuracy 1 Hz GPS + Compass active.");

                // Fast non-blocking initial fix (accepts recent cached OS fix up to 10m old within 2.5s -> zero 5s stall!)
                Task.Run(async () =>
                {
                    try
                    {
                        Geoposition pos = await _locator.GetGeopositionAsync(TimeSpan.FromMinutes(10), TimeSpan.FromMilliseconds(2500));
                        if (pos != null && pos.Coordinate != null)
                        {
                            EmitCoordinate(pos.Coordinate);
                        }
                    }
                    catch { }
                });

                return "GPS active";
            }
            catch (Exception ex)
            {
                DiagLog.Error("GPS", "GPS start failed: " + ex.Message);
                return "GPS error: " + ex.Message;
            }
        }

        public static void Stop()
        {
            if (_locator != null)
            {
                _locator.PositionChanged -= OnPositionChanged;
                _locator = null;
            }
            if (_compass != null)
            {
                _compass.ReadingChanged -= OnCompassReadingChanged;
                _compass = null;
            }
            IsRunning = false;
            DiagLog.Info("GPS", "GPS & Compass released to save battery.");
        }

        private static void OnCompassReadingChanged(Compass sender, CompassReadingChangedEventArgs args)
        {
            try
            {
                if (args == null || args.Reading == null) return;
                double raw = args.Reading.HeadingTrueNorth.HasValue
                    ? args.Reading.HeadingTrueNorth.Value
                    : args.Reading.HeadingMagneticNorth;
                if (double.IsNaN(raw) || double.IsInfinity(raw)) return;

                double diff = ((raw - _smoothedCompass + 540.0) % 360.0) - 180.0;
                if (Math.Abs(diff) < 1.5) return;
                _smoothedCompass = (_smoothedCompass + diff * 0.35 + 360.0) % 360.0;

                var h = CompassHeadingUpdated;
                if (h != null) h(_smoothedCompass);
            }
            catch { }
        }

        private static void OnPositionChanged(Geolocator sender, PositionChangedEventArgs args)
        {
            try
            {
                if (args != null && args.Position != null && args.Position.Coordinate != null)
                {
                    EmitCoordinate(args.Position.Coordinate);
                }
            }
            catch { }
        }

        private static void EmitCoordinate(Geocoordinate coord)
        {
            double lat = coord.Point.Position.Latitude;
            double lon = coord.Point.Position.Longitude;
            if (double.IsNaN(lat) || double.IsNaN(lon) || double.IsInfinity(lat) || double.IsInfinity(lon)) return;
            double acc = (double.IsNaN(coord.Accuracy) || double.IsInfinity(coord.Accuracy)) ? 50.0 : coord.Accuracy;
            if (acc > 2500) return;

            double speedMs = (coord.Speed.HasValue && !double.IsNaN(coord.Speed.Value) && !double.IsInfinity(coord.Speed.Value)) ? coord.Speed.Value : 0.0;
            // Reject impossible A-GPS / cell-tower speed spikes (e.g. 1180 km/h) and sub-walking drift
            if (speedMs < 0.4 || speedMs > 65.0 || acc > 100.0) speedMs = 0.0;
            double rawHeading = (coord.Heading.HasValue && !double.IsNaN(coord.Heading.Value) && !double.IsInfinity(coord.Heading.Value) && speedMs >= 1.2)
                ? coord.Heading.Value
                : _smoothedCompass;
            double heading = rawHeading;
            if (LastFix != null && speedMs >= 1.2)
            {
                double diff = ((rawHeading - LastFix.Heading + 540.0) % 360.0) - 180.0;
                heading = (LastFix.Heading + diff * 0.45 + 360.0) % 360.0;
            }

            var fix = new GpsFix
            {
                Lat = lat,
                Lon = lon,
                SpeedKmh = Math.Max(0.0, speedMs * 3.6),
                AccuracyMeters = acc,
                Heading = heading
            };
            LastFix = fix;

            var h = FixUpdated;
            if (h != null) h(fix);
        }
    }
}
