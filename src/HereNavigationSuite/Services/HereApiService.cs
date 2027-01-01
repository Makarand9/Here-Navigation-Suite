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
        public double Lat { get; set; }
        public double Lon { get; set; }
    }

    public class RoutePlan
    {
        public bool Success { get; set; }
        public string ProviderUsed { get; set; }
        public string RouteLabel { get; set; }
        public string TravelMode { get; set; }
        public double TotalDistanceMeters { get; set; }
        public double TotalDurationSeconds { get; set; }
        public List<RouteStep> Steps { get; set; }
        public List<double[]> PolylinePoints { get; set; }
        public string ErrorMessage { get; set; }

        public RoutePlan()
        {
            Steps = new List<RouteStep>();
            PolylinePoints = new List<double[]>();
            RouteLabel = "Fastest";
            TravelMode = "car";
        }
    }

    public static class HereApiService
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.5");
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

            // 2. Free OpenStreetMap Nominatim Fallback (localized labels + proximity bias)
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

        public static async Task<PlaceResult> ReverseGeocodeAsync(double lat, double lon)
        {
            string lang = AppSettings.PreferredLanguage;

            // 1. HERE RevGeocode v1 if key available
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Geocode"))
            {
                try
                {
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://revgeocode.search.hereapi.com/v1/revgeocode?at={0:F6},{1:F6}&lang={2}&limit=1&apiKey={3}",
                        lat, lon, Uri.EscapeDataString(lang), Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
                    string json = await Http.GetStringAsync(url);
                    AppSettings.IncrementQuota("Geocode", 1);
                    JsonObject root = JsonObject.Parse(json);
                    if (root.ContainsKey("items"))
                    {
                        JsonArray items = root.GetNamedArray("items");
                        if (items.Count > 0)
                        {
                            JsonObject it = items[0].GetObject();
                            JsonObject addr = it.GetNamedObject("address");
                            return new PlaceResult
                            {
                                Title = it.GetNamedString("title", string.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}", lat, lon)),
                                Address = addr.GetNamedString("label", ""),
                                Lat = lat,
                                Lon = lon,
                                Category = "HERE"
                            };
                        }
                    }
                }
                catch { }
            }

            // 2. OSM Nominatim Reverse Geocode
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/reverse?lat={0:F6}&lon={1:F6}&format=json&accept-language={2}",
                    lat, lon, Uri.EscapeDataString(lang));
                string json = await Http.GetStringAsync(url);
                JsonObject o = JsonObject.Parse(json);
                string disp = o.GetNamedString("display_name", "");
                if (!string.IsNullOrWhiteSpace(disp))
                {
                    string shortTitle = disp.Contains(",") ? disp.Substring(0, disp.IndexOf(",")) : disp;
                    return new PlaceResult
                    {
                        Title = shortTitle,
                        Address = disp,
                        Lat = lat,
                        Lon = lon,
                        Category = "Pin"
                    };
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("REVGEO", "Reverse geocode failed: " + FormatEx(ex));
            }

            return new PlaceResult
            {
                Title = "Dropped Pin",
                Address = string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", lat, lon),
                Lat = lat,
                Lon = lon,
                Category = "Pin"
            };
        }

        public static async Task<List<PlaceResult>> SearchAlongRouteAsync(string category, double centerLat, double centerLon)
        {
            var list = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(category)) return list;
            string lang = AppSettings.PreferredLanguage;

            // Search within ~0.18 deg (~20 km) bounding box around active position/route
            double d = 0.18;
            string viewbox = string.Format(CultureInfo.InvariantCulture, "{0:F4},{1:F4},{2:F4},{3:F4}",
                centerLon - d, centerLat + d, centerLon + d, centerLat - d);

            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/search?q={0}&format=json&limit=6&bounded=1&viewbox={1}&accept-language={2}",
                    Uri.EscapeDataString(category.Trim()), viewbox, Uri.EscapeDataString(lang));
                string json = await Http.GetStringAsync(url);
                JsonArray arr = JsonArray.Parse(json);
                foreach (var v in arr)
                {
                    JsonObject o = v.GetObject();
                    double lat = double.Parse(o.GetNamedString("lat", "0"), CultureInfo.InvariantCulture);
                    double lon = double.Parse(o.GetNamedString("lon", "0"), CultureInfo.InvariantCulture);
                    string disp = o.GetNamedString("display_name", category);
                    string shortTitle = disp.Contains(",") ? disp.Substring(0, disp.IndexOf(",")) : disp;
                    list.Add(new PlaceResult
                    {
                        Title = shortTitle,
                        Address = disp,
                        Lat = lat,
                        Lon = lon,
                        Category = category
                    });
                }
                DiagLog.Info("POI", "Search along route (" + category + ") found " + list.Count + " result(s).");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("POI", "Search along route failed: " + FormatEx(ex));
            }
            return list;
        }

        public static async Task<RoutePlan> CalculateRouteAsync(double fromLat, double fromLon, double toLat, double toLon)
        {
            var routes = await CalculateRoutesAsync(fromLat, fromLon, toLat, toLon, AppSettings.TravelMode);
            if (routes != null && routes.Count > 0) return routes[0];
            return new RoutePlan { Success = false, ErrorMessage = "No route found." };
        }

        public static async Task<List<RoutePlan>> CalculateRoutesAsync(double fromLat, double fromLon, double toLat, double toLon, string travelMode)
        {
            var results = new List<RoutePlan>();
            string lang = AppSettings.PreferredLanguage;
            string mode = string.IsNullOrEmpty(travelMode) ? "car" : travelMode.ToLowerInvariant();

            string hereMode = mode == "bike" ? "bicycle" : (mode == "walk" ? "pedestrian" : "car");
            string osrmDeProfile = mode == "bike" ? "routed-bike/route/v1/driving" : (mode == "walk" ? "routed-foot/route/v1/driving" : "routed-car/route/v1/driving");
            string osrmOrgProfile = mode == "bike" ? "cycling" : (mode == "walk" ? "foot" : "driving");
            double practicalFactor = mode == "car" ? 1.12 : (mode == "bike" ? 1.05 : 1.0);

            // 1. Try HERE Routing v8 if API key present & under 85% cap
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Route"))
            {
                try
                {
                    var avoids = new List<string>();
                    if (mode == "car")
                    {
                        if (AppSettings.AvoidMotorways) avoids.Add("controlledAccessHighway");
                        if (AppSettings.AvoidTolls) avoids.Add("tollRoad");
                        if (AppSettings.AvoidFerries) avoids.Add("ferry");
                        if (AppSettings.AvoidTunnels) avoids.Add("tunnel");
                        if (AppSettings.AvoidUnpaved) avoids.Add("dirtRoad");
                        if (AppSettings.AvoidMotorail) avoids.Add("carShuttleTrain");
                    }

                    string avoidParam = avoids.Count > 0 ? ("&avoid[features]=" + string.Join(",", avoids)) : "";
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://router.hereapi.com/v8/routes?transportMode={0}&routingMode={1}&alternatives=2&origin={2:F6},{3:F6}&destination={4:F6},{5:F6}&return=summary,actions,instructions&lang={6}{7}&apiKey={8}",
                        hereMode, AppSettings.RouteMode, fromLat, fromLon, toLat, toLon, Uri.EscapeDataString(lang), avoidParam,
                        Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));

                    string json = await Http.GetStringAsync(url);
                    AppSettings.IncrementQuota("Route", 1);

                    JsonObject root = JsonObject.Parse(json);
                    JsonArray routes = root.GetNamedArray("routes");
                    int idx = 0;
                    foreach (var rVal in routes)
                    {
                        idx++;
                        JsonObject section = rVal.GetObject().GetNamedArray("sections")[0].GetObject();
                        JsonObject summary = section.GetNamedObject("summary");
                        var plan = new RoutePlan
                        {
                            Success = true,
                            ProviderUsed = "HERE Routing v8",
                            RouteLabel = idx == 1 ? "Fastest" : ("Alt " + idx),
                            TravelMode = mode,
                            TotalDistanceMeters = summary.GetNamedNumber("length", 0),
                            TotalDurationSeconds = summary.GetNamedNumber("duration", 0)
                        };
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
                                    RoundaboutExit = a.ContainsKey("exit") ? (int)a.GetNamedNumber("exit", 0) : 0,
                                    Lat = fromLat,
                                    Lon = fromLon
                                });
                            }
                        }
                        results.Add(plan);
                    }
                    if (results.Count > 0)
                    {
                        DiagLog.Info("ROUTE", string.Format("HERE v8 returned {0} route(s) ({1}).", results.Count, mode));
                        return results;
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("ROUTE", "HERE Routing v8 fallback: " + FormatEx(ex));
                }
            }

            // 2. Multi-endpoint OSRM Fallback (with alternatives=true + full GeoJSON polyline + step Lat/Lon!)
            string[] osrmEndpoints = new string[]
            {
                string.Format(CultureInfo.InvariantCulture,
                    "https://routing.openstreetmap.de/{0}/{1:F6},{2:F6};{3:F6},{4:F6}?overview=full&geometries=geojson&steps=true&alternatives=true",
                    osrmDeProfile, fromLon, fromLat, toLon, toLat),
                string.Format(CultureInfo.InvariantCulture,
                    "https://router.project-osrm.org/route/v1/{0}/{1:F6},{2:F6};{3:F6},{4:F6}?overview=full&geometries=geojson&steps=true&alternatives=true",
                    osrmOrgProfile, fromLon, fromLat, toLon, toLat),
                string.Format(CultureInfo.InvariantCulture,
                    "http://router.project-osrm.org/route/v1/{0}/{1:F6},{2:F6};{3:F6},{4:F6}?overview=full&geometries=geojson&steps=true&alternatives=true",
                    osrmOrgProfile, fromLon, fromLat, toLon, toLat)
            };

            string lastErr = "";
            foreach (string url in osrmEndpoints)
            {
                try
                {
                    DiagLog.Info("ROUTE", "Requesting " + (url.Contains("openstreetmap.de") ? "OSM.de OSRM" : (url.StartsWith("http://") ? "OSRM HTTP" : "OSRM HTTPS")) + " (" + mode + ")");
                    string json = await Http.GetStringAsync(url);
                    JsonObject root = JsonObject.Parse(json);
                    JsonArray routes = root.GetNamedArray("routes");
                    int idx = 0;
                    foreach (var rVal in routes)
                    {
                        if (idx >= 3) break;
                        idx++;
                        JsonObject r0 = rVal.GetObject();
                        var plan = new RoutePlan
                        {
                            Success = true,
                            ProviderUsed = url.Contains("openstreetmap.de") ? "OSM.de Routing" : "OSRM Routing",
                            RouteLabel = idx == 1 ? "Fastest" : ("Alt " + idx),
                            TravelMode = mode,
                            TotalDistanceMeters = r0.GetNamedNumber("distance", 0),
                            TotalDurationSeconds = r0.GetNamedNumber("duration", 0) * practicalFactor
                        };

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
                                double mLat = fromLat;
                                double mLon = fromLon;
                                if (man.ContainsKey("location"))
                                {
                                    JsonArray loc = man.GetNamedArray("location");
                                    if (loc.Count >= 2)
                                    {
                                        mLon = loc[0].GetNumber();
                                        mLat = loc[1].GetNumber();
                                    }
                                }
                                string text = string.IsNullOrEmpty(road)
                                    ? (mType + " " + mod).Trim()
                                    : string.Format("{0} {1} onto {2}", mType, mod, road).Trim();
                                plan.Steps.Add(new RouteStep
                                {
                                    Action = (mType + " " + mod).Trim(),
                                    Instruction = text,
                                    DistanceMeters = st.GetNamedNumber("distance", 0),
                                    RoundaboutExit = man.ContainsKey("exit") ? (int)man.GetNamedNumber("exit", 0) : 0,
                                    Lat = mLat,
                                    Lon = mLon
                                });
                            }
                        }
                        results.Add(plan);
                    }
                    if (results.Count > 0)
                    {
                        DiagLog.Info("ROUTE", string.Format("{0} ready: {1} route(s), best {2:F1} km, {3} pts.",
                            results[0].ProviderUsed, results.Count, results[0].TotalDistanceMeters / 1000.0, results[0].PolylinePoints.Count));
                        return results;
                    }
                }
                catch (Exception ex)
                {
                    lastErr = FormatEx(ex);
                    DiagLog.Warn("ROUTE", "Endpoint failed: " + lastErr);
                }
            }

            DiagLog.Error("ROUTE", "All routing endpoints failed: " + lastErr);
            results.Add(new RoutePlan { Success = false, ErrorMessage = lastErr });
            return results;
        }
    }
}
