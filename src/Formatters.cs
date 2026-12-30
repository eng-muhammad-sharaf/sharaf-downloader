using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SharafDownloader
{
    public static class Formatters
    {
        private static readonly string[] ReservedWindowsNames = new string[]
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public static readonly string[] AllCategories = new string[]
        {
            "برامج",
            "مضغوطات",
            "فيديو",
            "صوت",
            "مستندات",
            "صور",
            "أخرى"
        };

        private static readonly string[] DownloadableExtensions = new string[]
        {
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz",
            ".exe", ".msi", ".msix", ".iso", ".apk", ".dmg",
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".epub", ".csv",
            ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv",
            ".mp3", ".wav", ".flac", ".m4a", ".ogg", ".aac",
            ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bin", ".img"
        };

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return Loc.T("غير معروف", "Unknown");
            if (bytes < 1024) return bytes.ToString() + Loc.T(" ب", " B");
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.0") + Loc.T(" ك.ب", " KB");
            double mb = kb / 1024.0;
            if (mb < 1024.0) return mb.ToString("0.00") + Loc.T(" م.ب", " MB");
            double gb = mb / 1024.0;
            return gb.ToString("0.00") + Loc.T(" ج.ب", " GB");
        }

        public static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0) return Loc.T("0 ب/ث", "0 B/s");
            if (bytesPerSecond < 1024.0) return bytesPerSecond.ToString("0") + Loc.T(" ب/ث", " B/s");
            double kb = bytesPerSecond / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.0") + Loc.T(" ك.ب/ث", " KB/s");
            double mb = kb / 1024.0;
            if (mb < 1024.0) return mb.ToString("0.00") + Loc.T(" م.ب/ث", " MB/s");
            double gb = mb / 1024.0;
            return gb.ToString("0.00") + Loc.T(" ج.ب/ث", " GB/s");
        }

        public static string FormatEta(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                return Loc.T("غير محدد", "Not specified");
            if (seconds < 1) return Loc.T("أقل من ثانية", "Less than a second");
            long total = (long)Math.Ceiling(seconds);
            if (total < 60) return total.ToString() + Loc.T(" ث", " s");
            long mins = total / 60;
            long secs = total % 60;
            if (mins < 60)
            {
                if (secs == 0) return mins.ToString() + Loc.T(" د", " m");
                return mins.ToString() + Loc.T(" د ", " m ") + secs.ToString() + Loc.T(" ث", " s");
            }
            long hours = mins / 60;
            mins = mins % 60;
            if (mins == 0) return hours.ToString() + Loc.T(" س", " h");
            return hours.ToString() + Loc.T(" س ", " h ") + mins.ToString() + Loc.T(" د", " m");
        }

        public static string StatusToArabic(DownloadStatus status)
        {
            switch (status)
            {
                case DownloadStatus.Queued: return Loc.T("في قائمة الانتظار", "Queued");
                case DownloadStatus.Probing: return Loc.T("جارٍ فحص الرابط...", "Checking link...");
                case DownloadStatus.Downloading: return Loc.T("جارٍ التنزيل", "Downloading");
                case DownloadStatus.Merging: return Loc.T("جارٍ دمج الأجزاء...", "Merging segments...");
                case DownloadStatus.Paused: return Loc.T("متوقف مؤقتًا", "Paused");
                case DownloadStatus.Completed: return Loc.T("مكتمل", "Completed");
                case DownloadStatus.Failed: return Loc.T("فشل", "Failed");
                case DownloadStatus.Cancelled: return Loc.T("ملغي", "Cancelled");
                default: return status.ToString();
            }
        }

        public static string PriorityToArabic(DownloadPriority priority)
        {
            switch (priority)
            {
                case DownloadPriority.High: return Loc.T("عالية", "High");
                case DownloadPriority.Normal: return Loc.T("متوسطة", "Medium");
                case DownloadPriority.Low: return Loc.T("منخفضة", "Low");
                default: return Loc.T("متوسطة", "Medium");
            }
        }

        public static string PostActionToArabic(PostQueueAction action)
        {
            switch (action)
            {
                case PostQueueAction.Sleep: return Loc.T("نوم الجهاز", "Sleep");
                case PostQueueAction.Shutdown: return Loc.T("إيقاف التشغيل", "Shut down");
                default: return Loc.T("لا شيء", "Nothing");
            }
        }

        public static string DefenderStatusToArabic(DefenderScanStatus status)
        {
            switch (status)
            {
                case DefenderScanStatus.Clean: return Loc.T("فحص Defender: سليم", "Defender scan: clean");
                case DefenderScanStatus.ThreatDetected: return Loc.T("فحص Defender: تهديد!", "Defender scan: threat!");
                case DefenderScanStatus.Scanning: return Loc.T("جارٍ الفحص...", "Scanning...");
                case DefenderScanStatus.Unavailable: return Loc.T("فحص Defender: غير متاح", "Defender scan: unavailable");
                case DefenderScanStatus.Error: return Loc.T("فحص Defender: خطأ", "Defender scan: error");
                default: return Loc.T("لم يُفحص", "Not scanned");
            }
        }

        public static string FormatDateTimeArabic(DateTime? dt)
        {
            if (!dt.HasValue) return "-";
            return dt.Value.ToString("yyyy-MM-dd HH:mm");
        }

        // Card date/time: EN "25 Dec 2026 • 2:28 PM", AR "25 ديسمبر 2026 • 2:28 م"
        public static string FormatDownloadDateTime(DateTime dt)
        {
            if (dt == default(DateTime)) return "-";
            int hour12 = dt.Hour % 12;
            if (hour12 == 0) hour12 = 12;
            string time = hour12.ToString() + ":" + dt.Minute.ToString("00");
            if (Loc.IsArabic)
            {
                string[] months = new string[] { "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };
                return dt.Day.ToString() + " " + months[dt.Month - 1] + " " + dt.Year.ToString() + " \u2022 " + time + " " + (dt.Hour < 12 ? "ص" : "م");
            }
            string[] enMonths = new string[] { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
            return dt.Day.ToString() + " " + enMonths[dt.Month - 1] + " " + dt.Year.ToString() + " \u2022 " + time + " " + (dt.Hour < 12 ? "AM" : "PM");
        }

        public static string ClassifyCategory(string fileName)
        {
            string ext = "";
            try { ext = Path.GetExtension(fileName ?? "").ToLowerInvariant(); } catch { }
            switch (ext)
            {
                case ".exe": case ".msi": case ".msix": case ".iso": case ".apk": case ".dmg":
                    return "برامج";
                case ".zip": case ".rar": case ".7z": case ".tar": case ".gz": case ".bz2": case ".xz":
                    return "مضغوطات";
                case ".mp4": case ".mkv": case ".avi": case ".mov": case ".webm": case ".flv": case ".wmv": case ".m4v": case ".ts": case ".mpg": case ".mpeg": case ".3gp":
                    return "فيديو";
                case ".mp3": case ".wav": case ".flac": case ".m4a": case ".ogg": case ".aac": case ".opus": case ".wma":
                    return "صوت";
                case ".pdf": case ".doc": case ".docx": case ".xls": case ".xlsx": case ".ppt": case ".pptx":
                case ".txt": case ".epub": case ".csv": case ".rtf":
                    return "مستندات";
                case ".jpg": case ".jpeg": case ".png": case ".webp": case ".gif": case ".bmp": case ".svg": case ".avif": case ".heic": case ".ico": case ".tiff":
                    return "صور";
                default:
                    return "أخرى";
            }
        }

        public static string ResolveSaveDirectory(string baseDir, string fileName, bool useCategorySubfolders)
        {
            if (string.IsNullOrWhiteSpace(baseDir)) return baseDir;
            if (!useCategorySubfolders) return baseDir.Trim();
            string category = ClassifyCategory(fileName);
            return Path.Combine(baseDir.Trim(), category);
        }

        public static bool IsValidHttpUrl(string input, out Uri uri)
        {
            uri = null;
            if (string.IsNullOrWhiteSpace(input)) return false;
            string trimmed = input.Trim();
            Uri parsed;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out parsed)) return false;
            if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
            if (string.IsNullOrEmpty(parsed.Host)) return false;
            uri = parsed;
            return true;
        }

        public static bool LooksLikeDownloadableUrl(string input)
        {
            Uri uri;
            if (!IsValidHttpUrl(input, out uri)) return false;
            string path = (uri.AbsolutePath ?? "").ToLowerInvariant();
            for (int i = 0; i < DownloadableExtensions.Length; i++)
            {
                if (path.EndsWith(DownloadableExtensions[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static List<string> ParseBatchUrls(string text, out int invalidCount, out int duplicateInInputCount)
        {
            invalidCount = 0;
            duplicateInInputCount = 0;
            List<string> results = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return results;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = text.Split(new string[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("//"))
                    continue;

                List<string> expanded = ExpandUrlRange(line);
                for (int k = 0; k < expanded.Count; k++)
                {
                    Uri uri;
                    if (!IsValidHttpUrl(expanded[k], out uri))
                    {
                        invalidCount++;
                        continue;
                    }
                    string normalized = uri.AbsoluteUri;
                    // Repeated links are intentional re-downloads:
                    // keep every copy; each becomes (2), (3), (4)...
                    if (seen.Contains(normalized))
                        duplicateInInputCount++;
                    seen.Add(normalized);
                    results.Add(normalized);
                }
            }
            return results;
        }

        // Expands one [01-50] style range in a URL into many URLs (cap 200).
        public static List<string> ExpandUrlRange(string line)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrWhiteSpace(line)) return list;
            Match m = Regex.Match(line, @"\[(\d+)\s*-\s*(\d+)\]");
            if (!m.Success) { list.Add(line.Trim()); return list; }
            int from, to;
            if (!int.TryParse(m.Groups[1].Value, out from) || !int.TryParse(m.Groups[2].Value, out to))
            { list.Add(line.Trim()); return list; }
            int width = Math.Max(m.Groups[1].Value.Length, m.Groups[2].Value.Length);
            int step = from <= to ? 1 : -1;
            int count = 0;
            for (int n = from; ; n += step)
            {
                string num = n.ToString().PadLeft(width, '0');
                list.Add(line.Substring(0, m.Index) + num + line.Substring(m.Index + m.Length));
                count++;
                if (n == to || count >= 200) break;
            }
            return list;
        }

        // Removes tokens/cookies from URLs and text before showing/logging.
        public static string RedactSecrets(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string t = Regex.Replace(text, @"(?i)([?&](?:token|access_token|auth|key|api_key|signature|sig|password|cookie|session)=)[^&\s""']+", "$1***");
            t = Regex.Replace(t, @"(?i)(Authorization|Cookie|X-Sharaf-Token)\s*[:=]\s*[^\r\n]+", "$1: ***");
            // DPAPI blobs and bare 64-hex tokens (the bridge pairing
            // key shape) must never reach a log or an error dialog.
            t = Regex.Replace(t, @"(?i)dpapi2?:[A-Za-z0-9+/=]+", "dpapi:***");
            t = Regex.Replace(t, @"\b[0-9a-fA-F]{64}\b", "***");
            t = Regex.Replace(t, @"(?i)(ProtectedCookies|ProtectedBridgeToken)\s*[:=]\s*\S+", "$1=***");
            return t;
        }

        public static bool IsPrivateOrLocalHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            host = host.Trim().Trim('[', ']').ToLowerInvariant();
            if (host == "localhost" || host.EndsWith(".local")) return true;
            System.Net.IPAddress ip;
            if (!System.Net.IPAddress.TryParse(host, out ip)) return false;
            if (System.Net.IPAddress.IsLoopback(ip)) return true;
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                if (b[0] == 0) return true;
            }
            else if (b.Length == 16)
            {
                if ((b[0] & 0xfe) == 0xfc) return true; // fc00::/7 unique local
                if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return true; // fe80::/10 link local
            }
            return false;
        }

        // Mark-of-the-Web so Windows/Office warnings work on downloaded files.
        public static void WriteMarkOfTheWeb(string filePath, string sourceUrl)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
                string ads = filePath + ":Zone.Identifier";
                string content = "[ZoneTransfer]\r\nZoneId=3\r\n";
                if (!string.IsNullOrWhiteSpace(sourceUrl))
                {
                    Uri u;
                    if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out u))
                        content += "ReferrerUrl=" + u.Scheme + "://" + u.Host + "/\r\nHostUrl=" + RedactSecrets(sourceUrl) + "\r\n";
                }
                File.WriteAllText(ads, content);
            }
            catch { }
        }

        public static string SanitizeFileName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                return "download.bin";

            string name = rawName.Trim();
            name = name.Replace('\\', '/');
            int lastSlash = name.LastIndexOf('/');
            if (lastSlash >= 0)
            {
                name = name.Substring(lastSlash + 1);
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool isBad = false;
                for (int j = 0; j < invalid.Length; j++)
                {
                    if (c == invalid[j]) { isBad = true; break; }
                }
                sb.Append(isBad ? '_' : c);
            }

            name = sb.ToString().Trim().TrimEnd('.', ' ');
            if (string.IsNullOrEmpty(name) || name == "." || name == "..")
                return "download.bin";

            if (name.Length > 180)
            {
                string ext = Path.GetExtension(name);
                if (ext.Length > 20) ext = ext.Substring(0, 20);
                string basePart = Path.GetFileNameWithoutExtension(name);
                int maxBase = 180 - ext.Length;
                if (maxBase < 1) maxBase = 1;
                if (basePart.Length > maxBase) basePart = basePart.Substring(0, maxBase);
                name = basePart + ext;
            }

            string stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
            for (int i = 0; i < ReservedWindowsNames.Length; i++)
            {
                if (stem == ReservedWindowsNames[i])
                {
                    name = "_" + name;
                    break;
                }
            }

            return name;
        }

        public static string ExtractFileNameFromHeadersOrUrl(WebResponse response, string url)
        {
            if (response != null)
            {
                string cd = response.Headers["Content-Disposition"];
                if (!string.IsNullOrWhiteSpace(cd))
                {
                    string parsed = ParseContentDispositionFileName(cd);
                    if (!string.IsNullOrWhiteSpace(parsed))
                        return SanitizeFileName(parsed);
                }
            }

            if (!string.IsNullOrWhiteSpace(url))
            {
                Uri uri;
                if (Uri.TryCreate(url, UriKind.Absolute, out uri))
                {
                    string path = uri.AbsolutePath;
                    if (!string.IsNullOrEmpty(path) && !path.EndsWith("/"))
                    {
                        string seg = path.Substring(path.LastIndexOf('/') + 1);
                        try { seg = Uri.UnescapeDataString(seg); } catch { }
                        if (!string.IsNullOrWhiteSpace(seg))
                            return SanitizeFileName(seg);
                    }
                }
            }

            return "download.bin";
        }

        public static string ParseContentDispositionFileName(string header)
        {
            if (string.IsNullOrWhiteSpace(header)) return null;

            Match mStar = Regex.Match(header, @"filename\*\s*=\s*([^']*)'[^']*'([^;\r\n]+)", RegexOptions.IgnoreCase);
            if (mStar.Success)
            {
                string encoded = mStar.Groups[2].Value.Trim().Trim('"');
                try
                {
                    return Uri.UnescapeDataString(encoded);
                }
                catch { }
            }

            Match mStd = Regex.Match(header, @"filename\s*=\s*(""([^""]+)""|([^;\r\n]+))", RegexOptions.IgnoreCase);
            if (mStd.Success)
            {
                string val = mStd.Groups[2].Success ? mStd.Groups[2].Value : mStd.Groups[3].Value;
                val = val.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }

            return null;
        }

        public static string GetUniqueFilePath(string directory, string fileName)
        {
            string safeName = SanitizeFileName(fileName);
            string candidate = Path.Combine(directory, safeName);
            if (!File.Exists(candidate))
                return candidate;

            string ext = Path.GetExtension(safeName);
            string baseName = Path.GetFileNameWithoutExtension(safeName);
            // Subtitle side files: "title.en.vtt" -> "title (2).en.vtt"
            Match lang = Regex.Match(baseName, @"^(.*)(\.[A-Za-z]{2,3})$");
            if (lang.Success && (ext.Equals(".vtt", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".srt", StringComparison.OrdinalIgnoreCase)))
            {
                baseName = lang.Groups[1].Value;
                ext = lang.Groups[2].Value + ext;
            }
            // Re-downloading "name (2).ext" continues at (3), (4)... —
            // never "name (2) (2).ext" and never reuse the old file.
            Match suffix = Regex.Match(baseName, @"^(.*) \(\d+\)$");
            if (suffix.Success) baseName = suffix.Groups[1].Value;
            int max = 1;
            try
            {
                foreach (string f in Directory.GetFiles(directory))
                {
                    string fn = Path.GetFileName(f);
                    if (!string.Equals(Path.GetExtension(fn), ext, StringComparison.OrdinalIgnoreCase)) continue;
                    string fb = Path.GetFileNameWithoutExtension(fn);
                    if (string.Equals(fb, baseName, StringComparison.OrdinalIgnoreCase)) { if (max < 1) max = 1; continue; }
                    Match m = Regex.Match(fb, @"^" + Regex.Escape(baseName) + @" \((\d+)\)$", RegexOptions.IgnoreCase);
                    int n;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out n) && n > max) max = n;
                }
            }
            catch { }
            for (int n = Math.Max(2, max + 1); n < 100000; n++)
            {
                string next = Path.Combine(directory, string.Format("{0} ({1}){2}", baseName, n, ext));
                if (!File.Exists(next))
                    return next;
            }
            return Path.Combine(directory, string.Format("{0}_{1}{2}", baseName, Guid.NewGuid().ToString("N").Substring(0, 6), ext));
        }

        public static bool ParseContentRangeTotal(string contentRange, out long start, out long end, out long total)
        {
            start = -1;
            end = -1;
            total = -1;
            if (string.IsNullOrWhiteSpace(contentRange)) return false;

            Match m = Regex.Match(contentRange.Trim(), @"bytes\s+(\d+)-(\d+)/(\d+|\*)", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            if (!long.TryParse(m.Groups[1].Value, out start)) return false;
            if (!long.TryParse(m.Groups[2].Value, out end)) return false;
            if (m.Groups[3].Value != "*")
            {
                if (!long.TryParse(m.Groups[3].Value, out total)) return false;
            }
            return true;
        }

        public static bool TryParseTimeOfDay(string hhmm, out TimeSpan result)
        {
            result = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(hhmm)) return false;
            string[] parts = hhmm.Trim().Split(':');
            if (parts.Length != 2) return false;
            int h, m;
            if (!int.TryParse(parts[0], out h) || !int.TryParse(parts[1], out m)) return false;
            if (h < 0 || h > 23 || m < 0 || m > 59) return false;
            result = new TimeSpan(h, m, 0);
            return true;
        }

        public static bool IsNowInScheduleWindow(QueueDefinition q, DateTime localNow)
        {
            if (q == null || !q.ScheduleEnabled) return false;
            int dayBit = 1 << (int)localNow.DayOfWeek;
            if ((q.DaysMask & dayBit) == 0) return false;

            TimeSpan start;
            if (!TryParseTimeOfDay(q.StartTime, out start)) return false;
            TimeSpan now = localNow.TimeOfDay;

            TimeSpan stop;
            bool hasStop = TryParseTimeOfDay(q.StopTime, out stop);
            if (!hasStop || start == stop)
            {
                return now >= start;
            }
            if (start < stop)
            {
                return now >= start && now < stop;
            }
            // Overnight window (e.g. 23:00 -> 06:00)
            return now >= start || now < stop;
        }
    }
}
