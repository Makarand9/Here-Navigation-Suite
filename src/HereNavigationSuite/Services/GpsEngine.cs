using System;
using System.Threading.Tasks;
using Windows.Devices.Geolocation;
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
        public static bool IsRunning { get; private set; }
        public static GpsFix LastFix { get; private set; }

        public static event Action<GpsFix> FixUpdated;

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

                IsRunning = true;
                DiagLog.Info("GPS", "High-accuracy 1 Hz GPS started.");

                // Request an immediate first position fix (works indoors & outdoors)
                try
                {
                    Geoposition pos = await _locator.GetGeopositionAsync(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(8));
                    if (pos != null && pos.Coordinate != null)
                    {
                        EmitCoordinate(pos.Coordinate);
                    }
                }
                catch (Exception initEx)
                {
                    DiagLog.Warn("GPS", "Initial fix pending: " + initEx.Message);
                }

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
            IsRunning = false;
            DiagLog.Info("GPS", "GPS released to save battery.");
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
            if (double.IsNaN(lat) || double.IsNaN(lon)) return;
            if (coord.Accuracy > 2500) return;

            double speedMs = (coord.Speed.HasValue && !double.IsNaN(coord.Speed.Value)) ? coord.Speed.Value : 0.0;
            double heading = (coord.Heading.HasValue && !double.IsNaN(coord.Heading.Value) && speedMs >= 1.2)
                ? coord.Heading.Value
                : (LastFix != null ? LastFix.Heading : 0.0);

            var fix = new GpsFix
            {
                Lat = lat,
                Lon = lon,
                SpeedKmh = Math.Max(0.0, speedMs * 3.6),
                AccuracyMeters = coord.Accuracy,
                Heading = heading
            };
            LastFix = fix;

            var h = FixUpdated;
            if (h != null) h(fix);
        }
    }
}
