using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media.Imaging;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public static class TileCacheService
    {
        private static readonly HttpClient Http = CreateClient();
        private static readonly Dictionary<string, BitmapImage> MemCache = new Dictionary<string, BitmapImage>();
        private static readonly LinkedList<string> MemLru = new LinkedList<string>();
        private static readonly HashSet<string> FailedProvidersThisSession = new HashSet<string>();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(12);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.5");
            return c;
        }

        public static void ResetProviderFailures()
        {
            FailedProvidersThisSession.Clear();
        }

        public static string BuildTileUrl(int z, int x, int y, string style, string providerOverride = null)
        {
            string provider = string.IsNullOrEmpty(providerOverride) ? AppSettings.MapProvider : providerOverride;
            string lang = AppSettings.PreferredLanguage;
            string feat = AppSettings.MapFeature;

            // Feature-layer base map overrides (when not in satellite mode)
            if (style != "satellite")
            {
                if (feat == "transit")
                {
                    return string.Format(CultureInfo.InvariantCulture,
                        "https://tileserver.memomaps.de/tilegen/{0}/{1}/{2}.png", z, x, y);
                }
                if (feat == "pedestrian")
                {
                    return string.Format(CultureInfo.InvariantCulture,
                        "https://a.tile.opentopomap.org/{0}/{1}/{2}.png", z, x, y);
                }
            }

            // 1. HERE Raster Tile v3 — supports day, satellite, night natively
            if (provider == "HERE_V3" && !string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Tiles"))
            {
                string hStyle = "explore.day";
                if (style == "night") hStyle = "explore.night";
                else if (style == "satellite") hStyle = "explore.satellite.day";
                return string.Format(CultureInfo.InvariantCulture,
                    "https://maps.hereapi.com/v3/base/mc/{0}/{1}/{2}/png8?style={3}&lang={4}&apiKey={5}",
                    z, x, y, hStyle, Uri.EscapeDataString(lang), Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
            }

            // 2. TomTom Free Tier — supports day, satellite, night natively
            if (provider == "TOMTOM" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                if (style == "satellite")
                {
                    return string.Format(CultureInfo.InvariantCulture,
                        "https://api.tomtom.com/map/1/tile/sat/main/{0}/{1}/{2}.jpg?key={3}",
                        z, x, y, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));
                }
                string tStyle = style == "night" ? "night" : "main";
                return string.Format(CultureInfo.InvariantCulture,
                    "https://api.tomtom.com/map/1/tile/basic/{0}/{1}/{2}/{3}.png?key={4}",
                    tStyle, z, x, y, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));
            }

            // 3. Esri EN (Free, zero-key, 100% W10M TLS 1.2 reliable English street map; also handles legacy CARTO_EN)
            if (provider == "CARTO_EN" || provider == "ESRI_EN")
            {
                if (style == "satellite")
                {
                    return string.Format(CultureInfo.InvariantCulture,
                        "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{0}/{2}/{1}",
                        z, x, y);
                }
                return string.Format(CultureInfo.InvariantCulture,
                    "https://server.arcgisonline.com/ArcGIS/rest/services/World_Street_Map/MapServer/tile/{0}/{2}/{1}",
                    z, x, y);
            }

            // 4. Custom URL
            if (provider == "CUSTOM" && !string.IsNullOrWhiteSpace(AppSettings.CustomTileUrl))
            {
                return AppSettings.CustomTileUrl
                    .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
                    .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
                    .Replace("{y}", y.ToString(CultureInfo.InvariantCulture));
            }

            // 5. OpenStreetMap (Default) — satellite uses Esri World_Imagery without changing provider
            if (style == "satellite")
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{0}/{2}/{1}",
                    z, x, y);
            }
            return string.Format(CultureInfo.InvariantCulture,
                "https://tile.openstreetmap.org/{0}/{1}/{2}.png", z, x, y);
        }

        public static string BuildOverlayTileUrl(int z, int x, int y, string overlayKind)
        {
            if (overlayKind == "sat_roads")
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://server.arcgisonline.com/ArcGIS/rest/services/Reference/World_Transportation/MapServer/tile/{0}/{2}/{1}",
                    z, x, y);
            }
            if (overlayKind == "sat_labels")
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://server.arcgisonline.com/ArcGIS/rest/services/Reference/World_Boundaries_and_Places/MapServer/tile/{0}/{2}/{1}",
                    z, x, y);
            }
            if (overlayKind == "traffic" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://api.tomtom.com/traffic/map/4/tile/flow/relative0/{0}/{1}/{2}.png?key={3}",
                    z, x, y, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));
            }
            return null;
        }

        private static string GetCacheKey(int z, int x, int y, string style, string providerOverride = null)
        {
            string provider = string.IsNullOrEmpty(providerOverride) ? AppSettings.MapProvider : providerOverride;
            string lbl = AppSettings.ShowStreetLabels ? "L1" : "L0";
            string feat = (style != "satellite" && (AppSettings.MapFeature == "transit" || AppSettings.MapFeature == "pedestrian"))
                ? AppSettings.MapFeature : "std";
            return string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}_{3}_{4}_{5}_{6}",
                provider, style, feat, lbl, z, x, y);
        }

        public static BitmapImage TryGetMemoryTile(int z, int x, int y, string style)
        {
            string effective = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
            string key = GetCacheKey(z, x, y, style, effective);
            BitmapImage img;
            if (MemCache.TryGetValue(key, out img))
            {
                return img;
            }
            return null;
        }

        private static void PutMemoryTile(string key, BitmapImage img)
        {
            int cap = Math.Max(32, MemoryAndBatteryGuard.RecommendedInMemoryTileCap);
            if (!MemCache.ContainsKey(key))
            {
                MemLru.AddFirst(key);
                while (MemLru.Count > cap)
                {
                    string oldest = MemLru.Last.Value;
                    MemLru.RemoveLast();
                    MemCache.Remove(oldest);
                }
            }
            MemCache[key] = img;
        }

        public static void ClearMemoryCache()
        {
            MemCache.Clear();
            MemLru.Clear();
        }

        public static async Task<BitmapImage> GetOverlayTileImageAsync(int z, int x, int y, string overlayKind)
        {
            string url = BuildOverlayTileUrl(z, x, y, overlayKind);
            if (string.IsNullOrEmpty(url)) return null;

            string key = string.Format(CultureInfo.InvariantCulture, "OV_{0}_{1}_{2}_{3}", overlayKind, z, x, y);
            BitmapImage memImg;
            if (MemCache.TryGetValue(key, out memImg)) return memImg;

            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(url);
                if (bytes == null || bytes.Length < 64) return null;
                var bmp = new BitmapImage();
                using (var ras = new InMemoryRandomAccessStream())
                {
                    await ras.WriteAsync(bytes.AsBuffer());
                    ras.Seek(0);
                    await bmp.SetSourceAsync(ras);
                }
                PutMemoryTile(key, bmp);
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<BitmapImage> GetTileImageAsync(int z, int x, int y, string style)
        {
            string effective = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
            string key = GetCacheKey(z, x, y, style, effective);
            BitmapImage memImg;
            if (MemCache.TryGetValue(key, out memImg))
            {
                return memImg;
            }

            byte[] pngBytes = await GetRawTileBytesAsync(z, x, y, style, false);
            if (pngBytes == null || pngBytes.Length < 64) return null;

            try
            {
                var bmp = new BitmapImage();
                using (var ras = new InMemoryRandomAccessStream())
                {
                    await ras.WriteAsync(pngBytes.AsBuffer());
                    ras.Seek(0);
                    await bmp.SetSourceAsync(ras);
                }
                string finalProvider = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
                PutMemoryTile(GetCacheKey(z, x, y, style, finalProvider), bmp);
                return bmp;
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Decode failed " + z + "/" + x + "/" + y + ": " + ex.Message);
                return null;
            }
        }

        private static async Task<byte[]> TryReadCachedAsync(StorageFolder folder, string fileName)
        {
            try
            {
                IStorageItem existing = await folder.TryGetItemAsync(fileName);
                if (existing is StorageFile)
                {
                    IBuffer buf = await FileIO.ReadBufferAsync((StorageFile)existing);
                    return buf.ToArray();
                }
            }
            catch { }
            return null;
        }

        public static async Task<byte[]> GetRawTileBytesAsync(int z, int x, int y, string style, bool cacheOnly)
        {
            string activeProvider = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
            string fileName = GetCacheKey(z, x, y, style, activeProvider) + ".png";
            StorageFolder folder = await GetTilesFolderAsync();

            byte[] cached = await TryReadCachedAsync(folder, fileName);
            if (cached != null && cached.Length > 64) return cached;

            if (cacheOnly) return null;

            string url = BuildTileUrl(z, x, y, style, activeProvider);
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(url);
                if (bytes != null && bytes.Length > 64)
                {
                    if (activeProvider == "HERE_V3" && !string.IsNullOrWhiteSpace(AppSettings.HereApiKey))
                    {
                        AppSettings.IncrementQuota("Tiles", 1);
                    }
                    if (await MemoryAndBatteryGuard.HasSafeStorageForDownloadAsync(65536))
                    {
                        await WriteAtomicAsync(folder, fileName, bytes);
                    }
                    return bytes;
                }
            }
            catch (Exception ex)
            {
                string detail = ex.InnerException != null ? (ex.Message + " | " + ex.InnerException.Message) : ex.Message;
                if (activeProvider != "OSM" && !FailedProvidersThisSession.Contains(activeProvider))
                {
                    FailedProvidersThisSession.Add(activeProvider);
                    DiagLog.Warn("TILE", string.Format("Provider {0} failed ({1}) — falling back to OSM.", activeProvider, detail));
                }

                if (activeProvider != "OSM")
                {
                    string fbFile = GetCacheKey(z, x, y, style, "OSM") + ".png";
                    byte[] fbCached = await TryReadCachedAsync(folder, fbFile);
                    if (fbCached != null && fbCached.Length > 64) return fbCached;

                    try
                    {
                        string fallbackUrl = BuildTileUrl(z, x, y, style, "OSM");
                        byte[] fbBytes = await Http.GetByteArrayAsync(fallbackUrl);
                        if (fbBytes != null && fbBytes.Length > 64)
                        {
                            if (await MemoryAndBatteryGuard.HasSafeStorageForDownloadAsync(65536))
                            {
                                await WriteAtomicAsync(folder, fbFile, fbBytes);
                            }
                            return fbBytes;
                        }
                    }
                    catch (Exception fbEx)
                    {
                        DiagLog.Warn("TILE", "OSM fallback failed " + z + "/" + x + "/" + y + ": " + fbEx.Message);
                    }
                }
            }
            return null;
        }

        private static async Task<StorageFolder> GetTilesFolderAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync("TilesCache", CreationCollisionOption.OpenIfExists);
        }

        private static async Task WriteAtomicAsync(StorageFolder folder, string fileName, byte[] data)
        {
            try
            {
                StorageFile file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(file, data);
            }
            catch { }
        }

        public static async Task<Tuple<int, long>> GetCacheStatsAsync()
        {
            try
            {
                StorageFolder folder = await GetTilesFolderAsync();
                var files = await folder.GetFilesAsync();
                long total = 0;
                foreach (StorageFile f in files)
                {
                    var props = await f.GetBasicPropertiesAsync();
                    total += (long)props.Size;
                }
                return Tuple.Create(files.Count, total);
            }
            catch
            {
                return Tuple.Create(0, 0L);
            }
        }

        public static async Task ClearCacheAsync()
        {
            ClearMemoryCache();
            try
            {
                StorageFolder folder = await GetTilesFolderAsync();
                var files = await folder.GetFilesAsync();
                foreach (StorageFile f in files)
                {
                    await f.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                DiagLog.Info("CACHE", "Cleared all cached tiles.");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("CACHE", "Clear failed: " + ex.Message);
            }
        }
    }
}
