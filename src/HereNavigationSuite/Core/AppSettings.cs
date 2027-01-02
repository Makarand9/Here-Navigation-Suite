using System;
using Windows.Storage;

namespace HereNavigationSuite.Core
{
    public static class AppSettings
    {
        private static readonly ApplicationDataContainer Local = ApplicationData.Current.LocalSettings;

        public const string HereOrgId = "org980837345";
        public const int HereTileMonthlyLimit = 30000;
        public const int HereGeocodeMonthlyLimit = 30000;
        public const int HereRouteMonthlyLimit = 30000;
        public const int HereSearchMonthlyLimit = 5000;

        public static double QuotaCapPercent
        {
            get { return GetDouble("QuotaCapPercent", 85.0); }
            set { Local.Values["QuotaCapPercent"] = Math.Max(10.0, Math.Min(100.0, value)); }
        }

        public static string HereApiKey
        {
            get { return GetString("HereApiKey", ""); }
            set { Local.Values["HereApiKey"] = (value ?? "").Trim(); }
        }

        public static string TomTomApiKey
        {
            get { return GetString("TomTomApiKey", ""); }
            set { Local.Values["TomTomApiKey"] = (value ?? "").Trim(); }
        }

        public static string GroqApiKey
        {
            get { return GetString("GroqApiKey", ""); }
            set { Local.Values["GroqApiKey"] = (value ?? "").Trim(); }
        }

        /// <summary>
        /// Defaults to OSM (proven zero-key working on W10M) so first launch never shows a blank screen.
        /// Never silently switches provider when changing day/satellite/night map layers.
        /// </summary>
        public static string MapProvider
        {
            get
            {
                string saved = GetString("MapProvider", "");
                if (string.IsNullOrEmpty(saved)) return "OSM";
                if (saved == "HERE_V3" && string.IsNullOrEmpty(HereApiKey)) return "OSM";
                if (saved == "TOMTOM" && string.IsNullOrEmpty(TomTomApiKey)) return "OSM";
                return saved;
            }
            set { Local.Values["MapProvider"] = value ?? "OSM"; }
        }

        public static string MapStyle
        {
            get { return GetString("MapStyle", "day"); }
            set { Local.Values["MapStyle"] = value ?? "day"; }
        }

        public static bool ShowStreetLabels
        {
            get { return GetBool("ShowStreetLabels", true); }
            set { Local.Values["ShowStreetLabels"] = value; }
        }

        public static bool ShowTraffic
        {
            get { return GetBool("ShowTraffic", false); }
            set { Local.Values["ShowTraffic"] = value; }
        }

        public static string MapFeature
        {
            get { return GetString("MapFeature", "standard"); }
            set { Local.Values["MapFeature"] = value ?? "standard"; }
        }

        public static bool Drive3DMode
        {
            get { return GetBool("Drive3DMode", true); }
            set { Local.Values["Drive3DMode"] = value; }
        }

        public static string PreferredLanguage
        {
            get { return GetString("PreferredLanguage", "en"); }
            set { Local.Values["PreferredLanguage"] = string.IsNullOrWhiteSpace(value) ? "en" : value.Trim(); }
        }

        public static string CustomTileUrl
        {
            get { return GetString("CustomTileUrl", "https://tile.openstreetmap.org/{z}/{x}/{y}.png"); }
            set { Local.Values["CustomTileUrl"] = value ?? ""; }
        }

        public static bool AvoidMotorways { get { return GetBool("AvoidMotorways", false); } set { Local.Values["AvoidMotorways"] = value; } }
        public static bool AvoidTolls { get { return GetBool("AvoidTolls", false); } set { Local.Values["AvoidTolls"] = value; } }
        public static bool AvoidFerries { get { return GetBool("AvoidFerries", false); } set { Local.Values["AvoidFerries"] = value; } }
        public static bool AvoidTunnels { get { return GetBool("AvoidTunnels", false); } set { Local.Values["AvoidTunnels"] = value; } }
        public static bool AvoidUnpaved { get { return GetBool("AvoidUnpaved", true); } set { Local.Values["AvoidUnpaved"] = value; } }
        public static bool AvoidMotorail { get { return GetBool("AvoidMotorail", false); } set { Local.Values["AvoidMotorail"] = value; } }

        public static string RouteMode
        {
            get { return GetString("RouteMode", "fast"); }
            set { Local.Values["RouteMode"] = value ?? "fast"; }
        }

