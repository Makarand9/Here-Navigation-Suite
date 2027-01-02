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
        public string RoadName { get; set; }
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
            c.Timeout = TimeSpan.FromSeconds(14);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.12");
            return c;
        }

        private static string SafeStr(JsonObject o, string key, string def = "")
        {
            if (o == null || !o.ContainsKey(key)) return def;
            IJsonValue v = o.GetNamedValue(key);
            if (v == null || v.ValueType != JsonValueType.String) return def;
            return v.GetString() ?? def;
        }

        private static string FormatEx(Exception ex)
        {
            if (ex == null) return "Unknown error";
            if (ex.InnerException != null) return ex.Message + " | " + ex.InnerException.Message;
            return ex.Message;
        }

        public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371.0;
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2.0) * Math.Sin(dLat / 2.0) +
                       Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                       Math.Sin(dLon / 2.0) * Math.Sin(dLon / 2.0);
            return R * 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0.0, 1.0 - a)));
        }

        public static string FormatDistBadge(double km)
        {
            string u = AppSettings.UnitsSystem;
            if (u == "imperial_uk" || u == "imperial_us")
            {
                double miles = km * 0.621371;
                if (miles < 0.25)
                {
                    if (u == "imperial_uk")
                        return string.Format(CultureInfo.InvariantCulture, "{0} yd", Math.Max(10, ((int)Math.Round(km * 1093.61 / 10.0)) * 10));
                    return string.Format(CultureInfo.InvariantCulture, "{0} ft", Math.Max(50, ((int)Math.Round(km * 3280.84 / 50.0)) * 50));
                }
                if (miles < 100.0) return string.Format(CultureInfo.InvariantCulture, "{0:F1} mi", miles);
                return string.Format(CultureInfo.InvariantCulture, "{0:F0} mi", miles);
            }
            if (km < 1.0) return string.Format(CultureInfo.InvariantCulture, "{0} m", Math.Max(10, ((int)Math.Round(km * 1000.0 / 10.0)) * 10));
            if (km < 100.0) return string.Format(CultureInfo.InvariantCulture, "{0:F1} km", km);
            return string.Format(CultureInfo.InvariantCulture, "{0:F0} km", km);
        }

        private static void AttachDistanceAndSort(List<PlaceResult> list, double refLat, double refLon, bool sortByDistance)
        {
            if (list == null || list.Count == 0) return;
            if (sortByDistance)
            {
                list.Sort((a, b) => HaversineKm(refLat, refLon, a.Lat, a.Lon).CompareTo(HaversineKm(refLat, refLon, b.Lat, b.Lon)));
            }
            foreach (var p in list)
            {
                double km = HaversineKm(refLat, refLon, p.Lat, p.Lon);
                string badge = FormatDistBadge(km);
                if (string.IsNullOrWhiteSpace(p.Address))
                    p.Address = badge + " away";
                else if (!p.Address.StartsWith(badge))
                    p.Address = badge + " • " + p.Address;
            }
        }

        public static async Task<List<PlaceResult>> SearchPlacesAsync(string query, double biasLat, double biasLon)
        {
            var list = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(query)) return list;
            string q = query.Trim();
            string lang = AppSettings.PreferredLanguage;

            // 1. Try HERE Geocode v7 if API key present & under 85% cap
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Geocode"))
            {
                try
                {
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://geocode.search.hereapi.com/v1/geocode?q={0}&at={1:F5},{2:F5}&lang={3}&limit=10&apiKey={4}",
                        Uri.EscapeDataString(q), biasLat, biasLon,
                        Uri.EscapeDataString(lang),
                        Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
                    string json = await Http.GetStringAsync(url);
                    AppSettings.IncrementQuota("Geocode", 1);

                    JsonObject root = JsonObject.Parse(json);
                    if (root.ContainsKey("items"))
                    {
                        foreach (var itemVal in root.GetNamedArray("items"))
                        {
                            JsonObject it = itemVal.GetObject();
                            JsonObject pos = it.GetNamedObject("position");
                            JsonObject addr = it.GetNamedObject("address");
                            list.Add(new PlaceResult
                            {
                                Title = it.GetNamedString("title", q),
                                Address = addr.GetNamedString("label", ""),
                                Lat = pos.GetNamedNumber("lat", 0),
                                Lon = pos.GetNamedNumber("lng", 0),
                                Category = "HERE"
                            });
                        }
                    }
                    if (list.Count > 0) { AttachDistanceAndSort(list, biasLat, biasLon, false); return list; }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("SEARCH", "HERE Geocode fallback: " + FormatEx(ex));
                }
            }

            // 2. Photon (Komoot) Fast Proximity-Biased Autocomplete (returns 8-10 rich Google-Maps-style results!)
            try
            {
                string photonUrl = string.Format(CultureInfo.InvariantCulture,
                    "https://photon.komoot.io/api/?q={0}&lat={1:F4}&lon={2:F4}&limit=10",
                    Uri.EscapeDataString(q), biasLat, biasLon);
                string json = await Http.GetStringAsync(photonUrl);
                JsonObject root = JsonObject.Parse(json);
                if (root.ContainsKey("features"))
                {
                    foreach (var fVal in root.GetNamedArray("features"))
                    {
                        JsonObject f = fVal.GetObject();
                        JsonObject geom = f.GetNamedObject("geometry");
                        JsonArray coords = geom.GetNamedArray("coordinates");
                        if (coords.Count < 2) continue;
                        double lon = coords[0].GetNumber();
                        double lat = coords[1].GetNumber();

                        JsonObject props = f.GetNamedObject("properties");
                        string name = SafeStr(props, "name", "");
                        string street = SafeStr(props, "street", "");
                        string city = SafeStr(props, "city", "");
                        string district = SafeStr(props, "county", "");
                        string state = SafeStr(props, "state", "");
                        string country = SafeStr(props, "country", "");
                        string osmVal = SafeStr(props, "osm_value", "");

                        string title = !string.IsNullOrWhiteSpace(name) ? name : (!string.IsNullOrWhiteSpace(street) ? street : city);
                        if (string.IsNullOrWhiteSpace(title)) title = q;

                        var addrParts = new List<string>();
                        if (!string.IsNullOrWhiteSpace(street) && street != title) addrParts.Add(street);
                        if (!string.IsNullOrWhiteSpace(city) && city != title) addrParts.Add(city);
                        if (!string.IsNullOrWhiteSpace(district) && district != city && district != title) addrParts.Add(district);
                        if (!string.IsNullOrWhiteSpace(state)) addrParts.Add(state);
                        if (!string.IsNullOrWhiteSpace(country)) addrParts.Add(country);

                        list.Add(new PlaceResult
                        {
                            Title = title,
                            Address = addrParts.Count > 0 ? string.Join(", ", addrParts) : osmVal,
                            Lat = lat,
                            Lon = lon,
                            Category = string.IsNullOrWhiteSpace(osmVal) ? "Place" : osmVal
                        });
                    }
                }
                DiagLog.Info("SEARCH", "Photon returned " + list.Count + " result(s) for " + q);
                if (list.Count >= 3) { AttachDistanceAndSort(list, biasLat, biasLon, false); return list; }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SEARCH", "Photon fallback: " + FormatEx(ex));
            }

            // 3. OpenStreetMap Nominatim Fallback (up to 10 results, localized)
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/search?q={0}&format=json&limit=10&addressdetails=1&accept-language={1}",
                    Uri.EscapeDataString(q), Uri.EscapeDataString(lang));
                string json = await Http.GetStringAsync(url);
                JsonArray arr = JsonArray.Parse(json);
                foreach (var v in arr)
                {
                    JsonObject o = v.GetObject();
                    double lat = 0, lon = 0;
                    if (!double.TryParse(SafeStr(o, "lat", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                        !double.TryParse(SafeStr(o, "lon", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                        continue;
                    string disp = o.GetNamedString("display_name", q);
                    string shortTitle = disp.Contains(",") ? disp.Substring(0, disp.IndexOf(",")) : disp;

                    bool dup = false;
                    foreach (var exItem in list)
                    {
                        if (Math.Abs(exItem.Lat - lat) < 0.002 && Math.Abs(exItem.Lon - lon) < 0.002) { dup = true; break; }
                    }
                    if (!dup)
                    {
                        list.Add(new PlaceResult
                        {
                            Title = shortTitle,
                            Address = disp,
                            Lat = lat,
                            Lon = lon,
                            Category = "OSM"
                        });
                    }
                }
                DiagLog.Info("SEARCH", "Total search results: " + list.Count);
            }
            catch (Exception ex)
            {
                DiagLog.Error("SEARCH", "Nominatim failed: " + FormatEx(ex));
            }
            AttachDistanceAndSort(list, biasLat, biasLon, false);
            return list;
        }

        public static async Task<PlaceResult> ReverseGeocodeAsync(double lat, double lon)
        {
            string lang = AppSettings.PreferredLanguage;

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
                    if (root.ContainsKey("items") && root.GetNamedArray("items").Count > 0)
                    {
                        JsonObject it = root.GetNamedArray("items")[0].GetObject();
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
                catch { }
            }

            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/reverse?lat={0:F6},{1:F6}&format=json&accept-language={2}",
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

        public static async Task<List<PlaceResult>> SearchAlongRouteAsync(string category, double centerLat, double centerLon, List<double[]> routePoints = null)
        {
            var list = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(category)) return list;
            string cat = category.Trim().ToLowerInvariant();

            string tomTomQuery;
            string hereCategoryId;
            string defaultLabel;
            string[] photonTerms;
            string nominatimAmenity;

            if (cat == "fuel" || cat == "petrol" || cat == "gas")
            {
                tomTomQuery = "petrol pump";
                hereCategoryId = "700-7600-0116";
                defaultLabel = "Petrol Pump";
                photonTerms = new string[] { "petrol", "fuel", "IndianOil" };
                nominatimAmenity = "[fuel]";
            }
            else if (cat == "atm" || cat == "bank")
            {
                tomTomQuery = "cash dispenser";
                hereCategoryId = "700-7010-0108";
                defaultLabel = "ATM / Bank";
                photonTerms = new string[] { "bank", "ATM" };
                nominatimAmenity = "[atm]";
            }
            else if (cat == "hospital" || cat == "clinic")
            {
                tomTomQuery = "hospital";
                hereCategoryId = "800-8000-0159";
                defaultLabel = "Hospital / Clinic";
                photonTerms = new string[] { "hospital", "clinic" };
                nominatimAmenity = "[hospital]";
            }
            else
            {
                tomTomQuery = "restaurant";
                hereCategoryId = "100-1000-0000";
                defaultLabel = "Restaurant / Food";
                photonTerms = new string[] { "hotel", "restaurant", "cafe" };
                nominatimAmenity = "[restaurant]";
            }

            // Use route midpoint (~1/3 ahead) if actively navigating, else current center
            double queryLat = centerLat;
            double queryLon = centerLon;
            if (routePoints != null && routePoints.Count >= 6)
            {
                int idx = Math.Min(routePoints.Count - 1, Math.Max(1, routePoints.Count / 4));
                if (routePoints[idx] != null && routePoints[idx].Length >= 2)
                {
                    double dAnchor = HaversineKm(centerLat, centerLon, routePoints[idx][0], routePoints[idx][1]);
                    if (dAnchor <= 20.0)
                    {
                        queryLat = routePoints[idx][0];
                        queryLon = routePoints[idx][1];
                    }
                }
            }

            // 0. Nearest-First Overpass API (1 km -> 3 km -> 10 km around exact GPS fix for India hotels/dhabas/food/fuel/ATM/hospitals!)
            try
            {
                string ovFilter;
                if (cat == "fuel" || cat == "petrol" || cat == "gas")
                    ovFilter = "nwr[\"amenity\"=\"fuel\"](around:{0},{1:F5},{2:F5});";
                else if (cat == "atm" || cat == "bank")
                    ovFilter = "nwr[\"amenity\"~\"atm|bank\"](around:{0},{1:F5},{2:F5});";
                else if (cat == "hospital" || cat == "clinic")
                    ovFilter = "nwr[\"amenity\"~\"hospital|clinic|pharmacy|doctors\"](around:{0},{1:F5},{2:F5});";
                else
                    ovFilter = "nwr[\"amenity\"~\"restaurant|fast_food|cafe|food_court\"](around:{0},{1:F5},{2:F5});nwr[\"tourism\"~\"hotel|guest_house|motel\"](around:{0},{1:F5},{2:F5});nwr[\"name\"~\"Hotel|Dhaba|Mess|Bhojanalay|Restaurant|Cafe\",i](around:{0},{1:F5},{2:F5});";

                int[] radii = new int[] { 1200, 3500, 10000 };
                for (int ri = 0; ri < radii.Length && list.Count < 6; ri++)
                {
                    string qBody = "[out:json][timeout:8];(" + string.Format(CultureInfo.InvariantCulture, ovFilter, radii[ri], queryLat, queryLon) + ");out center 25;";
                    string ovUrl = "https://overpass-api.de/api/interpreter?data=" + Uri.EscapeDataString(qBody);
                    string ovJson = await Http.GetStringAsync(ovUrl);
                    JsonObject ovRoot;
                    if (JsonObject.TryParse(ovJson, out ovRoot) && ovRoot.ContainsKey("elements"))
                    {
                        JsonArray elems = ovRoot.GetNamedArray("elements");
                        for (uint ei = 0; ei < elems.Count; ei++)
                        {
                            JsonObject el = elems.GetObjectAt(ei);
                            double elLat = 0, elLon = 0;
                            if (el.ContainsKey("lat") && el.ContainsKey("lon"))
                            {
                                elLat = el.GetNamedNumber("lat", 0);
                                elLon = el.GetNamedNumber("lon", 0);
                            }
                            else if (el.ContainsKey("center"))
                            {
                                JsonObject ctr = el.GetNamedObject("center");
                                elLat = ctr.GetNamedNumber("lat", 0);
                                elLon = ctr.GetNamedNumber("lon", 0);
                            }
                            if (Math.Abs(elLat) < 0.001 && Math.Abs(elLon) < 0.001) continue;
                            string title = defaultLabel;
                            string addr = "";
                            if (el.ContainsKey("tags"))
                            {
                                JsonObject tags = el.GetNamedObject("tags");
                                if (tags.ContainsKey("name")) title = tags.GetNamedString("name", defaultLabel);
                                else if (tags.ContainsKey("brand")) title = tags.GetNamedString("brand", defaultLabel);
                                string street = tags.ContainsKey("addr:street") ? tags.GetNamedString("addr:street", "") : "";
                                string city = tags.ContainsKey("addr:city") ? tags.GetNamedString("addr:city", "") : "";
                                if (!string.IsNullOrEmpty(street) && !string.IsNullOrEmpty(city)) addr = street + ", " + city;
                                else if (!string.IsNullOrEmpty(street)) addr = street;
                                else if (!string.IsNullOrEmpty(city)) addr = city;
                                else if (tags.ContainsKey("cuisine")) addr = tags.GetNamedString("cuisine", "");
                                else if (tags.ContainsKey("tourism")) addr = tags.GetNamedString("tourism", "");
                                else if (tags.ContainsKey("amenity")) addr = tags.GetNamedString("amenity", "");
                            }
                            bool dup = false;
                            for (int di = 0; di < list.Count; di++)
                            {
                                if (HaversineKm(list[di].Lat, list[di].Lon, elLat, elLon) < 0.04) { dup = true; break; }
                            }
                            if (!dup)
                            {
                                list.Add(new PlaceResult { Title = title, Address = addr, Lat = elLat, Lon = elLon, Category = defaultLabel });
                            }
                        }
                    }
                }
                if (list.Count > 0)
                {
                    DiagLog.Info("POI", "Overpass nearest-first returned " + list.Count + " results for " + cat);
                    AttachDistanceAndSort(list, centerLat, centerLon, true);
                    if (list.Count > 15) list.RemoveRange(15, list.Count - 15);
                    return list;
                }
            }
            catch (Exception exOv)
            {
                DiagLog.Warn("POI", "Overpass fallback: " + FormatEx(exOv));
            }

            // 1. Primary (Proven W10M Engine): TomTom Search v2 (radius=15000, categorySet=7397,7328 for ATM)
            if (!string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                try
                {
                    string ttUrl = (cat == "atm" || cat == "bank")
                        ? string.Format(CultureInfo.InvariantCulture,
                            "https://api.tomtom.com/search/2/categorySearch/cash%20dispenser.json?lat={0:F5}&lon={1:F5}&radius=15000&limit=12&categorySet=7397,7328&key={2}",
                            queryLat, queryLon, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()))
                        : string.Format(CultureInfo.InvariantCulture,
                            "https://api.tomtom.com/search/2/search/{0}.json?lat={1:F5}&lon={2:F5}&radius=15000&limit=12&key={3}",
                            Uri.EscapeDataString(tomTomQuery), queryLat, queryLon, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));

                    string json = await Http.GetStringAsync(ttUrl);
                    JsonObject root;
                    if (JsonObject.TryParse(json, out root) && root.ContainsKey("results"))
                    {
                        JsonArray arr = root.GetNamedArray("results");
                        for (uint i = 0; i < arr.Count; i++)
                        {
                            JsonObject r = arr.GetObjectAt(i);
                            if (!r.ContainsKey("position")) continue;
                            JsonObject pos = r.GetNamedObject("position");
                            double plat = pos.GetNamedNumber("lat", 0);
                            double plon = pos.GetNamedNumber("lon", 0);
                            if (Math.Abs(plat) < 0.0001 && Math.Abs(plon) < 0.0001) continue;

                            string name = defaultLabel;
                            if (r.ContainsKey("poi"))
                            {
                                string pName = SafeStr(r.GetNamedObject("poi"), "name", "");
                                if (!string.IsNullOrWhiteSpace(pName)) name = pName;
                            }
                            string addr = "";
                            if (r.ContainsKey("address"))
                            {
                                addr = SafeStr(r.GetNamedObject("address"), "freeformAddress", "");
                            }
                            if (string.IsNullOrWhiteSpace(addr)) addr = defaultLabel;

                            bool dup = false;
                            foreach (var exItem in list)
                            {
                                if (HaversineKm(exItem.Lat, exItem.Lon, plat, plon) < 0.10) { dup = true; break; }
                            }
                            if (!dup)
                            {
                                list.Add(new PlaceResult { Title = name, Address = addr, Lat = plat, Lon = plon, Category = cat });
                            }
                        }
                        DiagLog.Info("POI", "TomTom Search v2 found " + list.Count + " " + cat + " POI(s)");
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("POI", "TomTom Search v2 fallback: " + FormatEx(ex));
                }
            }

            // 2. Primary 2: HERE Browse API v1 (when HERE API key is configured & within monthly quota)
            if (list.Count < 4 && !string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Search"))
            {
                try
                {
                    string hUrl = string.Format(CultureInfo.InvariantCulture,
                        "https://browse.search.hereapi.com/v1/browse?at={0:F5},{1:F5}&categories={2}&limit=12&lang={3}&apiKey={4}",
                        queryLat, queryLon, Uri.EscapeDataString(hereCategoryId),
                        Uri.EscapeDataString(AppSettings.PreferredLanguage),
                        Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));

                    string json = await Http.GetStringAsync(hUrl);
                    AppSettings.IncrementQuota("Search");
                    JsonObject root;
                    if (JsonObject.TryParse(json, out root) && root.ContainsKey("items"))
                    {
                        foreach (var itemVal in root.GetNamedArray("items"))
                        {
                            JsonObject item = itemVal.GetObject();
                            if (!item.ContainsKey("position")) continue;
                            JsonObject pos = item.GetNamedObject("position");
                            double plat = pos.GetNamedNumber("lat", 0);
                            double plon = pos.GetNamedNumber("lng", 0);
                            if (Math.Abs(plat) < 0.0001 && Math.Abs(plon) < 0.0001) continue;

                            string title = SafeStr(item, "title", defaultLabel);
                            string addr = item.ContainsKey("address") ? SafeStr(item.GetNamedObject("address"), "label", defaultLabel) : defaultLabel;
                            bool dup = false;
                            foreach (var exItem in list)
                            {
                                if (HaversineKm(exItem.Lat, exItem.Lon, plat, plon) < 0.10) { dup = true; break; }
                            }
                            if (!dup)
                            {
                                list.Add(new PlaceResult { Title = title, Address = addr, Lat = plat, Lon = plon, Category = cat });
                            }
                        }
                        DiagLog.Info("POI", "HERE Browse v1 found " + list.Count + " total " + cat + " POI(s)");
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("POI", "HERE Browse v1 fallback: " + FormatEx(ex));
                }
            }

            // 3. Zero-Key Open Fallback A: Photon with STRICT bbox= (never global un-bounded!)
            if (list.Count < 4)
            {
                double dBox = 0.25;
                string bbox = string.Format(CultureInfo.InvariantCulture, "{0:F4},{1:F4},{2:F4},{3:F4}",
                    queryLon - dBox, queryLat - dBox, queryLon + dBox, queryLat + dBox);

                foreach (string term in photonTerms)
                {
                    try
                    {
                        string pUrl = string.Format(CultureInfo.InvariantCulture,
                            "https://photon.komoot.io/api/?q={0}&lat={1:F4}&lon={2:F4}&bbox={3}&limit=10",
                            Uri.EscapeDataString(term), queryLat, queryLon, bbox);
                        string json = await Http.GetStringAsync(pUrl);
                        JsonObject root;
                        if (JsonObject.TryParse(json, out root) && root.ContainsKey("features"))
                        {
                            int added = 0;
                            foreach (var fVal in root.GetNamedArray("features"))
                            {
                                JsonObject f = fVal.GetObject();
                                JsonArray coords = f.GetNamedObject("geometry").GetNamedArray("coordinates");
                                if (coords.Count < 2) continue;
                                double lon = coords[0].GetNumber();
                                double lat = coords[1].GetNumber();
                                if (HaversineKm(queryLat, queryLon, lat, lon) > 30.0) continue;

                                JsonObject props = f.GetNamedObject("properties");
                                string name = SafeStr(props, "name", "");
                                string city = SafeStr(props, "city", "");
                                string state = SafeStr(props, "state", "");
                                string title = !string.IsNullOrWhiteSpace(name) ? name : defaultLabel;

                                bool dup = false;
                                foreach (var exItem in list)
                                {
                                    if (HaversineKm(exItem.Lat, exItem.Lon, lat, lon) < 0.15) { dup = true; break; }
                                }
                                if (!dup)
                                {
                                    list.Add(new PlaceResult
                                    {
                                        Title = title,
                                        Address = string.Join(", ", new string[] { city, state }).Trim(',', ' '),
                                        Lat = lat,
                                        Lon = lon,
                                        Category = cat
                                    });
                                    added++;
                                }
                            }
                            DiagLog.Info("POI", "Photon bbox (" + term + ") added " + added + " hit(s)");
                        }
                        if (list.Count >= 6) break;
                    }
                    catch (Exception ex)
                    {
                        DiagLog.Warn("POI", "Photon bbox (" + term + ") error: " + FormatEx(ex));
                    }
                }
            }

            // 4. Zero-Key Open Fallback B: Single-Shot Bounded Nominatim [amenity] (1 request -> zero 429 throttle!)
            if (list.Count < 4)
            {
                try
                {
                    double d = 0.25;
                    string viewbox = string.Format(CultureInfo.InvariantCulture, "{0:F4},{1:F4},{2:F4},{3:F4}",
                        queryLon - d, queryLat + d, queryLon + d, queryLat - d);
                    string nUrl = string.Format(CultureInfo.InvariantCulture,
                        "https://nominatim.openstreetmap.org/search?q={0}&format=json&limit=10&bounded=1&viewbox={1}&accept-language={2}",
                        Uri.EscapeDataString(nominatimAmenity), viewbox, Uri.EscapeDataString(AppSettings.PreferredLanguage));
                    string json = await Http.GetStringAsync(nUrl);
                    JsonArray arr;
                    if (JsonArray.TryParse(json, out arr))
                    {
                        int added = 0;
                        foreach (var v in arr)
                        {
                            JsonObject o = v.GetObject();
                            double lat = 0, lon = 0;
                            if (!double.TryParse(SafeStr(o, "lat", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                                !double.TryParse(SafeStr(o, "lon", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                                continue;
                            if (HaversineKm(queryLat, queryLon, lat, lon) > 30.0) continue;
                            string disp = SafeStr(o, "display_name", defaultLabel);
                            string shortTitle = disp.Contains(",") ? disp.Substring(0, disp.IndexOf(",")) : disp;
                            bool dup = false;
                            foreach (var exItem in list)
                            {
                                if (HaversineKm(exItem.Lat, exItem.Lon, lat, lon) < 0.15) { dup = true; break; }
                            }
                            if (!dup)
                            {
                                list.Add(new PlaceResult { Title = shortTitle, Address = disp, Lat = lat, Lon = lon, Category = cat });
                                added++;
                            }
                        }
                        DiagLog.Info("POI", "Nominatim single-shot " + nominatimAmenity + " added " + added + " hit(s)");
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("POI", "Nominatim single-shot error: " + FormatEx(ex));
                }
            }

            // 5. Route-Corridor Detour Tagging (when actively navigating a route)
            if (routePoints != null && routePoints.Count >= 2 && list.Count > 0)
            {
                int step = Math.Max(1, routePoints.Count / 60);
                var sampled = new List<double[]>();
                for (int i = 0; i < routePoints.Count; i += step)
                {
                    if (routePoints[i] != null && routePoints[i].Length >= 2) sampled.Add(routePoints[i]);
                }
                if (routePoints[routePoints.Count - 1] != null && routePoints[routePoints.Count - 1].Length >= 2)
                    sampled.Add(routePoints[routePoints.Count - 1]);

                foreach (var item in list)
                {
                    double bestKm = double.MaxValue;
                    for (int si = 0; si < sampled.Count; si++)
                    {
                        double dKm = HaversineKm(item.Lat, item.Lon, sampled[si][0], sampled[si][1]);
                        if (dKm < bestKm) bestKm = dKm;
                    }
                    if (bestKm <= 2.5)
                    {
                        int detourMin = Math.Max(1, (int)Math.Round((bestKm * 2000.0) / 550.0));
                        item.Address = "+" + detourMin.ToString(CultureInfo.InvariantCulture) + " min detour · " + (item.Address ?? "");
                    }
                }
            }

            AttachDistanceAndSort(list, centerLat, centerLon, true);
            if (list.Count > 12) list.RemoveRange(12, list.Count - 12);
            return list;
        }

        public static async Task<RoutePlan> CalculateRouteAsync(double fromLat, double fromLon, double toLat, double toLon)
        {
            var routes = await CalculateRoutesAsync(fromLat, fromLon, toLat, toLon, AppSettings.TravelMode);
            if (routes != null && routes.Count > 0) return routes[0];
            return new RoutePlan { Success = false, ErrorMessage = "No route found." };
        }

        /// <summary>
        /// Road-class-aware practical ETA (like Google Maps): adjusts raw OSRM free-flow duration
        /// per step based on urban turn density vs. open highway segments.
        /// </summary>
        private static double ComputePracticalDurationSeconds(JsonObject routeObj, string mode)
        {
            double rawTotal = routeObj.GetNamedNumber("duration", 0);
            if (mode == "walk") return rawTotal * 1.04;
            if (mode == "transit") return rawTotal * 1.45;
            if (mode == "bike") return rawTotal * 1.08;

            bool isMoto = (mode == "motorcycle" || mode == "scooter");
            double adjusted = 0.0;
            try
            {
                JsonArray legs = routeObj.GetNamedArray("legs");
                foreach (var legVal in legs)
                {
                    foreach (var stVal in legVal.GetObject().GetNamedArray("steps"))
                    {
                        JsonObject st = stVal.GetObject();
                        double d = st.GetNamedNumber("distance", 0);
                        double dur = st.GetNamedNumber("duration", 0);
                        // Two-wheelers filter urban congestion faster (+12% vs car +30%), highway stays ~1.08x
                        double mult = isMoto
                            ? (d < 1200.0 ? 1.12 : (d < 8000.0 ? 1.08 : 1.06))
                            : (d < 1200.0 ? 1.30 : (d < 8000.0 ? 1.20 : 1.10));
                        adjusted += dur * mult;
                    }
                }
            }
            catch (Exception ex) { DiagLog.Warn("ROUTE", "Practical ETA step adjustment fallback: " + ex.Message); }

            return adjusted > 1.0 ? adjusted : rawTotal * (isMoto ? 1.08 : 1.18);
        }

        public static async Task<List<RoutePlan>> CalculateRoutesAsync(double fromLat, double fromLon, double toLat, double toLon, string travelMode)
        {
            var results = new List<RoutePlan>();
            string lang = AppSettings.PreferredLanguage;
            string mode = string.IsNullOrEmpty(travelMode) ? "car" : travelMode.ToLowerInvariant();

            bool isMotoMode = (mode == "motorcycle" || mode == "scooter");
            string hereMode = isMotoMode ? "scooter"
                : (mode == "bike" ? "bicycle"
                : (mode == "walk" ? "pedestrian"
                : (mode == "transit" ? "bus" : "car")));
            string osrmDeProfile = mode == "bike" ? "routed-bike/route/v1/driving"
                : (mode == "walk" ? "routed-foot/route/v1/driving" : "routed-car/route/v1/driving");
            string osrmOrgProfile = mode == "bike" ? "cycling"
                : (mode == "walk" ? "foot" : "driving");
            DiagLog.Info("ROUTE", "Calculating route mode=" + mode + " (HERE=" + hereMode + ", OSRM=" + osrmOrgProfile + ")");

            // 1. HERE Routing v8 if API key configured
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Route"))
            {
                try
                {
                    var avoids = new List<string>();
                    if (mode == "car" || isMotoMode)
                    {
                        if (AppSettings.AvoidMotorways) avoids.Add("controlledAccessHighway");
                        if (AppSettings.AvoidTolls) avoids.Add("tollRoad");
                        if (AppSettings.AvoidFerries) avoids.Add("ferry");
                        if (AppSettings.AvoidTunnels) avoids.Add("tunnel");
                        if (AppSettings.AvoidUnpaved) avoids.Add("dirtRoad");
                        if (mode == "car" && AppSettings.AvoidMotorail) avoids.Add("carShuttleTrain");
                    }

                    string avoidParam = avoids.Count > 0 ? ("&avoid[features]=" + string.Join(",", avoids)) : "";
                    if (isMotoMode && AppSettings.AvoidMotorways)
                    {
                        avoidParam += "&scooter[allowHighway]=false";
                    }
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://router.hereapi.com/v8/routes?transportMode={0}&routingMode={1}&alternatives=2&origin={2:F6},{3:F6}&destination={4:F6},{5:F6}&return=summary,actions,instructions&lang={6}{7}&apiKey={8}",
                        hereMode, AppSettings.RouteMode, fromLat, fromLon, toLat, toLon, Uri.EscapeDataString(lang), avoidParam,
                        Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));

                    string json = await Http.GetStringAsync(url);
                    AppSettings.IncrementQuota("Route", 1);

                    JsonObject root = JsonObject.Parse(json);
                    int idx = 0;
                    foreach (var rVal in root.GetNamedArray("routes"))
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
                                string hRoad = "";
                                if (a.ContainsKey("nextRoad"))
                                {
                                    try
                                    {
                                        JsonObject nr = a.GetNamedObject("nextRoad");
                                        if (nr.ContainsKey("name"))
                                        {
                                            JsonArray nArr = nr.GetNamedArray("name");
                                            if (nArr.Count > 0) hRoad = SafeStr(nArr[0].GetObject(), "value", "");
                                        }
                                    }
                                    catch { }
                                }
                                plan.Steps.Add(new RouteStep
                                {
                                    Action = a.GetNamedString("action", "continue"),
                                    Instruction = a.GetNamedString("instruction", "Continue straight"),
                                    RoadName = hRoad,
                                    DistanceMeters = a.GetNamedNumber("length", 0),
                                    RoundaboutExit = a.ContainsKey("exit") ? (int)a.GetNamedNumber("exit", 0) : 0,
                                    Lat = fromLat,
                                    Lon = fromLon
                                });
                            }
                        }
                        results.Add(plan);
                    }
                    if (results.Count > 0) return results;
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("ROUTE", "HERE Routing v8 fallback: " + FormatEx(ex));
                }
            }

            // 2. Multi-endpoint OSRM Fallback (with alternatives=true + road-class practical ETA)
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
                            TotalDurationSeconds = ComputePracticalDurationSeconds(r0, mode)
                        };

                        if (r0.ContainsKey("geometry"))
                        {
                            JsonObject geom = r0.GetNamedObject("geometry");
                            if (geom.ContainsKey("coordinates"))
                            {
                                foreach (var cVal in geom.GetNamedArray("coordinates"))
                                {
                                    JsonArray pt = cVal.GetArray();
                                    if (pt.Count >= 2)
                                        plan.PolylinePoints.Add(new double[] { pt[1].GetNumber(), pt[0].GetNumber() });
                                }
                            }
                        }

                        foreach (var legVal in r0.GetNamedArray("legs"))
                        {
                            foreach (var stVal in legVal.GetObject().GetNamedArray("steps"))
                            {
                                JsonObject st = stVal.GetObject();
                                JsonObject man = st.GetNamedObject("maneuver");
                                string road = st.GetNamedString("name", "");
                                string mType = man.GetNamedString("type", "continue");
                                string mod = SafeStr(man, "modifier", "");
                                double mLat = fromLat, mLon = fromLon;
                                if (man.ContainsKey("location"))
                                {
                                    JsonArray loc = man.GetNamedArray("location");
                                    if (loc.Count >= 2) { mLon = loc[0].GetNumber(); mLat = loc[1].GetNumber(); }
                                }
                                string text = string.IsNullOrEmpty(road)
                                    ? (mType + " " + mod).Trim()
                                    : string.Format("{0} {1} onto {2}", mType, mod, road).Trim();
                                plan.Steps.Add(new RouteStep
                                {
                                    Action = (mType + " " + mod).Trim(),
                                    Instruction = text,
                                    RoadName = road,
                                    DistanceMeters = st.GetNamedNumber("distance", 0),
                                    RoundaboutExit = man.ContainsKey("exit") ? (int)man.GetNamedNumber("exit", 0) : 0,
                                    Lat = mLat,
                                    Lon = mLon
                                });
                            }
                        }
                        results.Add(plan);
                    }
                    if (results.Count > 0) return results;
                }
                catch (Exception ex)
                {
                    lastErr = FormatEx(ex);
                    DiagLog.Warn("ROUTE", "Endpoint failed: " + lastErr);
                }
            }

            results.Add(new RoutePlan { Success = false, ErrorMessage = lastErr });
            return results;
        }
    }
}
