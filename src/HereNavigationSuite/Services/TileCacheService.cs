using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public static class TileCacheService
    {
        private static readonly HttpClient Http = CreateClient();
        private static readonly Dictionary<string, ImageSource> MemCache = new Dictionary<string, ImageSource>();
        private static readonly LinkedList<string> MemLru = new LinkedList<string>();
        private static readonly HashSet<string> FailedProvidersThisSession = new HashSet<string>();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(12);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.0.8");
            return c;
        }

        public static void TrimMemoryCache()
        {
            int before = MemCache.Count;
            int target = Math.Max(8, before / 2);
            while (MemLru.Count > target)
            {
                string oldest = MemLru.First.Value;
                MemLru.RemoveFirst();
                MemCache.Remove(oldest);
            }
            DiagLog.Info("RAM", "TrimMemoryCache evicted " + (before - MemCache.Count) + " tiles (" + MemCache.Count + " retained).");
        }

        public static void ResetProviderFailures()
        {
            FailedProvidersThisSession.Clear();
        }

        private static bool NeedsSoftwareNightLut(string style, string provider)
        {
            if (style != "night") return false;
            string feat = AppSettings.MapFeature;
            // Feature layers (MemoMaps / OpenTopoMap) are light-only tiles, so always invert in night mode
            if (feat == "transit" || feat == "pedestrian") return true;
            // HERE v3 and TomTom serve native dark night tiles when their API keys are active
            if (provider == "HERE_V3" && !string.IsNullOrWhiteSpace(AppSettings.HereApiKey) && AppSettings.CanConsumeQuota("Tiles"))
                return false;
            if (provider == "TOMTOM" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
                return false;
            // OSM, ESRI_EN, CARTO_EN, CUSTOM -> apply real per-pixel Dark Night LUT!
            return true;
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
                        "https://server.arcgisonline.com/ArcGIS/rest/services/World_Street_Map/MapServer/tile/{0}/{2}/{1}", z, x, y);
                }
                if (feat == "topo")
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
            string feat = (style != "satellite" && (AppSettings.MapFeature == "transit" || AppSettings.MapFeature == "pedestrian" || AppSettings.MapFeature == "topo"))
                ? AppSettings.MapFeature : "std";
            return string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}_{3}_{4}_{5}_{6}",
                provider, style, feat, lbl, z, x, y);
        }

        public static ImageSource TryGetMemoryTile(int z, int x, int y, string style)
        {
            string effective = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
            string key = GetCacheKey(z, x, y, style, effective);
            ImageSource img;
            if (MemCache.TryGetValue(key, out img))
            {
                return img;
            }
            return null;
        }

        private static void PutMemoryTile(string key, ImageSource img)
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

        public static async Task<ImageSource> GetOverlayTileImageAsync(int z, int x, int y, string overlayKind)
        {
            string url = BuildOverlayTileUrl(z, x, y, overlayKind);
            if (string.IsNullOrEmpty(url)) return null;

            string key = string.Format(CultureInfo.InvariantCulture, "OV_{0}_{1}_{2}_{3}", overlayKind, z, x, y);
            ImageSource memImg;
            if (MemCache.TryGetValue(key, out memImg)) return memImg;

            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(url);
                if (bytes == null || bytes.Length < 64) return null;
                var bmp = new BitmapImage { DecodePixelWidth = 256 };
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

        /// <summary>
        /// Real per-pixel Dark Night LUT inversion (100% W10M 10586 compatible).
        /// Converts bright OSM/Esri/Topo tiles into deep Nokia midnight (#0E1624) with glowing
        /// cyan/blue roads and crisp white-silver street labels.
        /// </summary>
        private static async Task<ImageSource> DecodeWithNightLutAsync(byte[] imageBytes)
        {
            using (var ras = new InMemoryRandomAccessStream())
            {
                await ras.WriteAsync(imageBytes.AsBuffer());
                ras.Seek(0);
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(ras);
                uint w = decoder.PixelWidth;
                uint h = decoder.PixelHeight;
                if (w == 0 || h == 0) return null;

                PixelDataProvider px = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    new BitmapTransform(),
                    ExifOrientationMode.IgnoreExifOrientation,
                    ColorManagementMode.DoNotColorManage);

                byte[] bgra = px.DetachPixelData();
                for (int i = 0; i < bgra.Length; i += 4)
                {
                    int b = bgra[i];
                    int g = bgra[i + 1];
                    int r = bgra[i + 2];

                    int invR = 255 - r;
                    int invG = 255 - g;
                    int invB = 255 - b;

                    // Cool Nokia midnight-navy palette:
                    // Bright land (~242) -> deep midnight (#0E1624)
                    // Dark labels (~30) -> crisp ice-white (#DCE6F4)
                    // Highways/roads -> glowing cyan-blue/steel accents
                    int nr = (int)(invR * 0.84 + 8);
                    int ng = (int)(invG * 0.90 + 14);
                    int nb = (int)(invB * 1.04 + 22);

                    if (nr < 0) nr = 0; else if (nr > 255) nr = 255;
                    if (ng < 0) ng = 0; else if (ng > 255) ng = 255;
                    if (nb < 0) nb = 0; else if (nb > 255) nb = 255;

                    bgra[i] = (byte)nb;
                    bgra[i + 1] = (byte)ng;
                    bgra[i + 2] = (byte)nr;
                }

                var wb = new WriteableBitmap((int)w, (int)h);
                using (Stream s = wb.PixelBuffer.AsStream())
                {
                    await s.WriteAsync(bgra, 0, bgra.Length);
                }
                wb.Invalidate();
                return wb;
            }
        }

        public static async Task<ImageSource> GetTileImageAsync(int z, int x, int y, string style)
        {
            string effective = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
            string key = GetCacheKey(z, x, y, style, effective);
            ImageSource memImg;
            if (MemCache.TryGetValue(key, out memImg))
            {
                return memImg;
            }

            byte[] pngBytes = await GetRawTileBytesAsync(z, x, y, style, false);
            if (pngBytes == null || pngBytes.Length < 64) return null;

            string finalProvider = FailedProvidersThisSession.Contains(AppSettings.MapProvider) ? "OSM" : AppSettings.MapProvider;
            try
            {
                ImageSource decoded;
                if (NeedsSoftwareNightLut(style, finalProvider))
                {
                    decoded = await DecodeWithNightLutAsync(pngBytes);
                }
                else
                {
                    var bmp = new BitmapImage { DecodePixelWidth = 256 };
                    using (var ras = new InMemoryRandomAccessStream())
                    {
                        await ras.WriteAsync(pngBytes.AsBuffer());
                        ras.Seek(0);
                        await bmp.SetSourceAsync(ras);
                    }
                    decoded = bmp;
                }

                if (decoded != null)
                {
                    PutMemoryTile(GetCacheKey(z, x, y, style, finalProvider), decoded);
                }
                return decoded;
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
            // For software night LUT providers, reuse day cached bytes on disk so night mode works offline too!
            string diskStyle = NeedsSoftwareNightLut(style, activeProvider) ? "day" : style;
            string fileName = GetCacheKey(z, x, y, diskStyle, activeProvider) + ".png";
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
                    string fbDiskStyle = NeedsSoftwareNightLut(style, "OSM") ? "day" : style;
                    string fbFile = GetCacheKey(z, x, y, fbDiskStyle, "OSM") + ".png";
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
