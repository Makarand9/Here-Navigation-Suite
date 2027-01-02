using System;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;

namespace HereNavigationSuite.Core
{
    public static class MemoryAndBatteryGuard
    {
        public const ulong MinFreeStorageBytes = 500UL * 1024UL * 1024UL; // 500 MB safety floor
        public static bool IsLowMemoryPressure { get; private set; }
        public static int RecommendedInMemoryTileCap { get; private set; }
        public static event Action MemoryPressureTriggered;

        public static void Initialize()
        {
            RecommendedInMemoryTileCap = 64;
            try
            {
                ulong limitMb = MemoryManager.AppMemoryUsageLimit / (1024UL * 1024UL);
                if (limitMb <= 250)
                {
                    RecommendedInMemoryTileCap = 24;
                }
                else if (limitMb <= 450)
                {
                    RecommendedInMemoryTileCap = 40;
                }
                else
                {
                    RecommendedInMemoryTileCap = 96;
                }

                MemoryManager.AppMemoryUsageIncreased += (s, e) =>
                {
                    var level = MemoryManager.AppMemoryUsageLevel;
                    if (level == AppMemoryUsageLevel.High || level == AppMemoryUsageLevel.OverLimit)
                    {
                        IsLowMemoryPressure = true;
                        DiagLog.Warn("RAM", "High memory pressure (" + level + ") — trimming tile cache.");
                        Action cb = MemoryPressureTriggered;
                        if (cb != null) cb();
                    }
                };
                MemoryManager.AppMemoryUsageDecreased += (s, e) =>
                {
                    if (MemoryManager.AppMemoryUsageLevel == AppMemoryUsageLevel.Low ||
                        MemoryManager.AppMemoryUsageLevel == AppMemoryUsageLevel.Medium)
                    {
                        IsLowMemoryPressure = false;
                    }
                };
                DiagLog.Info("RAM", "Memory watchdog ready. App limit: " + limitMb + " MB, tile cap: " + RecommendedInMemoryTileCap);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("RAM", "MemoryManager init warning: " + ex.Message);
            }
        }

        public static string GetRamSummary()
        {
            try
            {
                ulong usedMb = MemoryManager.AppMemoryUsage / (1024UL * 1024UL);
                ulong limitMb = MemoryManager.AppMemoryUsageLimit / (1024UL * 1024UL);
                return string.Format("{0} MB / {1} MB ({2})", usedMb, limitMb, MemoryManager.AppMemoryUsageLevel);
            }
            catch
            {
                return "N/A";
            }
        }

        public static async Task<ulong> GetFreeStorageBytesAsync()
        {
            try
            {
                var props = await ApplicationData.Current.LocalFolder.Properties.RetrievePropertiesAsync(
                    new string[] { "System.FreeSpace" });
                object val;
                if (props.TryGetValue("System.FreeSpace", out val) && val is ulong)
                {
                    return (ulong)val;
                }
            }
            catch { }
            return ulong.MaxValue;
        }

        public static async Task<bool> HasSafeStorageForDownloadAsync(ulong estimatedBytes)
        {
            ulong free = await GetFreeStorageBytesAsync();
            if (free == ulong.MaxValue) return true;
            return free > (estimatedBytes + MinFreeStorageBytes);
        }
    }
}
