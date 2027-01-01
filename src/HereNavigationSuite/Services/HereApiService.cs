using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Data.Json;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public class PlaceResult
    {
        public string Title { get; set; }
        public string Address { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public string Category { get; set; }
    }

    public class RouteStep
    {
        public string Instruction { get; set; }
        public double DistanceMeters { get; set; }
        public string Action { get; set; }
        public int RoundaboutExit { get; set; }
    }

    public class RoutePlan
    {
        public bool Success { get; set; }
        public string ProviderUsed { get; set; }
        public double TotalDistanceMeters { get; set; }
        public double TotalDurationSeconds { get; set; }
        public List<RouteStep> Steps { get; set; }
        public string ErrorMessage { get; set; }

        public RoutePlan()
        {
            Steps = new List<RouteStep>();
        }
    }

    public static class HereApiService
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.1");
            return c;
        }

        public static async Task<List<PlaceResult>> SearchPlacesAsync(string query, double biasLat, double biasLon)
        {
            var list = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(query)) return list;

            // 1. Try HERE Geocode / Discover v7 if API key present & under 85% cap
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Geocode"))
            {
                try
                {
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://geocode.search.hereapi.com/v1/geocode?q={0}&at={1:F5},{2:F5}&lang=en&limit=6&apiKey={3}",
                        Uri.EscapeDataString(query.Trim()), biasLat, biasLon,
                        Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
                    string json = await Http.GetStringAsync(url);
                    AppSettings.IncrementQuota("Geocode", 1);

                    JsonObject root = JsonObject.Parse(json);
                    if (root.ContainsKey("items"))
                    {
                        JsonArray items = root.GetNamedArray("items");
                        foreach (var itemVal in items)
                        {
                            JsonObject it = itemVal.GetObject();
                            JsonObject pos = it.GetNamedObject("position");
                            JsonObject addr = it.GetNamedObject("address");
                            list.Add(new PlaceResult
                            {
                                Title = it.GetNamedString("title", query),
                                Address = addr.GetNamedString("label", ""),
                                Lat = pos.GetNamedNumber("lat", 0),
                                Lon = pos.GetNamedNumber("lng", 0),
                                Category = "HERE"
                            });
                        }
                    }
                    DiagLog.Info("SEARCH", "HERE Geocode returned " + list.Count + " result(s).");
                    if (list.Count > 0) return list;
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("SEARCH", "HERE Geocode fallback triggered: " + ex.Message);
                }
            }

            // 2. Free OpenStreetMap Nominatim Fallback (English labels)
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/search?q={0}&format=json&limit=6&accept-language=en",
                    Uri.EscapeDataString(query.Trim()));
                string json = await Http.GetStringAsync(url);
                JsonArray arr = JsonArray.Parse(json);
                foreach (var v in arr)
                {
                    JsonObject o = v.GetObject();
                    double lat = double.Parse(o.GetNamedString("lat", "0"), CultureInfo.InvariantCulture);
                    double lon = double.Parse(o.GetNamedString("lon", "0"), CultureInfo.InvariantCulture);
                    string disp = o.GetNamedString("display_name", query);
                    string shortTitle = disp.Contains(",") ? disp.Substring(0, disp.IndexOf(",")) : disp;
                    list.Add(new PlaceResult
                    {
                        Title = shortTitle,
                        Address = disp,
                        Lat = lat,
                        Lon = lon,
                        Category = "OSM"
                    });
                }
                DiagLog.Info("SEARCH", "OSM Nominatim returned " + list.Count + " result(s).");
            }
            catch (Exception ex)
            {
                DiagLog.Error("SEARCH", "Search failed: " + ex.Message);
            }
            return list;
        }

        public static async Task<RoutePlan> CalculateRouteAsync(double fromLat, double fromLon, double toLat, double toLon)
        {
            var plan = new RoutePlan();

            // 1. Try HERE Routing v8 if API key present & under 85% cap
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Route"))
            {
                try
                {
                    var avoids = new List<string>();
                    if (AppSettings.AvoidMotorways) avoids.Add("controlledAccessHighway");
                    if (AppSettings.AvoidTolls) avoids.Add("tollRoad");
                    if (AppSettings.AvoidFerries) avoids.Add("ferry");
                    if (AppSettings.AvoidTunnels) avoids.Add("tunnel");
                    if (AppSettings.AvoidUnpaved) avoids.Add("dirtRoad");
                    if (AppSettings.AvoidMotorail) avoids.Add("carShuttleTrain");

                    string avoidParam = avoids.Count > 0 ? ("&avoid[features]=" + string.Join(",", avoids)) : "";
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://router.hereapi.com/v8/routes?transportMode=car&routingMode={0}&origin={1:F6},{2:F6}&destination={3:F6},{4:F6}&return=summary,actions,instructions&lang=en{5}&apiKey={6}",
                        AppSettings.RouteMode, fromLat, fromLon, toLat, toLon, avoidParam,
                        Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));

                    string json = await Http.GetStringAsync(url);
                    AppSettings.IncrementQuota("Route", 1);

                    JsonObject root = JsonObject.Parse(json);
                    JsonArray routes = root.GetNamedArray("routes");
                    if (routes.Count > 0)
                    {
                        JsonObject section = routes[0].GetObject().GetNamedArray("sections")[0].GetObject();
                        JsonObject summary = section.GetNamedObject("summary");
                        plan.TotalDistanceMeters = summary.GetNamedNumber("length", 0);
                        plan.TotalDurationSeconds = summary.GetNamedNumber("duration", 0);
                        plan.ProviderUsed = "HERE Routing v8";

                        if (section.ContainsKey("actions"))
                        {
                            foreach (var actVal in section.GetNamedArray("actions"))
                            {
                                JsonObject a = actVal.GetObject();
                                plan.Steps.Add(new RouteStep
                                {
                                    Action = a.GetNamedString("action", "continue"),
                                    Instruction = a.GetNamedString("instruction", "Continue straight"),
                                    DistanceMeters = a.GetNamedNumber("length", 0),
                                    RoundaboutExit = a.ContainsKey("exit") ? (int)a.GetNamedNumber("exit", 0) : 0
                                });
                            }
                        }
                        plan.Success = true;
                        DiagLog.Info("ROUTE", string.Format("HERE v8 route ready: {0:F1} km, {1} steps.", plan.TotalDistanceMeters / 1000.0, plan.Steps.Count));
                        return plan;
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("ROUTE", "HERE Routing v8 fallback triggered: " + ex.Message);
                }
            }

            // 2. Free OSRM Public Fallback
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://router.project-osrm.org/route/v1/driving/{0:F6},{1:F6};{2:F6},{3:F6}?overview=false&steps=true",
                    fromLon, fromLat, toLon, toLat);
                string json = await Http.GetStringAsync(url);
                JsonObject root = JsonObject.Parse(json);
                JsonArray routes = root.GetNamedArray("routes");
                if (routes.Count > 0)
                {
                    JsonObject r0 = routes[0].GetObject();
                    plan.TotalDistanceMeters = r0.GetNamedNumber("distance", 0);
                    plan.TotalDurationSeconds = r0.GetNamedNumber("duration", 0);
                    plan.ProviderUsed = "OSRM Fallback";

                    JsonArray legs = r0.GetNamedArray("legs");
                    foreach (var legVal in legs)
                    {
                        foreach (var stVal in legVal.GetObject().GetNamedArray("steps"))
                        {
                            JsonObject st = stVal.GetObject();
                            JsonObject man = st.GetNamedObject("maneuver");
                            string road = st.GetNamedString("name", "");
                            string mType = man.GetNamedString("type", "continue");
                            string mod = man.ContainsKey("modifier") ? man.GetNamedString("modifier", "") : "";
                            string text = string.IsNullOrEmpty(road)
                                ? (mType + " " + mod).Trim()
                                : string.Format("{0} {1} onto {2}", mType, mod, road).Trim();
                            plan.Steps.Add(new RouteStep
                            {
                                Action = mType,
                                Instruction = text,
                                DistanceMeters = st.GetNamedNumber("distance", 0),
                                RoundaboutExit = man.ContainsKey("exit") ? (int)man.GetNamedNumber("exit", 0) : 0
                            });
                        }
                    }
                    plan.Success = true;
                    DiagLog.Info("ROUTE", string.Format("OSRM route ready: {0:F1} km, {1} steps.", plan.TotalDistanceMeters / 1000.0, plan.Steps.Count));
                    return plan;
                }
            }
            catch (Exception ex)
            {
                plan.ErrorMessage = ex.Message;
                DiagLog.Error("ROUTE", "Routing failed: " + ex.Message);
            }

            return plan;
        }
    }
}
