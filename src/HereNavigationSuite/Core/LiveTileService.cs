using System;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace HereNavigationSuite.Core
{
    public static class LiveTileService
    {
        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&apos;");
        }

        public static void UpdateModuleTile(string moduleTitle, string line1, string line2, int badgeNumber = 0)
        {
            try
            {
                string safeTitle = EscapeXml(moduleTitle ?? "HERE Navigation Suite");
                string safeL1 = EscapeXml(line1 ?? "");
                string safeL2 = EscapeXml(line2 ?? "");

                string tileXml =
                    "<tile>" +
                    "  <visual branding=\"name\">" +
                    "    <binding template=\"TileMedium\" displayName=\"" + safeTitle + "\">" +
                    "      <text hint-style=\"caption\" hint-wrap=\"true\">" + safeL1 + "</text>" +
                    "      <text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeL2 + "</text>" +
                    "    </binding>" +
                    "    <binding template=\"TileWide\" displayName=\"" + safeTitle + "\">" +
                    "      <text hint-style=\"subtitle\" hint-wrap=\"true\">" + safeL1 + "</text>" +
                    "      <text hint-style=\"bodySubtle\" hint-wrap=\"true\">" + safeL2 + "</text>" +
                    "    </binding>" +
                    "    <binding template=\"TileLarge\" displayName=\"" + safeTitle + "\">" +
                    "      <text hint-style=\"subtitle\" hint-wrap=\"true\">" + safeTitle + "</text>" +
                    "      <text hint-style=\"body\" hint-wrap=\"true\">" + safeL1 + "</text>" +
                    "      <text hint-style=\"captionSubtle\" hint-wrap=\"true\">" + safeL2 + "</text>" +
                    "    </binding>" +
                    "  </visual>" +
                    "</tile>";

                var xmlDoc = new XmlDocument();
                xmlDoc.LoadXml(tileXml);
                var notification = new TileNotification(xmlDoc);
                TileUpdateManager.CreateTileUpdaterForApplication().Update(notification);

                if (badgeNumber > 0)
                {
                    var badgeDoc = BadgeUpdateManager.GetTemplateContent(BadgeTemplateType.BadgeNumber);
                    var badgeEl = (XmlElement)badgeDoc.SelectSingleNode("/badge");
                    badgeEl.SetAttribute("value", badgeNumber.ToString());
                    BadgeUpdateManager.CreateBadgeUpdaterForApplication().Update(new BadgeNotification(badgeDoc));
                }
                else
                {
                    BadgeUpdateManager.CreateBadgeUpdaterForApplication().Clear();
                }

                DiagLog.Info("TILE", "Updated Live Tile & Lock Screen -> " + moduleTitle + " | " + line1);
            }
            catch (Exception ex)
            {
                DiagLog.Warn("TILE", "Live Tile update skipped: " + ex.Message);
            }
        }
    }
}
