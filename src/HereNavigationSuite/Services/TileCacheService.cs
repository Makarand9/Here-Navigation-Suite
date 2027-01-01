using System;
using System.IO;
using System.Net.Http;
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

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(12);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/0.1");
            return c;
        }

        public static string BuildTileUrl(int z, int x, int y, out string effectiveProvider)
        {
            string provider = AppSettings.ActiveProvider;
            string style = AppSettings.MapStyle;

            // Enforce 85% monthly HERE quota cap -> seamless fallback to Carto English / OSM
            if (provider == "HERE_V3")
            {
                if (string.IsNullOrWhiteSpace(AppSettings.HereApiKey) || !AppSettings.CanConsumeQuota("Tile"))
                {
                    effectiveProvider = "CARTO_EN";
                }
                else
                {
                    effectiveProvider = "HERE_V3";
                    string hereStyle = "explore.day";
                    if (style == "night") hereStyle = "explore.night";
                    else if (style == "satellite") hereStyle = "satellite.day";
                    return string.Format(
                        "https://maps.hereapi.com/v3/base/mc/{0}/{1}/{2}/png?style={3}&lang=en&apiKey={4}",
                        z, x, y, hereStyle, Uri.EscapeDataString(AppSettings.HereApiKey.Trim()));
                }
            }
            else
            {
                effectiveProvider = provider;
            }

            if (effectiveProvider == "TOMTOM" && !string.IsNullOrWhiteSpace(AppSettings.TomTomApiKey))
            {
                string ttStyle = (style == "night") ? "night" : "main";
                return string.Format(
                    "https://api.tomtom.com/map/1/tile/basic/{0}/{1}/{2}/{3}.png?key={4}",
                    ttStyle, z, x, y, Uri.EscapeDataString(AppSettings.TomTomApiKey.Trim()));
            }

            if (effectiveProvider == "CUSTOM" && !string.IsNullOrWhiteSpace(AppSettings.CustomTileUrl))
            {
                return AppSettings.CustomTileUrl
                    .Replace("{z}", z.ToString())
                    .Replace("{x}", x.ToString())
                    .Replace("{y}", y.ToString());
            }

            if (effectiveProvider == "OSM")
            {
                return string.Format("https://tile.openstreetmap.org/{0}/{1}/{2}.png", z, x, y);
            }

            // Default clean English fallback: Carto Voyager / Dark Matter
            string carto = (style == "night") ? "dark_all" : "rastertiles/voyager";
            return string.Format("https://a.basemaps.cartocdn.com/{0}/{1}/{2}.png", carto, z, x, y);
        }

        public static async Task<byte[]> GetOrFetchRawPngAsync(int z, int x, int y, bool allowNetwork = true)
        {
            string effectiveProvider;
            string url = BuildTileUrl(z, x, y, out effectiveProvider);
            string fileName = string.Format("{0}_{1}_{2}_{3}_{4}.png", effectiveProvider, AppSettings.MapStyle, z, x, y);

            StorageFolder cacheFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                "TileCache", CreationCollisionOption.OpenIfExists);

            // 1. Check Zero-Bloat Raw PNG Cache on disk first
            IStorageItem existing = await cacheFolder.TryGetItemAsync(fileName);
            if (existing is StorageFile)
            {
                IBuffer buf = await FileIO.ReadBufferAsync((StorageFile)existing);
                byte[] cached = new byte[buf.Length];
                DataReader.FromBuffer(buf).ReadBytes(cached);
                if (cached.Length > 100) return cached;
            }

            if (!allowNetwork) return null;

            // 2. Fetch raw compressed PNG bytes directly (15-45 KB/tile, NEVER Bgra8!)
            try
            {
                byte[] rawPng = await Http.GetByteArrayAsync(url);
                if (rawPng != null && rawPng.Length > 100)
                {
                    if (effectiveProvider == "HERE_V3")
                    {
                        AppSettings.IncrementQuota("Tile", 1);
                    }
                    // Atomic write to .tmp then rename so cache never corrupts
                    StorageFile tmp = await cacheFolder.CreateFileAsync(fileName + ".tmp", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteBytesAsync(tmp, rawPng);
                    await tmp.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
                    return rawPng;
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", string.Format("Tile {0}/{1}/{2} failed: {3}", z, x, y, ex.Message));
            }
            return null;
        }

        public static async Task<BitmapImage> DecodeToBitmapAsync(byte[] rawPng)
        {
            if (rawPng == null || rawPng.Length == 0) return null;
            using (var ms = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(ms.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(rawPng);
                    await writer.StoreAsync();
                    writer.DetachStream();
                }
                ms.Seek(0);
                var bmp = new BitmapImage();
                await bmp.SetSourceAsync(ms);
                return bmp;
            }
        }

        public static async Task<Tuple<int, double>> GetCacheStatsAsync()
        {
            try
            {
                StorageFolder cacheFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                    "TileCache", CreationCollisionOption.OpenIfExists);
                var files = await cacheFolder.GetFilesAsync();
                ulong totalBytes = 0;
                foreach (var f in files)
                {
                    var p = await f.GetBasicPropertiesAsync();
                    totalBytes += p.Size;
                }
                return Tuple.Create(files.Count, totalBytes / (1024.0 * 1024.0));
            }
            catch
            {
                return Tuple.Create(0, 0.0);
            }
        }

        public static async Task ClearCacheAsync()
        {
            try
            {
                StorageFolder cacheFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync(
                    "TileCache", CreationCollisionOption.OpenIfExists);
                var files = await cacheFolder.GetFilesAsync();
                foreach (var f in files)
                {
                    await f.DeleteAsync();
                }
                DiagLog.Info("OFFLINE", "Cleared all cached tiles.");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("OFFLINE", "ClearCache error: " + ex.Message);
            }
        }
    }
}