        public static string UnitsSystem
        {
            get { return GetString("UnitsSystem", "metric"); }
            set { Local.Values["UnitsSystem"] = string.IsNullOrWhiteSpace(value) ? "metric" : value.Trim(); }
        }

        public static bool UseAppOffline
        {
            get { return GetBool("UseAppOffline", false); }
            set { Local.Values["UseAppOffline"] = value; }
        }

        public static bool UseMyLocation
        {
            get { return GetBool("UseMyLocation", true); }
            set { Local.Values["UseMyLocation"] = value; }
        }

        public static bool ShowFavouritesOnMap
        {
            get { return GetBool("ShowFavouritesOnMap", true); }
            set { Local.Values["ShowFavouritesOnMap"] = value; }
        }

        public static bool SyncFavouritesAuto
        {
            get { return GetBool("SyncFavouritesAuto", false); }
            set { Local.Values["SyncFavouritesAuto"] = value; }
        }

        public static string TravelMode
        {
            get { return GetString("TravelMode", "car"); }
            set { Local.Values["TravelMode"] = value ?? "car"; }
        }

        public static string RecentSearchesJson
        {
            get { return GetString("RecentSearchesJson", "[]"); }
            set { Local.Values["RecentSearchesJson"] = value ?? "[]"; }
        }

        public static int SpeedLimitToleranceKmh
        {
            get { return GetInt("SpeedLimitToleranceKmh", 5); }
            set { Local.Values["SpeedLimitToleranceKmh"] = value; }
        }

        public static bool HazardAlertsEnabled
        {
            get { return GetBool("HazardAlertsEnabled", true); }
            set { Local.Values["HazardAlertsEnabled"] = value; }
        }

        public static bool VoiceGuidanceEnabled
        {
            get { return GetBool("VoiceGuidanceEnabled", true); }
            set { Local.Values["VoiceGuidanceEnabled"] = value; }
        }

        public static double LastLat { get { return GetDouble("LastLat", 19.0948); } set { Local.Values["LastLat"] = value; } }
        public static double LastLon { get { return GetDouble("LastLon", 74.7480); } set { Local.Values["LastLon"] = value; } }
        public static int LastZoom { get { return GetInt("LastZoom", 13); } set { Local.Values["LastZoom"] = Math.Max(3, Math.Min(19, value)); } }

        public static string CollectionsJson
        {
            get { return GetString("CollectionsJson", "[]"); }
            set { Local.Values["CollectionsJson"] = value ?? "[]"; }
        }

        public static string RouteOptimization
        {
            get { return GetString("RouteOptimization", "faster"); }
            set { Local.Values["RouteOptimization"] = value ?? "faster"; }
        }

        public static string DriveMapColorMode
        {
            get { return GetString("DriveMapColorMode", "auto"); }
            set { Local.Values["DriveMapColorMode"] = value ?? "auto"; }
        }

        public static bool SpeedLimitAlertEnabled
        {
            get { return GetBool("SpeedLimitAlertEnabled", true); }
            set { Local.Values["SpeedLimitAlertEnabled"] = value; }
        }

        public static bool Show3DLandmarks
        {
            get { return GetBool("Show3DLandmarks", true); }
            set { Local.Values["Show3DLandmarks"] = value; }
        }

        public static bool HasParkedCar
        {
            get { return GetBool("HasParkedCar", false); }
            set { Local.Values["HasParkedCar"] = value; }
        }

        public static double ParkedCarLat { get { return GetDouble("ParkedCarLat", 0.0); } set { Local.Values["ParkedCarLat"] = value; } }
        public static double ParkedCarLon { get { return GetDouble("ParkedCarLon", 0.0); } set { Local.Values["ParkedCarLon"] = value; } }
        public static string ParkedCarAddress { get { return GetString("ParkedCarAddress", "Not parked yet"); } set { Local.Values["ParkedCarAddress"] = value ?? ""; } }
        public static string ParkedCarNote { get { return GetString("ParkedCarNote", ""); } set { Local.Values["ParkedCarNote"] = value ?? ""; } }
        public static string ParkedCarTimestamp { get { return GetString("ParkedCarTimestamp", ""); } set { Local.Values["ParkedCarTimestamp"] = value ?? ""; } }
        public static bool AutoVirtualGpsTelemetry { get { return GetBool("AutoVirtualGpsTelemetry", true); } set { Local.Values["AutoVirtualGpsTelemetry"] = value; } }
        public static bool AutoParkOnBtDisconnect { get { return GetBool("AutoParkOnBtDisconnect", true); } set { Local.Values["AutoParkOnBtDisconnect"] = value; } }
        public static string AutoLastObdDeviceName { get { return GetString("AutoLastObdDeviceName", ""); } set { Local.Values["AutoLastObdDeviceName"] = value ?? ""; } }
        public static bool AutoLiveTileCompanion { get { return GetBool("AutoLiveTileCompanion", true); } set { Local.Values["AutoLiveTileCompanion"] = value; } }
        public static bool HudMirrorEnabled { get { return GetBool("HudMirrorEnabled", true); } set { Local.Values["HudMirrorEnabled"] = value; } }
        public static int HudThemeIndex { get { return GetInt("HudThemeIndex", 0); } set { Local.Values["HudThemeIndex"] = value; } }
        public static bool BtBridgeAutoReconnect { get { return GetBool("BtBridgeAutoReconnect", true); } set { Local.Values["BtBridgeAutoReconnect"] = value; } }

