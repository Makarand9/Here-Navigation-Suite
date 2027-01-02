using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HereNavigationSuite.Core;
using Windows.Data.Json;
using Windows.Storage;

namespace HereNavigationSuite.Services
{
    /// <summary>
    /// Persists the last 10 full turn-by-turn routes locally in LocalFolder\offline_routes_cache.json
    /// so HERE Drive+ can resume or replay routes 100% offline in Airplane Mode / Lumia 1020.
    /// </summary>
    public static class OfflineRouteCacheService
    {
        private const string FileName = "offline_routes_cache.json";
        private const int MaxCachedRoutes = 10;

        public static async Task SaveRouteAsync(string destTitle, double destLat, double destLon, RoutePlan plan)
        {
            if (plan == null || !plan.Success || plan.PolylinePoints == null || plan.PolylinePoints.Count < 2) return;
            try
            {
                JsonArray arr = await LoadArrayAsync();

                // Remove older cached entry for the same destination (< 600 m)
                var kept = new JsonArray();
                var entry = new JsonObject();
                entry.SetNamedValue("title", JsonValue.CreateStringValue(destTitle ?? "Destination"));
                entry.SetNamedValue("dlat", JsonValue.CreateNumberValue(destLat));
                entry.SetNamedValue("dlon", JsonValue.CreateNumberValue(destLon));
                entry.SetNamedValue("dist", JsonValue.CreateNumberValue(plan.TotalDistanceMeters));
                entry.SetNamedValue("dur", JsonValue.CreateNumberValue(plan.TotalDurationSeconds));
                entry.SetNamedValue("label", JsonValue.CreateStringValue(plan.RouteLabel ?? "Offline Cached"));
                entry.SetNamedValue("mode", JsonValue.CreateStringValue(plan.TravelMode ?? "car"));

                // Subsample polyline to max 400 points to keep storage tiny & instant on Lumia 1020/930
                var polyArr = new JsonArray();
                int step = Math.Max(1, plan.PolylinePoints.Count / 400);
                for (int i = 0; i < plan.PolylinePoints.Count; i += step)
                {
                    var pt = plan.PolylinePoints[i];
                    if (pt == null || pt.Length < 2) continue;
                    var pair = new JsonArray();
                    pair.Add(JsonValue.CreateNumberValue(Math.Round(pt[0], 5)));
                    pair.Add(JsonValue.CreateNumberValue(Math.Round(pt[1], 5)));
                    polyArr.Add(pair);
                }
                var lastPt = plan.PolylinePoints[plan.PolylinePoints.Count - 1];
                if (lastPt != null && lastPt.Length >= 2)
                {
                    var pair = new JsonArray();
                    pair.Add(JsonValue.CreateNumberValue(Math.Round(lastPt[0], 5)));
                    pair.Add(JsonValue.CreateNumberValue(Math.Round(lastPt[1], 5)));
                    polyArr.Add(pair);
                }
                entry.SetNamedValue("poly", polyArr);

                var stepsArr = new JsonArray();
                if (plan.Steps != null)
                {
                    for (int i = 0; i < plan.Steps.Count && i < 120; i++)
                    {
                        var st = plan.Steps[i];
                        var so = new JsonObject();
                        so.SetNamedValue("ins", JsonValue.CreateStringValue(st.Instruction ?? ""));
                        so.SetNamedValue("rd", JsonValue.CreateStringValue(st.RoadName ?? ""));
                        so.SetNamedValue("act", JsonValue.CreateStringValue(st.Action ?? ""));
                        so.SetNamedValue("d", JsonValue.CreateNumberValue(st.DistanceMeters));
                        so.SetNamedValue("lat", JsonValue.CreateNumberValue(st.Lat));
                        so.SetNamedValue("lon", JsonValue.CreateNumberValue(st.Lon));
                        stepsArr.Add(so);
                    }
                }
                entry.SetNamedValue("steps", stepsArr);
                kept.Add(entry);

                for (uint i = 0; i < arr.Count && kept.Count < MaxCachedRoutes; i++)
                {
                    var o = arr.GetObjectAt(i);
                    double olat = o.GetNamedNumber("dlat", 0);
                    double olon = o.GetNamedNumber("dlon", 0);
                    if (HaversineMeters(destLat, destLon, olat, olon) < 600.0) continue;
                    kept.Add(o);
                }

                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(FileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, kept.Stringify());
                DiagLog.Info("OFFLINE_ROUTE", "Saved offline route cache for " + (destTitle ?? "Destination") + " (" + kept.Count + " total)");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("OFFLINE_ROUTE", "Save failed: " + ex.Message);
            }
        }

        public static async Task<RoutePlan> TryFindCachedRouteAsync(double destLat, double destLon)
        {
            try
            {
                JsonArray arr = await LoadArrayAsync();
                for (uint i = 0; i < arr.Count; i++)
                {
                    var o = arr.GetObjectAt(i);
                    double olat = o.GetNamedNumber("dlat", 0);
                    double olon = o.GetNamedNumber("dlon", 0);
                    if (HaversineMeters(destLat, destLon, olat, olon) > 800.0) continue;

                    var plan = new RoutePlan
                    {
                        Success = true,
                        ProviderUsed = "Offline Route Cache",
                        RouteLabel = (o.ContainsKey("label") ? o.GetNamedString("label", "Offline") : "Offline") + " (Offline)",
                        TravelMode = o.ContainsKey("mode") ? o.GetNamedString("mode", "car") : "car",
                        TotalDistanceMeters = o.GetNamedNumber("dist", 0),
                        TotalDurationSeconds = o.GetNamedNumber("dur", 0)
                    };

                    if (o.ContainsKey("poly"))
                    {
                        var pa = o.GetNamedArray("poly");
                        for (uint pi = 0; pi < pa.Count; pi++)
                        {
                            var pair = pa.GetArrayAt(pi);
                            if (pair.Count >= 2)
                                plan.PolylinePoints.Add(new double[] { pair.GetNumberAt(0), pair.GetNumberAt(1) });
                        }
                    }

                    if (o.ContainsKey("steps"))
                    {
                        var sa = o.GetNamedArray("steps");
                        for (uint si = 0; si < sa.Count; si++)
                        {
                            var so = sa.GetObjectAt(si);
                            plan.Steps.Add(new RouteStep
                            {
                                Instruction = so.ContainsKey("ins") ? so.GetNamedString("ins", "") : "",
                                RoadName = so.ContainsKey("rd") ? so.GetNamedString("rd", "") : "",
                                Action = so.ContainsKey("act") ? so.GetNamedString("act", "") : "",
                                DistanceMeters = so.GetNamedNumber("d", 0),
                                Lat = so.GetNamedNumber("lat", 0),
                                Lon = so.GetNamedNumber("lon", 0)
                            });
                        }
                    }

                    if (plan.PolylinePoints.Count >= 2)
                    {
                        DiagLog.Info("OFFLINE_ROUTE", "Loaded cached offline route (" + plan.PolylinePoints.Count + " pts)");
                        return plan;
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("OFFLINE_ROUTE", "Lookup failed: " + ex.Message);
            }
            return null;
        }

        private static async Task<JsonArray> LoadArrayAsync()
        {
            var item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(FileName);
            var file = item as StorageFile;
            if (file == null) return new JsonArray();
            string txt = await FileIO.ReadTextAsync(file);
            JsonArray arr;
            return JsonArray.TryParse(txt, out arr) ? arr : new JsonArray();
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
