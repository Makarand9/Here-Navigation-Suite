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
        public List<double[]> PolylinePoints { get; set; }
        public string ErrorMessage { get; set; }

        public RoutePlan()
        {
            Steps = new List<RouteStep>();
            PolylinePoints = new List<double[]>();
        }
    }

    public static class HereApiService
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.2");
            return c;
        }

        private static string FormatEx(Exception ex)
        {
            if (ex == null) return "Unknown error";
            if (ex.InnerException != null)
            {
                return ex.Message + " | " + ex.InnerException.Message;
            }
            return ex.Message;
        }

        public static async Task<List<PlaceResult>> SearchPlacesAsync(string query, double biasLat, double biasLon)
        {
            var list = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(query)) return list;
            string lang = AppSettings.PreferredLanguage;

            // 1. Try HERE Geocode v7 if API key present & under 85% cap
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Geocode"))
            {
                try
                {
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://geocode.search.hereapi.com/v1/geocode?q={0}&at={1:F5},{2:F5}&lang={3}&limit=6&apiKey={4}",
                        Uri.EscapeDataString(query.Trim()), biasLat, biasLon,
                        Uri.EscapeDataString(lang),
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
                    DiagLog.Warn("SEARCH", "HERE Geocode fallback: " + FormatEx(ex));
                }
            }

            // 2. Free OpenStreetMap Nominatim Fallback (localized labels)
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/search?q={0}&format=json&limit=6&accept-language={1}",
                    Uri.EscapeDataString(query.Trim()), Uri.EscapeDataString(lang));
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
                DiagLog.Error("SEARCH", "Search failed: " + FormatEx(ex));
            }
            return list;
        }

        public static async Task<RoutePlan> CalculateRouteAsync(double fromLat, double fromLon, double toLat, double toLon)
        {
            var plan = new RoutePlan();
            string lang = AppSettings.PreferredLanguage;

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
                        "https://router.hereapi.com/v8/routes?transportMode=car&routingMode={0}&origin={1:F6},{2:F6}&destination={3:F6},{4:F6}&return=summary,actions,instructions&lang={5}{6}&apiKey={7}",
                        AppSettings.RouteMode, fromLat, fromLon, toLat, toLon, Uri.EscapeDataString(lang), avoidParam,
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
                        plan.PolylinePoints.Add(new double[] { fromLat, fromLon });
                        plan.PolylinePoints.Add(new double[] { toLat, toLon });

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
                    DiagLog.Warn("ROUTE", "HERE Routing v8 fallback: " + FormatEx(ex));
                }
            }

            // 2. Multi-endpoint OSRM Fallback (W10M TLS-safe chain with full GeoJSON route polyline!)
            string[] osrmEndpoints = new string[]
            {
                string.Format(CultureInfo.InvariantCulture,
                    "https://routing.openstreetmap.de/routed-car/route/v1/driving/{0:F6},{1:F6};{2:F6},{3:F6}?overview=full&geometries=geojson&steps=true",
                    fromLon, fromLat, toLon, toLat),
                string.Format(CultureInfo.InvariantCulture,
                    "https://router.project-osrm.org/route/v1/driving/{0:F6},{1:F6};{2:F6},{3:F6}?overview=full&geometries=geojson&steps=true",
                    fromLon, fromLat, toLon, toLat),
                string.Format(CultureInfo.InvariantCulture,
                    "http://router.project-osrm.org/route/v1/driving/{0:F6},{1:F6};{2:F6},{3:F6}?overview=full&geometries=geojson&steps=true",
                    fromLon, fromLat, toLon, toLat)
            };

            string lastErr = "";
            foreach (string url in osrmEndpoints)
            {
                try
                {
                    DiagLog.Info("ROUTE", "Requesting " + (url.Contains("openstreetmap.de") ? "OSM.de OSRM" : (url.StartsWith("http://") ? "OSRM HTTP" : "OSRM HTTPS")));
                    string json = await Http.GetStringAsync(url);
                    JsonObject root = JsonObject.Parse(json);
                    JsonArray routes = root.GetNamedArray("routes");
                    if (routes.Count > 0)
                    {
                        JsonObject r0 = routes[0].GetObject();
                        plan.TotalDistanceMeters = r0.GetNamedNumber("distance", 0);
                        plan.TotalDurationSeconds = r0.GetNamedNumber("duration", 0);
                        plan.ProviderUsed = url.Contains("openstreetmap.de") ? "OSM.de Routing" : "OSRM Routing";

                        // Parse full GeoJSON route geometry so Drive+ draws the blue route ribbon!
                        if (r0.ContainsKey("geometry"))
                        {
                            JsonObject geom = r0.GetNamedObject("geometry");
                            if (geom.ContainsKey("coordinates"))
                            {
                                JsonArray coords = geom.GetNamedArray("coordinates");
                                foreach (var cVal in coords)
                                {
                                    JsonArray pt = cVal.GetArray();
                                    if (pt.Count >= 2)
                                    {
                                        plan.PolylinePoints.Add(new double[] { pt[1].GetNumber(), pt[0].GetNumber() });
                                    }
                                }
                            }
                        }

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
                        DiagLog.Info("ROUTE", string.Format("{0} ready: {1:F1} km, {2} steps, {3} pts.",
                            plan.ProviderUsed, plan.TotalDistanceMeters / 1000.0, plan.Steps.Count, plan.PolylinePoints.Count));
                        return plan;
                    }
                }
                catch (Exception ex)
                {
                    lastErr = FormatEx(ex);
                    DiagLog.Warn("ROUTE", "Endpoint failed: " + lastErr);
                }
            }

            plan.ErrorMessage = lastErr;
            DiagLog.Error("ROUTE", "All routing endpoints failed: " + lastErr);
            return plan;
        }
    }
}
