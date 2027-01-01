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
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.3");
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

            // 3. Carto Zero-Key English — supports day (voyager) & night (dark_all); satellite uses Esri while keeping provider=CARTO_EN
            if (provider == "CARTO_EN")
            {
                if (style == "satellite")
                {
                    return string.Format(CultureInfo.InvariantCulture,
                        "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{0}/{2}/{1}",
                        z, x, y);
                }
                if (style == "night")
                {
                    string darkLayer = AppSettings.ShowStreetLabels ? "dark_all" : "dark_nolabels";
                    return string.Format(CultureInfo.InvariantCulture,
                        "https://a.basemaps.cartocdn.com/{0}/{1}/{2}/{3}.png", darkLayer, z, x, y);
                }
                string voyagerLayer = AppSettings.ShowStreetLabels ? "voyager" : "voyager_nolabels";
                return string.Format(CultureInfo.InvariantCulture,
                    "https://a.basemaps.cartocdn.com/rastertiles/{0}/{1}/{2}/{3}.png", voyagerLayer, z, x, y);
            }

            // 4. Custom URL
            if (provider == "CUSTOM" && !string.IsNullOrWhiteSpace(AppSettings.CustomTileUrl))
            {
                return AppSettings.CustomTileUrl
                    .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
                    .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
                    .Replace("{y}", y.ToString(CultureInfo.InvariantCulture));
            }

            // 5. OpenStreetMap (Default) — stays on OSM for day & night (UI applies dark tint for night); satellite uses Esri without changing provider
            if (style == "satellite")
            {
                return string.Format(CultureInfo.InvariantCulture,
                    "https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{0}/{2}/{1}",
                    z, x, y);
            }
            return string.Format(CultureInfo.InvariantCulture,
                "https://tile.openstreetmap.org/{0}/{1}/{2}.png", z, x, y);
        }

        private static string GetCacheKey(int z, int x, int y, string style, string providerOverride = null)
        {
            string provider = string.IsNullOrEmpty(providerOverride) ? AppSettings.MapProvider : providerOverride;
            string lbl = AppSettings.ShowStreetLabels ? "L1" : "L0";
            return string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}_{3}_{4}_{5}",
                provider, style, lbl, z, x, y);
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
                    DiagLog.Warn("TILE", string.Format("Provider {0} failed ({1}) — using OSM fallback for this session until provider/key is updated.", activeProvider, detail));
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
                    catch { }
                }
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
