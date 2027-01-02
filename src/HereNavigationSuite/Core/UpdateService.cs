using System;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Data.Json;
using Windows.System;

namespace HereNavigationSuite.Core
{
    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool UpdateAvailable { get; set; }
        public string LatestVersion { get; set; }
        public string DownloadUrl { get; set; }
        public string Notes { get; set; }
        public string Message { get; set; }
    }

    public static class UpdateService
    {
        public const string CurrentVersion = "0.0.20";
        public const string VersionJsonUrl =
            "https://github.com/Makarand9/HERE-Navigation-Suite/releases/latest/download/version.json";

        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient();
            c.Timeout = TimeSpan.FromSeconds(15);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HERE-Navigation-Suite-W10M/" + CurrentVersion);
            return c;
        }

        public static async Task<UpdateCheckResult> CheckForUpdatesAsync()
        {
            var res = new UpdateCheckResult();
            try
            {
                DiagLog.Info("UPDATER", "Fetching " + VersionJsonUrl);
                string json = await Client.GetStringAsync(VersionJsonUrl);
                JsonObject obj = JsonObject.Parse(json);
                string latest = obj.GetNamedString("version", CurrentVersion).Trim().TrimStart('v', 'V');
                string url = obj.GetNamedString("downloadUrl", "").Trim();
                string notes = obj.GetNamedString("notes", "");

                res.Success = true;
                res.LatestVersion = latest;
                res.DownloadUrl = url;
                res.Notes = notes;
                res.UpdateAvailable = (!string.Equals(latest, CurrentVersion, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(url));
                res.Message = res.UpdateAvailable
                    ? ("Update available: v" + latest + " — opening download in Edge...")
                    : ("You are on the latest version (v" + CurrentVersion + ").");
                DiagLog.Info("UPDATER", res.Message);
            }
            catch (Exception ex)
            {
                string detail = ex.InnerException != null ? (ex.Message + " | " + ex.InnerException.Message) : ex.Message;
                res.Success = false;
                res.Message = "Update check failed: " + detail;
                DiagLog.Warn("UPDATER", res.Message);
            }
            return res;
        }

        public static async Task OpenDownloadAsync(string url)
        {
            if (!string.IsNullOrEmpty(url))
            {
                await Launcher.LaunchUriAsync(new Uri(url));
            }
        }
    }
}
