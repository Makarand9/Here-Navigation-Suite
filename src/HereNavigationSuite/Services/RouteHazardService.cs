using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Threading.Tasks;
using HereNavigationSuite.Core;
using Windows.Data.Json;

namespace HereNavigationSuite.Services
{
    public sealed class RouteHazard
    {
        public string Kind; // "SpeedCamera", "TollBooth", "RailwayCrossing"
        public string Label;
        public double Lat;
        public double Lon;
        public bool Announced;
    }

    /// <summary>
    /// Proactive Speed Camera, Toll Plaza, and Railway Level-Crossing hazard detector along the active Drive+ route.
    /// Zero visual clutter: announces once via VoiceTtsService + flashes a temporary alert pill when < 450 m away.
    /// </summary>
    public static class RouteHazardService
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            try { c.DefaultRequestHeaders.UserAgent.ParseAdd("HereNavigationSuiteW10M/0.0.18"); }
            catch (Exception ex) { DiagLog.Warn("HAZARD", "UA: " + ex.Message); }
            return c;
        }

        public static async Task<List<RouteHazard>> FetchHazardsAlongRouteAsync(List<double[]> poly)
        {
            var result = new List<RouteHazard>();
            if (poly == null || poly.Count < 2 || AppSettings.UseAppOffline) return result;
            try
            {
                double minLat = 90, maxLat = -90, minLon = 180, maxLon = -180;
                for (int i = 0; i < poly.Count; i++)
                {
                    if (poly[i] == null || poly[i].Length < 2) continue;
                    if (poly[i][0] < minLat) minLat = poly[i][0];
                    if (poly[i][0] > maxLat) maxLat = poly[i][0];
                    if (poly[i][1] < minLon) minLon = poly[i][1];
                    if (poly[i][1] > maxLon) maxLon = poly[i][1];
                }
                // Cap bbox span to 1.5 deg (~160 km) to keep Overpass fast & lightweight
                if ((maxLat - minLat) > 1.5 || (maxLon - minLon) > 1.5)
                {
                    double cLat = poly[0][0], cLon = poly[0][1];
                    minLat = cLat - 0.45; maxLat = cLat + 0.45;
                    minLon = cLon - 0.45; maxLon = cLon + 0.45;
                }
                else
                {
                    minLat -= 0.008; maxLat += 0.008;
                    minLon -= 0.008; maxLon += 0.008;
                }

                string q = string.Format(CultureInfo.InvariantCulture,
                    "[out:json][timeout:8];(node[\"highway\"=\"speed_camera\"]({0:F4},{1:F4},{2:F4},{3:F4});node[\"barrier\"=\"toll_booth\"]({0:F4},{1:F4},{2:F4},{3:F4});node[\"railway\"=\"level_crossing\"]({0:F4},{1:F4},{2:F4},{3:F4}););out 60;",
                    minLat, minLon, maxLat, maxLon);
                string url = "https://overpass-api.de/api/interpreter?data=" + Uri.EscapeDataString(q);
                string json = await Http.GetStringAsync(url);

                JsonObject root;
                if (!JsonObject.TryParse(json, out root) || !root.ContainsKey("elements")) return result;

                // Subsample polyline for fast proximity filtering (within 130 m of route)
                int step = Math.Max(1, poly.Count / 120);
                var sampled = new List<double[]>();
                for (int i = 0; i < poly.Count; i += step)
                {
                    if (poly[i] != null && poly[i].Length >= 2) sampled.Add(poly[i]);
                }
                if (poly[poly.Count - 1] != null && poly[poly.Count - 1].Length >= 2) sampled.Add(poly[poly.Count - 1]);

                var elems = root.GetNamedArray("elements");
                for (uint i = 0; i < elems.Count; i++)
                {
                    var el = elems.GetObjectAt(i);
                    double lat = el.GetNamedNumber("lat", 0);
                    double lon = el.GetNamedNumber("lon", 0);
                    if (Math.Abs(lat) < 0.001 && Math.Abs(lon) < 0.001) continue;

                    double minM = double.MaxValue;
                    for (int s = 0; s < sampled.Count; s++)
                    {
                        double d = HaversineMeters(lat, lon, sampled[s][0], sampled[s][1]);
                        if (d < minM) minM = d;
                    }
                    if (minM > 140.0) continue;

                    string kind = "SpeedCamera";
                    string label = "Speed camera ahead";
                    if (el.ContainsKey("tags"))
                    {
                        var tags = el.GetNamedObject("tags");
                        if (tags.ContainsKey("barrier") && tags.GetNamedString("barrier", "") == "toll_booth")
                        {
                            kind = "TollBooth";
                            string nm = tags.ContainsKey("name") ? tags.GetNamedString("name", "") : "";
                            label = string.IsNullOrWhiteSpace(nm) ? "Toll plaza ahead" : ("Toll plaza: " + nm);
                        }
                        else if (tags.ContainsKey("railway") && tags.GetNamedString("railway", "") == "level_crossing")
                        {
                            kind = "RailwayCrossing";
                            label = "Railway crossing ahead";
                        }
                    }

                    result.Add(new RouteHazard { Kind = kind, Label = label, Lat = lat, Lon = lon, Announced = false });
                }
                DiagLog.Info("HAZARD", "Detected " + result.Count + " route hazard(s) (cameras/tolls/rail).");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("HAZARD", "Hazard fetch fallback: " + ex.Message);
            }
            return result;
        }

        public static RouteHazard CheckApproachingHazard(List<RouteHazard> hazards, double lat, double lon, out int distMeters)
        {
            distMeters = 0;
            if (hazards == null || hazards.Count == 0) return null;
            for (int i = 0; i < hazards.Count; i++)
            {
                var hz = hazards[i];
                if (hz.Announced) continue;
                double d = HaversineMeters(lat, lon, hz.Lat, hz.Lon);
                if (d <= 450.0)
                {
                    hz.Announced = true;
                    distMeters = Math.Max(50, ((int)Math.Round(d / 50.0)) * 50);
                    return hz;
                }
            }
            return null;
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
