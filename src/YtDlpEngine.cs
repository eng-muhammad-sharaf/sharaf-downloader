using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;

namespace SharafDownloader
{
    public static class YtDlpEngine
    {
        public static string CookieBrowser = "edge";
        public static string CookiesFilePath = "";
        public static bool EmbedSubtitles = true;
        public static bool EmbedThumbnailMetadata = true;
        // Start-latency: title cache filled by prefetch-on-paste so the
        // download itself never waits on a separate yt-dlp title run.
        private static readonly Dictionary<string,string> TitleCache = new Dictionary<string,string>();
        private static readonly HashSet<string> Prefetching = new HashSet<string>();

        // ---- Telegram session handoff ----
        // Public embed pages withhold large media ("Media is too big")
        // and private t.me/c links carry no file at all. Those items
        // become jobs the browser extension claims: it opens the exact
        // message in the user's signed-in Telegram Web session, captures
        // the progressive stream in the page (MAIN) world so Telegram's
        // service worker serves the ranges, and uploads the bytes to
        // this same item through the bridge.
        public class TelegramJob
        {
            public string ItemId; public string ChatId; public string MessageId;
            public string Username; public string Title; public string MediaType;
            public string Quality; public string Url;
            public DateTime CreatedUtc; public DateTime ClaimedUtc;
            public DownloadOutcome Outcome;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }
        private static readonly Dictionary<string, TelegramJob> TelegramJobs =
            new Dictionary<string, TelegramJob>();
        private static TelegramJob RegisterTelegramJob(DownloadItem item, string chatId,
            string messageId, string username, string title)
        {
            TelegramJob job = new TelegramJob
            {
                ItemId = item.Id, ChatId = chatId, MessageId = messageId,
                Username = username, Title = title,
                MediaType = item.MediaType == "audio" ? "audio" : "video",
                Quality = string.IsNullOrEmpty(item.Quality) ? "best" : item.Quality,
                Url = item.Url, CreatedUtc = DateTime.UtcNow, ClaimedUtc = DateTime.MinValue
            };
            lock (TelegramJobs) TelegramJobs[item.Id] = job;
            LogLatency("telegram-job-registered chat=" + (chatId ?? "-") + " msg=" + (messageId ?? "-")
                + " user=" + (username ?? "-") + " type=" + job.MediaType);
            return job;
        }
        public static TelegramJob ClaimNextTelegramJob()
        {
            lock (TelegramJobs)
            {
                TelegramJob best = null;
                foreach (TelegramJob j in TelegramJobs.Values)
                {
                    if (j.Done.IsSet) continue;
                    // Reclaim only if a claim produced no upload for 300s
                    // (extension/browser died); upload-start re-attaches
                    // to the same item, so a late duplicate is harmless.
                    if (j.ClaimedUtc != DateTime.MinValue
                        && (DateTime.UtcNow - j.ClaimedUtc).TotalSeconds < 300) continue;
                    if (best == null || j.CreatedUtc < best.CreatedUtc) best = j;
                }
                if (best != null)
                {
                    best.ClaimedUtc = DateTime.UtcNow;
                    LogLatency("telegram-job-claimed msg=" + (best.MessageId ?? "-"));
                }
                return best;
            }
        }
        public static bool IsTelegramJobClaimed(string itemId)
        {
            lock (TelegramJobs)
            {
                TelegramJob j;
                return TelegramJobs.TryGetValue(itemId ?? "", out j)
                    && j.ClaimedUtc != DateTime.MinValue;
            }
        }
        public static void NotifyTelegramUpload(string itemId, DownloadOutcome outcome)
        {
            lock (TelegramJobs)
            {
                TelegramJob j;
                if (TelegramJobs.TryGetValue(itemId ?? "", out j) && !j.Done.IsSet)
                {
                    if (outcome != null) outcome.AlreadyHandled = true;
                    j.Outcome = outcome;
                    j.Done.Set();
                }
            }
        }
        public static void FailTelegramJob(string itemId, string error)
        {
            lock (TelegramJobs)
            {
                TelegramJob j;
                if (TelegramJobs.TryGetValue(itemId ?? "", out j) && !j.Done.IsSet)
                {
                    j.Outcome = new DownloadOutcome { ErrorMessage = error };
                    j.Done.Set();
                    LogLatency("telegram-job-failed " + error);
                }
            }
        }
        private static DownloadOutcome WaitTelegramJob(DownloadItem item, TelegramJob job,
            CancellationToken pauseToken, CancellationToken cancelToken, Action onProgressChanged)
        {
            DateTime start = DateTime.UtcNow;
            string lastMsg = null;
            while (!job.Done.Wait(250))
            {
                if (pauseToken.IsCancellationRequested)
                {
                    lock (TelegramJobs) TelegramJobs.Remove(item.Id);
                    return new DownloadOutcome { WasPaused = true };
                }
                if (cancelToken.IsCancellationRequested)
                {
                    lock (TelegramJobs) TelegramJobs.Remove(item.Id);
                    return new DownloadOutcome { WasCancelled = true };
                }
                double elapsed = (DateTime.UtcNow - start).TotalSeconds;
                bool claimed = IsTelegramJobClaimed(item.Id);
                if (!claimed && elapsed > 90)
                {
                    lock (TelegramJobs) TelegramJobs.Remove(item.Id);
                    return new DownloadOutcome { ErrorMessage = Loc.T(
                        "لم تصل إضافة المتصفح إلى طلب تيليجرام. افتح Brave وسجّل دخولك في Telegram Web وتأكد أن إضافة Sharaf Downloader مفعّلة وأن البرنامج يعمل، ثم أعد المحاولة.",
                        "The browser extension did not pick up the Telegram request. Open Brave, sign in to Telegram Web, make sure the Sharaf Downloader extension is enabled and the app is running, then retry.") };
                }
                if (elapsed > 15 * 60)
                {
                    lock (TelegramJobs) TelegramJobs.Remove(item.Id);
                    return new DownloadOutcome { ErrorMessage = Loc.T(
                        "انتهت مهلة التقاط فيديو تيليجرام من جلسة المتصفح. افتح الرسالة في Telegram Web وشغّل الفيديو ثم أعد المحاولة أو استخدم زر شعار البرنامج فوق الفيديو.",
                        "Timed out capturing the Telegram video from the browser session. Open the message in Telegram Web, play the video, then retry or use the program logo button above the video.") };
                }
                string msg = claimed
                    ? Loc.T("جارٍ التقاط الوسائط من جلسة Telegram Web المسجلة...",
                            "Capturing the media from your signed-in Telegram Web session...")
                    : Loc.T("بانتظار إضافة المتصفح لفتح رسالة تيليجرام...",
                            "Waiting for the browser extension to open the Telegram message...");
                if (msg != lastMsg)
                {
                    lastMsg = msg; item.Status = DownloadStatus.Downloading;
                    item.StatusMessage = msg;
                    if (onProgressChanged != null) onProgressChanged();
                }
            }
            lock (TelegramJobs) TelegramJobs.Remove(item.Id);
            return job.Outcome ?? new DownloadOutcome { ErrorMessage = Loc.T("فشل تنزيل تيليجرام.", "Telegram download failed.") };
        }
        public static void LogLatency(string msg)
        {
            try {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharafDownloader");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "start-latency.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + "\r\n");
            } catch { }
        }

