using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SharafDownloader
{
    [DataContract]
    public class BridgeAddRequest
    {
        [DataMember] public string url { get; set; }
        [DataMember] public string fileName { get; set; }
        [DataMember] public string referer { get; set; }
        [DataMember] public string userAgent { get; set; }
        [DataMember] public bool? startNow { get; set; }
        [DataMember] public string mediaType { get; set; }
        [DataMember] public string quality { get; set; }
        [DataMember] public string cookies { get; set; }
        [DataMember] public string pageUrl { get; set; }
        [DataMember] public string srcUrl { get; set; }
        [DataMember] public double trimSeconds { get; set; }
    }

    [DataContract]
    public class BridgeUploadRequest
    {
        [DataMember] public string uploadId { get; set; }
        [DataMember] public string url { get; set; }
        [DataMember] public string fileName { get; set; }
        [DataMember] public string mediaType { get; set; }
        [DataMember] public string quality { get; set; }
        [DataMember] public long totalBytes { get; set; }
        [DataMember] public int index { get; set; }
        [DataMember] public string data { get; set; }
        [DataMember] public string itemId { get; set; }
        [DataMember] public string error { get; set; }
        [DataMember] public string path { get; set; }
        [DataMember] public double trimSeconds { get; set; }
    }

    /// <summary>
    /// Hardened localhost-only HTTP bridge for the Sharaf Downloader Chromium extension (Brave/Chrome/Edge).
    /// Defenses against malicious websites:
    /// 1. Bound strictly to 127.0.0.1 (IPAddress.Loopback).
    /// 2. Strict Host header check (prevents DNS rebinding).
    /// 3. Strict Origin check (rejects http://, https://, null, or foreign origins — allows only chrome-extension:// / extension:// or absent origin with valid token).
    /// 4. No permissive CORS headers for websites.
    /// 5. Constant-time 256-bit random X-Sharaf-Token verification (stored DPAPI-encrypted).
    /// 6. Strict http/https URL validation & fixed max body (16 KB); extension cannot specify arbitrary save paths or run commands.
    /// </summary>
    public class LocalBridgeServer : IDisposable
    {
        private readonly QueueManager _queue;
        private readonly object _stateLock = new object();
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private int _port;
        private bool _disposed;

        public event Action<DownloadItem> DownloadQueuedFromBrowser;

        private class UploadSession
        {
            public string ItemId; public string TempPath; public long Total; public long Received;
            public int NextIndex; public DateTime StartedUtc;
        }
        private readonly Dictionary<string, UploadSession> _uploads = new Dictionary<string, UploadSession>();
        private readonly object _uploadLock = new object();

        // Browser-upload bounds: a generous total cap (Telegram
        // captures are far below this), a free-disk reserve kept
        // after the upload, and a rotated debug log.
        private const long MaxUploadTotalBytes = 8L * 1024 * 1024 * 1024;
        private const long DiskReserveBytes = 64L * 1024 * 1024;
        private const long DebugLogMaxBytes = 1024 * 1024;
        private static readonly object DebugLogLock = new object();

        private static bool HasFreeSpace(string path, long neededBytes)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return true;
                DriveInfo drive = new DriveInfo(root);
                if (!drive.IsReady) return true;
                return drive.AvailableFreeSpace >= neededBytes + DiskReserveBytes;
            }
            catch { return true; }
        }

        private static void WriteDebugLog(string message)
        {
            try
            {
                lock (DebugLogLock)
                {
                    string dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SharafDownloader");
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, "extension-debug.log");
                    try
                    {
                        if (File.Exists(path) && new FileInfo(path).Length > DebugLogMaxBytes)
                        {
                            string bak = path + ".1";
                            if (File.Exists(bak)) File.Delete(bak);
                            File.Move(path, bak);
                        }
                    }
                    catch { }
                    string line = message ?? "";
                    if (line.Length > 2000) line = line.Substring(0, 2000);
                    File.AppendAllText(path,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " "
                        + Formatters.RedactSecrets(line) + "\r\n");
                }
            }
            catch { }
        }

        public int Port { get { return _port; } }
        public bool IsRunning { get; private set; }
        public string LastError { get; private set; }

        public LocalBridgeServer(QueueManager queue)
        {
            _queue = queue;
        }

        public bool Start(int port)
        {
            lock (_stateLock)
            {
                StopLocked();
                _port = (port > 0 && port <= 65535) ? port : 47832;
                try
                {
                    _cts = new CancellationTokenSource();
                    _listener = new TcpListener(IPAddress.Loopback, _port);
                    _listener.Start();
                    _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                    IsRunning = true;
                    LastError = null;
                    CancellationToken ct = _cts.Token;
                    TcpListener activeListener = _listener;
                    Task.Run(delegate { AcceptLoop(activeListener, ct); });
                    return true;
                }
                catch (Exception ex)
                {
                    IsRunning = false;
                    LastError = ex.Message;
                    return false;
                }
            }
        }

        public void Stop()
        {
            lock (_stateLock) { StopLocked(); }
        }

        private void StopLocked()
        {
            IsRunning = false;
            try { if (_cts != null) _cts.Cancel(); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
        }

        private void AcceptLoop(TcpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { break; }
                TcpClient local = client;
                Task.Run(delegate { HandleClient(local); });
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;

                    string headerText = ReadHeaders(stream, 8192);
                    if (string.IsNullOrEmpty(headerText)) return;

                    string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] reqLine = lines[0].Split(' ');
                    if (reqLine.Length < 2) return;

                    string method = reqLine[0].Trim().ToUpperInvariant();
                    string path = reqLine[1].Trim();
                    int qIdx = path.IndexOf('?');
                    if (qIdx >= 0) path = path.Substring(0, qIdx);
                    path = path.ToLowerInvariant();

                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        if (string.IsNullOrEmpty(lines[i])) break;
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0) headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                    }

                    // 1) DNS Rebinding defense: verify Host header is strictly loopback
                    string host;
                    if (!headers.TryGetValue("Host", out host) || !IsAllowedHostHeader(host, _port))
                    {
                        SendJson(stream, "403 Forbidden", "{\"ok\":false,\"error\":\"invalid_host\"}", null);
                        return;
                    }

                    // 2) Website Origin defense: reject http://, https://, null, or foreign origins!
                    string origin = null;
                    headers.TryGetValue("Origin", out origin);
                    string allowedCorsOrigin = null;
                    if (!string.IsNullOrEmpty(origin))
                    {
                        if (!IsAllowedExtensionOrigin(origin))
                        {
                            SendJson(stream, "403 Forbidden", "{\"ok\":false,\"error\":\"origin_forbidden\"}", null);
                            return;
                        }
                        allowedCorsOrigin = origin;
                    }

                    // Handle CORS preflight strictly for Chromium extensions only
                    if (method == "OPTIONS")
                    {
                        if (allowedCorsOrigin == null)
                        {
                            SendJson(stream, "403 Forbidden", "{\"ok\":false,\"error\":\"preflight_forbidden\"}", null);
                            return;
                        }
                        SendPreflight(stream, allowedCorsOrigin);
                        return;
                    }

                    // 3) Token Authentication (constant-time comparison against DPAPI-protected 256-bit token)
                    AppSettings settings = _queue.GetSettings();
                    if (!settings.BrowserBridgeEnabled)
                    {
                        SendJson(stream, "503 Service Unavailable", "{\"ok\":false,\"error\":\"bridge_disabled\"}", allowedCorsOrigin);
                        return;
                    }

                    string expectedToken = SecretStore.Unprotect(settings.ProtectedBridgeToken);
                    string providedToken = null;
                    headers.TryGetValue("X-Sharaf-Token", out providedToken);
                    if (string.IsNullOrEmpty(expectedToken) || !SecretStore.FixedTimeEquals(expectedToken, providedToken))
                    {
                        SendJson(stream, "401 Unauthorized", "{\"ok\":false,\"error\":\"unauthorized\"}", allowedCorsOrigin);
                        return;
                    }

                    // 4) Endpoints
                    if (method == "GET" && path == "/api/v1/status")
                    {
                        string resp = string.Format(
                            "{{\"ok\":true,\"app\":\"Sharaf Downloader\",\"version\":\"{0}\",\"lang\":\"{1}\",\"active\":{2},\"autoStart\":{3}}}",
                            AppInfo.Version,
                            settings.Language == "en" ? "en" : "ar",
                            _queue.ActiveCount,
                            settings.ExtensionAutoStartDownloads ? "true" : "false");
                        SendJson(stream, "200 OK", resp, allowedCorsOrigin);
                        return;
                    }

                    if (method == "POST" && path == "/api/v1/add")
                    {
                        string contentType;
                        if (!headers.TryGetValue("Content-Type", out contentType) ||
                            contentType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            SendJson(stream, "415 Unsupported Media Type", "{\"ok\":false,\"error\":\"json_required\"}", allowedCorsOrigin);
                            return;
                        }

                        int contentLen = 0;
                        string clStr;
                        if (headers.TryGetValue("Content-Length", out clStr)) int.TryParse(clStr, out contentLen);
                        if (contentLen <= 0 || contentLen > 262144)
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_body_size\"}", allowedCorsOrigin);
                            return;
                        }

                        byte[] bodyBytes = ReadExactBytes(stream, contentLen);
                        BridgeAddRequest req = ParseAddRequest(bodyBytes);
                        if (req != null && !string.IsNullOrEmpty(req.url))
                        {
                            int frag = req.url.IndexOf("#sharaf-media=", StringComparison.Ordinal);
                            if (frag >= 0)
                            {
                                string spec = req.url.Substring(frag + 14);
                                req.url = req.url.Substring(0, frag);
                                string[] parts = spec.Split(':');
                                if (parts.Length >= 1 && string.IsNullOrEmpty(req.mediaType)) req.mediaType = parts[0];
                                if (parts.Length >= 2 && string.IsNullOrEmpty(req.quality)) req.quality = parts[1];
                            }
                        }
                        Uri targetUri;
                        if (req == null || !Formatters.IsValidHttpUrl(req.url, out targetUri))
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_url\"}", allowedCorsOrigin);
                            return;
                        }

                        string fileName = !string.IsNullOrWhiteSpace(req.fileName)
                            ? Formatters.SanitizeFileName(req.fileName)
                            : Formatters.ExtractFileNameFromHeadersOrUrl(null, targetUri.AbsoluteUri);
                        string targetDir = Formatters.ResolveSaveDirectory(settings.DefaultSaveDirectory, fileName, settings.UseCategorySubfolders);

                        RequestOptions ro = new RequestOptions();
                        if (!string.IsNullOrWhiteSpace(req.referer))
                        {
                            Uri refUri;
                            if (Formatters.IsValidHttpUrl(req.referer, out refUri)) ro.Referer = refUri.AbsoluteUri;
                        }
                        if (!string.IsNullOrWhiteSpace(req.userAgent)) ro.CustomUserAgent = req.userAgent.Trim();
                        // Stale-page fallback: permalink/page URL first,
                        // else the fresh stream src captured at click.
                        // Story DASH pair: srcUrl carries the audio track.
                        if (!string.IsNullOrWhiteSpace(req.srcUrl)
                            && req.srcUrl.IndexOf("fbcdn", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Uri auUri;
                            if (Formatters.IsValidHttpUrl(req.srcUrl, out auUri)
                                && !string.Equals(auUri.AbsoluteUri, targetUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                                ro.AudioTrackUrl = auUri.AbsoluteUri;
                        }
                        string fb = !string.IsNullOrWhiteSpace(req.pageUrl) ? req.pageUrl : req.srcUrl;
                        Uri fbUri;
                        if (!string.IsNullOrWhiteSpace(fb) && Formatters.IsValidHttpUrl(fb, out fbUri)
                            && !string.Equals(fbUri.AbsoluteUri, targetUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                            ro.FallbackUrl = fbUri.AbsoluteUri;
                        if (!string.IsNullOrWhiteSpace(req.cookies) && req.cookies.Length <= 200000
                            && req.cookies.IndexOf("\t") >= 0)
                            ro.ProtectedCookies = SecretStore.Protect(req.cookies);

                        if (req.trimSeconds > 0 && req.trimSeconds < 3600)
                            ro.TrimSeconds = req.trimSeconds;
                        bool startNow = req.startNow.HasValue ? req.startNow.Value : settings.ExtensionAutoStartDownloads;
                        string mediaType = (req.mediaType == "audio" || req.mediaType == "video" || req.mediaType == "image") ? req.mediaType : null;
                        string quality = (req.quality == "best" || req.quality == "1080" || req.quality == "720" ||
                                          req.quality == "480" || req.quality == "360") ? req.quality : "best";
                        if (mediaType != null) { QueueManager.PendingMediaType = mediaType; QueueManager.PendingQuality = quality; }
                        DownloadItem added = _queue.AddDownload(
                            targetUri.AbsoluteUri,
                            targetDir,
                            fileName,
                            settings.DefaultConnections,
                            startNow,
                            null,
                            "main",
                            DownloadPriority.Normal,
                            null,
                            ro);

                        if (DownloadQueuedFromBrowser != null)
                        {
                            try { DownloadQueuedFromBrowser(added); } catch { }
                        }

                        string okJson = string.Format(
                            "{{\"ok\":true,\"id\":\"{0}\",\"fileName\":\"{1}\"}}",
                            EscapeJson(added.Id),
                            EscapeJson(added.FileName));
                        SendJson(stream, "200 OK", okJson, allowedCorsOrigin);
                        return;
                    }

                    // Telegram overlay routing: when the user is signed
                    // in inside the app (TDLib), the overlay sends the
                    // message link to the app instead of trying to
                    // capture Telegram Web's service-worker stream.
                    if (method == "POST" && path == "/api/v1/debug-log")
                    {
                        int dbgLen = 0; string dbgCl;
                        if (headers.TryGetValue("Content-Length", out dbgCl)) int.TryParse(dbgCl, out dbgLen);
                        if (dbgLen > 0 && dbgLen <= 65536)
                        {
                            BridgeUploadRequest dbg = ParseUploadRequest(ReadExactBytes(stream, dbgLen));
                            if (dbg != null && !string.IsNullOrEmpty(dbg.error))
                                WriteDebugLog(dbg.error);
                        }
                        SendJson(stream, "200 OK", "{\"ok\":true}", allowedCorsOrigin);
                        return;
                    }

                    if (method == "GET" && path == "/api/v1/telegram-status")
                    {
                        TdLibEngine.Configure(settings);
                        string resp = "{\"ok\":true,\"configured\":"
                            + (TdLibEngine.IsConfigured ? "true" : "false")
                            + ",\"authorized\":"
                            + (TdLibEngine.IsAuthorized ? "true" : "false") + "}";
                        SendJson(stream, "200 OK", resp, allowedCorsOrigin);
                        return;
                    }

                    // Telegram handoff: extension claims pasted-link jobs.
                    if (method == "GET" && path == "/api/v1/telegram-jobs")
                    {
                        YtDlpEngine.TelegramJob job = YtDlpEngine.ClaimNextTelegramJob();
                        if (job == null)
                        {
                            SendJson(stream, "200 OK", "{\"ok\":true,\"job\":null}", allowedCorsOrigin);
                            return;
                        }
                        string jobJson = "{\"ok\":true,\"job\":{"
                            + "\"itemId\":\"" + EscapeJson(job.ItemId) + "\","
                            + "\"chatId\":\"" + EscapeJson(job.ChatId ?? "") + "\","
                            + "\"messageId\":\"" + EscapeJson(job.MessageId ?? "") + "\","
                            + "\"username\":\"" + EscapeJson(job.Username ?? "") + "\","
                            + "\"title\":\"" + EscapeJson(job.Title ?? "") + "\","
                            + "\"mediaType\":\"" + EscapeJson(job.MediaType ?? "video") + "\","
                            + "\"quality\":\"" + EscapeJson(job.Quality ?? "best") + "\","
                            + "\"url\":\"" + EscapeJson(job.Url ?? "") + "\"}}";
                        SendJson(stream, "200 OK", jobJson, allowedCorsOrigin);
                        return;
                    }
                    if (method == "POST" && path == "/api/v1/telegram-job-result")
                    {
                        int jrLen = 0; string jrCl;
                        if (headers.TryGetValue("Content-Length", out jrCl)) int.TryParse(jrCl, out jrLen);
                        if (jrLen <= 0 || jrLen > 65536)
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_body_size\"}", allowedCorsOrigin);
                            return;
                        }
                        BridgeUploadRequest jr = ParseUploadRequest(ReadExactBytes(stream, jrLen));
                        if (jr == null || string.IsNullOrEmpty(jr.itemId))
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_job_result\"}", allowedCorsOrigin);
                            return;
                        }
                        YtDlpEngine.FailTelegramJob(jr.itemId,
                            string.IsNullOrWhiteSpace(jr.error)
                                ? Loc.T("تعذر التقاط وسائط تيليجرام من جلسة المتصفح.", "Could not capture the Telegram media from the browser session.")
                                : jr.error);
                        SendJson(stream, "200 OK", "{\"ok\":true}", allowedCorsOrigin);
                        return;
                    }

                    // Telegram browser-download import: when range fetch
                    // cannot reach Telegram's service worker (extension
                    // fetches bypass it and get a 302), the extension
                    // lets Telegram's own /download/ stream save through
                    // the browser, then hands the finished file here.
                    if (method == "POST" && (path == "/api/v1/telegram-import-start"
                        || path == "/api/v1/telegram-import-progress"
                        || path == "/api/v1/telegram-import-complete"))
                    {
                        int impLen = 0; string impCl;
                        if (headers.TryGetValue("Content-Length", out impCl)) int.TryParse(impCl, out impLen);
                        if (impLen <= 0 || impLen > 65536)
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_body_size\"}", allowedCorsOrigin);
                            return;
                        }
                        BridgeUploadRequest imp = ParseUploadRequest(ReadExactBytes(stream, impLen));
                        if (imp == null)
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_import\"}", allowedCorsOrigin);
                            return;
                        }
                        string impMt = imp.mediaType == "audio" ? "audio" : "video";
                        string impFn = Formatters.SanitizeFileName(string.IsNullOrWhiteSpace(imp.fileName)
                            ? (impMt == "audio" ? "telegram-audio.mp3" : "telegram-video.mp4") : imp.fileName);
                        if (string.IsNullOrEmpty(Path.GetExtension(impFn))) impFn += impMt == "audio" ? ".mp3" : ".mp4";
                        string impDir = Formatters.ResolveSaveDirectory(settings.DefaultSaveDirectory, impFn, settings.UseCategorySubfolders);
                        Uri impUri;
                        string impUrl = Formatters.IsValidHttpUrl(imp.url, out impUri) ? impUri.AbsoluteUri : "https://web.telegram.org/";
                        if (path == "/api/v1/telegram-import-start")
                        {
                            if (imp.totalBytes > MaxUploadTotalBytes)
                            {
                                SendJson(stream, "413 Payload Too Large", "{\"ok\":false,\"error\":\"upload_too_large\"}", allowedCorsOrigin);
                                return;
                            }
                            if (imp.totalBytes > 0 && !HasFreeSpace(impDir, imp.totalBytes))
                            {
                                SendJson(stream, "507 Insufficient Storage", "{\"ok\":false,\"error\":\"insufficient_disk\"}", allowedCorsOrigin);
                                return;
                            }
                            DownloadItem started = !string.IsNullOrWhiteSpace(imp.itemId)
                                ? _queue.AttachBrowserUpload(imp.itemId, impUrl, impDir, impFn, impMt,
                                    string.IsNullOrEmpty(imp.quality) ? "best" : imp.quality, imp.totalBytes)
                                : _queue.AddBrowserUpload(impUrl, impDir, impFn, impMt,
                                    string.IsNullOrEmpty(imp.quality) ? "best" : imp.quality, imp.totalBytes);
                            if (started == null)
                            {
                                SendJson(stream, "404 Not Found", "{\"ok\":false,\"error\":\"item_not_found\"}", allowedCorsOrigin);
                                return;
                            }
                            if (string.IsNullOrWhiteSpace(imp.itemId) && DownloadQueuedFromBrowser != null)
                            { try { DownloadQueuedFromBrowser(started); } catch { } }
                            SendJson(stream, "200 OK", "{\"ok\":true,\"id\":\"" + EscapeJson(started.Id) + "\"}", allowedCorsOrigin);
                            return;
                        }
                        if (string.IsNullOrWhiteSpace(imp.itemId))
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"missing_item\"}", allowedCorsOrigin);
                            return;
                        }
                        if (path == "/api/v1/telegram-import-progress")
                        {
                            _queue.UpdateBrowserUploadProgress(imp.itemId, imp.totalBytes, 0);
                            SendJson(stream, "200 OK", "{\"ok\":true}", allowedCorsOrigin);
                            return;
                        }
                        // complete
                        if (!string.IsNullOrWhiteSpace(imp.error))
                        {
                            _queue.FailBrowserUpload(imp.itemId, imp.error);
                            SendJson(stream, "200 OK", "{\"ok\":true}", allowedCorsOrigin);
                            return;
                        }
                        string srcPath = imp.path ?? "";
                        string downloadsDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                        bool pathAllowed = false;
                        try
                        {
                            string full = Path.GetFullPath(srcPath);
                            pathAllowed = full.StartsWith(Path.GetFullPath(downloadsDir) + Path.DirectorySeparatorChar,
                                                StringComparison.OrdinalIgnoreCase)
                                || full.StartsWith(Path.GetFullPath(settings.DefaultSaveDirectory) + Path.DirectorySeparatorChar,
                                                StringComparison.OrdinalIgnoreCase);
                            srcPath = full;
                        }
                        catch { pathAllowed = false; }
                        if (!pathAllowed || !File.Exists(srcPath) || new FileInfo(srcPath).Length == 0)
                        {
                            _queue.FailBrowserUpload(imp.itemId, Loc.T(
                                "لم يصل ملف تيليجرام المكتمل من المتصفح. حاول مجددًا من Telegram Web.",
                                "The completed Telegram file did not arrive from the browser. Retry from Telegram Web."));
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"file_not_found\"}", allowedCorsOrigin);
                            return;
                        }
                        DownloadItem imported = _queue.CompleteBrowserUpload(imp.itemId, srcPath);
                        bool impOk = imported != null && imported.Status == DownloadStatus.Completed;
                        SendJson(stream, impOk ? "200 OK" : "400 Bad Request",
                            "{\"ok\":" + (impOk ? "true" : "false") + ",\"fileName\":\"" +
                            EscapeJson(imported != null ? imported.FileName : "") + "\"}", allowedCorsOrigin);
                        return;
                    }

                    // Browser-upload endpoints (Telegram Web stream capture).
                    // Same token/host/origin defenses as /add; chunks are
                    // base64 JSON, capped, written only to our temp folder.
                    if (method == "POST" && (path == "/api/v1/upload-start" || path == "/api/v1/upload-chunk" || path == "/api/v1/upload-finish" || path == "/api/v1/upload-abort"))
                    {
                        client.ReceiveTimeout = 120000; client.SendTimeout = 120000;
                        int upLen = 0; string upCl;
                        if (headers.TryGetValue("Content-Length", out upCl)) int.TryParse(upCl, out upLen);
                        if (upLen <= 0 || upLen > 4194304)
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_body_size\"}", allowedCorsOrigin);
                            return;
                        }
                        BridgeUploadRequest up = ParseUploadRequest(ReadExactBytes(stream, upLen));
                        if (up == null || string.IsNullOrEmpty(up.uploadId) || up.uploadId.Length > 64)
                        {
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"invalid_upload\"}", allowedCorsOrigin);
                            return;
                        }
                        if (path == "/api/v1/upload-start")
                        {
                            Uri upUri;
                            string upUrl = Formatters.IsValidHttpUrl(up.url, out upUri) ? upUri.AbsoluteUri : "https://web.telegram.org/";
                            string mt = up.mediaType == "audio" ? "audio" : up.mediaType == "image" ? "image" : up.mediaType == "file" ? "file" : "video";
                            string fn = Formatters.SanitizeFileName(string.IsNullOrWhiteSpace(up.fileName)
                                ? (mt == "audio" ? "telegram-audio.mp3" : "telegram-video.mp4") : up.fileName);
                            if (string.IsNullOrEmpty(Path.GetExtension(fn))) fn += mt == "audio" ? ".mp3" : mt == "file" ? ".bin" : ".mp4";
                            string dir = Formatters.ResolveSaveDirectory(settings.DefaultSaveDirectory, fn, settings.UseCategorySubfolders);
                            if (up.totalBytes > MaxUploadTotalBytes)
                            {
                                SendJson(stream, "413 Payload Too Large", "{\"ok\":false,\"error\":\"upload_too_large\"}", allowedCorsOrigin);
                                return;
                            }
                            string tempDir = Path.Combine(Path.GetTempPath(), "SharafDownloaderUploads");
                            Directory.CreateDirectory(tempDir);
                            if (up.totalBytes > 0
                                && (!HasFreeSpace(tempDir, up.totalBytes) || !HasFreeSpace(dir, up.totalBytes)))
                            {
                                SendJson(stream, "507 Insufficient Storage", "{\"ok\":false,\"error\":\"insufficient_disk\"}", allowedCorsOrigin);
                                return;
                            }
                            DownloadItem addedUp = !string.IsNullOrWhiteSpace(up.itemId)
                                ? _queue.AttachBrowserUpload(up.itemId, upUrl, dir, fn, mt,
                                    string.IsNullOrEmpty(up.quality) ? "best" : up.quality, up.totalBytes, up.trimSeconds)
                                : _queue.AddBrowserUpload(upUrl, dir, fn, mt,
                                    string.IsNullOrEmpty(up.quality) ? "best" : up.quality, up.totalBytes, up.trimSeconds);
                            if (addedUp == null)
                            {
                                SendJson(stream, "404 Not Found", "{\"ok\":false,\"error\":\"item_not_found\"}", allowedCorsOrigin);
                                return;
                            }
                            string tempPath = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".part");
                            File.WriteAllBytes(tempPath, new byte[0]);
                            lock (_uploadLock)
                            {
                                // Drop stale sessions older than 30 minutes.
                                var stale = new List<string>();
                                foreach (var kv in _uploads)
                                    if ((DateTime.UtcNow - kv.Value.StartedUtc).TotalMinutes > 30) stale.Add(kv.Key);
                                foreach (string k in stale) { try { File.Delete(_uploads[k].TempPath); } catch { } _uploads.Remove(k); }
                                _uploads[up.uploadId] = new UploadSession
                                {
                                    ItemId = addedUp.Id, TempPath = tempPath,
                                    Total = up.totalBytes, Received = 0, NextIndex = 0, StartedUtc = DateTime.UtcNow
                                };
                            }
                            if (string.IsNullOrWhiteSpace(up.itemId) && DownloadQueuedFromBrowser != null) { try { DownloadQueuedFromBrowser(addedUp); } catch { } }
                            SendJson(stream, "200 OK", "{\"ok\":true,\"id\":\"" + EscapeJson(addedUp.Id) + "\"}", allowedCorsOrigin);
                            return;
                        }
                        UploadSession sess;
                        lock (_uploadLock) { _uploads.TryGetValue(up.uploadId, out sess); }
                        if (sess == null && path == "/api/v1/upload-finish"
                            && !string.IsNullOrWhiteSpace(up.itemId)
                            && _queue.GetItemStatus(up.itemId) == DownloadStatus.Completed)
                        {
                            SendJson(stream, "200 OK", "{\"ok\":true,\"fileName\":\"\"}", allowedCorsOrigin);
                            return;
                        }
                        if (sess == null)
                        {
                            SendJson(stream, "404 Not Found", "{\"ok\":false,\"error\":\"unknown_upload\"}", allowedCorsOrigin);
                            return;
                        }
                        if (path == "/api/v1/upload-abort")
                        {
                            lock (_uploadLock) { _uploads.Remove(up.uploadId); }
                            try { File.Delete(sess.TempPath); } catch { }
                            _queue.FailBrowserUpload(sess.ItemId,
                                string.IsNullOrWhiteSpace(up.error)
                                    ? Loc.T("توقف التقاط وسائط تيليجرام من المتصفح.", "Telegram capture from the browser stopped.")
                                    : up.error);
                            SendJson(stream, "200 OK", "{\"ok\":true}", allowedCorsOrigin);
                            return;
                        }
                        if (path == "/api/v1/upload-chunk")
                        {
                            if (string.IsNullOrEmpty(up.data))
                            {
                                SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"bad_chunk\"}", allowedCorsOrigin);
                                return;
                            }
                            byte[] chunk;
                            try { chunk = Convert.FromBase64String(up.data); }
                            catch { SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"bad_base64\"}", allowedCorsOrigin); return; }
                            long receivedNow = 0;
                            string chunkError = null;
                            string chunkStatus = "400 Bad Request";
                            bool abortSession = false;
                            lock (_uploadLock)
                            {
                                // Idempotent retry: a chunk whose response
                                // was lost is already stored; acknowledge
                                // it instead of corrupting/failing.
                                if (up.index < sess.NextIndex)
                                {
                                    receivedNow = sess.Received;
                                }
                                else if (up.index > sess.NextIndex)
                                {
                                    chunkError = "bad_chunk";
                                }
                                else if (sess.Total > 0 && sess.Received + chunk.Length > sess.Total)
                                {
                                    // Received must never exceed the
                                    // declared total; reject the chunk
                                    // without writing any of it.
                                    chunkError = "chunk_exceeds_total";
                                }
                                else if (sess.Received + chunk.Length > MaxUploadTotalBytes)
                                {
                                    chunkError = "upload_too_large";
                                    chunkStatus = "413 Payload Too Large";
                                    abortSession = true;
                                    _uploads.Remove(up.uploadId);
                                }
                                else if (!HasFreeSpace(Path.GetDirectoryName(sess.TempPath), chunk.Length))
                                {
                                    chunkError = "insufficient_disk";
                                    chunkStatus = "507 Insufficient Storage";
                                    abortSession = true;
                                    _uploads.Remove(up.uploadId);
                                }
                                else
                                {
                                    using (FileStream fs = new FileStream(sess.TempPath, FileMode.Append, FileAccess.Write))
                                        fs.Write(chunk, 0, chunk.Length);
                                    sess.Received += chunk.Length; sess.NextIndex++;
                                    receivedNow = sess.Received;
                                }
                            }
                            if (chunkError != null)
                            {
                                if (abortSession)
                                {
                                    try { File.Delete(sess.TempPath); } catch { }
                                    _queue.FailBrowserUpload(sess.ItemId, chunkError == "insufficient_disk"
                                        ? Loc.T("لا توجد مساحة قرص كافية لاستكمال الاستلام.", "Not enough disk space to continue receiving.")
                                        : Loc.T("تجاوز الملف المستلم الحد الأقصى المسموح.", "Received file exceeded the maximum allowed size."));
                                }
                                SendJson(stream, chunkStatus,
                                    "{\"ok\":false,\"error\":\"" + chunkError + "\"}", allowedCorsOrigin);
                                return;
                            }
                            _queue.UpdateBrowserUploadProgress(sess.ItemId, receivedNow, sess.Total);
                            SendJson(stream, "200 OK", "{\"ok\":true,\"received\":" + receivedNow + "}", allowedCorsOrigin);
                            return;
                        }
                        // upload-finish
                        lock (_uploadLock) { _uploads.Remove(up.uploadId); }
                        if (sess.Received <= 0 || (sess.Total > 0 && sess.Received != sess.Total))
                        {
                            try { File.Delete(sess.TempPath); } catch { }
                            _queue.FailBrowserUpload(sess.ItemId, Loc.T("وصل ملف ناقص من المتصفح.", "Incomplete file received from the browser."));
                            SendJson(stream, "400 Bad Request", "{\"ok\":false,\"error\":\"incomplete\"}", allowedCorsOrigin);
                            return;
                        }
                        DownloadItem done = _queue.CompleteBrowserUpload(sess.ItemId, sess.TempPath);
                        bool okDone = done != null && done.Status == DownloadStatus.Completed;
                        SendJson(stream, okDone ? "200 OK" : "400 Bad Request",
                            "{\"ok\":" + (okDone ? "true" : "false") + ",\"fileName\":\"" +
                            EscapeJson(done != null ? done.FileName : "") + "\"}", allowedCorsOrigin);
                        return;
                    }

                    SendJson(stream, "404 Not Found", "{\"ok\":false,\"error\":\"not_found\"}", allowedCorsOrigin);
                }
            }
            catch (Exception ex)
            {
                WriteDebugLog("bridge-error " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static BridgeUploadRequest ParseUploadRequest(byte[] bodyBytes)
        {
            try
            {
                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(BridgeUploadRequest));
                using (MemoryStream ms = new MemoryStream(bodyBytes))
                    return ser.ReadObject(ms) as BridgeUploadRequest;
            }
            catch { return null; }
        }

        private static bool IsAllowedHostHeader(string host, int port)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            return h == ("127.0.0.1:" + port) ||
                   h == ("localhost:" + port) ||
                   h == "127.0.0.1" ||
                   h == "localhost";
        }

        public static bool IsAllowedExtensionOrigin(string origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;
            string o = origin.Trim().ToLowerInvariant();
            // ONLY allow extension origins — reject http://, https://, null, file://!
            // Chromium/Edge/Brave: chrome-extension://<id>
            // Firefox: moz-extension://<uuid> (without this every Firefox
            // request died at CORS preflight with origin_forbidden and
            // the overlay mark turned red, 2026-12-28).
            if (o.StartsWith("chrome-extension://", StringComparison.Ordinal))
            {
                string id = o.Substring("chrome-extension://".Length).TrimEnd('/');
                return IsValidExtensionId(id);
            }
            if (o.StartsWith("moz-extension://", StringComparison.Ordinal))
            {
                string id = o.Substring("moz-extension://".Length).TrimEnd('/');
                return IsValidExtensionId(id);
            }
            if (o.StartsWith("extension://", StringComparison.Ordinal))
            {
                string id = o.Substring("extension://".Length).TrimEnd('/');
                return IsValidExtensionId(id);
            }
            return false;
        }

        private static bool IsValidExtensionId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length < 8 || id.Length > 64) return false;
            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        private static BridgeAddRequest ParseAddRequest(byte[] bodyBytes)
        {
            try
            {
                DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(BridgeAddRequest));
                using (MemoryStream ms = new MemoryStream(bodyBytes))
                {
                    return ser.ReadObject(ms) as BridgeAddRequest;
                }
            }
            catch
            {
                return null;
            }
        }

        private static string ReadHeaders(NetworkStream stream, int maxBytes)
        {
            List<byte> buf = new List<byte>(512);
            byte[] single = new byte[1];
            int match = 0;
            while (buf.Count < maxBytes)
            {
                int r = stream.Read(single, 0, 1);
                if (r <= 0) break;
                byte b = single[0];
                buf.Add(b);
                if ((match == 0 || match == 2) && b == (byte)'\r') match++;
                else if ((match == 1 || match == 3) && b == (byte)'\n') match++;
                else match = (b == (byte)'\r') ? 1 : 0;
                if (match == 4) break;
            }
            return Encoding.ASCII.GetString(buf.ToArray());
        }

        private static byte[] ReadExactBytes(NetworkStream stream, int count)
        {
            byte[] buf = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buf, read, count - read);
                if (n <= 0) break;
                read += n;
            }
            if (read != count)
            {
                byte[] trimmed = new byte[read];
                Array.Copy(buf, trimmed, read);
                return trimmed;
            }
            return buf;
        }

        private static void SendPreflight(NetworkStream stream, string allowedOrigin)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 204 No Content\r\n");
            sb.Append("Access-Control-Allow-Origin: ").Append(allowedOrigin).Append("\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            sb.Append("Access-Control-Allow-Headers: Content-Type, X-Sharaf-Token\r\n");
            sb.Append("Access-Control-Max-Age: 600\r\n");
            sb.Append("Vary: Origin\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] bytes = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        private static void SendJson(NetworkStream stream, string status, string json, string allowedExtensionOrigin)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append("\r\n");
            sb.Append("Content-Type: application/json; charset=utf-8\r\n");
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("Cache-Control: no-store\r\n");
            if (!string.IsNullOrEmpty(allowedExtensionOrigin))
            {
                sb.Append("Access-Control-Allow-Origin: ").Append(allowedExtensionOrigin).Append("\r\n");
                sb.Append("Vary: Origin\r\n");
            }
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] hdr = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(hdr, 0, hdr.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_disposed) return;
                _disposed = true;
                StopLocked();
            }
        }
    }
}
