using System;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace HereNavigationSuite.Core
{
    public static class LiveTileService
    {
        /// <summary>
        /// Clears any temporary live tile text so the pinned Start Tile returns
        /// cleanly to the Modern 1 (Cyan Pointer Accent) logo tile.
        /// </summary>
        public static void ClearToLogo()
        {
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
        /// Updates the Start Tile and Lock Screen ONLY during active navigation or commute alerts.
        /// </summary>
        public static void UpdateActiveNavigation(string moduleTitle, string primaryLine, string secondaryLine)
        {
            try
            {
                string safeModule = EscapeXml(moduleTitle);
                string safePrimary = EscapeXml(primaryLine);
                string safeSecondary = EscapeXml(secondaryLine);

                string xml =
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

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var updater = TileUpdateManager.CreateTileUpdaterForApplication();
                updater.EnableNotificationQueue(false);
                updater.Update(new TileNotification(doc));
                DiagLog.Info("TILE", "Updated active navigation tile -> " + moduleTitle + " | " + primaryLine);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Live tile update skipped: " + ex.Message);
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
