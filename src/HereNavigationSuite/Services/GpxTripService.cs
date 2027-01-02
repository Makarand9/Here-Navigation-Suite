using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Windows.Storage;
using Windows.Storage.Pickers;
using HereNavigationSuite.Core;

namespace HereNavigationSuite.Services
{
    public class GpxTrackPoint
    {
        public double Lat { get; set; }
        public double Lon { get; set; }
        public double SpeedKmh { get; set; }
        public DateTime TimeUtc { get; set; }
    }

    public class SavedGpxTripInfo
    {
        public string FileName { get; set; }
        public string DisplayTitle { get; set; }
        public double DistanceKm { get; set; }
        public int PointCount { get; set; }
    }

    public static class GpxTripService
    {
        private static readonly List<GpxTrackPoint> _activePoints = new List<GpxTrackPoint>();
        private static DateTime _startUtc;
        private static double _totalDistanceKm = 0.0;
        private static double _maxSpeedKmh = 0.0;

        public static bool IsRecording { get; private set; }
        public static double ActiveDistanceKm { get { return _totalDistanceKm; } }
        public static double ActiveMaxSpeedKmh { get { return _maxSpeedKmh; } }
        public static int ActivePointCount { get { return _activePoints.Count; } }
        public static TimeSpan ActiveDuration { get { return IsRecording ? (DateTime.UtcNow - _startUtc) : TimeSpan.Zero; } }

        public static double ActiveAvgSpeedKmh
        {
            get
            {
                double hours = ActiveDuration.TotalHours;
                return hours > 0.0005 ? (_totalDistanceKm / hours) : 0.0;
            }
        }

        public static void StartRecording()
        {
            _activePoints.Clear();
            _totalDistanceKm = 0.0;
            _maxSpeedKmh = 0.0;
            _startUtc = DateTime.UtcNow;
            IsRecording = true;
            DiagLog.Info("GPX", "Trip recording started at " + _startUtc.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " UTC");
        }

        public static void RecordPoint(double lat, double lon, double speedKmh)
        {
            if (!IsRecording) return;
            if (Math.Abs(lat) < 0.0001 && Math.Abs(lon) < 0.0001) return;

            if (_activePoints.Count > 0)
            {
                GpxTrackPoint prev = _activePoints[_activePoints.Count - 1];
                double segKm = HereApiService.HaversineKm(prev.Lat, prev.Lon, lat, lon);
                if (segKm < 0.004) return; // filter GPS jitter < 4m
                if (segKm < 5.0) _totalDistanceKm += segKm;
            }

            if (speedKmh > _maxSpeedKmh && speedKmh < 320.0) _maxSpeedKmh = speedKmh;

            _activePoints.Add(new GpxTrackPoint
            {
                Lat = lat,
                Lon = lon,
                SpeedKmh = Math.Max(0.0, speedKmh),
                TimeUtc = DateTime.UtcNow
            });
        }

        public static async Task<SavedGpxTripInfo> StopAndSaveAsync()
        {
            IsRecording = false;
            int mins = Math.Max(1, (int)Math.Round((DateTime.UtcNow - _startUtc).TotalMinutes));
            double distKm = Math.Round(_totalDistanceKm, 2);
            double avgKmh = Math.Round(ActiveAvgSpeedKmh, 1);
            int pts = _activePoints.Count;

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string fileName = "HERE_Trip_" + stamp + ".gpx";
            string title = "Trip " + DateTime.Now.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) + " (" + distKm.ToString("F2", CultureInfo.InvariantCulture) + " km)";

            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("GpxTrips", CreationCollisionOption.OpenIfExists);
                StorageFile file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                string gpxXml = BuildGpxXml(title, _activePoints);
                await FileIO.WriteTextAsync(file, gpxXml);
                DiagLog.Info("GPX", "Saved GPX track " + fileName + " (" + pts + " pts, " + distKm.ToString("F2", CultureInfo.InvariantCulture) + " km, avg " + avgKmh.ToString("F1", CultureInfo.InvariantCulture) + " km/h)");

                if (AppSettings.AutoLiveTileCompanion)
                {
                    LiveTileService.UpdateTripSummaryTile(title, distKm, avgKmh, mins);
                }

