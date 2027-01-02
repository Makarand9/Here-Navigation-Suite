using System;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace HereNavigationSuite.Core
{
    public static class LiveTileService
    {
        public static bool IsNavigatingActive { get; private set; }

        /// <summary>
        /// Clears any temporary live tile text so the pinned Start Tile returns
        /// cleanly to the Modern 1 (Cyan Pointer Accent) logo tile when idle.
        /// </summary>
        public static void ClearToLogo()
        {
            IsNavigatingActive = false;
            try
            {
                TileUpdateManager.CreateTileUpdaterForApplication().Clear();
                BadgeUpdateManager.CreateBadgeUpdaterForApplication().Clear();
                DiagLog.Info("TILE", "Cleared live tile overlay -> showing Modern 1 brand logo.");
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Tile clear skipped: " + ex.Message);
            }
        }

        /// <summary>
        /// Updates the Start Tile during active navigation with a 2-frame cycling tile
        /// (Frame 1: live turn + distance + ETA; Frame 2: Modern 1 logo peek + turn info).
        /// Preserved while app is suspended during active navigation.
        /// </summary>
        public static void UpdateActiveNavigation(string moduleTitle, string primaryLine, string secondaryLine)
        {
            IsNavigatingActive = true;
            try
            {
                string safeModule = EscapeXml(moduleTitle);
                string safePrimary = EscapeXml(primaryLine);
                string safeSecondary = EscapeXml(secondaryLine);

                string navXml =
                    "<tile>" +
                    "<visual branding=\"name\" displayName=\"" + safeModule + "\">" +
                    "<binding template=\"TileMedium\">" +
                    "<text hint-style=\"caption\" hint-wrap=\"true\">" + safePrimary + "</text>" +
                    "<text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeSecondary + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileWide\">" +
                    "<text hint-style=\"subtitle\" hint-wrap=\"true\">" + safePrimary + "</text>" +
                    "<text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeSecondary + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileLarge\">" +
                    "<text hint-style=\"title\" hint-wrap=\"true\">" + safeModule + "</text>" +
                    "<text hint-style=\"subtitle\" hint-wrap=\"true\">" + safePrimary + "</text>" +
                    "<text hint-style=\"bodySubtle\" hint-wrap=\"true\">" + safeSecondary + "</text>" +
                    "</binding>" +
                    "</visual>" +
                    "</tile>";

                string logoPeekXml =
                    "<tile>" +
                    "<visual branding=\"name\" displayName=\"" + safeModule + "\">" +
                    "<binding template=\"TileMedium\">" +
                    "<image src=\"ms-appx:///Assets/Square150x150Logo.png\" placement=\"peek\" />" +
                    "<text hint-style=\"caption\" hint-wrap=\"true\">" + safePrimary + "</text>" +
                    "<text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeSecondary + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileWide\">" +
                    "<image src=\"ms-appx:///Assets/Wide310x150Logo.png\" placement=\"peek\" />" +
                    "<text hint-style=\"subtitle\" hint-wrap=\"true\">" + safePrimary + "</text>" +
                    "<text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeSecondary + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileLarge\">" +
                    "<image src=\"ms-appx:///Assets/Square310x310Logo.png\" placement=\"peek\" />" +
                    "<text hint-style=\"subtitle\" hint-wrap=\"true\">" + safePrimary + "</text>" +
                    "<text hint-style=\"bodySubtle\" hint-wrap=\"true\">" + safeSecondary + "</text>" +
                    "</binding>" +
                    "</visual>" +
                    "</tile>";

                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                updater.Clear();
                updater.EnableNotificationQueue(true);

                var doc1 = new XmlDocument();
                doc1.LoadXml(navXml);
                updater.Update(new TileNotification(doc1) { Tag = "nav_turn" });

                var doc2 = new XmlDocument();
                doc2.LoadXml(logoPeekXml);
                updater.Update(new TileNotification(doc2) { Tag = "nav_peek" });

                DiagLog.Info("TILE", "Updated active cycling live tile -> " + moduleTitle + " | " + primaryLine);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Live tile update skipped: " + ex.Message);
            }
        }

        /// <summary>
        /// Updates the Start Tile with the 1:1 WP8.1 My Commute wide live tile layout
        /// (commute minutes, destination label, updated timestamp, and traffic severity summary).
        /// </summary>
        public static void UpdateMyCommuteTile(int minutes, string destinationLabel, string updatedTime, string trafficSummary)
        {
            try
            {
                string safeMin = EscapeXml(minutes + " min");
                string safeDest = EscapeXml("to " + (string.IsNullOrWhiteSpace(destinationLabel) ? "Work" : destinationLabel));
                string safeUpd = EscapeXml("updated at " + (string.IsNullOrWhiteSpace(updatedTime) ? DateTime.Now.ToString("H:mm") : updatedTime));
                string safeTraffic = EscapeXml(string.IsNullOrWhiteSpace(trafficSummary) ? "Light traffic" : trafficSummary);

                string commuteXml =
                    "<tile>" +
                    "<visual branding=\"name\" displayName=\"My Commute\">" +
                    "<binding template=\"TileMedium\">" +
                    "<text hint-style=\"title\">" + safeMin + "</text>" +
                    "<text hint-style=\"caption\">" + safeDest + "</text>" +
                    "<text hint-style=\"captionSubtle\">" + safeUpd + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileWide\">" +
                    "<text hint-style=\"header\">" + safeMin + "</text>" +
                    "<text hint-style=\"body\">" + safeDest + "</text>" +
                    "<text hint-style=\"captionSubtle\">" + safeUpd + " • " + safeTraffic + "</text>" +
                    "</binding>" +
                    "<binding template=\"TileLarge\">" +
                    "<text hint-style=\"header\">" + safeMin + "</text>" +
                    "<text hint-style=\"subtitle\">" + safeDest + "</text>" +
                    "<text hint-style=\"bodySubtle\">" + safeUpd + "</text>" +
                    "<text hint-style=\"captionSubtle\">" + safeTraffic + "</text>" +
                    "</binding>" +
                    "</visual>" +
                    "</tile>";

                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                updater.Clear();
                var doc = new XmlDocument();
                doc.LoadXml(commuteXml);
                updater.Update(new TileNotification(doc) { Tag = "my_commute" });
                DiagLog.Info("TILE", "Updated My Commute wide live tile -> " + safeMin + " " + safeDest);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "My Commute tile update skipped: " + ex.Message);
            }
        }

        public static void UpdateParkedCarTile(string address, string savedTime)
        {
            try
            {
                string safeAddr = EscapeXml(string.IsNullOrWhiteSpace(address) ? "Saved GPS Pin" : address);
                string safeTime = EscapeXml("Parked " + (string.IsNullOrWhiteSpace(savedTime) ? DateTime.Now.ToString("H:mm") : savedTime));
                string xml =
                    "<tile><visual branding=\"name\" displayName=\"Parked Car\">" +
                    "<binding template=\"TileMedium\"><text hint-style=\"caption\" hint-wrap=\"true\">" + safeAddr + "</text><text hint-style=\"captionSubtle\">" + safeTime + "</text></binding>" +
                    "<binding template=\"TileWide\"><text hint-style=\"subtitle\" hint-wrap=\"true\">Parked Car</text><text hint-style=\"caption\" hint-wrap=\"true\">" + safeAddr + "</text><text hint-style=\"captionSubtle\">" + safeTime + "</text></binding>" +
                    "<binding template=\"TileLarge\"><text hint-style=\"title\">Parked Car</text><text hint-style=\"body\" hint-wrap=\"true\">" + safeAddr + "</text><text hint-style=\"captionSubtle\">" + safeTime + "</text></binding>" +
                    "</visual></tile>";
                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                updater.Update(new TileNotification(doc) { Tag = "parked_car" });
                DiagLog.Info("TILE", "Updated Parked Car live tile -> " + address);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Parked Car live tile skipped: " + ex.Message);
            }
        }

        public static void UpdateTripSummaryTile(string tripTitle, double distKm, double avgKmh, int minutes)
        {
            try
            {
                string safeTitle = EscapeXml(string.IsNullOrWhiteSpace(tripTitle) ? "Last GPX Trip" : tripTitle);
                string safeStats = EscapeXml(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2} km • {1} min • avg {2:F0} km/h", distKm, minutes, avgKmh));
                string xml =
                    "<tile><visual branding=\"name\" displayName=\"HERE Trip\">" +
                    "<binding template=\"TileMedium\"><text hint-style=\"caption\" hint-wrap=\"true\">" + safeTitle + "</text><text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeStats + "</text></binding>" +
                    "<binding template=\"TileWide\"><text hint-style=\"subtitle\" hint-wrap=\"true\">" + safeTitle + "</text><text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeStats + "</text></binding>" +
                    "<binding template=\"TileLarge\"><text hint-style=\"title\" hint-wrap=\"true\">" + safeTitle + "</text><text hint-style=\"bodySubtle\" hint-wrap=\"true\">" + safeStats + "</text></binding>" +
                    "</visual></tile>";
                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                updater.Update(new TileNotification(doc) { Tag = "trip_summary" });
                DiagLog.Info("TILE", "Updated Trip Summary live tile -> " + safeStats);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Trip Summary live tile skipped: " + ex.Message);
            }
        }

        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;")
                    .Replace("<", "&lt;")
                    .Replace(">", "&gt;")
                    .Replace("\"", "&quot;")
                    .Replace("'", "&apos;");
        }
    }
}