        public static string CommuteHomeAddress { get { return GetString("CommuteHomeAddress", "Home"); } set { Local.Values["CommuteHomeAddress"] = value ?? "Home"; } }
        public static double HomeLat { get { return GetDouble("HomeLat", 0.0); } set { Local.Values["HomeLat"] = value; } }
        public static double HomeLon { get { return GetDouble("HomeLon", 0.0); } set { Local.Values["HomeLon"] = value; } }
        public static double WorkLat { get { return GetDouble("WorkLat", 0.0); } set { Local.Values["WorkLat"] = value; } }
        public static double WorkLon { get { return GetDouble("WorkLon", 0.0); } set { Local.Values["WorkLon"] = value; } }
        public static double VehicleMileageKmPerL { get { return GetDouble("VehicleMileageKmPerL", 18.0); } set { Local.Values["VehicleMileageKmPerL"] = Math.Max(4.0, value); } }
        public static double FuelPricePerLiter { get { return GetDouble("FuelPricePerLiter", 105.0); } set { Local.Values["FuelPricePerLiter"] = Math.Max(1.0, value); } }
        public static string CommuteWorkAddress { get { return GetString("CommuteWorkAddress", "Work"); } set { Local.Values["CommuteWorkAddress"] = value ?? "Work"; } }

        public static void EnsureCurrentMonthQuota()
        {
            string monthKey = DateTime.UtcNow.ToString("yyyy-MM");
            if (GetString("QuotaMonth", "") != monthKey)
            {
                Local.Values["QuotaMonth"] = monthKey;
                Local.Values["QuotaTiles"] = 0;
                Local.Values["QuotaGeocode"] = 0;
                Local.Values["QuotaRoute"] = 0;
                Local.Values["QuotaSearch"] = 0;
                DiagLog.Info("QUOTA", "Reset monthly HERE API counters for " + monthKey);
            }
        }

        public static bool CanConsumeQuota(string bucket)
        {
            EnsureCurrentMonthQuota();
            int used = GetQuotaUsed(bucket);
            int cap = GetQuotaHardCap(bucket);
            return used < cap;
        }

        public static void IncrementQuota(string bucket, int amount = 1)
        {
            EnsureCurrentMonthQuota();
            string key = "Quota" + bucket;
            Local.Values[key] = GetInt(key, 0) + amount;
        }

        public static int GetQuotaUsed(string bucket) { return GetInt("Quota" + bucket, 0); }

        public static int GetQuotaHardCap(string bucket)
        {
            int limit = HereTileMonthlyLimit;
            if (bucket == "Geocode") limit = HereGeocodeMonthlyLimit;
            else if (bucket == "Route") limit = HereRouteMonthlyLimit;
            else if (bucket == "Search") limit = HereSearchMonthlyLimit;
            return (int)Math.Floor(limit * (QuotaCapPercent / 100.0));
        }

        private static string GetString(string k, string def) { return Local.Values.ContainsKey(k) ? (Local.Values[k] as string ?? def) : def; }
        private static bool GetBool(string k, bool def) { return Local.Values.ContainsKey(k) && Local.Values[k] is bool ? (bool)Local.Values[k] : def; }
        private static int GetInt(string k, int def) { return Local.Values.ContainsKey(k) && Local.Values[k] is int ? (int)Local.Values[k] : def; }
        private static double GetDouble(string k, double def) { return Local.Values.ContainsKey(k) && Local.Values[k] is double ? (double)Local.Values[k] : def; }
    }
}
