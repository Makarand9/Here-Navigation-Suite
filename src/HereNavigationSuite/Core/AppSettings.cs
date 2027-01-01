using System;
using Windows.Storage;

namespace HereNavigationSuite.Core
{
    public static class AppSettings
    {
        private static ApplicationDataContainer Local
        {
            get { return ApplicationData.Current.LocalSettings; }
        }

        public static string HereApiKey
        {
            get { return GetString("HereApiKey", ""); }
            set { SetString("HereApiKey", value ?? ""); }
        }

        public static string TomTomApiKey
        {
            get { return GetString("TomTomApiKey", ""); }
            set { SetString("TomTomApiKey", value ?? ""); }
        }

        public static string ActiveProvider
        {
            // HERE_V3 | OSM | CARTO_EN | TOMTOM | CUSTOM
            get { return GetString("ActiveProvider", "HERE_V3"); }
            set { SetString("ActiveProvider", value ?? "HERE_V3"); }
        }

        public static string CustomTileUrl
        {
            get { return GetString("CustomTileUrl", ""); }
            set { SetString("CustomTileUrl", value ?? ""); }
        }

        public static string MapStyle
        {
            // day | night | satellite
            get { return GetString("MapStyle", "day"); }
            set { SetString("MapStyle", value ?? "day"); }
        }

        public static bool ShowTrafficOverlay
        {
            get { return GetBool("ShowTrafficOverlay", false); }
            set { SetBool("ShowTrafficOverlay", value); }
        }

        public static bool VoiceGuidanceEnabled
        {
            get { return GetBool("VoiceGuidanceEnabled", true); }
            set { SetBool("VoiceGuidanceEnabled", value); }
        }

        public static int CapPercent
        {
            get { return GetInt("CapPercent", 85); }
            set { SetInt("CapPercent", Math.Max(10, Math.Min(100, value))); }
        }

        // Route 6-option avoidances
        public static bool AvoidMotorways { get { return GetBool("AvoidMotorways", false); } set { SetBool("AvoidMotorways", value); } }
        public static bool AvoidTolls { get { return GetBool("AvoidTolls", false); } set { SetBool("AvoidTolls", value); } }
        public static bool AvoidFerries { get { return GetBool("AvoidFerries", false); } set { SetBool("AvoidFerries", value); } }
        public static bool AvoidTunnels { get { return GetBool("AvoidTunnels", false); } set { SetBool("AvoidTunnels", value); } }
        public static bool AvoidUnpaved { get { return GetBool("AvoidUnpaved", true); } set { SetBool("AvoidUnpaved", value); } }
        public static bool AvoidMotorail { get { return GetBool("AvoidMotorail", false); } set { SetBool("AvoidMotorail", value); } }
        public static string RouteMode
        {
            // fast | short
            get { return GetString("RouteMode", "fast"); }
            set { SetString("RouteMode", value ?? "fast"); }
        }

        // Monthly HERE Base Plan Quota Tracking (auto-resets 1st of month)
        public static void EnsureCurrentQuotaMonth()
        {
            string currentMonth = DateTime.UtcNow.ToString("yyyy-MM");
            string storedMonth = GetString("QuotaMonth", "");
            if (storedMonth != currentMonth)
            {
                SetString("QuotaMonth", currentMonth);
                SetInt("Quota_Tile", 0);
                SetInt("Quota_Geocode", 0);
                SetInt("Quota_Route", 0);
                SetInt("Quota_Search", 0);
                SetInt("Quota_Transit", 0);
                DiagLog.Info("QUOTA", "Reset monthly HERE API counters for " + currentMonth);
            }
        }

        public static int GetQuotaUsed(string bucket)
        {
            EnsureCurrentQuotaMonth();
            return GetInt("Quota_" + bucket, 0);
        }

        public static int GetQuotaFreeLimit(string bucket)
        {
            if (bucket == "Tile" || bucket == "Geocode" || bucket == "Route") return 30000;
            if (bucket == "Search" || bucket == "Transit") return 5000;
            return 2500;
        }

        public static int GetQuotaCap(string bucket)
        {
            int limit = GetQuotaFreeLimit(bucket);
            return (limit * CapPercent) / 100;
        }

        public static bool CanConsumeQuota(string bucket)
        {
            EnsureCurrentQuotaMonth();
            int used = GetInt("Quota_" + bucket, 0);
            int cap = GetQuotaCap(bucket);
            return used < cap;
        }

        public static void IncrementQuota(string bucket, int delta = 1)
        {
            EnsureCurrentQuotaMonth();
            int used = GetInt("Quota_" + bucket, 0) + delta;
            SetInt("Quota_" + bucket, used);
        }

        private static string GetString(string key, string def)
        {
            object val;
            if (Local.Values.TryGetValue(key, out val) && val is string) return (string)val;
            return def;
        }

        private static void SetString(string key, string val)
        {
            Local.Values[key] = val;
        }

        private static int GetInt(string key, int def)
        {
            object val;
            if (Local.Values.TryGetValue(key, out val) && val is int) return (int)val;
            return def;
        }

        private static void SetInt(string key, int val)
        {
            Local.Values[key] = val;
        }

        private static bool GetBool(string key, bool def)
        {
            object val;
            if (Local.Values.TryGetValue(key, out val) && val is bool) return (bool)val;
            return def;
        }

        private static void SetBool(string key, bool val)
        {
            Local.Values[key] = val;
        }
    }
}
