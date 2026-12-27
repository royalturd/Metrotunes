using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace MetroTunes.Core
{
    /// <summary>One entry of errors.log: its time, and the cleaned text.</summary>
    public sealed class LogEntry
    {
        public string Time { get; set; }
        public string Text { get; set; }
    }

    /// <summary>
    /// Turns errors.log into something that is safe to pass on: takes out links, sign-in details,
    /// addresses, file paths and device names. Song ids stay, so a broken song can be found.
    /// </summary>
    public static class LogReport
    {
        private const string Secret = "[removed]";

        private static readonly Regex EntryStart =
            new Regex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) [+-]\d\d:\d\d  ", RegexOptions.Multiline);

        // In this order: a rule may rely on the ones above it.
        private static readonly KeyValuePair<Regex, string>[] Rules =
        {
            // Links whole, also a stream host by itself: it names the server near the user.
            Rule(@"\b[a-z][a-z0-9+.\-]*://[^\s""'<>]+", "[link removed]"),
            Rule(@"\b[a-z0-9.\-]+\.googlevideo\.com\b[^\s""'<>]*", "[link removed]"),
            // Sign-in details: by name, then by how Google's own look.
            Rule(@"\b(bearer|basic)\s+[^\s""',;]+", "$1 " + Secret),
            Rule(@"([""']?\b(?:access_token|refresh_token|id_token|token|client_id|client_secret|device_code|user_code|code_verifier|code|key|api_key|password|authorization|cookie|visitor_?data|visitor_?id)[""']?\s*[=:]\s*)(?!\d{3}\b|0x)(?:""[^""]*""|'[^']*'|[^\s""',;&]+)", "$1" + Secret),
            Rule(@"\bya29\.[\w.\-]+", Secret),
            Rule(@"\b1//[\w\-]+", Secret),
            Rule(@"\b(?:GOCSPX-|AIza)[\w\-]+", Secret),
            Rule(@"\b[\w\-]+\.apps\.googleusercontent\.com\b", Secret),
            Rule(@"\bproject \d{6,}", "project " + Secret),
            // Where and who.
            Rule(@"\b[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)+", "[address removed]"),
            Rule(@"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[address removed]"),
            Rule(@"\b(?:[0-9a-f]{1,4}:){4,7}[0-9a-f]{0,4}(?::[0-9a-f]{1,4})*", "[address removed]"),
            Rule(@"\b[a-z]:\\[^\r\n""]*", "[file removed]"),
            // A headset is often named after its owner.
            Rule(@"\bdevice: (?!default\b)[^\r\n]*", "device: other"),
            // Any other long run of letters and digits is a token of some kind.
            Rule(@"(?=[\w\-%]*\d)[\w\-%]{40,}", Secret),
        };

        private static KeyValuePair<Regex, string> Rule(string pattern, string with)
        {
            return new KeyValuePair<Regex, string>(new Regex(pattern, RegexOptions.IgnoreCase), with);
        }

        public static string Clean(string text)
        {
            foreach (var r in Rules) text = r.Key.Replace(text, r.Value);
            return text;
        }

        /// <summary>The newest entries first, cleaned, up to about maxChars in all.</summary>
        public static List<LogEntry> Entries(string log, int maxChars)
        {
            var list = new List<LogEntry>();
            log = log ?? "";
            var starts = EntryStart.Matches(log);
            int end = log.Length, used = 0;
            for (int i = starts.Count - 1; i >= 0; i--)
            {
                var m = starts[i];
                int from = m.Index + m.Length;
                var e = new LogEntry { Time = m.Groups[1].Value, Text = Clean(log.Substring(from, end - from).Trim()) };
                end = m.Index;
                used += e.Time.Length + e.Text.Length + 4;
                if (used > maxChars && list.Count > 0) break;
                list.Add(e);
            }
            return list;
        }

        public static string Compose(string phone, List<LogEntry> entries)
        {
            var sb = new StringBuilder();
            sb.Append(phone).Append("\r\n\r\n");
            if (entries.Count == 0) sb.Append("no errors\r\n");
            foreach (var e in entries) sb.Append(e.Time).Append("  ").Append(e.Text).Append("\r\n\r\n");
            return sb.ToString();
        }
    }
}
