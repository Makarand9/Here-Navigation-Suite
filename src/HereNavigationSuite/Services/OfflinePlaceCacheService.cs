using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using HereNavigationSuite.Core;
using Windows.Data.Json;
using Windows.Storage;

namespace HereNavigationSuite.Services
{
    /// <summary>
    /// Persistent local Places Index (up to 500 visited/searched/saved places)
    /// so HERE Maps & Drive+ search work instantaneously even in 100% Airplane Mode / Lumia 1020.
    /// </summary>
    public static class OfflinePlaceCacheService
    {
        private const string CacheFileName = "offline_places_index.json";
        private const int MaxEntries = 500;
        private static readonly List<PlaceResult> _cache = new List<PlaceResult>();
        private static bool _loaded = false;
        private static bool _saving = false;

        public static async Task EnsureLoadedAsync()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                var item = await ApplicationData.Current.LocalFolder.TryGetItemAsync(CacheFileName);
                var file = item as StorageFile;
                if (file == null) return;
                string txt = await FileIO.ReadTextAsync(file);
                JsonArray arr;
                if (!JsonArray.TryParse(txt, out arr)) return;
                lock (_cache)
                {
                    _cache.Clear();
                    for (uint i = 0; i < arr.Count && _cache.Count < MaxEntries; i++)
                    {
                        var o = arr.GetObjectAt(i);
                        string title = o.ContainsKey("t") ? o.GetNamedString("t", "") : "";
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        _cache.Add(new PlaceResult
                        {
                            Title = title,
                            Address = o.ContainsKey("a") ? o.GetNamedString("a", "") : "",
                            Category = o.ContainsKey("c") ? o.GetNamedString("c", "Cached") : "Cached",
                            Lat = o.ContainsKey("lat") ? o.GetNamedNumber("lat", 0) : 0,
                            Lon = o.ContainsKey("lon") ? o.GetNamedNumber("lon", 0) : 0
                        });
                    }
                }
                DiagLog.Info("OFFLINE_POI", "Loaded " + _cache.Count + " cached offline places.");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("OFFLINE_POI", "Load failed: " + ex.Message);
            }
        }

        public static void RecordPlace(PlaceResult p)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Title)) return;
            if (Math.Abs(p.Lat) < 0.001 && Math.Abs(p.Lon) < 0.001) return;
            bool changed = false;
            lock (_cache)
            {
                for (int i = 0; i < _cache.Count; i++)
                {
                    if (string.Equals(_cache[i].Title, p.Title, StringComparison.OrdinalIgnoreCase)
                        && Math.Abs(_cache[i].Lat - p.Lat) < 0.002
                        && Math.Abs(_cache[i].Lon - p.Lon) < 0.002)
                    {
                        return;
                    }
                }
                _cache.Insert(0, new PlaceResult
                {
                    Title = p.Title,
                    Address = p.Address ?? "",
                    Category = p.Category ?? "Saved",
                    Lat = p.Lat,
                    Lon = p.Lon
                });
                if (_cache.Count > MaxEntries) _cache.RemoveRange(MaxEntries, _cache.Count - MaxEntries);
                changed = true;
            }
            if (changed) { var _ = SaveDebouncedAsync(); }
        }

        public static void RecordPlaces(List<PlaceResult> list)
        {
            if (list == null || list.Count == 0) return;
            int added = 0;
            lock (_cache)
            {
                for (int k = 0; k < list.Count && k < 12; k++)
                {
                    var p = list[k];
                    if (p == null || string.IsNullOrWhiteSpace(p.Title)) continue;
                    if (Math.Abs(p.Lat) < 0.001 && Math.Abs(p.Lon) < 0.001) continue;
                    bool dup = false;
                    for (int i = 0; i < _cache.Count; i++)
                    {
                        if (string.Equals(_cache[i].Title, p.Title, StringComparison.OrdinalIgnoreCase)
                            && Math.Abs(_cache[i].Lat - p.Lat) < 0.002
                            && Math.Abs(_cache[i].Lon - p.Lon) < 0.002)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (!dup)
                    {
                        _cache.Insert(0, new PlaceResult
                        {
                            Title = p.Title,
                            Address = p.Address ?? "",
                            Category = p.Category ?? "Cached",
                            Lat = p.Lat,
                            Lon = p.Lon
                        });
                        added++;
                    }
                }
                if (_cache.Count > MaxEntries) _cache.RemoveRange(MaxEntries, _cache.Count - MaxEntries);
            }
            if (added > 0) { var _ = SaveDebouncedAsync(); }
        }

        public static List<PlaceResult> SearchCached(string query, double refLat, double refLon, int max = 12)
        {
            var res = new List<PlaceResult>();
            if (string.IsNullOrWhiteSpace(query)) return res;
            string q = query.Trim().ToLowerInvariant();
            lock (_cache)
            {
                for (int i = 0; i < _cache.Count; i++)
                {
                    var p = _cache[i];
                    bool hit = (p.Title != null && p.Title.ToLowerInvariant().Contains(q))
                            || (p.Address != null && p.Address.ToLowerInvariant().Contains(q))
                            || (p.Category != null && p.Category.ToLowerInvariant().Contains(q));
                    if (hit)
                    {
                        res.Add(new PlaceResult
                        {
                            Title = p.Title,
                            Address = p.Address,
                            Category = p.Category,
                            Lat = p.Lat,
                            Lon = p.Lon
                        });
                        if (res.Count >= max) break;
                    }
                }
            }
            return res;
        }

        public static int GetCount()
        {
            lock (_cache) { return _cache.Count; }
        }

        private static async Task SaveDebouncedAsync()
        {
            if (_saving) return;
            _saving = true;
            try
            {
                await Task.Delay(1200);
                var arr = new JsonArray();
                lock (_cache)
                {
                    for (int i = 0; i < _cache.Count; i++)
                    {
                        var p = _cache[i];
                        var o = new JsonObject();
                        o.SetNamedValue("t", JsonValue.CreateStringValue(p.Title ?? ""));
                        o.SetNamedValue("a", JsonValue.CreateStringValue(p.Address ?? ""));
                        o.SetNamedValue("c", JsonValue.CreateStringValue(p.Category ?? ""));
                        o.SetNamedValue("lat", JsonValue.CreateNumberValue(p.Lat));
                        o.SetNamedValue("lon", JsonValue.CreateNumberValue(p.Lon));
                        arr.Add(o);
                    }
                }
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(CacheFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, arr.Stringify());
            }
            catch (Exception ex)
            {
                DiagLog.Warn("OFFLINE_POI", "Save failed: " + ex.Message);
            }
            finally
            {
                _saving = false;
            }
        }
    }
}
