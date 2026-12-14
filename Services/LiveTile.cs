using System;
using System.Diagnostics;
using System.Text;
using MetroTunes.Core;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MetroTunes.Services
{
    /// <summary>
    /// Start-screen tile showing the track that is playing, like MixRadio's tile: the album art
    /// fills the tile, with the title and artist on top. The tile keeps the last track after the
    /// app closes. Uses adaptive tile XML (Windows 10, works on 15063 Mobile).
    /// Remote tile images must be at most 1024x1024 and 200 KB; the 544 px JPEG thumbnails fit.
    /// </summary>
    public static class LiveTile
    {
        public static void Show(Track t)
        {
            if (t == null) return;
            try
            {
                var img = Ui.Img(t.ThumbUrl);
                string art = img == null ? "" :
                    "<image placement='background' hint-overlay='40' src='" + Esc(img.AbsoluteUri) + "'/>";
                string title = Esc(t.Title ?? "");
                string artist = Esc(t.Artist ?? "");

                var xml = new StringBuilder();
                xml.Append("<tile><visual branding='name' displayName='MetroTunes'>");
                // Small: art only.
                xml.Append("<binding template='TileSmall' branding='none'>").Append(art).Append("</binding>");
                // Medium: art, title and artist at the bottom.
                xml.Append("<binding template='TileMedium' hint-textStacking='bottom'>").Append(art)
                   .Append("<text hint-style='caption' hint-wrap='true' hint-maxLines='2'>").Append(title).Append("</text>")
                   .Append("<text hint-style='captionSubtle'>").Append(artist).Append("</text></binding>");
                // Wide and large: same, larger type.
                xml.Append("<binding template='TileWide' hint-textStacking='bottom'>").Append(art)
                   .Append("<text hint-style='body'>").Append(title).Append("</text>")
                   .Append("<text hint-style='captionSubtle'>").Append(artist).Append("</text></binding>");
                xml.Append("<binding template='TileLarge' hint-textStacking='bottom'>").Append(art)
                   .Append("<text hint-style='subtitle' hint-wrap='true' hint-maxLines='2'>").Append(title).Append("</text>")
                   .Append("<text hint-style='bodySubtle'>").Append(artist).Append("</text></binding>");
                xml.Append("</visual></tile>");

                var doc = new XmlDocument();
                doc.LoadXml(xml.ToString());
                TileUpdateManager.CreateTileUpdaterForApplication().Update(new TileNotification(doc));
            }
            catch (Exception e)
            {
                // A tile failure must never stop playback.
                Debug.WriteLine("live tile: " + e.Message);
            }
        }

        public static void Clear()
        {
            try { TileUpdateManager.CreateTileUpdaterForApplication().Clear(); }
            catch (Exception e) { Debug.WriteLine("live tile clear: " + e.Message); }
        }

        private static string Esc(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                switch (c)
                {
                    case '&': b.Append("&amp;"); break;
                    case '<': b.Append("&lt;"); break;
                    case '>': b.Append("&gt;"); break;
                    case '\'': b.Append("&apos;"); break;
                    case '"': b.Append("&quot;"); break;
                    default:
                        // Drop characters XML 1.0 forbids (control chars other than tab/newline).
                        if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r') b.Append(c);
                        break;
                }
            }
            return b.ToString();
        }
    }
}
