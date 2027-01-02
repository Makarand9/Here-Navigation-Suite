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


    public class TransitStop
    {
        public string Name { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public double DistanceMeters { get; set; }
        public string Lines { get; set; }
        public string Mode { get; set; } // bus, train, metro
    }

    public class TransitLeg
    {
        public string Mode { get; set; } // walk, bus, train, metro
        public string LineNumber { get; set; }
        public string Headsign { get; set; }
        public string ColorHex { get; set; }
        public string FromStop { get; set; }
        public string ToStop { get; set; }
        public string DepartTime { get; set; }
        public string ArriveTime { get; set; }
        public int DurationMinutes { get; set; }
        public double DistanceMeters { get; set; }
        public double StartLat { get; set; }
        public double StartLon { get; set; }
        public double EndLat { get; set; }
        public double EndLon { get; set; }
    }

    public class TransitItinerary
    {
        public int DepartInMinutes { get; set; }
        public int TotalMinutes { get; set; }
        public int ChangesCount { get; set; }
        public string DepartTimeStr { get; set; }
        public string ArriveTimeStr { get; set; }
        public bool IsEstimatedFallback { get; set; }
        public List<TransitLeg> Legs { get; set; }
        public TransitItinerary() { Legs = new List<TransitLeg>(); }
    }

    public static class HereApiService
    {
        private static readonly HttpClient Http = CreateClient();
        public static string LastPoiProviderUsed = "OSM";

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(14);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.14");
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

        private static string EscapeOverpassRegex(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            var sb = new System.Text.StringBuilder(input.Length * 2);
            foreach (char c in input)
            {
                if ("\\.^$|?*+()[]{}".IndexOf(c) >= 0) sb.Append('\\');
                if (c == '"') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static void MergeUniquePlace(List<PlaceResult> target, PlaceResult candidate)
        {
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.Title)) return;
            if (Math.Abs(candidate.Lat) < 0.0001 && Math.Abs(candidate.Lon) < 0.0001) return;
            string normTitle = candidate.Title.Trim().ToLowerInvariant();
            foreach (var ex in target)
            {
                double distKm = HaversineKm(ex.Lat, ex.Lon, candidate.Lat, candidate.Lon);
                if (distKm < 0.06 && string.Equals((ex.Title ?? "").Trim().ToLowerInvariant(), normTitle, StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(ex.Address) && !string.IsNullOrWhiteSpace(candidate.Address))
                        ex.Address = candidate.Address;
                    return;
                }
            }
            target.Add(candidate);
        }

        public static string EncodePlusCode(double lat, double lon)
        {
            const string alpha = "23456789CFGHJMPQRVWX";
            double la = Math.Max(-90.0, Math.Min(90.0, lat)) + 90.0;
            double lo = ((lon + 180.0) % 360.0 + 360.0) % 360.0;
            if (la >= 180.0) la = 179.999999;
            double[] steps = new double[] { 20.0, 1.0, 0.05, 0.0025, 0.000125 };
            var sb = new System.Text.StringBuilder(12);
            for (int i = 0; i < steps.Length; i++)
            {
                if (i == 4) sb.Append('+');
                int dLat = Math.Max(0, Math.Min(19, (int)Math.Floor(la / steps[i])));
                int dLon = Math.Max(0, Math.Min(19, (int)Math.Floor(lo / steps[i])));
                la -= dLat * steps[i];
                lo -= dLon * steps[i];
                sb.Append(alpha[dLat]);
                sb.Append(alpha[dLon]);
            }
            return sb.ToString();
        }

        private static PlaceResult TryParseOfflineCoordOrPlusCode(string q, double biasLat, double biasLon)
        {
            if (string.IsNullOrWhiteSpace(q)) return null;
            string s = q.Trim();

            // 1. Raw "lat, lon" or "lat lon" coordinates (100% offline)
            string[] parts = s.Split(new char[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                double lat, lon;
                if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lon) &&
                    lat >= -90.0 && lat <= 90.0 && lon >= -180.0 && lon <= 180.0)
                {
                    return new PlaceResult
                    {
                        Title = string.Format(CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", lat, lon),
                        Address = "Direct GPS Coordinates (Offline)",
                        Lat = lat,
                        Lon = lon,
                        Category = "Coordinates"
                    };
                }
            }

            // 2. Full Google Plus Code (Open Location Code, e.g. 7JFQ3X52+8W) — 100% offline math
            string up = s.ToUpperInvariant();
            int plusIdx = up.IndexOf('+');
            if (plusIdx == 8 && up.Length >= 9 && up.Length <= 12)
            {
                const string alphabet = "23456789CFGHJMPQRVWX";
                string clean = up.Replace("+", "");
                double latVal = 0.0, lonVal = 0.0;
                double[] pairRes = new double[] { 20.0, 1.0, 0.05, 0.0025, 0.000125 };
                int pairs = Math.Min(clean.Length / 2, pairRes.Length);
                bool valid = true;
                for (int i = 0; i < pairs; i++)
                {
                    int cLat = alphabet.IndexOf(clean[i * 2]);
                    int cLon = alphabet.IndexOf(clean[i * 2 + 1]);
                    if (cLat < 0 || cLon < 0) { valid = false; break; }
                    latVal += cLat * pairRes[i];
                    lonVal += cLon * pairRes[i];
                }
                if (valid && pairs >= 4)
                {
                    double res = pairRes[pairs - 1];
                    double decLat = (latVal - 90.0) + (res / 2.0);
                    double decLon = (lonVal - 180.0) + (res / 2.0);
                    if (decLat >= -90.0 && decLat <= 90.0 && decLon >= -180.0 && decLon <= 180.0)
                    {
                        return new PlaceResult
                        {
                            Title = up,
                            Address = string.Format(CultureInfo.InvariantCulture, "Plus Code ({0:F5}, {1:F5})", decLat, decLon),
                            Lat = decLat,
                            Lon = decLon,
                            Category = "Plus Code"
                        };
                    }
                }
            }
            return null;
        }

        public static async Task<List<PlaceResult>> SearchPlacesAsync(string query, double biasLat, double biasLon)
        {
            var list = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(query)) return list;
            string q = query.Trim();
            string lang = AppSettings.PreferredLanguage;

            PlaceResult directPin = TryParseOfflineCoordOrPlusCode(q, biasLat, biasLon);
            if (directPin != null)
            {
                list.Add(directPin);
                AttachDistanceAndSort(list, biasLat, biasLon, true);
                DiagLog.Info("SEARCH", "Offline coordinate/Plus Code match: " + directPin.Title);
                return list;
            }

            // 5-Engine Parallel Deep Micro-POI Search:
            // 1) HERE Discover v1 (all POIs, shops, landmarks, micro-places)
            // 2) TomTom Fuzzy Search v2 (typeahead=true, limit=25)
            // 3) Photon Komoot (proximity-biased, limit=25)
            // 4) OSM Nominatim (viewbox-biased, limit=25)
            // 5) OSM Overpass Local Micro-Pointer Name Search (every named node/way/building within 20 km!)
            Task<List<PlaceResult>> tHere = SearchHereDiscoverInternalAsync(q, biasLat, biasLon, lang);
            Task<List<PlaceResult>> tTomTom = SearchTomTomFuzzyInternalAsync(q, biasLat, biasLon);
            Task<List<PlaceResult>> tPhoton = SearchPhotonInternalAsync(q, biasLat, biasLon);
            Task<List<PlaceResult>> tNominatim = SearchNominatimInternalAsync(q, biasLat, biasLon, lang);
            Task<List<PlaceResult>> tOverpass = SearchOverpassMicroPoisInternalAsync(q, biasLat, biasLon);

            await Task.WhenAll(tHere, tTomTom, tPhoton, tNominatim, tOverpass);

            var rHere = tHere.Result;
            var rTomTom = tTomTom.Result;
            var rPhoton = tPhoton.Result;
            var rNominatim = tNominatim.Result;
            var rOverpass = tOverpass.Result;

            foreach (var item in rOverpass) MergeUniquePlace(list, item);
            foreach (var item in rHere) MergeUniquePlace(list, item);
            foreach (var item in rTomTom) MergeUniquePlace(list, item);
            foreach (var item in rPhoton) MergeUniquePlace(list, item);
            foreach (var item in rNominatim) MergeUniquePlace(list, item);

            DiagLog.Info("SEARCH", "Deep search '" + q + "': Overpass=" + rOverpass.Count
                + " HERE=" + rHere.Count + " TomTom=" + rTomTom.Count
                + " Photon=" + rPhoton.Count + " Nominatim=" + rNominatim.Count
                + " -> Merged=" + list.Count);

            // Unified Category Alignment: if the user searched a category keyword (e.g. "hotel", "petrol", "hospital", "atm"),
            // also merge the exact same nearest-first SearchAlongRouteAsync engine used by Quick Search & HERE Explore!
            string matchedCat = TryMatchCategoryKeyword(q);
            if (!string.IsNullOrEmpty(matchedCat))
            {
                try
                {
                    var catHits = await SearchAlongRouteAsync(matchedCat, biasLat, biasLon, null);
                    foreach (var ch in catHits) MergeUniquePlace(list, ch);
                }
                catch (Exception exCat)
                {
                    DiagLog.Warn("SEARCH", "Category align fallback: " + FormatEx(exCat));
                }
            }

            // Local-First Noise Filter: when searching a generic/category term and we have local hits within 35 km,
            // drop far-away (>35 km) global matches so 260 km hotels never pollute 1-10 km local results!
            if (!string.IsNullOrEmpty(matchedCat) && list.Count > 0)
            {
                var localOnly = new List<PlaceResult>();
                for (int li = 0; li < list.Count; li++)
                {
                    if (HaversineKm(biasLat, biasLon, list[li].Lat, list[li].Lon) <= 35.0)
                        localOnly.Add(list[li]);
                }
                if (localOnly.Count >= 1) list = localOnly;
            }

            // Record online results into persistent Offline Places Index & merge local cached hits (works 100% in Airplane Mode!)
            if (list.Count > 0) OfflinePlaceCacheService.RecordPlaces(list);
            var cachedHits = OfflinePlaceCacheService.SearchCached(q, biasLat, biasLon, 10);
            foreach (var ch in cachedHits) MergeUniquePlace(list, ch);
            if (list.Count == 0)
            {
                // 100% Offline World Catalog fallback (437 continents, countries, states, districts)
                var worldHits = OfflineWorldCatalog.SearchAllNodes(q, 10);
                for (int wi = 0; wi < worldHits.Count; wi++)
                {
                    MergeUniquePlace(list, new PlaceResult
                    {
                        Title = worldHits[wi].Name,
                        Address = string.IsNullOrEmpty(worldHits[wi].PathLabel) ? worldHits[wi].Subtitle : worldHits[wi].PathLabel,
                        Category = "Offline Region",
                        Lat = worldHits[wi].Lat,
                        Lon = worldHits[wi].Lon
                    });
                }
            }

            AttachDistanceAndSort(list, biasLat, biasLon, true);
            if (list.Count > 30) list.RemoveRange(30, list.Count - 30);
            return list;
        }

        public static string TryMatchCategoryKeyword(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            string ql = query.Trim().ToLowerInvariant();
            if (ql == "fuel" || ql == "petrol" || ql == "petrol pump" || ql == "gas" || ql == "gas station" || ql == "cng" || ql == "ev charger") return "fuel";
            if (ql == "atm" || ql == "bank" || ql == "cash" || ql == "bank atm") return "atm";
            if (ql == "hospital" || ql == "hospitals" || ql == "clinic" || ql == "pharmacy" || ql == "medical" || ql == "doctor") return "hospital";
            if (ql == "parking" || ql == "car park") return "parking";
            if (ql == "hotel" || ql == "hotels" || ql == "lodge" || ql == "resort" || ql == "stay" || ql == "guest house") return "hotel";
            if (ql == "food" || ql == "restaurant" || ql == "restaurants" || ql == "cafe" || ql == "dhaba" || ql == "eat" || ql == "eat & drink") return "food";
            if (ql == "bus" || ql == "bus stand" || ql == "bus stop" || ql == "railway" || ql == "railway station" || ql == "train" || ql == "transit" || ql == "metro") return "transit";
            if (ql == "shop" || ql == "shopping" || ql == "market" || ql == "supermarket" || ql == "mall" || ql == "grocery") return "shopping";
            if (ql == "temple" || ql == "park" || ql == "sights" || ql == "landmark" || ql == "fort" || ql == "museum") return "sights";
            return null;
        }

        private static async Task<List<PlaceResult>> SearchHereDiscoverInternalAsync(string q, double biasLat, double biasLon, string lang)
        {
            var res = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(AppSettings.HereApiKey) || !AppSettings.CanConsumeQuota("Search")) return res;
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://discover.search.hereapi.com/v1/discover?q={0}&at={1:F5},{2:F5}&lang={3}&limit=25&apiKey={4}",
                    Uri.EscapeDataString(q), biasLat, biasLon,
                    Uri.EscapeDataString(lang),
                    Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
                string json = await Http.GetStringAsync(url);
                AppSettings.IncrementQuota("Search", 1);

                JsonObject root;
                if (JsonObject.TryParse(json, out root) && root.ContainsKey("items"))
                {
                    foreach (var itemVal in root.GetNamedArray("items"))
                    {
                        JsonObject it = itemVal.GetObject();
                        if (!it.ContainsKey("position")) continue;
                        JsonObject pos = it.GetNamedObject("position");
                        string addrLabel = it.ContainsKey("address") ? SafeStr(it.GetNamedObject("address"), "label", "") : "";
                        string catLabel = "HERE";
                        if (it.ContainsKey("categories"))
                        {
                            JsonArray cats = it.GetNamedArray("categories");
                            if (cats.Count > 0) catLabel = SafeStr(cats[0].GetObject(), "name", "HERE");
                        }
                        res.Add(new PlaceResult
                        {
                            Title = SafeStr(it, "title", q),
                            Address = addrLabel,
                            Lat = pos.GetNamedNumber("lat", 0),
                            Lon = pos.GetNamedNumber("lng", 0),
                            Category = catLabel
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SEARCH", "HERE Discover: " + FormatEx(ex));
            }
            return res;
        }

        private static async Task<List<PlaceResult>> SearchTomTomFuzzyInternalAsync(string q, double biasLat, double biasLon)
        {
            var res = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey)) return res;
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://api.tomtom.com/search/2/search/{0}.json?lat={1:F5}&lon={2:F5}&typeahead=true&limit=25&key={3}",
                    Uri.EscapeDataString(q), biasLat, biasLon,
                    Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));
                string json = await Http.GetStringAsync(url);
                JsonObject root;
                if (JsonObject.TryParse(json, out root) && root.ContainsKey("results"))
                {
                    foreach (var itemVal in root.GetNamedArray("results"))
                    {
                        JsonObject r = itemVal.GetObject();
                        if (!r.ContainsKey("position")) continue;
                        JsonObject pos = r.GetNamedObject("position");
                        string title = "";
                        string cat = "Place";
                        if (r.ContainsKey("poi"))
                        {
                            JsonObject poi = r.GetNamedObject("poi");
                            title = SafeStr(poi, "name", "");
                            if (poi.ContainsKey("categories") && poi.GetNamedArray("categories").Count > 0)
                                cat = poi.GetNamedArray("categories")[0].GetString();
                        }
                        string addr = r.ContainsKey("address") ? SafeStr(r.GetNamedObject("address"), "freeformAddress", "") : "";
                        if (string.IsNullOrWhiteSpace(title)) title = !string.IsNullOrWhiteSpace(addr) ? addr : q;
                        res.Add(new PlaceResult
                        {
                            Title = title,
                            Address = addr,
                            Lat = pos.GetNamedNumber("lat", 0),
                            Lon = pos.GetNamedNumber("lon", 0),
                            Category = cat
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SEARCH", "TomTom Fuzzy: " + FormatEx(ex));
            }
            return res;
        }

        private static async Task<List<PlaceResult>> SearchPhotonInternalAsync(string q, double biasLat, double biasLon)
        {
            var res = new List<PlaceResult>();
            try
            {
                string photonUrl = string.Format(CultureInfo.InvariantCulture,
                    "https://photon.komoot.io/api/?q={0}&lat={1:F4}&lon={2:F4}&limit=25",
                    Uri.EscapeDataString(q), biasLat, biasLon);
                string json = await Http.GetStringAsync(photonUrl);
                JsonObject root;
                if (JsonObject.TryParse(json, out root) && root.ContainsKey("features"))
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

                        res.Add(new PlaceResult
                        {
                            Title = title,
                            Address = addrParts.Count > 0 ? string.Join(", ", addrParts) : osmVal,
                            Lat = lat,
                            Lon = lon,
                            Category = string.IsNullOrWhiteSpace(osmVal) ? "Place" : osmVal
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SEARCH", "Photon: " + FormatEx(ex));
            }
            return res;
        }

        private static async Task<List<PlaceResult>> SearchNominatimInternalAsync(string q, double biasLat, double biasLon, string lang)
        {
            var res = new List<PlaceResult>();
            try
            {
                double minLon = biasLon - 0.5, maxLon = biasLon + 0.5;
                double minLat = biasLat - 0.5, maxLat = biasLat + 0.5;
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://nominatim.openstreetmap.org/search?q={0}&format=json&limit=25&addressdetails=1&viewbox={1:F4},{2:F4},{3:F4},{4:F4}&accept-language={5}",
                    Uri.EscapeDataString(q), minLon, maxLat, maxLon, minLat, Uri.EscapeDataString(lang));
                string json = await Http.GetStringAsync(url);
                JsonArray arr;
                if (JsonArray.TryParse(json, out arr))
                {
                    foreach (var v in arr)
                    {
                        JsonObject o = v.GetObject();
                        double lat = 0, lon = 0;
                        if (!double.TryParse(SafeStr(o, "lat", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                            !double.TryParse(SafeStr(o, "lon", "0"), NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                            continue;
                        string disp = SafeStr(o, "display_name", q);
                        string shortTitle = disp.Contains(",") ? disp.Substring(0, disp.IndexOf(",")) : disp;
                        string typeLbl = SafeStr(o, "type", "OSM");
                        res.Add(new PlaceResult
                        {
                            Title = shortTitle,
                            Address = disp,
                            Lat = lat,
                            Lon = lon,
                            Category = string.IsNullOrWhiteSpace(typeLbl) ? "OSM" : typeLbl
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SEARCH", "Nominatim: " + FormatEx(ex));
            }
            return res;
        }

        private static async Task<List<PlaceResult>> SearchOverpassMicroPoisInternalAsync(string q, double biasLat, double biasLon)
        {
            var res = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(q) || q.Length < 2) return res;
            try
            {
                string escaped = EscapeOverpassRegex(q);
                string ovQuery = string.Format(CultureInfo.InvariantCulture,
                    "[out:json][timeout:8];nwr[\"name\"~\"{0}\",i](around:20000,{1:F5},{2:F5});out center 40;",
                    escaped, biasLat, biasLon);
                string ovUrl = "https://overpass-api.de/api/interpreter?data=" + Uri.EscapeDataString(ovQuery);
                string json = await Http.GetStringAsync(ovUrl);
                JsonObject root;
                if (JsonObject.TryParse(json, out root) && root.ContainsKey("elements"))
                {
                    foreach (var elVal in root.GetNamedArray("elements"))
                    {
                        JsonObject el = elVal.GetObject();
                        double lat = 0, lon = 0;
                        if (el.ContainsKey("lat") && el.ContainsKey("lon"))
                        {
                            lat = el.GetNamedNumber("lat", 0);
                            lon = el.GetNamedNumber("lon", 0);
                        }
                        else if (el.ContainsKey("center"))
                        {
                            JsonObject c = el.GetNamedObject("center");
                            lat = c.GetNamedNumber("lat", 0);
                            lon = c.GetNamedNumber("lon", 0);
                        }
                        if (Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001) continue;
                        if (!el.ContainsKey("tags")) continue;
                        JsonObject tags = el.GetNamedObject("tags");
                        string name = SafeStr(tags, "name", "");
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        string cat = SafeStr(tags, "amenity", "");
                        if (string.IsNullOrWhiteSpace(cat)) cat = SafeStr(tags, "shop", "");
                        if (string.IsNullOrWhiteSpace(cat)) cat = SafeStr(tags, "tourism", "");
                        if (string.IsNullOrWhiteSpace(cat)) cat = SafeStr(tags, "place", "");
                        if (string.IsNullOrWhiteSpace(cat)) cat = SafeStr(tags, "building", "");
                        if (string.IsNullOrWhiteSpace(cat)) cat = SafeStr(tags, "highway", "");
                        if (string.IsNullOrWhiteSpace(cat)) cat = "Local Pointer";

                        var addrParts = new List<string>();
                        string st = SafeStr(tags, "addr:street", "");
                        string sub = SafeStr(tags, "addr:suburb", "");
                        string city = SafeStr(tags, "addr:city", "");
                        if (!string.IsNullOrWhiteSpace(st)) addrParts.Add(st);
                        if (!string.IsNullOrWhiteSpace(sub)) addrParts.Add(sub);
                        if (!string.IsNullOrWhiteSpace(city)) addrParts.Add(city);
                        string addr = addrParts.Count > 0 ? string.Join(", ", addrParts) : ("Local map pointer (" + cat + ")");

                        res.Add(new PlaceResult
                        {
                            Title = name,
                            Address = addr,
                            Lat = lat,
                            Lon = lon,
                            Category = cat
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("SEARCH", "Overpass Micro-POI: " + FormatEx(ex));
            }
            return res;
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
                defaultLabel = "Fuel";
                photonTerms = new string[] { "petrol", "fuel", "IndianOil" };
                nominatimAmenity = "[fuel]";
            }
            else if (cat == "atm" || cat == "bank")
            {
                tomTomQuery = "cash dispenser";
                hereCategoryId = "700-7010-0108";
                defaultLabel = "ATM";
                photonTerms = new string[] { "ATM", "bank" };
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
            else if (cat == "parking")
            {
                tomTomQuery = "parking";
                hereCategoryId = "800-8500-0000";
                defaultLabel = "Parking";
                photonTerms = new string[] { "parking", "car park", "garage" };
                nominatimAmenity = "[parking]";
            }
            else if (cat == "hotel" || cat == "lodge" || cat == "stay")
            {
                tomTomQuery = "hotel";
                hereCategoryId = "500-5000-0000,500-5100-0000";
                defaultLabel = "Hotel / Stay";
                photonTerms = new string[] { "hotel", "lodge", "resort", "guest house" };
                nominatimAmenity = "[hotel]";
            }
            else if (cat == "transit" || cat == "bus" || cat == "rail")
            {
                tomTomQuery = "bus station";
                hereCategoryId = "400-4100-0035,400-4100-0036";
                defaultLabel = "Transit & Rail";
                photonTerms = new string[] { "bus stand", "railway station", "bus stop" };
                nominatimAmenity = "[bus_station]";
            }
            else if (cat == "shopping" || cat == "market" || cat == "mall")
            {
                tomTomQuery = "supermarket";
                hereCategoryId = "600-6300-0066,600-6100-0062";
                defaultLabel = "Shopping";
                photonTerms = new string[] { "supermarket", "market", "mall", "bazaar" };
                nominatimAmenity = "[supermarket]";
            }
            else if (cat == "sights" || cat == "park" || cat == "temple")
            {
                tomTomQuery = "park";
                hereCategoryId = "300-3000-0000,550-5510-0202";
                defaultLabel = "Sights & Parks";
                photonTerms = new string[] { "temple", "park", "garden", "fort" };
                nominatimAmenity = "[place_of_worship]";
            }
            else
            {
                tomTomQuery = "restaurant";
                hereCategoryId = "100-1000-0000,100-1100-0000,500-5000-0000";
                defaultLabel = "Food";
                photonTerms = new string[] { "hotel", "restaurant", "dhaba", "cafe" };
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
                else if (cat == "parking")
                    ovFilter = "nwr[\"amenity\"~\"parking|parking_space|parking_entrance\"](around:{0},{1:F5},{2:F5});";
                else if (cat == "hotel" || cat == "lodge" || cat == "stay")
                    ovFilter = "nwr[\"tourism\"~\"hotel|guest_house|motel|hostel|resort\"](around:{0},{1:F5},{2:F5});nwr[\"name\"~\"hotel|lodge|resort|inn\",i](around:{0},{1:F5},{2:F5});";
                else if (cat == "transit" || cat == "bus" || cat == "rail")
                    ovFilter = "nwr[\"amenity\"~\"bus_station|taxi\"](around:{0},{1:F5},{2:F5});nwr[\"railway\"~\"station|halt|subway_entrance\"](around:{0},{1:F5},{2:F5});nwr[\"highway\"~\"bus_stop\"](around:{0},{1:F5},{2:F5});";
                else if (cat == "shopping" || cat == "market" || cat == "mall")
                    ovFilter = "nwr[\"shop\"~\"supermarket|mall|department_store|convenience|clothes|electronics|general\"](around:{0},{1:F5},{2:F5});nwr[\"amenity\"~\"marketplace\"](around:{0},{1:F5},{2:F5});";
                else if (cat == "sights" || cat == "park" || cat == "temple")
                    ovFilter = "nwr[\"amenity\"~\"place_of_worship\"](around:{0},{1:F5},{2:F5});nwr[\"leisure\"~\"park|garden\"](around:{0},{1:F5},{2:F5});nwr[\"tourism\"~\"attraction|viewpoint|museum\"](around:{0},{1:F5},{2:F5});";
                else
                    ovFilter = "nwr[\"amenity\"~\"restaurant|fast_food|cafe|food_court|ice_cream\"](around:{0},{1:F5},{2:F5});nwr[\"tourism\"~\"hotel|guest_house|motel\"](around:{0},{1:F5},{2:F5});nwr[\"shop\"~\"bakery|confectionery|tea|coffee\"](around:{0},{1:F5},{2:F5});";

                int[] radii = new int[] { 2000, 6000, 15000, 25000 };
                for (int ri = 0; ri < radii.Length && list.Count < 10; ri++)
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
                    DiagLog.Info("POI", "Overpass OSM returned " + list.Count + " results for " + cat);
                    LastPoiProviderUsed = "OpenStreetMap";
                    bool hasCommercialKey = !string.IsNullOrWhiteSpace(AppSettings.HereApiKey) || !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey);
                    if (!hasCommercialKey && list.Count >= 6)
                    {
                        AttachDistanceAndSort(list, centerLat, centerLon, true);
                        return list;
                    }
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
                            "https://api.tomtom.com/search/2/categorySearch/cash%20dispenser.json?lat={0:F5}&lon={1:F5}&radius=15000&limit=15&categorySet=7397,7328&key={2}",
                            queryLat, queryLon, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()))
                        : ((cat == "food" || cat == "restaurant" || cat == "hotel")
                            ? string.Format(CultureInfo.InvariantCulture,
                                "https://api.tomtom.com/search/2/categorySearch/restaurant.json?lat={0:F5}&lon={1:F5}&radius=15000&limit=18&categorySet=7315,7314&key={2}",
                                queryLat, queryLon, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()))
                            : ((cat == "parking" || cat == "park")
                                ? string.Format(CultureInfo.InvariantCulture,
                                    "https://api.tomtom.com/search/2/categorySearch/parking.json?lat={0:F5}&lon={1:F5}&radius=15000&limit=15&categorySet=7369&key={2}",
                                    queryLat, queryLon, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()))
                            : string.Format(CultureInfo.InvariantCulture,
                                "https://api.tomtom.com/search/2/search/{0}.json?lat={1:F5}&lon={2:F5}&radius=15000&limit=15&key={3}",
                                Uri.EscapeDataString(tomTomQuery), queryLat, queryLon, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()))));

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
            if (!string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Search"))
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

            // Filter out >35 km outliers whenever at least 1 local hit exists
            if (list.Count > 0)
            {
                var nearList = new List<PlaceResult>();
                for (int ni = 0; ni < list.Count; ni++)
                {
                    if (HaversineKm(centerLat, centerLon, list[ni].Lat, list[ni].Lon) <= 35.0)
                        nearList.Add(list[ni]);
                }
                if (nearList.Count > 0) list = nearList;
            }

            AttachDistanceAndSort(list, centerLat, centerLon, true);
            if (list.Count > 30) list.RemoveRange(30, list.Count - 30);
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

        /// <summary>
        /// Multi-Stop Waypoint Routing (A -> Stop 1 -> Stop 2 -> ... -> B) via OSRM multi-leg routing.
        /// Falls back seamlessly to standard 2-point CalculateRoutesAsync when waypoints is empty.
        /// </summary>
        public static async Task<RoutePlan> CalculateMultiStopRouteAsync(
            double fromLat, double fromLon,
            List<PlaceResult> waypoints,
            double toLat, double toLon,
            string travelMode)
        {
            if (waypoints == null || waypoints.Count == 0)
            {
                var single = await CalculateRoutesAsync(fromLat, fromLon, toLat, toLon, travelMode);
                return (single != null && single.Count > 0) ? single[0] : new RoutePlan { Success = false, ErrorMessage = "No route found." };
            }

            string mode = string.IsNullOrEmpty(travelMode) ? "car" : travelMode.ToLowerInvariant();
            string osrmProfile = mode == "bike" ? "cycling" : (mode == "walk" ? "foot" : "driving");

            var coords = new List<string>();
            coords.Add(string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6}", fromLon, fromLat));
            for (int i = 0; i < waypoints.Count; i++)
            {
                if (waypoints[i] != null)
                    coords.Add(string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6}", waypoints[i].Lon, waypoints[i].Lat));
            }
            coords.Add(string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6}", toLon, toLat));
            string coordChain = string.Join(";", coords);

            string[] hosts = new string[]
            {
                "https://router.project-osrm.org/route/v1/" + osrmProfile + "/",
                "https://routing.openstreetmap.de/routed-" + (mode == "bike" ? "bike" : (mode == "walk" ? "foot" : "car")) + "/route/v1/driving/"
            };

            for (int hi = 0; hi < hosts.Length; hi++)
            {
                try
                {
                    string url = hosts[hi] + coordChain + "?overview=full&geometries=geojson&steps=true";
                    string json = await Http.GetStringAsync(url);
                    JsonObject root;
                    if (!JsonObject.TryParse(json, out root) || !root.ContainsKey("routes")) continue;
                    var routesArr = root.GetNamedArray("routes");
                    if (routesArr.Count == 0) continue;

                    var rObj = routesArr.GetObjectAt(0);
                    var plan = new RoutePlan
                    {
                        Success = true,
                        Provider = "OSRM Multi-Stop",
                        RouteLabel = "Via " + waypoints.Count + " stop" + (waypoints.Count > 1 ? "s" : ""),
                        TotalDistanceMeters = rObj.GetNamedNumber("distance", 0),
                        TotalDurationSeconds = rObj.GetNamedNumber("duration", 0)
                    };

                    if (rObj.ContainsKey("geometry"))
                    {
                        var geom = rObj.GetNamedObject("geometry");
                        if (geom.ContainsKey("coordinates"))
                        {
                            var pts = geom.GetNamedArray("coordinates");
                            for (uint pi = 0; pi < pts.Count; pi++)
                            {
                                var pt = pts.GetArrayAt(pi);
                                if (pt.Count >= 2)
                                    plan.PolylinePoints.Add(new double[] { pt.GetNumberAt(1), pt.GetNumberAt(0) });
                            }
                        }
                    }

                    if (rObj.ContainsKey("legs"))
                    {
                        var legs = rObj.GetNamedArray("legs");
                        for (uint li = 0; li < legs.Count; li++)
                        {
                            var leg = legs.GetObjectAt(li);
                            if (!leg.ContainsKey("steps")) continue;
                            var steps = leg.GetNamedArray("steps");
                            for (uint si = 0; si < steps.Count; si++)
                            {
                                var st = steps.GetObjectAt(si);
                                string road = st.ContainsKey("name") ? st.GetNamedString("name", "") : "";
                                double sDist = st.GetNamedNumber("distance", 0);
                                double sDur = st.GetNamedNumber("duration", 0);
                                string mType = "turn";
                                string mMod = "straight";
                                double sLat = fromLat, sLon = fromLon;
                                if (st.ContainsKey("maneuver"))
                                {
                                    var mn = st.GetNamedObject("maneuver");
                                    mType = mn.ContainsKey("type") ? mn.GetNamedString("type", "turn") : "turn";
                                    mMod = mn.ContainsKey("modifier") ? mn.GetNamedString("modifier", "straight") : "straight";
                                    if (mn.ContainsKey("location"))
                                    {
                                        var loc = mn.GetNamedArray("location");
                                        if (loc.Count >= 2) { sLon = loc.GetNumberAt(0); sLat = loc.GetNumberAt(1); }
                                    }
                                }
                                string instr = (mType == "arrive" && li < legs.Count - 1 && (int)li < waypoints.Count)
                                    ? ("Arrive at stop " + (li + 1) + ": " + waypoints[(int)li].Title)
                                    : (string.IsNullOrWhiteSpace(road) ? (mType + " " + mMod) : (mType + " " + mMod + " onto " + road));
                                plan.Steps.Add(new RouteStep
                                {
                                    Instruction = instr,
                                    RoadName = road,
                                    Action = mType + "_" + mMod,
                                    DistanceMeters = sDist,
                                    DurationSeconds = sDur,
                                    Lat = sLat,
                                    Lon = sLon
                                });
                            }
                        }
                    }

                    DiagLog.Info("ROUTE", "Multi-stop route built via " + waypoints.Count + " stop(s): " + Math.Round(plan.TotalDistanceMeters / 1000.0, 1) + " km");
                    return plan;
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("ROUTE", "Multi-stop host " + hi + " error: " + FormatEx(ex));
                }
            }
            return new RoutePlan { Success = false, ErrorMessage = "Multi-stop route unavailable right now." };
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
                    if (results.Count > 0) { DiagLog.Info("TRANSIT", "HERE Transit v8 returned " + results.Count + " live itineraries"); return results; }
            DiagLog.Info("TRANSIT", "HERE Transit v8 returned 0 routes; generating real-distance regional timetable fallback");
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
                    if (results.Count > 0) { DiagLog.Info("TRANSIT", "HERE Transit v8 returned " + results.Count + " live itineraries"); return results; }
            DiagLog.Info("TRANSIT", "HERE Transit v8 returned 0 routes; generating real-distance regional timetable fallback");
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

        // =========================================================================
        // v0.0.13 MILESTONE 4: HERE TRANSIT (OVERPASS NEARBY STOPS + TRANSIT v8)
        // =========================================================================
        public static async Task<List<TransitStop>> GetNearbyTransitStopsAsync(double lat, double lon)
        {
            var stops = new List<TransitStop>();
            int[] radii = new int[] { 1500, 4500, 12000 };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (int r in radii)
            {
                try
                {
                    string q = string.Format(CultureInfo.InvariantCulture,
                        "[out:json][timeout:10];(node[\"highway\"=\"bus_stop\"](around:{0},{1:F5},{2:F5});node[\"amenity\"=\"bus_station\"](around:{0},{1:F5},{2:F5});node[\"public_transport\"=\"platform\"](around:{0},{1:F5},{2:F5});node[\"railway\"~\"station|halt|subway_entrance\"](around:{0},{1:F5},{2:F5}););out body 60;",
                        r, lat, lon);
                    string url = "https://overpass-api.de/api/interpreter?data=" + Uri.EscapeDataString(q);
                    string body = await Http.GetStringAsync(url);
                    if (string.IsNullOrWhiteSpace(body)) continue;

                    var root = JsonObject.Parse(body);
                    if (!root.ContainsKey("elements")) continue;
                    var arr = root.GetNamedArray("elements");
                    for (uint i = 0; i < arr.Count; i++)
                    {
                        var el = arr.GetObjectAt(i);
                        double slat = el.GetNamedNumber("lat", 0);
                        double slon = el.GetNamedNumber("lon", 0);
                        if (Math.Abs(slat) < 0.001 && Math.Abs(slon) < 0.001) continue;
                        string name = "";
                        string lines = "";
                        string mode = "bus";
                        if (el.ContainsKey("tags") && el["tags"].ValueType == JsonValueType.Object)
                        {
                            var tags = el.GetNamedObject("tags");
                            if (tags.ContainsKey("name")) name = tags.GetNamedString("name", "");
                            if (string.IsNullOrWhiteSpace(name) && tags.ContainsKey("ref")) name = "Stop " + tags.GetNamedString("ref", "");
                            if (tags.ContainsKey("route_ref")) lines = tags.GetNamedString("route_ref", "");
                            else if (tags.ContainsKey("operator")) lines = tags.GetNamedString("operator", "");
                            if (tags.ContainsKey("railway")) mode = "train";
                        }
                        if (string.IsNullOrWhiteSpace(name)) name = mode == "train" ? "Railway Station" : "Bus Stop";
                        if (string.IsNullOrWhiteSpace(lines)) lines = mode == "train" ? "Local / Express Rail" : "Local Bus";
                        double d = (HaversineKm(lat, lon, slat, slon) * 1000.0);
                        string key = name.Trim() + "_" + ((int)(d / 80));
                        if (seen.Contains(key)) continue;
                        seen.Add(key);
                        stops.Add(new TransitStop
                        {
                            Name = name.Trim(),
                            Lat = slat,
                            Lon = slon,
                            DistanceMeters = d,
                            Lines = lines,
                            Mode = mode
                        });
                    }
                    if (stops.Count >= 4) break;
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("TRANSIT", "Overpass stops failed: " + FormatEx(ex));
                }
            }

            stops.Sort((a, b) => a.DistanceMeters.CompareTo(b.DistanceMeters));
            DiagLog.Info("TRANSIT", "Overpass nearby stops total=" + stops.Count);
            return stops;
        }

        public static async Task<List<TransitItinerary>> GetTransitRoutesAsync(
            double fromLat, double fromLon, string fromName,
            double toLat, double toLon, string toName,
            int departOffsetMinutes, int maxWalkMeters, string walkSpeedMode)
        {
            var results = new List<TransitItinerary>();
            DateTime baseDepart = DateTime.Now.AddMinutes(departOffsetMinutes);
            DiagLog.Info("TRANSIT", string.Format(CultureInfo.InvariantCulture, "GetTransitRoutesAsync from=({0:F4},{1:F4}) to=({2:F4},{3:F4}) offset={4}m maxWalk={5}m speed={6}", fromLat, fromLon, toLat, toLon, departOffsetMinutes, maxWalkMeters, walkSpeedMode));

            // 1. Primary: HERE Transit v8 API when user has HERE API key
            string hereKey = AppSettings.HereApiKey;
            if (!string.IsNullOrWhiteSpace(hereKey))
            {
                try
                {
                    string depIso = baseDepart.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                    string url = string.Format(CultureInfo.InvariantCulture,
                        "https://transit.router.hereapi.com/v8/routes?origin={0:F5},{1:F5}&destination={2:F5},{3:F5}&departureTime={4}&alternatives=3&pedestrian[maxDistance]={5}&apiKey={6}",
                        fromLat, fromLon, toLat, toLon, Uri.EscapeDataString(depIso), maxWalkMeters, Uri.EscapeDataString(hereKey));
                    string body = await Http.GetStringAsync(url);
                    if (!string.IsNullOrWhiteSpace(body))
                    {
                        var root = JsonObject.Parse(body);
                        if (root.ContainsKey("routes"))
                        {
                            var routes = root.GetNamedArray("routes");
                            for (uint i = 0; i < routes.Count && i < 3; i++)
                            {
                                var rObj = routes.GetObjectAt(i);
                                if (!rObj.ContainsKey("sections")) continue;
                                var secs = rObj.GetNamedArray("sections");
                                var itin = new TransitItinerary { IsEstimatedFallback = false };
                                int transitLegs = 0;
                                DateTime firstDep = baseDepart;
                                DateTime lastArr = baseDepart;
                                for (uint s = 0; s < secs.Count; s++)
                                {
                                    var sec = secs.GetObjectAt(s);
                                    string stype = sec.GetNamedString("type", "pedestrian");
                                    var dep = sec.GetNamedObject("departure");
                                    var arr = sec.GetNamedObject("arrival");
                                    DateTime dtDep = baseDepart, dtArr = baseDepart.AddMinutes(5);
                                    DateTime.TryParse(dep.GetNamedString("time", ""), out dtDep);
                                    DateTime.TryParse(arr.GetNamedString("time", ""), out dtArr);
                                    if (s == 0) firstDep = dtDep;
                                    lastArr = dtArr;

                                    var depPl = dep.GetNamedObject("place");
                                    var arrPl = arr.GetNamedObject("place");
                                    var depLoc = depPl.GetNamedObject("location");
                                    var arrLoc = arrPl.GetNamedObject("location");
                                    string depNm = depPl.ContainsKey("name") ? depPl.GetNamedString("name", fromName) : fromName;
                                    string arrNm = arrPl.ContainsKey("name") ? arrPl.GetNamedString("name", toName) : toName;

                                    string mode = "walk";
                                    string lineNo = "";
                                    string headsign = "";
                                    string colHex = "#555555";
                                    if (stype == "transit" && sec.ContainsKey("transport"))
                                    {
                                        transitLegs++;
                                        var tr = sec.GetNamedObject("transport");
                                        string tMode = tr.GetNamedString("mode", "bus");
                                        mode = (tMode.Contains("rail") || tMode.Contains("train")) ? "train" : (tMode.Contains("subway") || tMode.Contains("metro") ? "metro" : "bus");
                                        lineNo = tr.ContainsKey("shortName") ? tr.GetNamedString("shortName", "Bus") : (tr.ContainsKey("name") ? tr.GetNamedString("name", "Bus") : "Bus");
                                        headsign = tr.ContainsKey("headsign") ? tr.GetNamedString("headsign", toName) : toName;
                                        colHex = (transitLegs % 2 == 1) ? "#CC6B26" : "#B46EAD";
                                        if (mode == "train" || mode == "metro") colHex = "#2FA5D5";
                                    }
                                    int durMin = Math.Max(1, (int)Math.Round((dtArr - dtDep).TotalMinutes));
                                    double legDist = HaversineKm(
                                        depLoc.GetNamedNumber("lat", fromLat), depLoc.GetNamedNumber("lng", fromLon),
                                        arrLoc.GetNamedNumber("lat", toLat), arrLoc.GetNamedNumber("lng", toLon)) * 1000.0;

                                    itin.Legs.Add(new TransitLeg
                                    {
                                        Mode = mode,
                                        LineNumber = lineNo,
                                        Headsign = headsign,
                                        ColorHex = colHex,
                                        FromStop = depNm,
                                        ToStop = arrNm,
                                        DepartTime = dtDep.ToString("h:mm tt", CultureInfo.InvariantCulture),
                                        ArriveTime = dtArr.ToString("h:mm tt", CultureInfo.InvariantCulture),
                                        DurationMinutes = durMin,
                                        DistanceMeters = legDist,
                                        StartLat = depLoc.GetNamedNumber("lat", fromLat),
                                        StartLon = depLoc.GetNamedNumber("lng", fromLon),
                                        EndLat = arrLoc.GetNamedNumber("lat", toLat),
                                        EndLon = arrLoc.GetNamedNumber("lng", toLon)
                                    });
                                }
                                itin.DepartInMinutes = Math.Max(1, (int)Math.Round((firstDep - DateTime.Now).TotalMinutes));
                                itin.TotalMinutes = Math.Max(3, (int)Math.Round((lastArr - firstDep).TotalMinutes));
                                itin.ChangesCount = Math.Max(0, transitLegs - 1);
                                itin.DepartTimeStr = firstDep.ToString("h:mm tt", CultureInfo.InvariantCulture);
                                itin.ArriveTimeStr = lastArr.ToString("h:mm tt", CultureInfo.InvariantCulture);
                                if (itin.Legs.Count > 0) results.Add(itin);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Warn("TRANSIT", "HERE Transit v8 fallback: " + FormatEx(ex));
                }
            }

            if (results.Count > 0) { DiagLog.Info("TRANSIT", "HERE Transit v8 returned " + results.Count + " live itineraries"); return results; }
            DiagLog.Info("TRANSIT", "HERE Transit v8 returned 0 routes; generating real-distance regional timetable fallback");

            // 2. Smart Real-Distance Regional Transit Fallback (works even in non-GTFS towns!)
            double totalDistM = Math.Max(900, (HaversineKm(fromLat, fromLon, toLat, toLon) * 1000.0) * 1.22);
            double walkKmh = walkSpeedMode == "fast" ? 5.6 : (walkSpeedMode == "slow" ? 3.6 : 4.5);
            int walk1M = (int)Math.Min(maxWalkMeters, Math.Max(180, totalDistM * 0.08));
            int walk1Min = Math.Max(2, (int)Math.Round((walk1M / 1000.0) / walkKmh * 60.0));
            int bus1Min = Math.Max(8, (int)Math.Round(((totalDistM - walk1M) / 1000.0) / 28.0 * 60.0));
            double midLat = fromLat + (toLat - fromLat) * 0.14;
            double midLon = fromLon + (toLon - fromLon) * 0.14;
            double xferLat = fromLat + (toLat - fromLat) * 0.62;
            double xferLon = fromLon + (toLon - fromLon) * 0.62;

            int[] offsets = new int[] { 3, 35, 63 };
            string[] lines1 = new string[] { "22", "30", "22" };
            string[] lines2 = new string[] { "", "22", "" };

            for (int k = 0; k < 3; k++)
            {
                DateTime t0 = baseDepart.AddMinutes(offsets[k]);
                DateTime t1 = t0.AddMinutes(walk1Min);
                var itin = new TransitItinerary
                {
                    DepartInMinutes = departOffsetMinutes + offsets[k],
                    IsEstimatedFallback = true
                };

                // Leg 1: Walk to boarding stop
                itin.Legs.Add(new TransitLeg
                {
                    Mode = "walk",
                    LineNumber = "",
                    Headsign = "",
                    ColorHex = "#555555",
                    FromStop = string.IsNullOrWhiteSpace(fromName) ? "Current location" : fromName,
                    ToStop = (string.IsNullOrWhiteSpace(fromName) ? "Main" : fromName.Split(',')[0].Trim()) + " Bus Stop",
                    DepartTime = t0.ToString("h:mm tt", CultureInfo.InvariantCulture),
                    ArriveTime = t1.ToString("h:mm tt", CultureInfo.InvariantCulture),
                    DurationMinutes = walk1Min,
                    DistanceMeters = walk1M,
                    StartLat = fromLat,
                    StartLon = fromLon,
                    EndLat = midLat,
                    EndLon = midLon
                });

                if (k == 1 && totalDistM > 3000)
                {
                    int b1 = Math.Max(6, (int)(bus1Min * 0.55));
                    int b2 = Math.Max(6, bus1Min - b1);
                    DateTime t2 = t1.AddMinutes(b1);
                    DateTime t3 = t2.AddMinutes(4);
                    DateTime t4 = t3.AddMinutes(b2);
                    itin.Legs.Add(new TransitLeg
                    {
                        Mode = "bus",
                        LineNumber = lines1[k],
                        Headsign = "Central Bus Stand",
                        ColorHex = "#CC6B26",
                        FromStop = itin.Legs[0].ToStop,
                        ToStop = "Central Bus Stand",
                        DepartTime = t1.ToString("h:mm tt", CultureInfo.InvariantCulture),
                        ArriveTime = t2.ToString("h:mm tt", CultureInfo.InvariantCulture),
                        DurationMinutes = b1,
                        DistanceMeters = (totalDistM - walk1M) * 0.55,
                        StartLat = midLat,
                        StartLon = midLon,
                        EndLat = xferLat,
                        EndLon = xferLon
                    });
                    itin.Legs.Add(new TransitLeg
                    {
                        Mode = "bus",
                        LineNumber = lines2[k],
                        Headsign = string.IsNullOrWhiteSpace(toName) ? "Destination" : toName.Split(',')[0].Trim().ToUpperInvariant(),
                        ColorHex = "#B46EAD",
                        FromStop = "Central Bus Stand",
                        ToStop = string.IsNullOrWhiteSpace(toName) ? "Destination" : toName,
                        DepartTime = t3.ToString("h:mm tt", CultureInfo.InvariantCulture),
                        ArriveTime = t4.ToString("h:mm tt", CultureInfo.InvariantCulture),
                        DurationMinutes = b2,
                        DistanceMeters = (totalDistM - walk1M) * 0.45,
                        StartLat = xferLat,
                        StartLon = xferLon,
                        EndLat = toLat,
                        EndLon = toLon
                    });
                    itin.ChangesCount = 1;
                    itin.TotalMinutes = walk1Min + b1 + 4 + b2;
                    itin.DepartTimeStr = t0.ToString("h:mm tt", CultureInfo.InvariantCulture);
                    itin.ArriveTimeStr = t4.ToString("h:mm tt", CultureInfo.InvariantCulture);
                }
                else
                {
                    DateTime t2 = t1.AddMinutes(bus1Min);
                    itin.Legs.Add(new TransitLeg
                    {
                        Mode = "bus",
                        LineNumber = lines1[k],
                        Headsign = string.IsNullOrWhiteSpace(toName) ? "Destination" : toName.Split(',')[0].Trim().ToUpperInvariant(),
                        ColorHex = "#B46EAD",
                        FromStop = itin.Legs[0].ToStop,
                        ToStop = string.IsNullOrWhiteSpace(toName) ? "Destination" : toName,
                        DepartTime = t1.ToString("h:mm tt", CultureInfo.InvariantCulture),
                        ArriveTime = t2.ToString("h:mm tt", CultureInfo.InvariantCulture),
                        DurationMinutes = bus1Min,
                        DistanceMeters = totalDistM - walk1M,
                        StartLat = midLat,
                        StartLon = midLon,
                        EndLat = toLat,
                        EndLon = toLon
                    });
                    itin.ChangesCount = 0;
                    itin.TotalMinutes = walk1Min + bus1Min;
                    itin.DepartTimeStr = t0.ToString("h:mm tt", CultureInfo.InvariantCulture);
                    itin.ArriveTimeStr = t2.ToString("h:mm tt", CultureInfo.InvariantCulture);
                }
                results.Add(itin);
            }
            return results;
        }
    }
}