        // Kill whole yt-dlp tree (incl. ffmpeg merge child) instantly:
        // proc.Kill() alone left ffmpeg running and stdout pipe open,
        // so Pause/Cancel appeared to wait. Job Object terminates all.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr a, string n);
        [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr j, int cls, IntPtr info, uint len);
        [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
        [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(IntPtr j, uint code);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_BASIC_LIMIT_INFORMATION { public long PerProcessUserTimeLimit; public long PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize; public UIntPtr MaximumWorkingSetSize; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass; public uint SchedulingClass; }
        [StructLayout(LayoutKind.Sequential)] private struct IO_COUNTERS { public ulong ReadOperationCount; public ulong WriteOperationCount; public ulong OtherOperationCount; public ulong ReadTransferCount; public ulong WriteTransferCount; public ulong OtherTransferCount; }
        [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION { public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; public IO_COUNTERS IoInfo; public UIntPtr ProcessMemoryLimit; public UIntPtr JobMemoryLimit; public UIntPtr PeakProcessMemoryUsed; public UIntPtr PeakJobMemoryUsed; }
        private static IntPtr MakeKillJob(Process proc)
        {
            try {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) return IntPtr.Zero;
                JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
                int len = Marshal.SizeOf(info); IntPtr ptr = Marshal.AllocHGlobal(len);
                try { Marshal.StructureToPtr(info, ptr, false); SetInformationJobObject(job, 9, ptr, (uint)len); }
                finally { Marshal.FreeHGlobal(ptr); }
                if (!AssignProcessToJobObject(job, proc.Handle)) { CloseHandle(job); return IntPtr.Zero; }
                return job;
            } catch { return IntPtr.Zero; }
        }
        private static void KillTree(Process proc, IntPtr job)
        {
            try { if (job != IntPtr.Zero) TerminateJobObject(job, 1); } catch { }
            try { if (!proc.HasExited) proc.Kill(); } catch { }
        }
        public static string CachedTitle(string url)
        {
            lock (TitleCache) { string t; return TitleCache.TryGetValue(url ?? "", out t) ? t : null; }
        }
        public static void PrefetchTitle(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !IsMediaUrl(url)) return;
            lock (TitleCache) { if (TitleCache.ContainsKey(url) || Prefetching.Contains(url)) return; Prefetching.Add(url); }
            Thread th = new Thread(new ThreadStart(delegate {
                var sw = Stopwatch.StartNew();
                try {
                    string exe = FindYtDlp(); if (exe == null) return;
                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    Process tp = new Process();
                    tp.StartInfo.FileName = exe;
                    // No cookies for prefetch: public title fast; login titles resolve in download run.
                    tp.StartInfo.Arguments = "--no-playlist --no-warnings --skip-download --socket-timeout 15 --print %(title)s"
                        + (File.Exists(Path.Combine(baseDir, "tools", "deno.exe")) ? " --js-runtimes " + Quote("deno:" + Path.Combine(baseDir, "tools", "deno.exe")) : "")
                        + " " + Quote(NormalizeYoutubeUrl(url));
                    tp.StartInfo.UseShellExecute = false; tp.StartInfo.CreateNoWindow = true;
                    tp.StartInfo.RedirectStandardOutput = true; tp.StartInfo.RedirectStandardError = true;
                    tp.StartInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
                    tp.Start();
                    string title = tp.StandardOutput.ReadToEnd().Trim();
                    tp.WaitForExit(60000);
                    foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '-');
                    if (title.Length > 0) { lock (TitleCache) TitleCache[url] = title; LogLatency("prefetch-title " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s " + title); }
                } catch { }
                finally { lock (TitleCache) Prefetching.Remove(url); }
            }));
            th.IsBackground = true; th.Start();
        }
        // Cookies exported by the extension from the user's own signed-in
        // session (X/Facebook/...). Browser cookie DBs are locked while
        // Brave/Edge run ("Could not copy Chrome cookie database"), which
        // broke X downloads that need login; the exported file avoids it.
        private static string ItemCookiesPath(DownloadItem item)
        {
            try
            {
                if (item == null || item.RequestOptions == null
                    || string.IsNullOrWhiteSpace(item.RequestOptions.ProtectedCookies)) return null;
                string plain = SecretStore.Unprotect(item.RequestOptions.ProtectedCookies);
                if (string.IsNullOrWhiteSpace(plain) || plain.IndexOf("\t") < 0) return null;
                string dir = Path.Combine(Path.GetTempPath(), "SharafDownloaderCookies");
                Directory.CreateDirectory(dir);
                string id = Regex.Replace(item.Id ?? "item", @"[^A-Za-z0-9_-]", "");
                string path = Path.Combine(dir, (id.Length > 0 ? id : "item") + ".txt");
                File.WriteAllText(path, plain, new System.Text.UTF8Encoding(false));
                return path;
            }
            catch { return null; }
        }
        private static bool HasItemCookies(DownloadItem item)
        {
            return item != null && item.RequestOptions != null
                && !string.IsNullOrWhiteSpace(item.RequestOptions.ProtectedCookies);
        }
        private static string CookieArgs(bool useCookies, string browserOverride = null, DownloadItem item = null)
        {
            if (!useCookies) return "";
            if (browserOverride == "item" || (string.IsNullOrWhiteSpace(browserOverride) && HasItemCookies(item)))
            {
                string ip = ItemCookiesPath(item);
                if (ip != null) return " --cookies " + Quote(ip);
                if (browserOverride == "item") return "";
            }
            if (!string.IsNullOrWhiteSpace(CookiesFilePath) && File.Exists(CookiesFilePath)) return " --cookies " + Quote(CookiesFilePath);
            string b = !string.IsNullOrWhiteSpace(browserOverride) ? browserOverride : CookieBrowser;
            return string.IsNullOrEmpty(b) || b == "none" ? "" : " --cookies-from-browser " + b;
        }
        // A watch URL inside a playlist must download that one video:
        // strip list/index so yt-dlp never treats it as the playlist.
        public static string NormalizeYoutubeUrl(string url)
        {
            try {
                Uri uri;
                if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri)) return url;
                string host = uri.Host.ToLowerInvariant();
                if (!host.EndsWith("youtube.com") && host != "youtu.be") return url;
                var m = Regex.Match(uri.Query, @"[?&]v=([A-Za-z0-9_-]{6,})");
                if (m.Success) return "https://www.youtube.com/watch?v=" + m.Groups[1].Value;
                m = Regex.Match(uri.AbsolutePath, @"^/(?:shorts|live|embed)/([A-Za-z0-9_-]{6,})");
                if (m.Success) return "https://www.youtube.com/watch?v=" + m.Groups[1].Value;
                if (host == "youtu.be") {
                    m = Regex.Match(uri.AbsolutePath, @"^/([A-Za-z0-9_-]{6,})");
                    if (m.Success) return "https://www.youtube.com/watch?v=" + m.Groups[1].Value;
                }
            } catch { }
            return url;
        }
        private static bool IsPlaylistUrl(string url)
        {
            // A single clicked video must NEVER be treated as a playlist:
            // facebook.com/<id>/videos/<id>/ and tiktok.com/@user/video/<id>
            // are single videos. The old substring test matched "/videos"
            // and "/@", ran with --yes-playlist --ignore-errors, produced
            // no file (empty "NA" folder), exited 0, and the newest-file
            // fallback then claimed an OLD song as the completed download.
            Uri uri;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out uri)) return false;
            string path = uri.AbsolutePath.ToLowerInvariant().TrimEnd('/');
            string query = uri.Query.ToLowerInvariant();
            // Single-video shapes win over every playlist signal.
            if (Regex.IsMatch(path, @"/(videos?|reel|reels|shorts|watch|live)/[^/]+$")) return false;
            if (path.Contains("/watch") || query.Contains("v=")) return false;
            if (query.Contains("list=")) return true;
            if (path.EndsWith("/playlist") || path.Contains("/playlist/")) return true;
            // Channel/profile tabs (no specific video id after them).
            if (path.EndsWith("/videos") || path.EndsWith("/streams") || path.EndsWith("/shorts")) return true;
            if (Regex.IsMatch(path, @"^/@[^/]+$")) return true;
            if (Regex.IsMatch(path, @"^/(channel|c|user)/[^/]+$")) return true;
            return false;
        }
        private static string HeaderArgs(DownloadItem item)
        {
            string a = "";
            try
            {
                if (item.RequestOptions != null)
                {
                    if (!string.IsNullOrWhiteSpace(item.RequestOptions.Referer)) a += " --referer " + Quote(item.RequestOptions.Referer);
                    if (!string.IsNullOrWhiteSpace(item.RequestOptions.CustomUserAgent)) a += " --user-agent " + Quote(item.RequestOptions.CustomUserAgent);
                    if (item.RequestOptions.Headers != null)
                        foreach (var h in item.RequestOptions.Headers)
                        { string hv = !string.IsNullOrEmpty(h.ProtectedValue) ? SecretStore.Unprotect(h.ProtectedValue) : (h.PlainValue ?? ""); if (!string.IsNullOrWhiteSpace(h.Name) && hv.Length > 0) a += " --add-header " + Quote(h.Name + ": " + hv); }
                }
            }
            catch { }
            return a;
        }
        public static bool IsMediaUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            string host = uri.Host.ToLowerInvariant();
            // Direct image files (Facebook/Instagram/X CDN photos) are
            // plain files: routing fbcdn/cdninstagram to yt-dlp made
            // image downloads fail. Segmented engine handles them.
            string directExt = System.IO.Path.GetExtension(uri.AbsolutePath);
            string[] imageExts = new string[] { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif", ".bmp", ".svg" };
            for (int i = 0; i < imageExts.Length; i++)
                if (directExt.Equals(imageExts[i], StringComparison.OrdinalIgnoreCase)) return false;
            // Direct media files (Instagram/Facebook story DASH CDN
            // .mp4, signed CDN audio/video) are plain files too:
            // routing them to yt-dlp's generic extractor failed live
            // on an Instagram story. Segmented engine + format
            // enforcement (MP4 merge / MP3 extract) handles them.
            string[] directMediaExts = new string[] { ".mp4", ".mov", ".webm", ".mkv",
                ".m4v", ".mp3", ".m4a", ".ogg", ".oga", ".opus", ".wav", ".flac", ".aac" };
            for (int i = 0; i < directMediaExts.Length; i++)
                if (directExt.Equals(directMediaExts[i], StringComparison.OrdinalIgnoreCase)) return false;
            if (host.EndsWith("twimg.com")) return false;
            // WhatsApp Web status/chat stream URLs are session-bound
            // direct files; yt-dlp's generic extractor failed on them
            // live (2026-12-26). Segmented engine + format
            // enforcement handles them; the overlay normally uploads
            // the exact stream from the signed-in page instead.
            if (host == "web.whatsapp.com" || host.EndsWith(".whatsapp.com")
                || host.EndsWith("whatsapp.net")) return false;
            // GitHub release/archive links are direct files. The browser
            // capture hands over the redirected signed URL
            // (release-assets.githubusercontent.com/<uuid>?...filename=x.exe)
            // whose path has NO extension, so it fell into yt-dlp generic
            // and failed live (2026-12-28). Segmented engine handles them.
            if (host == "github.com" && (uri.AbsolutePath.IndexOf("/releases/download/", StringComparison.OrdinalIgnoreCase) >= 0
                || uri.AbsolutePath.IndexOf("/archive/", StringComparison.OrdinalIgnoreCase) >= 0)) return false;
            if (host.EndsWith("githubusercontent.com")) return false;
            // Signed direct-file URLs naming the file in the query
            // (rscd / response-content-disposition filename=...): a real
            // file extension there means a plain file, not a media page.
            string query = Uri.UnescapeDataString(uri.Query ?? "");
            int fnAt = query.IndexOf("filename=", StringComparison.OrdinalIgnoreCase);
            if (fnAt >= 0)
            {
                string fn = query.Substring(fnAt + 9).Split('&', ';', '"', '\'')[0].Trim();
                string fnExt = System.IO.Path.GetExtension(fn);
                if (!string.IsNullOrEmpty(fnExt)
                    && !fnExt.Equals(".html", StringComparison.OrdinalIgnoreCase)
                    && !fnExt.Equals(".htm", StringComparison.OrdinalIgnoreCase)) return false;
            }
            string[] mediaHosts = new string[]
            {
                "youtube.com", "youtu.be", "youtube-nocookie.com",
                "facebook.com", "fb.watch", "fbcdn.net", "instagram.com", "cdninstagram.com",
                "twitter.com", "x.com", "tiktok.com", "vimeo.com",
                "dailymotion.com", "twitch.tv", "soundcloud.com",
                "reddit.com", "pinterest.com", "snapchat.com",
                "threads.net", "bilibili.com", "vk.com", "ok.ru",
                "t.me", "telegram.me", "web.telegram.org", "telegram.org"
            };
            for (int i = 0; i < mediaHosts.Length; i++)
                if (host == mediaHosts[i] || host.EndsWith("." + mediaHosts[i])) return true;
            // Any other site: page links (no file extension) go to yt-dlp generic extractor,
            // which supports 1000+ sites; direct files stay on the segmented engine.
            string path = uri.AbsolutePath;
            string ext = System.IO.Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return true;
            string[] pageExts = new string[] { ".html", ".htm", ".php", ".asp", ".aspx", ".jsp" };
            for (int i = 0; i < pageExts.Length; i++)
                if (ext.Equals(pageExts[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string FindYtDlp()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "tools", "yt-dlp.exe"),
                Path.Combine(baseDir, "yt-dlp.exe")
            };
            for (int i = 0; i < candidates.Length; i++)
                if (File.Exists(candidates[i])) return candidates[i];
            return null;
        }

        private static string Quote(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "\\\"") + "\"";
        }

        public static string UpdateTools()
        {
            return ToolsManager.UpdateAll();
        }

        public static DownloadOutcome Execute(
            DownloadItem item,
            CancellationToken pauseToken,
            CancellationToken cancelToken,
            Action onProgressChanged)
        {
            try
            {
                item.Url = NormalizeYoutubeUrl(item.Url);
                DownloadOutcome outcome = ExecuteCore(item, pauseToken, cancelToken, onProgressChanged);
                if (outcome.Success && !outcome.WasPaused && !outcome.WasCancelled)
                    outcome = EnforceMediaFormat(item, outcome, pauseToken, cancelToken, onProgressChanged, true);
                return outcome;
            }
            finally
            {
                try
                {
                    string id = Regex.Replace(item.Id ?? "", @"[^A-Za-z0-9_-]", "");
                    if (id.Length > 0) File.Delete(Path.Combine(Path.GetTempPath(), "SharafDownloaderCookies", id + ".txt"));
                }
                catch { }
            }
        }

        private static string MediaKindFor(DownloadItem item, string path)
        {
            string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
            string[] v = { ".mp4", ".mkv", ".webm", ".mov", ".avi", ".flv", ".wmv", ".m4v", ".ts", ".mpg", ".mpeg", ".3gp" };
            string[] a = { ".mp3", ".m4a", ".opus", ".ogg", ".wav", ".flac", ".aac", ".wma" };
            // An exact file (e.g. WhatsApp document) stays as-is,
            // even when its extension is an audio/video one.
            if (item != null && item.MediaType == "file") return null;
            bool isV = false, isA = false;
            foreach (string e in v) if (ext == e) isV = true;
            foreach (string e in a) if (ext == e) isA = true;
            // A known non-media file (.dat/.exe/.zip/.pdf...) is a plain
            // download even though the Add dialog defaults MediaType=video.
            if (!isV && !isA && ext.Length > 0) return null;
            if (item != null && (item.MediaType == "audio" || item.MediaType == "video")) return item.MediaType;
            if (isV) return "video";
            if (isA) return "audio";
            return null;
        }

        private class StreamInfo { public bool HasVideo; public bool HasAudio; public string VideoCodec = ""; public string AudioCodec = ""; public double Duration; }

        private static StreamInfo ProbeStreams(string path, CancellationToken pauseToken, CancellationToken cancelToken)
        {
            string ffprobe = ToolsManager.ToolPath("ffprobe.exe");
            if (ffprobe == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            Process proc = new Process();
            proc.StartInfo.FileName = ffprobe;
            proc.StartInfo.Arguments = "-v error -show_entries stream=codec_type,codec_name:stream_disposition=attached_pic:format=duration -of csv=p=0 " + Quote(path);
            proc.StartInfo.UseShellExecute = false; proc.StartInfo.CreateNoWindow = true;
            proc.StartInfo.RedirectStandardOutput = true; proc.StartInfo.RedirectStandardError = true;
            StreamInfo info = new StreamInfo();
            try
            {
                proc.Start();
                IntPtr job = MakeKillJob(proc);
                CancellationTokenRegistration pr = pauseToken.Register(delegate { KillTree(proc, job); });
                CancellationTokenRegistration cr = cancelToken.Register(delegate { KillTree(proc, job); });
                string outText = proc.StandardOutput.ReadToEnd();
                try { proc.WaitForExit(); } catch { }
                try { pr.Dispose(); cr.Dispose(); if (job != IntPtr.Zero) CloseHandle(job); } catch { }
                if (proc.ExitCode != 0) return null;
                foreach (string raw in outText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] parts = raw.Trim().Split(',');
                    if (parts.Length == 1)
                    {
                        double dur;
                        if (double.TryParse(parts[0].Trim(),
                            System.Globalization.NumberStyles.Any,
                            System.Globalization.CultureInfo.InvariantCulture, out dur))
                            info.Duration = dur;
                        continue;
                    }
                    if (parts.Length < 2) continue;
                    string codec = parts[0].Trim().ToLowerInvariant();
                    string type = parts[1].Trim().ToLowerInvariant();
                    bool attached = parts.Length >= 3 && parts[2].Trim() == "1";
                    if (type == "video" && !attached) { info.HasVideo = true; if (info.VideoCodec.Length == 0) info.VideoCodec = codec; }
                    if (type == "audio") { info.HasAudio = true; if (info.AudioCodec.Length == 0) info.AudioCodec = codec; }
                }
                return info;
            }
            catch { return null; }
        }

        // Enforce the user's rule on EVERY path: Video = MP4 with a real
        // video stream AND sound; Audio = MP3, audio-only (no video track,
        // cover art excepted). Convert/remux with ffmpeg when the source
        // arrived as webm/mkv/m4a/opus/etc. A result missing the required
        // stream is a failure, never a false success.
        public static DownloadOutcome EnforceMediaFormat(DownloadItem item, DownloadOutcome outcome,
            CancellationToken pauseToken, CancellationToken cancelToken, Action onProgressChanged, bool silentOk = false)
        {
            if (outcome == null || !outcome.Success || string.IsNullOrEmpty(outcome.SavedFilePath)
                || !File.Exists(outcome.SavedFilePath)) return outcome;
            string kind = MediaKindFor(item, outcome.SavedFilePath);
            if (kind == null) return outcome;
            string src = outcome.SavedFilePath;
            double expectedDur = (item != null && item.RequestOptions != null)
                ? item.RequestOptions.TrimSeconds : 0;
            // FB Story MSE container: exact video+audio DASH segments
            // captured from the opened element, merged losslessly.
            try
            {
                byte[] head = new byte[64];
                int headLen = 0;
                using (FileStream hfs = File.OpenRead(src))
                    headLen = hfs.Read(head, 0, head.Length);
                string headText = System.Text.Encoding.ASCII.GetString(head, 0, headLen);
                if (headText.StartsWith("SHARAFMSE1\n"))
                {
                    string[] lines = headText.Split('\n');
                    long vLen = long.Parse(lines[1]);
                    long aLen = long.Parse(lines[2]);
                    int headerLen = ("SHARAFMSE1\n" + lines[1] + "\n" + lines[2] + "\n").Length;
                    string dirM = Path.GetDirectoryName(src);
                    string vPath = Path.Combine(Path.GetTempPath(),
                        "sharaf-mse-v-" + Guid.NewGuid().ToString("N") + ".mp4");
                    string aPath = Path.Combine(Path.GetTempPath(),
                        "sharaf-mse-a-" + Guid.NewGuid().ToString("N") + ".mp4");
                    using (FileStream ifs = File.OpenRead(src))
                    {
                        ifs.Seek(headerLen, SeekOrigin.Begin);
                        using (FileStream vfs = File.Create(vPath))
                        {
                            byte[] buf = new byte[262144]; long left = vLen;
                            while (left > 0)
                            {
                                int n = ifs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                                if (n <= 0) break;
                                vfs.Write(buf, 0, n); left -= n;
                            }
                        }
                        if (aLen > 0)
                        {
                            using (FileStream afs = File.Create(aPath))
                            {
                                byte[] buf = new byte[262144]; long left = aLen;
                                while (left > 0)
                                {
                                    int n = ifs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                                    if (n <= 0) break;
                                    afs.Write(buf, 0, n); left -= n;
                                }
                            }
                        }
                    }
                    string ffM = ToolsManager.ToolPath("ffmpeg.exe");
                    string destM = Formatters.GetUniqueFilePath(dirM,
                        Path.GetFileNameWithoutExtension(src) + ".mp4");
                    string argsM = aLen > 0
                        ? "-n -fflags +genpts -i " + Quote(vPath) + " -fflags +genpts -i " + Quote(aPath)
                          + " -map 0:v:0 -map 1:a:0 -c:v copy -codec:a aac -b:a 192k"
                          + " -avoid_negative_ts make_zero -movflags +faststart " + Quote(destM)
                        : "-n -fflags +genpts -i " + Quote(vPath)
                          + " -f lavfi -i anullsrc=channel_layout=stereo:sample_rate=44100"
                          + " -map 0:v:0 -map 1:a:0 -c:v copy -codec:a aac -b:a 128k -shortest"
                          + " -avoid_negative_ts make_zero -movflags +faststart " + Quote(destM);
                    DownloadOutcome mergeO = ffM == null ? null
                        : RunFallbackTool(ffM, argsM, dirM, item, pauseToken,
                            cancelToken, ".mp4", null, destM);
                    try { File.Delete(vPath); } catch { }
                    try { File.Delete(aPath); } catch { }
                    if (mergeO != null && mergeO.Success && File.Exists(destM)
                        && new FileInfo(destM).Length > 0)
                    {
                        try { File.Delete(src); } catch { }
                        outcome.SavedFilePath = destM;
                        src = destM;
                    }
                    else
                    {
                        try { if (File.Exists(destM)) File.Delete(destM); } catch { }
                        if (mergeO != null && (mergeO.WasPaused || mergeO.WasCancelled))
                            return mergeO;
                        outcome.Success = false;
                        outcome.ErrorMessage = Loc.T(
                            "تعذر دمج مقاطع الستوري كاملة. افتح الستوري وحاول مجددًا.",
                            "Could not merge the complete story segments. Open the story and retry.");
                        return outcome;
                    }
                }
            }
            catch (Exception)
            {
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T(
                    "تعذر دمج مقاطع الستوري كاملة. افتح الستوري وحاول مجددًا.",
                    "Could not merge the complete story segments. Open the story and retry.");
                return outcome;
            }
            StreamInfo info = ProbeStreams(src, pauseToken, cancelToken);
            if (pauseToken.IsCancellationRequested) { outcome.Success = false; outcome.WasPaused = true; return outcome; }
            if (cancelToken.IsCancellationRequested) { outcome.Success = false; outcome.WasCancelled = true; return outcome; }
            if (info == null)
            {
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T("تعذر التحقق من مسارات الصوت والصورة في الملف.", "Could not verify the audio/video streams in the file.");
                return outcome;
            }


            if (item != null && item.MediaType != "image"
                && item.RequestOptions != null
                && item.RequestOptions.TrimSeconds > 0
                && info.Duration > item.RequestOptions.TrimSeconds + 1)
            {
                // FB story: signed file is the full linked video; keep
                // only the exact story segment the user opened.
                string ffT = ToolsManager.ToolPath("ffmpeg.exe");
                if (ffT != null)
                {
                    string dirT = Path.GetDirectoryName(src);
                    string destT = Formatters.GetUniqueFilePath(dirT,
                        Path.GetFileNameWithoutExtension(src) + ".mp4");
                    string durT = item.RequestOptions.TrimSeconds.ToString(
                        "0.###", System.Globalization.CultureInfo.InvariantCulture);
                    string argsT = "-n -i " + Quote(src) + " -t " + durT
                        + " -map 0:v:0"
                        + (info.HasAudio ? " -map 0:a:0" : "")
                        + " -codec:v libx264 -preset veryfast -crf 18"
                        + (info.HasAudio ? " -codec:a aac -b:a 192k" : "")
                        + " -movflags +faststart " + Quote(destT);
                    DownloadOutcome trimO = RunFallbackTool(ffT, argsT, dirT,
                        item, pauseToken, cancelToken, ".mp4", null, destT);
                    if (trimO.Success && File.Exists(destT)
                        && new FileInfo(destT).Length > 0)
                    {
                        item.RequestOptions.TrimSeconds = 0;
                        try { File.Delete(src); } catch { }
                        outcome.SavedFilePath = destT;
                        src = destT;
                        info = ProbeStreams(src, pauseToken, cancelToken);
                        if (info == null)
                        {
                            outcome.Success = false;
                            outcome.ErrorMessage = Loc.T("تعذر التحقق من مسارات الصوت والصورة في الملف.", "Could not verify the audio/video streams in the file.");
                            return outcome;
                        }
                    }
                    else
                    {
                        try { if (File.Exists(destT)) File.Delete(destT); } catch { }
                        if (trimO.WasPaused || trimO.WasCancelled) return trimO;
                    }
                }
            }
            if (item != null && item.MediaType == "image" && info.HasVideo)
            {
                // Image choice on a video page (FB story thumbnail via
                // permalink): extract a real frame as JPG, never leave
                // the MP4 as the "image" result.
                string ffI = ToolsManager.ToolPath("ffmpeg.exe");
                if (ffI != null)
                {
                    string dirI = Path.GetDirectoryName(src);
                    string destI = Formatters.GetUniqueFilePath(dirI,
                        Path.GetFileNameWithoutExtension(src) + ".jpg");
                    double atI = info.Duration > 2 ? 1 : 0;
                    string argsI = "-n -ss " + atI.ToString("0.###",
                        System.Globalization.CultureInfo.InvariantCulture)
                        + " -i " + Quote(src)
                        + " -frames:v 1 -q:v 2 " + Quote(destI);
                    DownloadOutcome imgO = RunFallbackTool(ffI, argsI, dirI,
                        item, pauseToken, cancelToken, ".jpg", null, destI);
                    if (imgO.Success && File.Exists(destI)
                        && new FileInfo(destI).Length > 0)
                    {
                        try { File.Delete(src); } catch { }
                        outcome.SavedFilePath = destI;
                        item.FileName = Path.GetFileName(destI);
                        long lenI = new FileInfo(destI).Length;
                        item.TotalBytes = lenI; item.DownloadedBytes = lenI;
                        item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
                        return outcome;
                    }
                    try { if (File.Exists(destI)) File.Delete(destI); } catch { }
                    if (imgO.WasPaused || imgO.WasCancelled) return imgO;
                }
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T("تعذر استخراج صورة من الفيديو.", "Could not extract an image from the video.");
                return outcome;
            }
            if (kind == "audio" && !info.HasAudio)
            {
                // Source itself is silent (e.g. a muted Telegram/Facebook
                // video): the user asked for Audio, so complete with a
                // silent MP3 of the same duration instead of failing
                // after the whole file already downloaded — the mirror
                // of the silent-AAC rule for Video below.
                if (silentOk && info.HasVideo)
                {
                    string ff4 = ToolsManager.ToolPath("ffmpeg.exe");
                    if (ff4 != null)
                    {
                        string dir4 = Path.GetDirectoryName(src);
                        string dest4 = Formatters.GetUniqueFilePath(dir4,
                            Path.GetFileNameWithoutExtension(src) + ".mp3");
                        // anullsrc is infinite: bound it by the source
                        // duration (-shortest alone never terminates).
                        double dur4 = info.Duration > 0 ? info.Duration : 1;
                        string args4 = "-n -i " + Quote(src)
                            + " -f lavfi -i anullsrc=channel_layout=stereo:sample_rate=44100"
                            + " -map 1:a:0 -codec:a libmp3lame -q:a 0 -t "
                            + dur4.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
                            + " " + Quote(dest4);
                        DownloadOutcome silA = RunFallbackTool(ff4, args4, dir4, item,
                            pauseToken, cancelToken, ".mp3", null, dest4);
                        if (silA.Success)
                        {
                            StreamInfo chk4 = ProbeStreams(dest4, pauseToken, cancelToken);
                            if (chk4 != null && chk4.HasAudio && !chk4.HasVideo)
                            {
                                try { File.Delete(src); } catch { }
                                outcome.SavedFilePath = dest4;
                                item.FileName = Path.GetFileName(dest4);
                                long len4 = new FileInfo(dest4).Length;
                                item.TotalBytes = len4; item.DownloadedBytes = len4;
                                item.StatusMessage = Loc.T(
                                    "اكتمل التنزيل — المصدر بلا صوت أصلًا، فالصوت صامت",
                                    "Download completed — the source has no sound, so the audio is silent");
                                return outcome;
                            }
                            try { File.Delete(dest4); } catch { }
                        }
                        if (silA.WasPaused || silA.WasCancelled) return silA;
                    }
                }
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T("الملف المنزّل لا يحتوي على صوت.", "The downloaded file contains no audio.");
                return outcome;
            }
            if (kind == "video" && info.HasVideo && !info.HasAudio
                && item.RequestOptions != null
                && !string.IsNullOrWhiteSpace(item.RequestOptions.AudioTrackUrl))
            {
                // Story DASH: merge the separate audio track.
                string ff2 = ToolsManager.ToolPath("ffmpeg.exe");
                if (ff2 != null)
                {
                    string dir2 = Path.GetDirectoryName(src);
                    string dest2 = Formatters.GetUniqueFilePath(dir2,
                        Path.GetFileNameWithoutExtension(src) + ".mp4");
                    string args2 = "-n -i " + Quote(src) + " -i " +
                        Quote(item.RequestOptions.AudioTrackUrl) +
                        " -map 0:v:0 -map 1:a:0 -c:v copy -codec:a aac -b:a 192k -shortest -movflags +faststart " +
                        Quote(dest2);
                    DownloadOutcome merged = RunFallbackTool(ff2, args2, dir2, item,
                        pauseToken, cancelToken, ".mp4", null, dest2);
                    if (merged.Success)
                    {
                        StreamInfo chk = ProbeStreams(dest2, pauseToken, cancelToken);
                        if (chk != null && chk.HasVideo && chk.HasAudio)
                        {
                            try { File.Delete(src); } catch { }
                            outcome.SavedFilePath = dest2;
                            item.FileName = Path.GetFileName(dest2);
                            long len2 = new FileInfo(dest2).Length;
                            item.TotalBytes = len2; item.DownloadedBytes = len2;
                            return outcome;
                        }
                        try { File.Delete(dest2); } catch { }
                    }
                }
            }
            if (kind == "video" && info.HasVideo && !info.HasAudio && silentOk)
            {
                // Source itself is silent (e.g. Facebook CGI reel): after
                // cookie/audio-track retries, complete it with a silent
                // AAC track instead of failing a good picture.
                string ff3 = ToolsManager.ToolPath("ffmpeg.exe");
                if (ff3 != null)
                {
                    string dir3 = Path.GetDirectoryName(src);
                    string dest3 = Formatters.GetUniqueFilePath(dir3,
                        Path.GetFileNameWithoutExtension(src) + ".mp4");
                    string copyTry = "-n -i " + Quote(src) + " -f lavfi -i anullsrc=channel_layout=stereo:sample_rate=44100 -map 0:v:0 -map 1:a:0 -c:v copy -codec:a aac -b:a 128k -shortest -movflags +faststart " + Quote(dest3);
                    string encTry = "-n -i " + Quote(src) + " -f lavfi -i anullsrc=channel_layout=stereo:sample_rate=44100 -map 0:v:0 -map 1:a:0 -codec:v libx264 -preset veryfast -crf 18 -codec:a aac -b:a 128k -shortest -movflags +faststart " + Quote(dest3);
                    string[] tries = (info.VideoCodec == "av1" || info.VideoCodec == "vp9" || info.VideoCodec == "vp8")
                        ? new string[] { encTry, copyTry } : new string[] { copyTry, encTry };
                    foreach (string a3 in tries)
                    {
                        DownloadOutcome sil = RunFallbackTool(ff3, a3, dir3, item,
                            pauseToken, cancelToken, ".mp4", null, dest3);
                        if (sil.Success)
                        {
                            StreamInfo chk3 = ProbeStreams(dest3, pauseToken, cancelToken);
                            if (chk3 != null && chk3.HasVideo && chk3.HasAudio)
                            {
                                try { File.Delete(src); } catch { }
                                outcome.SavedFilePath = dest3;
                                item.FileName = Path.GetFileName(dest3);
                                long len3 = new FileInfo(dest3).Length;
                                item.TotalBytes = len3; item.DownloadedBytes = len3;
                                item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
                                return outcome;
                            }
                            try { File.Delete(dest3); } catch { }
                        }
                        if (sil.WasPaused || sil.WasCancelled) return sil;
                    }
                }
            }
            if (kind == "video" && (!info.HasVideo || !info.HasAudio))
            {
                outcome.Success = false;
                outcome.ErrorMessage = !info.HasVideo
                    ? Loc.T("الملف المنزّل صوت فقط وليس فيديو.", "The downloaded file is audio-only, not a video.")
                    : Loc.T("الفيديو المنزّل بلا صوت.", "The downloaded video has no sound.");
                return outcome;
            }
            if (expectedDur > 0 && info.Duration > 0
                && info.Duration < expectedDur - 1.5)
            {
                try { File.Delete(src); } catch { }
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T(
                    "الملف المنزّل ناقص عن مدة الستوري الكاملة. افتح الستوري وحاول مجددًا.",
                    "The downloaded file is shorter than the complete story. Open the story and retry.");
                return outcome;
            }
            string ext = Path.GetExtension(src).ToLowerInvariant();
            bool already = kind == "audio"
                ? (ext == ".mp3" && info.AudioCodec == "mp3" && !info.HasVideo)
                : (ext == ".mp4" && info.HasVideo && info.HasAudio && (info.VideoCodec == "h264" || info.VideoCodec == "hevc" || info.VideoCodec == "mpeg4"));
            if (already) return outcome;
            string ffmpeg = ToolsManager.ToolPath("ffmpeg.exe");
            if (ffmpeg == null)
            {
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T("أداة ffmpeg غير موجودة للتحويل إلى MP4/MP3.", "ffmpeg is missing for MP4/MP3 conversion.");
                return outcome;
            }
            string dir = Path.GetDirectoryName(src);
            string dest = Formatters.GetUniqueFilePath(dir,
                Path.GetFileNameWithoutExtension(src) + (kind == "audio" ? ".mp3" : ".mp4"));
            item.StatusMessage = kind == "audio"
                ? Loc.T("جارٍ التحويل إلى MP3 (صوت فقط)...", "Converting to MP3 (audio only)...")
                : Loc.T("جارٍ التحويل إلى MP4 (صورة وصوت)...", "Converting to MP4 (video with sound)...");
            if (onProgressChanged != null) onProgressChanged();
            string ffArgs;
            if (kind == "audio")
                ffArgs = "-n -i " + Quote(src) + " -vn -map 0:a:0 -af aresample=async=1:first_pts=0 -codec:a libmp3lame -q:a 0 -id3v2_version 3 " + Quote(dest);
            else if ((info.VideoCodec == "h264" || info.VideoCodec == "hevc" || info.VideoCodec == "mpeg4")
                     && (info.AudioCodec == "aac" || info.AudioCodec == "mp3" || info.AudioCodec == "ac3"))
                ffArgs = "-n -i " + Quote(src) + " -map 0:v:0 -map 0:a:0 -c copy -movflags +faststart " + Quote(dest);
            else
                ffArgs = "-n -i " + Quote(src) + " -map 0:v:0 -map 0:a:0 -vf fps=30,setpts=N/(30*TB) -af aresample=async=1:first_pts=0 -codec:v libx264 -preset veryfast -crf 18 -codec:a aac -b:a 192k -video_track_timescale 30000 -movflags +faststart " + Quote(dest);
            DownloadOutcome conv = RunFallbackTool(ffmpeg, ffArgs, dir, item, pauseToken, cancelToken,
                kind == "audio" ? ".mp3" : ".mp4", null, dest);
            if (!conv.Success) return conv;
            StreamInfo check = ProbeStreams(dest, pauseToken, cancelToken);
            bool ok = check != null && !(expectedDur > 0 && check.Duration > 0
                && check.Duration < expectedDur - 1.5) && (kind == "audio"
                ? (check.HasAudio && !check.HasVideo && check.AudioCodec == "mp3")
                : (check.HasVideo && check.HasAudio));
            if (!ok)
            {
                try { File.Delete(dest); } catch { }
                outcome.Success = false;
                outcome.ErrorMessage = Loc.T("فشل التحقق من الملف بعد التحويل.", "The converted file failed stream verification.");
                return outcome;
            }
            try { File.Delete(src); } catch { }
            outcome.SavedFilePath = dest;
            item.FileName = Path.GetFileName(dest);
            long len = new FileInfo(dest).Length;
            item.TotalBytes = len; item.DownloadedBytes = len;
            item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
            return outcome;
        }

        // Normalize every media file in staging (playlists / gallery-dl
        // produce several); sidecars (.jpg/.vtt/...) are left alone.
        private static string NormalizeStagingFiles(string staging, DownloadItem item,
            CancellationToken pauseToken, CancellationToken cancelToken, Action onProgressChanged,
            string finalPath, out string error)
        {
            error = null;
            string[] mediaExts = { ".mp4", ".mkv", ".webm", ".mov", ".avi", ".flv", ".wmv", ".m4v", ".ts", ".mpg", ".mpeg", ".3gp",
                                   ".mp3", ".m4a", ".opus", ".ogg", ".wav", ".flac", ".aac", ".wma" };
            try
            {
                foreach (string f in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
                {
                    if (new FileInfo(f).Length == 0) continue;
                    if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    bool isMedia = false;
                    foreach (string e in mediaExts) if (ext == e) isMedia = true;
                    if (!isMedia) continue;
                    DownloadOutcome one = new DownloadOutcome { Success = true, SavedFilePath = f };
                    one = EnforceMediaFormat(item, one, pauseToken, cancelToken, onProgressChanged, true);
                    if (!one.Success) { error = one.ErrorMessage; return null; }
                    if (string.Equals(f, finalPath, StringComparison.OrdinalIgnoreCase))
                        finalPath = one.SavedFilePath;
                }
            }
            catch (Exception ex) { error = ex.Message; return null; }
            return finalPath;
        }

        // Telegram via TDLib (the user's own in-app login) is tried
        // first whenever it is configured: it is the only path that
        // reliably fetches "Media is too big" posts and private
        // t.me/c links. Returns null when TDLib is not configured, so
        // the embed/browser-session paths below remain as fallback.
        private static DownloadOutcome TryTdLib(DownloadItem item, string url,
            string chatId, string messageId, string username,
            CancellationToken pauseToken, CancellationToken cancelToken,
            Action onProgressChanged)
        {
            if (!TdLibEngine.IsConfigured) return null;
            TdLibEngine.Result r = TdLibEngine.DownloadMessage(url, chatId,
                messageId, username, item, pauseToken, cancelToken, onProgressChanged);
            if (r.WasPaused) return new DownloadOutcome { WasPaused = true };
            if (r.WasCancelled) return new DownloadOutcome { WasCancelled = true };
            if (r.NotConfigured) return null;
            if (!r.Success)
            {
                LogLatency("telegram-tdlib-failed " + (r.Error ?? "-"));
                if (r.NotAuthorized)
                    return new DownloadOutcome { ErrorMessage = r.Error };
                return null; // fall back to embed / browser session
            }
            string folder = SaveFolder(item);
            string staging = StagingDir(item, folder);
            string dest = Path.Combine(staging,
                Formatters.SanitizeFileName(r.SuggestedName ?? "Telegram video.mp4"));
            File.Copy(r.LocalPath, dest, true);
            string finalDest = MoveToUnique(dest, staging, folder);
            CleanupStaging(staging);
            long len = new FileInfo(finalDest).Length;
            item.FileName = Path.GetFileName(finalDest);
            item.TotalBytes = len; item.DownloadedBytes = len;
            item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
            LogLatency("telegram-tdlib-ok bytes=" + len + " name=" + item.FileName);
            return new DownloadOutcome { Success = true, SavedFilePath = finalDest };
        }

        // Telegram: small public posts resolve through the embed page
        // (direct CDN media). Large public posts ("Media is too big"),
        // private t.me/c links and web.telegram.org message links go
        // through TDLib when signed in, else are handed to the
        // extension, which captures the stream inside the user's
        // signed-in Telegram Web session (see TelegramJob above).
        // Never fall through to yt-dlp for a t.me post: its telegram:embed
        // extractor returns nothing for exactly these posts.
        private static DownloadOutcome TryTelegram(DownloadItem item,
            CancellationToken pauseToken, CancellationToken cancelToken, Action onProgressChanged)
        {
            Uri uri;
            if (!Uri.TryCreate((item.Url ?? "").Trim(), UriKind.Absolute, out uri)) return null;
            string host = uri.Host.ToLowerInvariant();
            bool isTme = host == "t.me" || host == "telegram.me" || host.EndsWith(".t.me");
            bool isWeb = host == "web.telegram.org";
            if (!isTme && !isWeb) return null;
            string[] seg = uri.AbsolutePath.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            bool audioOnly = item.MediaType == "audio";
            string ext = audioOnly ? ".mp3" : ".mp4";

            if (isWeb)
            {
                // A progressive stream URL alone is session-bound and
                // short-lived; only the overlay inside the open chat can
                // capture it. A chat hash with a message id can hand off.
                string frag = uri.Fragment ?? "";
                Match hm = Regex.Match(frag, @"-100(\d+)(?:[_/](\d+))?");
                if (hm.Success && hm.Groups[2].Success)
                {
                    DownloadOutcome td = TryTdLib(item, null, hm.Groups[1].Value,
                        hm.Groups[2].Value, null, pauseToken, cancelToken, onProgressChanged);
                    if (td != null) return td;
                    TelegramJob job = RegisterTelegramJob(item, hm.Groups[1].Value,
                        hm.Groups[2].Value, null, null);
                    return WaitTelegramJob(item, job, pauseToken, cancelToken, onProgressChanged);
                }
                return new DownloadOutcome { ErrorMessage = Loc.T(
                    "هذا رابط محادثة أو بث تيليجرام لا يحدد رسالة بعينها. انسخ رابط الرسالة (t.me) والصقه هنا، أو افتح الفيديو في Telegram Web واضغط زر شعار البرنامج فوقه واختر Audio أو Video.",
                    "This Telegram chat/stream link does not identify one message. Copy the message link (t.me) and paste it here, or open the video in Telegram Web and use the program logo button above it.") };
            }
            if (seg.Length >= 1 && (seg[0] == "joinchat" || seg[0].StartsWith("+")))
            {
                return new DownloadOutcome { ErrorMessage = Loc.T(
                    "هذا رابط دعوة لتيليجرام وليس رابط رسالة. انضم أولًا ثم انسخ رابط الرسالة نفسها والصقه هنا.",
                    "This is a Telegram invite link, not a message link. Join first, then copy the message link itself and paste it here.") };
            }
            // Overlay story identity t.me/sharaf-story?peer=&name=&index=
            // &count=&duration= — resolved by TDLib active stories with
            // count/duration verification (never a different story).
            if (seg.Length >= 1 && seg[0] == "sharaf-story")
            {
                DownloadOutcome tdOverlayStory = TryTdLib(item, item.Url, null, null,
                    null, pauseToken, cancelToken, onProgressChanged);
                if (tdOverlayStory != null) return tdOverlayStory;
                return new DownloadOutcome { ErrorMessage = Loc.T(
                    "تعذر تحديد قصة تيليجرام المفتوحة بدقة، فلم يتم تنزيل قصة مختلفة. افتح القصة نفسها وحاول مجددًا بعلامة البرنامج.",
                    "The open Telegram story could not be identified exactly, so no different story was downloaded. Open the exact story and retry with the program mark.") };
            }
            // Story link t.me/<username>/s/<id> or t.me/c/<chat>/s/<id>:
            // TDLib only (embed/yt-dlp cannot read stories).
            if ((seg.Length >= 3 && seg[1] == "s" && Regex.IsMatch(seg[2], @"^\d+$"))
                || (seg.Length >= 4 && seg[0] == "c" && seg[2] == "s" && Regex.IsMatch(seg[3], @"^\d+$")))
            {
                DownloadOutcome tdStory = TryTdLib(item, item.Url, null, null,
                    null, pauseToken, cancelToken, onProgressChanged);
                if (tdStory != null) return tdStory;
                return new DownloadOutcome { ErrorMessage = Loc.T(
                    "قصص تيليجرام تحتاج تسجيل دخولك إلى تيليجرام داخل البرنامج: الإعدادات ← المتصفح ← تسجيل دخول تيليجرام، ثم أعد المحاولة.",
                    "Telegram stories need your in-app Telegram login: Settings > Browser > Telegram login, then retry.") };
            }
            if (seg.Length >= 3 && seg[0] == "c" && Regex.IsMatch(seg[1], @"^\d+$")
                && Regex.IsMatch(seg[2], @"^\d+$"))
            {
                DownloadOutcome tdPrivate = TryTdLib(item, item.Url, seg[1], seg[2],
                    null, pauseToken, cancelToken, onProgressChanged);
                if (tdPrivate != null) return tdPrivate;
                TelegramJob job = RegisterTelegramJob(item, seg[1], seg[2], null, null);
                return WaitTelegramJob(item, job, pauseToken, cancelToken, onProgressChanged);
            }
            if (seg.Length < 2 || !Regex.IsMatch(seg[1], @"^\d+$")) return null;
            string username = seg[0], messageId = seg[1];
            // Signed-in TDLib first: original quality, and it works for
            // the "Media is too big" posts the embed page withholds.
            DownloadOutcome tdPublic = TryTdLib(item, item.Url, null, messageId,
                username, pauseToken, cancelToken, onProgressChanged);
            if (tdPublic != null) return tdPublic;
            string embed = "https://t.me/" + username + "/" + messageId + "?embed=1";
            string html = null;
            try
            {
                item.StatusMessage = Loc.T("جارٍ قراءة منشور تيليجرام...", "Reading the Telegram post...");
                if (onProgressChanged != null) onProgressChanged();
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(embed);
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36";
                req.Timeout = 30000;
                using (WebResponse resp = req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8))
                    html = sr.ReadToEnd();
            }
            catch (Exception ex) { LogLatency("telegram-embed-fetch-failed " + ex.Message); }
            if (html != null)
            {
                string mediaUrl = null;
                bool imageOnly = item.MediaType == "image";
                string[] patterns = audioOnly
                    ? new string[] { @"<audio[^>]*src=""([^""]+)""", @"tgme_widget_message_(?:voice|audio)[^>]*src=""([^""]+)""",
                                     @"<video[^>]*src=""([^""]+)""", @"og:video(?::url)?"" content=""([^""]+)""" }
                    : imageOnly
                    ? new string[] { @"tgme_widget_message_photo_wrap[^>]*style=""[^""]*url\('([^']+)'\)",
                                     @"og:image"" content=""([^""]+)""" }
                    : new string[] { @"<video[^>]*src=""([^""]+)""", @"og:video(?::url)?"" content=""([^""]+)""",
                                     @"<audio[^>]*src=""([^""]+)""",
                                     @"tgme_widget_message_photo_wrap[^>]*style=""[^""]*url\('([^']+)'\)",
                                     @"og:image"" content=""([^""]+)""" };
                foreach (string p in patterns)
                {
                    Match m = Regex.Match(html, p, RegexOptions.IgnoreCase);
                    if (m.Success) { mediaUrl = WebUtility.HtmlDecode(m.Groups[1].Value); break; }
                }
                string title = null;
                Match dm = Regex.Match(html, @"og:description"" content=""([^""]+)""", RegexOptions.IgnoreCase);
                if (dm.Success) title = WebUtility.HtmlDecode(dm.Groups[1].Value).Trim();
                if (!string.IsNullOrWhiteSpace(title))
                {
                    string[] lines = title.Split(new char[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    title = lines.Length > 0 ? lines[0].Trim() : title;
                    if (title.Length > 80) title = title.Substring(0, 80).Trim();
                }
                if (string.IsNullOrWhiteSpace(title) || title.Length < 3)
                {
                    Match tm = Regex.Match(html, @"og:title"" content=""([^""]+)""", RegexOptions.IgnoreCase);
                    if (tm.Success) title = WebUtility.HtmlDecode(tm.Groups[1].Value).Trim();
                }
                if (string.IsNullOrWhiteSpace(title) || title.Length > 90)
                    title = "Telegram " + username + " " + messageId;
                foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '-');
                if (!string.IsNullOrEmpty(mediaUrl))
                {
                    string staging = null;
                    try
                    {
                        string folder = SaveFolder(item);
                        staging = StagingDir(item, folder);
                        string mediaPath = mediaUrl.Split('?')[0].ToLowerInvariant();
                        string destExt = mediaPath.EndsWith(".ogg") ? ".ogg"
                            : mediaPath.EndsWith(".mp3") ? ".mp3"
                            : mediaPath.EndsWith(".jpg") || mediaPath.EndsWith(".jpeg") ? ".jpg"
                            : mediaPath.EndsWith(".png") ? ".png"
                            : mediaPath.EndsWith(".webp") ? ".webp" : ".mp4";
                        string dest = Path.Combine(staging, title + destExt);
                        HttpWebRequest dl = (HttpWebRequest)WebRequest.Create(mediaUrl);
                        dl.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36";
                        dl.Referer = embed; dl.Timeout = 60000;
                        using (WebResponse resp = dl.GetResponse())
                        using (Stream rs = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                        {
                            byte[] buf = new byte[131072]; int n; long done = 0;
                            item.TotalBytes = resp.ContentLength;
                            while ((n = rs.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (pauseToken.IsCancellationRequested) return new DownloadOutcome { WasPaused = true };
                                if (cancelToken.IsCancellationRequested)
                                {
                                    CleanupStaging(staging);
                                    return new DownloadOutcome { WasCancelled = true };
                                }
                                fs.Write(buf, 0, n); done += n;
                                item.DownloadedBytes = done;
                                item.Status = DownloadStatus.Downloading;
                                item.StatusMessage = Loc.T("جارٍ التنزيل من تيليجرام...", "Downloading from Telegram...");
                                if (onProgressChanged != null) onProgressChanged();
                            }
                        }
                        if (File.Exists(dest) && new FileInfo(dest).Length > 0)
                        {
                            string finalDest = MoveToUnique(dest, staging, folder);
                            CleanupStaging(staging);
                            long len = new FileInfo(finalDest).Length;
                            item.FileName = Path.GetFileName(finalDest);
                            item.TotalBytes = len; item.DownloadedBytes = len;
                            item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
                            return new DownloadOutcome { Success = true, SavedFilePath = finalDest };
                        }
                    }
                    catch (Exception ex)
                    {
                        LogLatency("telegram-embed-media-failed " + ex.Message);
                        if (!pauseToken.IsCancellationRequested && staging != null) CleanupStaging(staging);
                    }
                }
                // No direct media: "Media is too big" (or login-walled).
                // data-peer="c<chatId>_<accessHash>" gives the exact chat.
                string chatId = null;
                Match pm = Regex.Match(html, @"data-peer=""c(\d+)_", RegexOptions.IgnoreCase);
                if (pm.Success) chatId = pm.Groups[1].Value;
                bool tooBig = html.IndexOf("Media is too big", StringComparison.OrdinalIgnoreCase) >= 0;
                LogLatency("telegram-embed-no-media tooBig=" + tooBig + " chat=" + (chatId ?? "-")
                    + " msg=" + messageId);
                item.FileName = title + ext;
                TelegramJob job = RegisterTelegramJob(item, chatId, messageId, username, title);
                return WaitTelegramJob(item, job, pauseToken, cancelToken, onProgressChanged);
            }
            // Embed unreachable: still hand off by username/message.
            TelegramJob fallbackJob = RegisterTelegramJob(item, null, messageId, username, null);
            return WaitTelegramJob(item, fallbackJob, pauseToken, cancelToken, onProgressChanged);
        }

        private static DownloadOutcome ExecuteCore(
            DownloadItem item,
            CancellationToken pauseToken,
            CancellationToken cancelToken,
            Action onProgressChanged)
        {
            DownloadOutcome tg = TryTelegram(item, pauseToken, cancelToken, onProgressChanged);
            if (tg != null) return tg;
            // Stories: gallery-dl has dedicated Instagram story/highlight
            // extractors (yt-dlp does not); instaloader is the second
            // (instaloader has no standalone Windows build; not bundled.)
            bool igStory = Regex.IsMatch(item.Url ?? "", "instagram\\.com/stories/", RegexOptions.IgnoreCase);
            bool igStoryExact = Regex.IsMatch(item.Url ?? "", "instagram\\.com/stories/[^/]+/\\d+", RegexOptions.IgnoreCase);
            if (igStory && !igStoryExact)
            {
                // A bare /stories/<user>/ link names no single story;
                // downloading "a" story from it delivered a different
                // story than the one clicked (2026-12-26). Fail clearly.
                return new DownloadOutcome { ErrorMessage = Loc.T(
                    "افتح القصة نفسها في إنستجرام ثم نزّلها بعلامة البرنامج، حتى لا يتم تنزيل قصة مختلفة.",
                    "Open the exact Instagram story, then download it with the program mark, so a different story is not downloaded.") };
            }
            if (Regex.IsMatch(item.Url ?? "", "instagram\\.com/stories/|facebook\\.com/stories/", RegexOptions.IgnoreCase)
                && ToolsManager.ToolPath("gallery-dl.exe") != null)
            {
                item.StatusMessage = Loc.T("تتم محاولة القصة باستخدام gallery-dl...", "Trying the story with gallery-dl...");
                if (onProgressChanged != null) onProgressChanged();
                DownloadOutcome lastGal = null;
                foreach (string gm in new string[] { "item", "browser", "none" })
                {
                    if (gm == "item" && !HasItemCookies(item)) continue;
                    var gal = ExecuteGallery(item, pauseToken, cancelToken, onProgressChanged, gm);
                    if (gal.Success) gal = EnforceMediaFormat(item, gal, pauseToken, cancelToken, onProgressChanged, true);
                    if (gal.Success || gal.WasPaused || gal.WasCancelled) return gal;
                    lastGal = gal;
                }
                // Exact IG story: never fall through to yt-dlp/generic,
                // which could deliver a neighbouring story instead.
                if (igStoryExact && lastGal != null) return lastGal;
            }
            // Fastest start: public content first WITHOUT browser cookies
            // (cookie-DB extraction each run was a major start delay and can
            // fail locked). Only if the site demands login do we retry with
            // the user's own browser cookies / cookies.txt.
            bool hasCookieSource = HasItemCookies(item)
                || (!string.IsNullOrWhiteSpace(CookiesFilePath) && File.Exists(CookiesFilePath))
                || (!string.IsNullOrEmpty(CookieBrowser) && CookieBrowser != "none");
            DownloadOutcome outcome = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, false);
            if (outcome.Success)
                outcome = EnforceMediaFormat(item, outcome, pauseToken, cancelToken, onProgressChanged);
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled && hasCookieSource
                && outcome.ErrorMessage != null && (NeedsLogin(outcome.ErrorMessage)
                    || (outcome.ErrorMessage.IndexOf("audio-only", StringComparison.OrdinalIgnoreCase) >= 0 || outcome.ErrorMessage.IndexOf("صوت فقط") >= 0)
                    || outcome.ErrorMessage.IndexOf("no sound", StringComparison.OrdinalIgnoreCase) >= 0
                    || outcome.ErrorMessage.IndexOf("Requested format is not available", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                item.StatusMessage = Loc.T("يتطلب هذا المحتوى تسجيل الدخول — تتم المحاولة بملفات تعريف ارتباط حسابك...", "This content needs login — retrying with your account cookies...");
                if (onProgressChanged != null) onProgressChanged();
                // Try the configured browser first, then the others the user
                // may actually be signed in on (e.g. Brave while the setting
                // still says Edge — Facebook feed videos failed that way).
                string[] cookieBrowsers = new string[] { "item", CookieBrowser, "brave", "edge", "chrome", "firefox" };
                string itemCookieError = null;
                var triedBrowsers = new System.Collections.Generic.HashSet<string>();
                foreach (string cb in cookieBrowsers)
                {
                    if (string.IsNullOrWhiteSpace(cb) || cb == "none" || !triedBrowsers.Add(cb)) continue;
                    if (cb == "item" && !HasItemCookies(item)) continue;
                    item.DownloadedBytes = 0;
                    outcome = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, true, false, false, false, false, cb);
                    if (outcome.Success)
                        outcome = EnforceMediaFormat(item, outcome, pauseToken, cancelToken, onProgressChanged);
                    if (cb == "item" && !outcome.Success) itemCookieError = outcome.ErrorMessage;
                    if (outcome.Success || outcome.WasPaused || outcome.WasCancelled) break;
                    if (outcome.ErrorMessage == null || (!NeedsLogin(outcome.ErrorMessage)
                        && (outcome.ErrorMessage.IndexOf("audio-only", StringComparison.OrdinalIgnoreCase) < 0 && outcome.ErrorMessage.IndexOf("صوت فقط") < 0)
                        && outcome.ErrorMessage.IndexOf("no sound", StringComparison.OrdinalIgnoreCase) < 0
                        && outcome.ErrorMessage.IndexOf("Requested format is not available", StringComparison.OrdinalIgnoreCase) < 0)) break;
                }
                if (!outcome.Success && itemCookieError != null && outcome.ErrorMessage != null
                    && outcome.ErrorMessage.IndexOf("Could not copy", StringComparison.OrdinalIgnoreCase) >= 0)
                    outcome.ErrorMessage = itemCookieError;
                if (!outcome.Success && outcome.ErrorMessage != null && outcome.ErrorMessage.IndexOf("cookie", StringComparison.OrdinalIgnoreCase) >= 0)
                    outcome.ErrorMessage += Loc.T(" — يتطلب هذا المحتوى تسجيل الدخول: أغلق المتصفح وحاول مجددًا، أو ضع ملف cookies.txt من حسابك في الإعدادات ← المتصفح.", " — this content needs login: close the browser and retry, or set a cookies.txt from your own account in Settings > Browser.");
            }
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled && outcome.ErrorMessage != null
                && (outcome.ErrorMessage.IndexOf("subtitle", StringComparison.OrdinalIgnoreCase) >= 0
                    || outcome.ErrorMessage.IndexOf("thumbnail", StringComparison.OrdinalIgnoreCase) >= 0
                    || Regex.IsMatch(outcome.ErrorMessage, @"No such file or directory:.*\.(jpg|jpeg|png|webp)", RegexOptions.IgnoreCase)
                    || outcome.ErrorMessage.IndexOf("Postprocessing:", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                item.StatusMessage = Loc.T("رُفضت الترجمة/الصورة — سيستمر الفيديو من دونها...", "Subtitles/thumbnail refused — continuing video without them...");
                if (onProgressChanged != null) onProgressChanged();
                var retry = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, false, false, true);
                if (retry.Success || retry.WasPaused || retry.WasCancelled) return retry;
                outcome = retry;
            }
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled && outcome.ErrorMessage != null
                && outcome.ErrorMessage.IndexOf("unable to open for writing", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                item.StatusMessage = Loc.T("اسم الملف غير صالح — تتم المحاولة باسم آمن...", "Invalid filename — retrying with a safe name...");
                if (onProgressChanged != null) onProgressChanged();
                var safeRetry = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, hasCookieSource, false, true, false, false,
                    HasItemCookies(item) ? "item" : null, true);
                if (safeRetry.Success)
                    safeRetry = EnforceMediaFormat(item, safeRetry, pauseToken, cancelToken, onProgressChanged);
                if (safeRetry.Success || safeRetry.WasPaused || safeRetry.WasCancelled) return safeRetry;
                outcome = safeRetry;
            }
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled && outcome.ErrorMessage != null
                && (outcome.ErrorMessage.IndexOf("Unsupported URL", StringComparison.OrdinalIgnoreCase) >= 0
                    || outcome.ErrorMessage.IndexOf("Unable to extract", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                item.StatusMessage = Loc.T("تتم المحاولة باستخدام المحرك العام...", "Trying the generic extractor...");
                if (onProgressChanged != null) onProgressChanged();
                var generic = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, false, true);
                if (generic.Success || generic.WasPaused || generic.WasCancelled) return generic;
                outcome = generic;
            }
            // Instagram and similar sites often expose only a combined
            // video+audio format, no audio-only stream. If the audio run
            // failed for any extraction/postprocessing reason, download
            // the combined best format and extract MP3 with ffmpeg,
            // without thumbnail/metadata/chapter embedding.
            bool audioItem = item.MediaType == "audio"
                || (item.FileName ?? "").ToLowerInvariant().EndsWith(".mp3");
            if (audioItem && !outcome.Success && !outcome.WasPaused && !outcome.WasCancelled)
            {
                item.StatusMessage = Loc.T("لا توجد صيغة صوت منفصلة — يُنزَّل الفيديو ويُستخرج الصوت MP3...", "No separate audio format — downloading video and extracting MP3...");
                if (onProgressChanged != null) onProgressChanged();
                item.DownloadedBytes = 0;
                bool withCookies = hasCookieSource && outcome.ErrorMessage != null && NeedsLogin(outcome.ErrorMessage);
                var fallback = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, withCookies, false, true, true);
                if (fallback.Success || fallback.WasPaused || fallback.WasCancelled) return fallback;
                outcome = fallback;
            }
            // aria2 retry for network-ish failures (multi-connection).
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled
                && ToolsManager.ToolPath("aria2c.exe") != null && outcome.ErrorMessage != null
                && Regex.IsMatch(outcome.ErrorMessage, "timed out|timeout|connection|network|503|502|429|fragment|HTTP Error 5", RegexOptions.IgnoreCase))
            {
                item.StatusMessage = Loc.T("تتم المحاولة باستخدام aria2 بعدة اتصالات...", "Retrying with aria2 multi-connection...");
                if (onProgressChanged != null) onProgressChanged();
                var aria = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, false, false, true, false, true);
                if (aria.Success || aria.WasPaused || aria.WasCancelled) return aria;
                outcome = aria;
            }
            // Stale-page fallback: primary URL may be an expired signed
            // CDN link; retry the page/permalink URL (with the fresh
            // session cookies the extension exported at click time).
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled
                && item.RequestOptions != null && !string.IsNullOrWhiteSpace(item.RequestOptions.FallbackUrl)
                && !string.Equals(item.RequestOptions.FallbackUrl, item.Url, StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(item.RequestOptions.FallbackUrl, "facebook\\.com|instagram\\.com|youtube\\.com|youtu\\.be|tiktok\\.com|(x|twitter)\\.com", RegexOptions.IgnoreCase)
                && !Regex.IsMatch(item.RequestOptions.FallbackUrl, "^(https?://[^/]+)/(\\?|#|$|explore/?(\\?|#|$)|home/?(\\?|#|$)|feed/?(\\?|#|$)|reels/?(\\?|#|$))", RegexOptions.IgnoreCase))
            {
                item.StatusMessage = Loc.T("انتهت صلاحية الرابط — تتم المحاولة من رابط المنشور...", "Link expired — retrying from the post link...");
                if (onProgressChanged != null) onProgressChanged();
                string origUrl = item.Url;
                item.Url = item.RequestOptions.FallbackUrl;
                item.DownloadedBytes = 0;
                var fbOutcome = ExecuteInternal(item, pauseToken, cancelToken, onProgressChanged, hasCookieSource, false, false, false, false,
                    HasItemCookies(item) ? "item" : null);
                if (fbOutcome.Success)
                    fbOutcome = EnforceMediaFormat(item, fbOutcome, pauseToken, cancelToken, onProgressChanged);
                if (fbOutcome.Success || fbOutcome.WasPaused || fbOutcome.WasCancelled) return fbOutcome;
                item.Url = origUrl;
                // Keep the original error: a general-page fallback
                // must not mask why the video itself failed.
                if (string.IsNullOrWhiteSpace(outcome.ErrorMessage))
                    outcome = fbOutcome;
            }
            // gallery-dl fallback: image galleries / sites yt-dlp cannot extract.
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled
                && ToolsManager.ToolPath("gallery-dl.exe") != null)
            {
                item.StatusMessage = Loc.T("تتم المحاولة باستخدام gallery-dl...", "Trying gallery-dl...");
                if (onProgressChanged != null) onProgressChanged();
                string[] galModes = new string[] { "item", "none", "browser" };
                foreach (string gm in galModes)
                {
                    if (gm == "item" && !HasItemCookies(item)) continue;
                    var gal = ExecuteGallery(item, pauseToken, cancelToken, onProgressChanged, gm);
                    if (gal.Success || gal.WasPaused || gal.WasCancelled) return gal;
                }
            }
            // streamlink fallback: live streams yt-dlp refused.
            if (!outcome.Success && !outcome.WasPaused && !outcome.WasCancelled
                && ToolsManager.StreamlinkPath != null
                && Regex.IsMatch(item.Url ?? "", "twitch\\.tv|/live|live\\.", RegexOptions.IgnoreCase))
            {
                item.StatusMessage = Loc.T("تتم المحاولة باستخدام streamlink للبث المباشر...", "Trying streamlink for the live stream...");
                if (onProgressChanged != null) onProgressChanged();
                var sl = ExecuteStreamlink(item, pauseToken, cancelToken, onProgressChanged);
                if (sl.Success || sl.WasPaused || sl.WasCancelled) return sl;
            }
            return outcome;
        }

        // Every media item downloads into its OWN staging folder, so a
        // re-download can never see (and claim/skip) the previous copy in
        // the save folder. On success the fresh file moves to a unique
        // (2)/(3)/(4) name. Pause keeps staging for resume.
        private static string StagingDir(DownloadItem item, string folder)
        {
            // Staging lives in LocalAppData temp, never the save folder;
            // a legacy staging folder is migrated so .part resume works.
            return TempWorkspace.EnsureMediaDir(item);
        }
        private static string MoveToUnique(string src, string staging, string folder)
        {
            string relDir = "";
            try
            {
                string srcDir = Path.GetDirectoryName(Path.GetFullPath(src));
                string stg = Path.GetFullPath(staging).TrimEnd('\\');
                if (srcDir.StartsWith(stg, StringComparison.OrdinalIgnoreCase))
                    relDir = srcDir.Substring(stg.Length).TrimStart('\\');
            }
            catch { }
            string destDir = relDir.Length > 0 ? Path.Combine(folder, relDir) : folder;
            try { Directory.CreateDirectory(destDir); } catch { }
            string dest = Formatters.GetUniqueFilePath(destDir, Path.GetFileName(src));
            File.Move(src, dest);
            return dest;
        }
        private static void CleanupStaging(string staging)
        {
            TempWorkspace.DeleteDir(staging);
        }
        private static DownloadOutcome RunFallbackTool(string exe, string args, string folder,
            DownloadItem item, CancellationToken pauseToken, CancellationToken cancelToken, string extFilter,
            string moveToFolder = null, string expectedPath = null, string exactNameContains = null)
        {
            DownloadOutcome outcome = new DownloadOutcome();
            DateTime runStartUtc = DateTime.UtcNow;
            Process proc = new Process();
            proc.StartInfo.FileName = exe; proc.StartInfo.Arguments = args;
            proc.StartInfo.UseShellExecute = false; proc.StartInfo.CreateNoWindow = true;
            proc.StartInfo.RedirectStandardOutput = true; proc.StartInfo.RedirectStandardError = true;
            proc.StartInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
            proc.StartInfo.StandardErrorEncoding = System.Text.Encoding.UTF8;
            proc.StartInfo.WorkingDirectory = folder;
            try { proc.StartInfo.EnvironmentVariables["PATH"] = ToolsManager.ToolsDir + ";" + Environment.GetEnvironmentVariable("PATH"); } catch { }
            string lastError = null;
            // Snapshot a pre-existing expected output so a stale file
            // from an earlier run can never pose as this run's result.
            bool expectedExisted = !string.IsNullOrEmpty(expectedPath) && File.Exists(expectedPath);
            long expectedOldLength = expectedExisted ? new FileInfo(expectedPath).Length : -1;
            DateTime expectedOldWriteUtc = expectedExisted
                ? new FileInfo(expectedPath).LastWriteTimeUtc : DateTime.MinValue;
            try { proc.Start(); } catch (Exception ex) { outcome.ErrorMessage = ex.Message; return outcome; }
            IntPtr job = MakeKillJob(proc);
            CancellationTokenRegistration pr = pauseToken.Register(delegate { KillTree(proc, job); });
            CancellationTokenRegistration cr = cancelToken.Register(delegate { KillTree(proc, job); });
            Thread err = new Thread(new ThreadStart(delegate {
                try { string l; while ((l = proc.StandardError.ReadLine()) != null) if (l.Trim().Length > 0) lastError = l.Trim(); } catch { }
            })); err.IsBackground = true; err.Start();
            try { string l; while ((l = proc.StandardOutput.ReadLine()) != null) { if (l.Contains("ERROR")) lastError = l.Trim(); } } catch { }
            try { proc.WaitForExit(); } catch { }
            int exitCode;
            try { exitCode = proc.ExitCode; } catch { exitCode = -1; }
            try { pr.Dispose(); cr.Dispose(); if (job != IntPtr.Zero) CloseHandle(job); } catch { }
            if (cancelToken.IsCancellationRequested)
            {
                outcome.WasCancelled = true;
                if (!string.IsNullOrEmpty(moveToFolder)) CleanupStaging(folder);
                return outcome;
            }
            if (pauseToken.IsCancellationRequested) { outcome.WasPaused = true; return outcome; }
            if (exitCode != 0 && !string.IsNullOrEmpty(expectedPath))
            {
                // Single deterministic output (ffmpeg/streamlink):
                // a non-zero exit means that file may be partial or
                // truncated even though it exists; never deliver it
                // as a completed download. The gallery-dl path (no
                // expectedPath) is different: it can exit non-zero
                // for one item of many while the exact requested
                // file is complete, so there the fresh-file rule
                // plus the ffprobe normalization below decide, and
                // a truncated file fails that probe instead.
                outcome.ErrorMessage = lastError ?? Loc.T(
                    "فشلت أداة التنزيل المساعدة (رمز الخروج " + exitCode + ").",
                    "Helper download tool failed (exit code " + exitCode + ").");
                if (!string.IsNullOrEmpty(moveToFolder)) CleanupStaging(folder);
                return outcome;
            }
            // Only a file this run produced counts as success.
            FileInfo best = null;
            if (!string.IsNullOrEmpty(expectedPath) && File.Exists(expectedPath))
            {
                FileInfo expected = new FileInfo(expectedPath);
                bool fresh = expected.Length > 0
                    && expected.LastWriteTimeUtc >= runStartUtc.AddSeconds(-2)
                    && (!expectedExisted
                        || expected.Length != expectedOldLength
                        || expected.LastWriteTimeUtc != expectedOldWriteUtc);
                if (fresh) best = expected;
            }
            try {
                foreach (string f in best != null ? new string[0] : Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                {
                    FileInfo fi = new FileInfo(f);
                    if (fi.LastWriteTimeUtc < runStartUtc.AddSeconds(-2) || fi.Length == 0) continue;
                    if (extFilter != null && !fi.Extension.Equals(extFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    // Exact-item guard (Instagram Story): only the file
                    // whose name carries the requested story id counts;
                    // neighbouring stories gallery-dl also fetched are
                    // never delivered as the clicked story.
                    if (!string.IsNullOrEmpty(exactNameContains)
                        && fi.Name.IndexOf(exactNameContains, StringComparison.Ordinal) < 0) continue;
                    if (best == null || fi.LastWriteTimeUtc > best.LastWriteTimeUtc) best = fi;
                }
            } catch { }
            if (best != null)
            {
                string finalBest = best.FullName;
                long bestLen = best.Length;
                if (!string.IsNullOrEmpty(moveToFolder))
                {
                    string normError;
                    string normBest = NormalizeStagingFiles(folder, item, pauseToken, cancelToken, null, best.FullName, out normError);
                    if (normBest == null)
                    {
                        if (cancelToken.IsCancellationRequested) { outcome.WasCancelled = true; return outcome; }
                        if (pauseToken.IsCancellationRequested) { outcome.WasPaused = true; return outcome; }
                        outcome.ErrorMessage = normError ?? Loc.T("فشل تحويل الملف إلى MP4/MP3.", "MP4/MP3 conversion failed.");
                        return outcome;
                    }
                    best = new FileInfo(normBest); bestLen = best.Length;
                    // Move EVERY fresh file out of staging to unique names.
                    try
                    {
                        foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                        {
                            FileInfo fi = new FileInfo(f);
                            if (fi.Length == 0) continue;
                            if (!string.IsNullOrEmpty(exactNameContains)
                                && !string.Equals(f, best.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                            bool isBest = string.Equals(f, best.FullName, StringComparison.OrdinalIgnoreCase);
                            string moved = MoveToUnique(f, folder, moveToFolder);
                            if (isBest) finalBest = moved;
                        }
                    }
                    catch (Exception ex) { outcome.ErrorMessage = ex.Message; return outcome; }
                    CleanupStaging(folder);
                }
                outcome.Success = true; outcome.SavedFilePath = finalBest;
                item.FileName = Path.GetFileName(finalBest); item.TotalBytes = bestLen; item.DownloadedBytes = bestLen;
                item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
                return outcome;
            }
            outcome.ErrorMessage = lastError ?? Loc.T(
                "فشل التنزيل." + (exitCode != 0 ? " (رمز الخروج " + exitCode + ")" : ""),
                "Download failed." + (exitCode != 0 ? " (exit code " + exitCode + ")" : ""));
            if (!string.IsNullOrEmpty(moveToFolder)) CleanupStaging(folder);
            return outcome;
        }
        private static string SaveFolder(DownloadItem item)
        {
            string folder = string.IsNullOrWhiteSpace(item.SaveDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads" : item.SaveDirectory;
            try { Directory.CreateDirectory(folder); } catch { }
            return folder;
        }
        private static DownloadOutcome ExecuteGallery(DownloadItem item, CancellationToken pauseToken, CancellationToken cancelToken, Action onProgressChanged, string cookieMode = "browser")
        {
            string folder = SaveFolder(item);
            string staging = StagingDir(item, folder);
            string args = "--directory " + Quote(staging) + " --no-mtime --no-skip"
                // X: include quoted-post media + videos (defaults vary).
                + " -o extractor.twitter.quoted=true -o extractor.twitter.videos=true";
            string itemCookies = cookieMode == "item" ? ItemCookiesPath(item) : null;
            if (itemCookies != null)
                args += " --cookies " + Quote(itemCookies);
            else if (cookieMode == "browser" && !string.IsNullOrWhiteSpace(CookiesFilePath) && File.Exists(CookiesFilePath))
                args += " --cookies " + Quote(CookiesFilePath);
            else if (cookieMode == "browser" && !string.IsNullOrEmpty(CookieBrowser) && CookieBrowser != "none")
                args += " --cookies-from-browser " + CookieBrowser;
            args += HeaderArgs(item).Replace("--add-header", "--header").Replace("--referer", "--referer");
            args += " " + Quote(item.Url);
            string storyId = null;
            Match sm = Regex.Match(item.Url ?? "", @"instagram\.com/stories/[^/]+/(\d+)", RegexOptions.IgnoreCase);
            if (sm.Success) storyId = sm.Groups[1].Value;
            return RunFallbackTool(ToolsManager.ToolPath("gallery-dl.exe"), args, staging, item, pauseToken, cancelToken, null, folder, null, storyId);
        }
        private static DownloadOutcome ExecuteStreamlink(DownloadItem item, CancellationToken pauseToken, CancellationToken cancelToken, Action onProgressChanged)
        {
            string folder = SaveFolder(item);
            bool audioOnly = item.MediaType == "audio";
            string quality = string.IsNullOrWhiteSpace(item.Quality) || item.Quality == "best" ? "best" : item.Quality + "p,best";
            string staging = StagingDir(item, folder);
            string tsPath = Path.Combine(staging, "streamlink-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".ts");
            string args = "--ffmpeg-ffmpeg " + Quote(ToolsManager.ToolPath("ffmpeg.exe") ?? "ffmpeg")
                + " --output " + Quote(tsPath) + " --force " + Quote(item.Url) + " " + quality;
            DownloadOutcome raw = RunFallbackTool(ToolsManager.StreamlinkPath, args, staging, item, pauseToken, cancelToken, ".ts", null, tsPath);
            if (!raw.Success)
            {
                if (!raw.WasPaused) CleanupStaging(staging);
                return raw;
            }
            // Remux .ts to MP4 (or extract MP3) with ffmpeg.
            string ffmpeg = ToolsManager.ToolPath("ffmpeg.exe");
            if (ffmpeg == null) return raw;
            string outBase = Path.GetFileNameWithoutExtension(raw.SavedFilePath) + (audioOnly ? ".mp3" : ".mp4");
            string outPath = Formatters.GetUniqueFilePath(staging, outBase);
            string ffArgs = "-n -i " + Quote(raw.SavedFilePath)
                + (audioOnly ? " -vn -codec:a libmp3lame -q:a 0 " : " -c copy -movflags +faststart ") + Quote(outPath);
            DownloadOutcome mux = RunFallbackTool(ffmpeg, ffArgs, staging, item, pauseToken, cancelToken, audioOnly ? ".mp3" : ".mp4", null, outPath);
            if (mux.Success)
            {
                string moved = MoveToUnique(mux.SavedFilePath, staging, folder);
                CleanupStaging(staging);
                mux.SavedFilePath = moved;
                item.FileName = Path.GetFileName(moved);
                return mux;
            }
            if (!audioOnly && !mux.WasPaused && !mux.WasCancelled)
            {
                string outPath2 = Formatters.GetUniqueFilePath(staging, outBase);
                string ffArgs2 = "-n -i " + Quote(raw.SavedFilePath)
                    + " -map 0:v:0 -map 0:a:0 -codec:v libx264 -preset veryfast -crf 18 -codec:a aac -b:a 192k -movflags +faststart " + Quote(outPath2);
                DownloadOutcome mux2 = RunFallbackTool(ffmpeg, ffArgs2, staging, item, pauseToken, cancelToken, ".mp4", null, outPath2);
                if (mux2.Success)
                {
                    string moved2 = MoveToUnique(mux2.SavedFilePath, staging, folder);
                    CleanupStaging(staging);
                    mux2.SavedFilePath = moved2;
                    item.FileName = Path.GetFileName(moved2);
                    return mux2;
                }
                if (!mux2.WasPaused) CleanupStaging(staging);
                return mux2;
            }
            if (!mux.WasPaused) CleanupStaging(staging);
            return mux;
        }

        private static bool NeedsLogin(string err)
        {
            string e = err.ToLowerInvariant();
            return e.Contains("sign in") || e.Contains("login") || e.Contains("log in") || e.Contains("age-restricted")
                || e.Contains("age restricted") || e.Contains("private video") || e.Contains("members-only")
                || e.Contains("members only") || e.Contains("cookies") || e.Contains("403") || e.Contains("401")
                || e.Contains("confirm your age") || e.Contains("not a bot")
                || e.Contains("nsfw") || e.Contains("authentication") || e.Contains("sensitive")
                // X hides sensitive/login-gated video as "No video could
                // be found in this tweet" without cookies; retry with the
                // user's own session before giving up (2026-12-26).
                || e.Contains("no video could be found");
        }
        private static DownloadOutcome ExecuteInternal(
            DownloadItem item,
            CancellationToken pauseToken,
            CancellationToken cancelToken,
            Action onProgressChanged,
            bool useCookies, bool forceGeneric = false, bool noExtras = false, bool audioFallback = false, bool useAria = false, string cookieBrowserOverride = null, bool safeName = false)
        {
            DownloadOutcome outcome = new DownloadOutcome();
            try
            {
                Uri checkUri = new Uri(item.Url);
                string path = checkUri.AbsolutePath.ToLowerInvariant();
                if (path == "/" || path == "/explore" || path == "/explore/" || path == "/home" || path == "/home/" || path == "/feed" || path == "/feed/")
                {
                    outcome.ErrorMessage = Loc.T("هذا رابط صفحة عامة وليس فيديو. افتح فيديو محددًا وانقر «تنزيل».", "This is a general page link, not a video. Open a specific video and download it.");
                    return outcome;
                }
            }
            catch { }
            string exe = FindYtDlp();
            if (exe == null)
            {
                outcome.ErrorMessage = Loc.T(
                    "أداة يوتيوب (yt-dlp) غير موجودة في مجلد tools بجانب البرنامج.",
                    "The YouTube tool (yt-dlp) is missing from the tools folder next to the program.");
                return outcome;
            }

            string folder = string.IsNullOrWhiteSpace(item.SaveDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads"
                : item.SaveDirectory;
            try { Directory.CreateDirectory(folder); } catch { }

            bool audioOnly = item.MediaType == "audio";
            string name = item.FileName ?? "";
            string lower = name.ToLowerInvariant();
            if (item.MediaType != "video"
                && (lower.EndsWith(".mp3") || lower.EndsWith(".m4a") || lower.EndsWith(".opus") || lower.EndsWith(".ogg")))
                audioOnly = true;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            bool hasFfmpeg = File.Exists(Path.Combine(baseDir, "tools", "ffmpeg.exe"))
                || File.Exists(Path.Combine(baseDir, "ffmpeg.exe"));
            // Quality = short side (480p portrait reel is 480x854,
            // landscape is 854x480). Nearest available: best at/under
            // the chosen quality, else smallest above it — never fail
            // only because the exact height is missing, and never fall
            // back to a video-only format (Facebook DASH trap).
            string q = (!string.IsNullOrWhiteSpace(item.Quality) && item.Quality != "best") ? item.Quality : null;
            string under = q == null ? "" : "[height<=" + q + "]";
            string underW = q == null ? "" : "[width<=" + q + "]";
            string over = q == null ? "" : "[height>" + q + "][width>" + q + "]";
            string format;
            if (audioFallback)
                format = "best[vcodec!=none][acodec!=none]/bestvideo[vcodec!=none]+bestaudio[acodec!=none]/bestaudio[acodec!=none]";
            else if (audioOnly)
                format = "bestaudio[acodec!=none]/best[acodec!=none]";
            else if (q == null)
                format = hasFfmpeg
                    ? "bestvideo[vcodec^=avc1]+bestaudio[ext=m4a]/bestvideo[vcodec^=avc1]+bestaudio[acodec!=none]/bestvideo[vcodec!=none]+bestaudio[acodec!=none]/best[vcodec!=none][acodec!=none]"
                    : "best[ext=mp4][vcodec!=none][acodec!=none]/best[vcodec!=none][acodec!=none]";
            else if (hasFfmpeg)
                format = "bestvideo[vcodec^=avc1]" + under + "+bestaudio[ext=m4a]"
                    + "/bestvideo[vcodec^=avc1]" + underW + "+bestaudio[ext=m4a]"
                    + "/bestvideo[vcodec!=none]" + under + "+bestaudio[acodec!=none]"
                    + "/bestvideo[vcodec!=none]" + underW + "+bestaudio[acodec!=none]"
                    + "/best[vcodec!=none][acodec!=none]" + under
                    + "/best[vcodec!=none][acodec!=none]" + underW
                    + (q == "360" ? "/best[format_id=sd]" : "")
                    + "/worstvideo[vcodec!=none]" + over + "+bestaudio[acodec!=none]"
                    + "/bestvideo[vcodec!=none]" + under
                    + "/bestvideo[vcodec!=none]" + underW
                    + "/worstvideo[vcodec!=none]" + over
                    + "/worst[vcodec!=none][acodec!=none]" + over
                    + "/bestvideo[vcodec!=none]+bestaudio[acodec!=none]"
                    + "/best[vcodec!=none][acodec!=none]";
            else
                format = "best[ext=mp4][vcodec!=none][acodec!=none]" + under
                    + "/best[vcodec!=none][acodec!=none]" + under
                    + "/best[vcodec!=none][acodec!=none]" + underW
                    + "/worst[vcodec!=none][acodec!=none]" + over
                    + "/best[vcodec!=none][acodec!=none]";

            string outputTemplate;
            string baseName = Path.GetFileNameWithoutExtension(name ?? "").Trim().ToLowerInvariant();
            // Bridge/Add-dialog names for media pages are often just the
            // numeric video id with no extension (TikTok/Facebook). Using
            // that as the literal output name broke ffmpeg postprocessing
            // ("Invalid argument") after the new file had downloaded.
            // Treat no-extension / all-digit names as generic so the real
            // %(title)s.%(ext)s template names the clicked item.
            string nameExt = Path.GetExtension(name ?? "").ToLowerInvariant();
            // "download.bin" from the extension overlay is generic too:
            // using it as the literal output name made ffmpeg merging /
            // extraction fail with "Invalid argument" on Instagram.
            bool genericName = baseName == "watch" || baseName == "audio" || baseName == "video" || baseName.Length == 0
                || nameExt.Length == 0 || Regex.IsMatch(baseName, @"^\d+$")
                || Regex.IsMatch(baseName, @"^download( \(\d+\))?$")
                || nameExt == ".bin" || nameExt == ".tmp" || nameExt == ".part"
                || nameExt == ".download" || nameExt == ".crdownload";
            string staging = StagingDir(item, folder);
            if (!genericName && !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                outputTemplate = Path.Combine(staging, name);
            else
                outputTemplate = Path.Combine(staging, "%(title)s.%(ext)s");

            // Title from prefetch cache only — never a serial yt-dlp run
            // before downloading. Without cache the %(title)s template
            // names the file in the same single run.
            if (genericName)
            {
                string cached = CachedTitle(item.Url);
                if (!string.IsNullOrEmpty(cached))
                {
                    item.FileName = cached + (audioOnly ? ".mp3" : ".mp4");
                    if (onProgressChanged != null) onProgressChanged();
                }
            }

            // Duplicate handling: staging (above) means yt-dlp never sees
            // the previous copy, so it always downloads fresh; the fresh
            // file then moves to (2)/(3)/(4) in the save folder. Cached
            // title only names the card early — output stays in staging.
            if (genericName && !string.IsNullOrEmpty(CachedTitle(item.Url))
                && !string.IsNullOrWhiteSpace(item.FileName))
                outputTemplate = Path.Combine(staging, item.FileName);

            item.Url = NormalizeYoutubeUrl(item.Url);
            bool playlist = IsPlaylistUrl(item.Url);
            if (playlist) outputTemplate = Path.Combine(staging, "%(playlist_title)s", "%(playlist_index)02d - %(title)s.%(ext)s");
            if (safeName) outputTemplate = Path.Combine(staging, "%(id)s.%(ext)s");
            string playlistArgs = playlist ? " --yes-playlist --playlist-end 50 --ignore-errors" : " --no-playlist";
            string args = playlistArgs + " --newline --no-colors --continue --no-download-archive --force-overwrites --windows-filenames --trim-filenames 120 --concurrent-fragments 8 --retries 10 --fragment-retries 10 --socket-timeout 30 --retry-sleep linear=1::2 --http-chunk-size 10M --live-from-start --merge-output-format mp4"
                + (forceGeneric ? " --force-generic-extractor" : "")
                + (useAria && ToolsManager.ToolPath("aria2c.exe") != null
                    ? " --external-downloader " + Quote(ToolsManager.ToolPath("aria2c.exe"))
                      + " --external-downloader-args " + Quote("aria2c:-x 16 -s 16 -k 1M --summary-interval=0 --console-log-level=warn") : "")
                + (EmbedSubtitles && !noExtras && !audioOnly ? " --write-subs --write-auto-subs --sub-langs " + Quote("ar,en") + " --embed-subs" : "")
                + (EmbedThumbnailMetadata && !noExtras ? " --embed-thumbnail --embed-metadata --embed-chapters" : "")
                + HeaderArgs(item)
                + (audioOnly ? " -x --audio-format mp3 --audio-quality 0" : "")
                + (hasFfmpeg ? " --ffmpeg-location " + Quote(Path.Combine(baseDir, "tools")) : "")
                + (File.Exists(Path.Combine(baseDir, "tools", "deno.exe")) ? " --js-runtimes " + Quote("deno:" + Path.Combine(baseDir, "tools", "deno.exe")) : "") + CookieArgs(useCookies, cookieBrowserOverride, item)
                + " -f " + Quote(format)
                + " -o " + Quote(outputTemplate)
                + " --print after_move:filepath"
                + " " + Quote(item.Url);

            item.Status = DownloadStatus.Downloading;
            item.StatusMessage = Loc.T("جارٍ التنزيل من الموقع...", "Downloading from site...");
            if (onProgressChanged != null) onProgressChanged();

            Process proc = new Process();
            proc.StartInfo.FileName = exe;
            proc.StartInfo.Arguments = args;
            proc.StartInfo.UseShellExecute = false;
            proc.StartInfo.CreateNoWindow = true;
            proc.StartInfo.RedirectStandardOutput = true;
            proc.StartInfo.RedirectStandardError = true;
            proc.StartInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
            proc.StartInfo.StandardErrorEncoding = System.Text.Encoding.UTF8;
            proc.StartInfo.WorkingDirectory = staging;
            try { proc.StartInfo.EnvironmentVariables["PATH"] = ToolsManager.ToolsDir + ";" + Environment.GetEnvironmentVariable("PATH"); } catch { }

            string finalPath = null;
            string lastError = null;
            Regex pctRx = new Regex(@"\[download\]\s+([0-9]+(?:\.[0-9]+)?)%\s+of\s+~?\s*([0-9]+(?:\.[0-9]+)?)\s*([KMG]iB|B)", RegexOptions.Compiled);
            Regex destRx = new Regex(@"\[download\] Destination:\s+(.+)$", RegexOptions.Compiled);
            Regex mergeRx = new Regex(@"\[Merger\] Merging formats into ""(.+)""", RegexOptions.Compiled);

            var startSw = Stopwatch.StartNew();
            DateTime runStartUtc = DateTime.UtcNow;
            bool firstProgressLogged = false;
            LogLatency("media-start cookies=" + useCookies + " cachedTitle=" + (CachedTitle(item.Url) != null) + " " + item.Url);
            try
            {
                proc.Start();
            }
            catch (Exception ex)
            {
                outcome.ErrorMessage = Loc.T("تعذر تشغيل أداة يوتيوب: ", "Could not start the YouTube tool: ") + ex.Message;
                return outcome;
            }

            Thread errThread = new Thread(new ThreadStart(delegate
            {
                try
                {
                    string line;
                    while ((line = proc.StandardError.ReadLine()) != null)
                    {
                        if (line.Trim().Length > 0) lastError = line.Trim();
                    }
                }
                catch { }
            }));
            errThread.IsBackground = true;
            errThread.Start();

            IntPtr killJob = MakeKillJob(proc);
            // Instant: token callback fires synchronously on Pause/Cancel
            // click (no 200ms polling), tree incl. ffmpeg dies at once.
            CancellationTokenRegistration pauseReg = pauseToken.Register(delegate { KillTree(proc, killJob); });
            CancellationTokenRegistration cancelReg = cancelToken.Register(delegate { KillTree(proc, killJob); });
            if (pauseToken.IsCancellationRequested || cancelToken.IsCancellationRequested) KillTree(proc, killJob);

            try
            {
                string line;
                while ((line = proc.StandardOutput.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("ERROR") || line.Contains("ERROR:")) lastError = line;

                    Match m = pctRx.Match(line);
                    if (m.Success)
                    {
                        double pct = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                        double size = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                        string unit = m.Groups[3].Value;
                        double mult = unit == "GiB" ? 1073741824.0 : unit == "MiB" ? 1048576.0 : unit == "KiB" ? 1024.0 : 1.0;
                        long total = (long)(size * mult);
                        if (total > 0)
                        {
                            item.TotalBytes = total;
                            item.DownloadedBytes = (long)(total * pct / 100.0);
                        }
                        if (!firstProgressLogged && pct > 0) { firstProgressLogged = true; LogLatency("media-first-progress " + startSw.Elapsed.TotalSeconds.ToString("0.0") + "s pct=" + pct); }
                        if (onProgressChanged != null) onProgressChanged();
                        continue;
                    }

                    Match d = destRx.Match(line);
                    if (d.Success) { finalPath = d.Groups[1].Value.Trim(); continue; }

                    Match mg = mergeRx.Match(line);
                    if (mg.Success) { finalPath = mg.Groups[1].Value.Trim(); continue; }

                    // --print after_move:filepath prints the final path alone
                    if (line.IndexOf('\\') >= 0 && File.Exists(line)) finalPath = line;
                }
            }
            catch { }

            try { proc.WaitForExit(); } catch { }
            try { pauseReg.Dispose(); } catch { }
            try { cancelReg.Dispose(); } catch { }
            try { if (killJob != IntPtr.Zero) CloseHandle(killJob); } catch { }

            if (cancelToken.IsCancellationRequested)
            {
                outcome.WasCancelled = true;
                return outcome;
            }
            if (pauseToken.IsCancellationRequested)
            {
                outcome.WasPaused = true;
                item.StatusMessage = Loc.T("متوقف مؤقتًا — سيستكمل من موضعه عند التشغيل", "Paused — will continue where it left off");
                return outcome;
            }

            if (proc.ExitCode == 0 && (finalPath == null || !File.Exists(finalPath)))
            {
                // Fallback ONLY for a file this very run produced (Arabic
                // titles can mangle in stdout). The old "newest mp4 in the
                // last 30 minutes" rule claimed a previously downloaded
                // song as the new item whenever yt-dlp produced nothing.
                try
                {
                    string ext = audioOnly ? ".mp3" : ".mp4";
                    FileInfo best = null;
                    foreach (string f in Directory.GetFiles(staging, "*" + ext, SearchOption.AllDirectories))
                    {
                        FileInfo fi = new FileInfo(f);
                        if (fi.LastWriteTimeUtc < runStartUtc.AddSeconds(-2)) continue;
                        if (best == null || fi.LastWriteTimeUtc > best.LastWriteTimeUtc) best = fi;
                    }
                    if (best != null) finalPath = best.FullName;
                }
                catch { }
            }
            if (proc.ExitCode == 0 && finalPath != null && File.Exists(finalPath))
            {
                string normError;
                finalPath = NormalizeStagingFiles(staging, item, pauseToken, cancelToken, onProgressChanged, finalPath, out normError);
                if (finalPath == null)
                {
                    if (cancelToken.IsCancellationRequested) { outcome.WasCancelled = true; return outcome; }
                    if (pauseToken.IsCancellationRequested) { outcome.WasPaused = true; return outcome; }
                    outcome.ErrorMessage = normError ?? Loc.T("فشل تحويل الملف إلى MP4/MP3.", "MP4/MP3 conversion failed.");
                    return outcome;
                }
                // Fresh file(s) leave staging under unique (2)/(3)/(4)
                // names (playlists move every produced file).
                try
                {
                    string movedFinal = null;
                    foreach (string f in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
                    {
                        if (new FileInfo(f).Length == 0) continue;
                        if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) continue;
                        bool isFinal = string.Equals(f, finalPath, StringComparison.OrdinalIgnoreCase);
                        string moved = MoveToUnique(f, staging, folder);
                        if (isFinal) movedFinal = moved;
                    }
                    finalPath = movedFinal ?? MoveToUnique(finalPath, staging, folder);
                }
                catch (Exception ex) { outcome.ErrorMessage = ex.Message; return outcome; }
                CleanupStaging(staging);
                outcome.Success = true;
                outcome.SavedFilePath = finalPath;
                item.FileName = Path.GetFileName(finalPath);
                long len = new FileInfo(finalPath).Length;
                item.TotalBytes = len;
                item.DownloadedBytes = len;
                item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
                return outcome;
            }

            outcome.ErrorMessage = !string.IsNullOrWhiteSpace(lastError)
                ? Loc.T("فشل تنزيل يوتيوب: ", "YouTube download failed: ") + lastError
                : Loc.T("فشل تنزيل يوتيوب.", "YouTube download failed.");
            return outcome;
        }
    }
}
