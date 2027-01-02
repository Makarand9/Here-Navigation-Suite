using System;
using System.Globalization;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    /// <summary>
    /// Real-time Trip Odometer, Average/Max Speed, Moving/Idle Time, and Estimated Fuel Cost (INR) tracker.
    /// Zero battery impact (piggybacks on existing GPS fixes).
    /// </summary>
    public static class TripStatsService
    {
        private static bool _active = false;
        private static bool _hasPrev = false;
        private static double _prevLat = 0;
        private static double _prevLon = 0;
        private static DateTime _prevFixUtc = DateTime.MinValue;

        public static double DistanceKm { get; private set; }
        public static double MaxSpeedKmh { get; private set; }
        public static double MovingSeconds { get; private set; }
        public static double IdleSeconds { get; private set; }

        public static void StartOrReset()
        {
            _active = true;
            _hasPrev = false;
            DistanceKm = 0.0;
            MaxSpeedKmh = 0.0;
            MovingSeconds = 0.0;
            IdleSeconds = 0.0;
            _prevFixUtc = DateTime.UtcNow;
            DiagLog.Info("TRIP_STATS", "Trip computer reset & armed.");
        }

        public static void RecordFix(double lat, double lon, double speedKmh)
        {
            if (!_active) return;
            DateTime now = DateTime.UtcNow;
            if (speedKmh > MaxSpeedKmh && speedKmh < 240.0) MaxSpeedKmh = speedKmh;

            if (_hasPrev)
            {
                double dt = (now - _prevFixUtc).TotalSeconds;
                if (dt > 0.2 && dt < 30.0)
                {
                    double segM = HaversineMeters(_prevLat, _prevLon, lat, lon);
                    if (segM >= 2.5 && segM < 1500.0)
                    {
                        DistanceKm += segM / 1000.0;
                    }
                    if (speedKmh >= 4.0) MovingSeconds += dt;
                    else IdleSeconds += dt;
                }
            }
            _prevLat = lat;
            _prevLon = lon;
            _prevFixUtc = now;
            _hasPrev = true;
        }

        public static double GetAverageSpeedKmh()
        {
            if (MovingSeconds < 5.0) return 0.0;
            return DistanceKm / (MovingSeconds / 3600.0);
        }

        public static double GetEstimatedFuelLiters()
        {
            double kmpl = Math.Max(4.0, AppSettings.VehicleMileageKmPerL);
            return DistanceKm / kmpl;
        }

        public static double GetEstimatedFuelCost()
        {
            return GetEstimatedFuelLiters() * Math.Max(1.0, AppSettings.FuelPricePerLiter);
        }

        public static string GetCompactSummary()
        {
            double avg = GetAverageSpeedKmh();
            double fuelL = GetEstimatedFuelLiters();
            double cost = GetEstimatedFuelCost();
            return string.Format(CultureInfo.InvariantCulture,
                "{0:F1} km · Avg {1:F0} / Max {2:F0} km/h · Est. {3:F2} L (Rs {4:F0})",
                DistanceKm, avg, MaxSpeedKmh, fuelL, cost);
        }

        private static double HaversineMeters(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371000.0;
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                     + Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0)
                     * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return R * 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
        }
    }
}
