using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(12);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.2");
            return c;
        }

        public static string BuildTileUrl(int z, int x, int y, string style)
        {
            string provider = AppSettings.MapProvider;
            string lang = AppSettings.PreferredLanguage;

            // 1. HERE Raster Tile v3 when API key is configured & under 85% monthly safety cap
            if (provider == "HERE_V3" && !string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Tiles"))
            {
                string hStyle = "explore.day";
                if (style == "night") hStyle = "explore.night";
                else if (style == "satellite") hStyle = "explore.satellite.day";
                else if (AppSettings.ShowTraffic) hStyle = "explore.day";
                return string.Format(CultureInfo.InvariantCulture,
                    "https://maps.hereapi.com/v3/base/mc/{0}/{1}/{2}/png8?style={3}&lang={4}&apiKey={5}",
                    z, x, y, hStyle, Uri.EscapeDataString(lang), Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
            }

            // 2. TomTom Free Tier when selected & key present
            if (provider == "TOMTOM" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                string tStyle = style == "night" ? "night" : "main";
                return string.Format(CultureInfo.InvariantCulture,
                    "https://api.tomtom.com/map/1/tile/basic/{0}/{1}/{2}/{3}.png?key={4}",
                    tStyle, z, x, y, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));
            }

            // 3. Satellite zero-key fallback (Esri World Imagery — note {z}/{y}/{x})
            if (style == "satellite")
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{0}/{2}/{1}",
                    z, x, y);
            }

            // 4. Night zero-key fallback (Carto Dark)
            if (style == "night")
            {
                string darkLayer = AppSettings.ShowStreetLabels ? "dark_all" : "dark_nolabels";
                return string.Format(CultureInfo.InvariantCulture,
                    "https://a.basemaps.cartocdn.com/{0}/{1}/{2}/{3}.png", darkLayer, z, x, y);
            }

            // 5. Custom URL
            if (provider == "CUSTOM" && !string.IsNullOrWhiteSpace(AppSettings.CustomTileUrl))
            {
                return AppSettings.CustomTileUrl
                    .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
                    .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
                    .Replace("{y}", y.ToString(CultureInfo.InvariantCulture));
            }

            // 6. Standard OpenStreetMap
            if (provider == "OSM")
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://tile.openstreetmap.org/{0}/{1}/{2}.png", z, x, y);
            }

            // 7. Default Zero-Key English Map (Carto Voyager — warm HERE-like palette, crisp labels, W10M TLS trusted)
            string voyagerLayer = AppSettings.ShowStreetLabels ? "voyager" : "voyager_nolabels";
            return string.Format(CultureInfo.InvariantCulture,
                "https://a.basemaps.cartocdn.com/rastertiles/{0}/{1}/{2}/{3}.png", voyagerLayer, z, x, y);
        }

        private static string GetCacheKey(int z, int x, int y, string style)
        {
            string lbl = AppSettings.ShowStreetLabels ? "L1" : "L0";
            return string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}_{3}_{4}_{5}",
                AppSettings.MapProvider, style, lbl, z, x, y);
        }

        public static BitmapImage TryGetMemoryTile(int z, int x, int y, string style)
        {
            string key = GetCacheKey(z, x, y, style);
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

        public static async Task<BitmapImage> GetTileImageAsync(int z, int x, int y, string style)
        {
            string key = GetCacheKey(z, x, y, style);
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
                PutMemoryTile(key, bmp);
                return bmp;
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Decode failed " + z + "/" + x + "/" + y + ": " + ex.Message);
                return null;
            }
        }

        public static async Task<byte[]> GetRawTileBytesAsync(int z, int x, int y, string style, bool cacheOnly)
        {
            string fileName = GetCacheKey(z, x, y, style) + ".png";
            StorageFolder folder = await GetTilesFolderAsync();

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

            if (cacheOnly) return null;

            string url = BuildTileUrl(z, x, y, style);
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(url);
                if (bytes != null && bytes.Length > 64)
                {
                    if (AppSettings.MapProvider == "HERE_V3" && !string.IsNullOrWhiteSpace(AppSettings.HereApiKey))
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
                DiagLog.Warn("TILE", string.Format("Tile {0}/{1}/{2} failed ({3}): {4}", z, x, y, AppSettings.MapProvider, detail));
            }
            return null;
        }

        private static async Task WriteAtomicAsync(StorageFolder folder, string finalName, byte[] data)
        {
            try
            {
                string tmpName = finalName + ".tmp";
                StorageFile tmp = await folder.CreateFileAsync(tmpName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(tmp, data);
                await tmp.RenameAsync(finalName, NameCollisionOption.ReplaceExisting);
            }
            catch { }
        }

        public static async Task<Tuple<int, long>> GetCacheStatsAsync()
        {
            StorageFolder folder = await GetTilesFolderAsync();
            var files = await folder.GetFilesAsync();
            long totalBytes = 0;
            int count = 0;
            foreach (StorageFile f in files)
            {
                if (f.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    var props = await f.GetBasicPropertiesAsync();
                    totalBytes += (long)props.Size;
                    count++;
                }
            }
            return Tuple.Create(count, totalBytes);
        }

        public static async Task ClearCacheAsync()
        {
            ClearMemoryCache();
            StorageFolder folder = await GetTilesFolderAsync();
            var files = await folder.GetFilesAsync();
            foreach (StorageFile f in files)
            {
                try { await f.DeleteAsync(); } catch { }
            }
            DiagLog.Info("CACHE", "Cleared all cached raw PNG tiles.");
        }

        private static async Task<StorageFolder> GetTilesFolderAsync()
        {
            return await ApplicationData.Current.LocalFolder.CreateFolderAsync("tile_cache", CreationCollisionOption.OpenIfExists);
        }
    }
}