                return new SavedGpxTripInfo
                {
                    FileName = fileName,
                    DisplayTitle = title,
                    DistanceKm = distKm,
                    PointCount = pts
                };
            }
            catch (Exception ex)
            {
                DiagLog.Error("GPX", "StopAndSaveAsync failed: " + ex.Message);
                return null;
            }
        }

        public static async Task<List<SavedGpxTripInfo>> ListSavedTripsAsync()
        {
            var list = new List<SavedGpxTripInfo>();
            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("GpxTrips", CreationCollisionOption.OpenIfExists);
                IReadOnlyList<StorageFile> files = await folder.GetFilesAsync();
                foreach (StorageFile f in files)
                {
                    if (!f.Name.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase)) continue;
                    string xml = await FileIO.ReadTextAsync(f);
                    List<double[]> pts = ParseGpxCoordinates(xml);
                    double dist = ComputePolylineKm(pts);
                    list.Add(new SavedGpxTripInfo
                    {
                        FileName = f.Name,
                        DisplayTitle = f.Name.Replace("HERE_Trip_", "Trip ").Replace(".gpx", ""),
                        DistanceKm = Math.Round(dist, 2),
                        PointCount = pts.Count
                    });
                }
                list.Sort((a, b) => string.Compare(b.FileName, a.FileName, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                DiagLog.Warn("GPX", "ListSavedTripsAsync: " + ex.Message);
            }
            return list;
        }

        public static async Task<List<double[]>> LoadSavedTripPointsAsync(string fileName)
        {
            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("GpxTrips", CreationCollisionOption.OpenIfExists);
                StorageFile f = await folder.GetFileAsync(fileName);
                string xml = await FileIO.ReadTextAsync(f);
                List<double[]> pts = ParseGpxCoordinates(xml);
                DiagLog.Info("GPX", "Loaded " + pts.Count + " points from " + fileName);
                return pts;
            }
            catch (Exception ex)
            {
                DiagLog.Error("GPX", "LoadSavedTripPointsAsync failed: " + ex.Message);
                return new List<double[]>();
            }
        }

        public static async Task<bool> DeleteSavedTripAsync(string fileName)
        {
            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("GpxTrips", CreationCollisionOption.OpenIfExists);
                StorageFile f = await folder.GetFileAsync(fileName);
                await f.DeleteAsync();
                DiagLog.Info("GPX", "Deleted saved trip " + fileName);
                return true;
            }
            catch (Exception ex)
            {
                DiagLog.Warn("GPX", "DeleteSavedTripAsync: " + ex.Message);
                return false;
            }
        }

        public static async Task<string> ExportTripWithPickerAsync(string fileName)
        {
            try
            {
                StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("GpxTrips", CreationCollisionOption.OpenIfExists);
                StorageFile src = await folder.GetFileAsync(fileName);
                string xml = await FileIO.ReadTextAsync(src);

                var picker = new FileSavePicker();
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeChoices.Add("GPX Track", new List<string> { ".gpx" });
                picker.SuggestedFileName = fileName.Replace(".gpx", "");
                StorageFile dest = await picker.PickSaveFileAsync();
                if (dest == null) return "Export cancelled.";

                await FileIO.WriteTextAsync(dest, xml);
                DiagLog.Info("GPX", "Exported GPX to " + dest.Name);
                return "Exported " + dest.Name;
            }
            catch (Exception ex)
            {
                DiagLog.Error("GPX", "ExportTripWithPickerAsync failed: " + ex.Message);
                return "Export error: " + ex.Message;
            }
        }

        public static async Task<Tuple<string, List<double[]>>> ImportGpxFromPickerAsync()
        {
            try
            {
                var picker = new FileOpenPicker();
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeFilter.Add(".gpx");
                picker.FileTypeFilter.Add(".xml");
                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null) return null;

                string xml = await FileIO.ReadTextAsync(file);
                List<double[]> pts = ParseGpxCoordinates(xml);
                if (pts.Count > 0)
                {
                    StorageFolder folder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("GpxTrips", CreationCollisionOption.OpenIfExists);
                    string copyName = file.Name.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase) ? file.Name : (file.Name + ".gpx");
                    StorageFile localCopy = await folder.CreateFileAsync(copyName, CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(localCopy, xml);
                }
                DiagLog.Info("GPX", "Imported " + file.Name + " (" + pts.Count + " points)");
                return Tuple.Create(file.Name, pts);
            }
            catch (Exception ex)
            {
                DiagLog.Error("GPX", "ImportGpxFromPickerAsync failed: " + ex.Message);
                return null;
            }
        }

        private static string BuildGpxXml(string title, List<GpxTrackPoint> pts)
        {
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine("<gpx version=\"1.1\" creator=\"HERE Navigation Suite W10M\" xmlns=\"http://www.topografix.com/GPX/1/1\">");
            sb.AppendLine("  <trk>");
            sb.AppendLine("    <name>" + SecurityEscape(title) + "</name>");
            sb.AppendLine("    <trkseg>");
            foreach (var p in pts)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "      <trkpt lat=\"{0:F6}\" lon=\"{1:F6}\"><time>{2}</time></trkpt>\r\n",
                    p.Lat, p.Lon, p.TimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            }
            sb.AppendLine("    </trkseg>");
            sb.AppendLine("  </trk>");
            sb.AppendLine("</gpx>");
            return sb.ToString();
        }

        private static List<double[]> ParseGpxCoordinates(string xml)
        {
            var pts = new List<double[]>();
            if (string.IsNullOrWhiteSpace(xml)) return pts;
            try
            {
                XDocument doc = XDocument.Parse(xml);
                foreach (XElement el in doc.Descendants())
                {
                    string ln = el.Name.LocalName;
                    if (ln != "trkpt" && ln != "rtept" && ln != "wpt") continue;
                    XAttribute aLat = el.Attribute("lat");
                    XAttribute aLon = el.Attribute("lon");
                    if (aLat == null || aLon == null) continue;
                    double lat, lon;
                    if (double.TryParse(aLat.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) &&
                        double.TryParse(aLon.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                    {
                        pts.Add(new double[] { lat, lon });
                    }
                }
            }
            catch (Exception ex)
            {
                DiagLog.Warn("GPX", "ParseGpxCoordinates: " + ex.Message);
            }
            return pts;
        }

        private static double ComputePolylineKm(List<double[]> pts)
        {
            double total = 0.0;
            for (int i = 1; i < pts.Count; i++)
            {
                total += HereApiService.HaversineKm(pts[i - 1][0], pts[i - 1][1], pts[i][0], pts[i][1]);
            }
            return total;
        }

        private static string SecurityEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
