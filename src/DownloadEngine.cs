using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SharafDownloader
{
    public class DownloadOutcome
    {
        public bool Success { get; set; }
        public bool WasPaused { get; set; }
        public bool WasCancelled { get; set; }
        public string SavedFilePath { get; set; }
        public string ErrorMessage { get; set; }
        // Browser-upload completion already set status + fired events
        // in QueueManager; the URL worker must not repeat them.
        public bool AlreadyHandled { get; set; }
    }

    public class AlwaysUseProxy : IWebProxy
    {
        private readonly Uri _proxyUri;
        public ICredentials Credentials { get; set; }

        public AlwaysUseProxy(string host, int port)
        {
            _proxyUri = new Uri("http://" + host + ":" + port + "/");
        }

        public Uri GetProxy(Uri destination)
        {
            return _proxyUri;
        }

        public bool IsBypassed(Uri host)
        {
            return false;
        }
    }

    public class DownloadEngine
    {
        public const int DefaultBufferSize = 65536;
        public const string DefaultUserAgent = AppInfo.UserAgent;

        public long MinSegmentSizeBytes { get; set; }
        public long MinDynamicSplitBytes { get; set; }
        public int MaxSegmentRetries { get; set; }
        public bool DynamicSplittingEnabled { get; set; }
        public bool AutoDefenderScan { get; set; }
        public SpeedLimiter SpeedLimiter { get; set; }
        public ProxySettings ProxySettings { get; set; }

        private static readonly Dictionary<string, Tuple<ProbeResult, DateTime>> ProbeCache = new Dictionary<string, Tuple<ProbeResult, DateTime>>();
        public static void PrefetchProbe(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || YtDlpEngine.IsMediaUrl(url)) return;
            lock (ProbeCache) { Tuple<ProbeResult, DateTime> e; if (ProbeCache.TryGetValue(url, out e) && e.Item2 > DateTime.Now) return; }
            Thread th = new Thread(new ThreadStart(delegate {
                try { new DownloadEngine().Probe(url, 8, null, CancellationToken.None); } catch { }
            }));
            th.IsBackground = true; th.Start();
        }
        public DownloadEngine()
        {
            MinSegmentSizeBytes = 128 * 1024;    // 128 KB
            MinDynamicSplitBytes = 128 * 1024;   // split when a segment has >= 256 KB left
            MaxSegmentRetries = 5;
            DynamicSplittingEnabled = true;
            AutoDefenderScan = false;
            SpeedLimiter = new SpeedLimiter();
            ProxySettings = new ProxySettings();
            ConfigureServicePoint();
        }

        public static void ConfigureServicePoint()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; // TLS 1.3 when supported
            }
            catch
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            }
            if (ServicePointManager.DefaultConnectionLimit < 64)
                ServicePointManager.DefaultConnectionLimit = 64;
            ServicePointManager.Expect100Continue = false;
        }

        public HttpWebRequest CreateRequest(string url, int timeoutSeconds, string method, RequestOptions reqOpts)
        {
            return CreateRequest(url, timeoutSeconds, method, reqOpts, ProxySettings);
        }

        public static HttpWebRequest CreateRequest(string url, int timeoutSeconds, string method, RequestOptions reqOpts, ProxySettings proxySettings)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 10;
            req.UserAgent = (reqOpts != null && !string.IsNullOrWhiteSpace(reqOpts.CustomUserAgent))
                ? reqOpts.CustomUserAgent.Trim()
                : DefaultUserAgent;
            req.Timeout = Math.Max(5, timeoutSeconds) * 1000;
            req.ReadWriteTimeout = Math.Max(10, timeoutSeconds) * 1000;
            req.AutomaticDecompression = DecompressionMethods.None;
            req.KeepAlive = true;
            req.ServicePoint.ConnectionLimit = Math.Max(64, req.ServicePoint.ConnectionLimit);

            // Proxy configuration
            if (proxySettings != null)
            {
                if (proxySettings.Mode == ProxyMode.Direct)
                {
                    req.Proxy = null;
                }
                else if (proxySettings.Mode == ProxyMode.Custom && !string.IsNullOrWhiteSpace(proxySettings.Host) && proxySettings.Port > 0)
                {
                    AlwaysUseProxy proxy = new AlwaysUseProxy(proxySettings.Host.Trim(), proxySettings.Port);
                    if (proxySettings.UseAuth)
                    {
                        string pUser = SecretStore.Unprotect(proxySettings.ProtectedUsername);
                        string pPass = SecretStore.Unprotect(proxySettings.ProtectedPassword);
                        if (!string.IsNullOrEmpty(pUser))
                        {
                            proxy.Credentials = new NetworkCredential(pUser, pPass);
                            string pTok = Convert.ToBase64String(Encoding.UTF8.GetBytes(pUser + ":" + pPass));
                            req.Headers["Proxy-Authorization"] = "Basic " + pTok;
                        }
                    }
                    req.Proxy = proxy;
                }
            }

            // Per-download Auth & Custom Headers
            if (reqOpts != null)
            {
                if (!string.IsNullOrWhiteSpace(reqOpts.Referer))
                {
                    req.Referer = reqOpts.Referer.Trim();
                }

                if (reqOpts.UseBasicAuth)
                {
                    string user = SecretStore.Unprotect(reqOpts.ProtectedAuthUsername);
                    string pass = SecretStore.Unprotect(reqOpts.ProtectedAuthPassword);
                    if (!string.IsNullOrEmpty(user) || !string.IsNullOrEmpty(pass))
                    {
                        string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass));
                        req.Headers["Authorization"] = "Basic " + token;
                    }
                }

                if (reqOpts.Headers != null)
                {
                    for (int i = 0; i < reqOpts.Headers.Count; i++)
                    {
                        HeaderEntry he = reqOpts.Headers[i];
                        if (he == null || string.IsNullOrWhiteSpace(he.Name)) continue;
                        string hName = he.Name.Trim();
                        string hVal = !string.IsNullOrEmpty(he.ProtectedValue)
                            ? SecretStore.Unprotect(he.ProtectedValue)
                            : (he.PlainValue ?? "");
                        if (string.IsNullOrEmpty(hVal)) continue;

                        if (hName.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                            req.UserAgent = hVal;
                        else if (hName.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                            req.Referer = hVal;
                        else if (hName.Equals("Accept", StringComparison.OrdinalIgnoreCase))
                            req.Accept = hVal;
                        else if (hName.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                            req.ContentType = hVal;
                        else if (!WebHeaderCollection.IsRestricted(hName))
                            req.Headers[hName] = hVal;
                    }
                }
            }

            return req;
        }

        public Task<ProbeResult> ProbeAsync(string url, int timeoutSeconds, CancellationToken ct)
        {
            return ProbeAsync(url, timeoutSeconds, null, ct);
        }

        public Task<ProbeResult> ProbeAsync(string url, int timeoutSeconds, RequestOptions reqOpts, CancellationToken ct)
        {
            return Task.Run<ProbeResult>(delegate
            {
                return Probe(url, timeoutSeconds, reqOpts, ct);
            });
        }

        public ProbeResult Probe(string url, int timeoutSeconds, CancellationToken ct)
        {
            return Probe(url, timeoutSeconds, null, ct);
        }

        public ProbeResult Probe(string url, int timeoutSeconds, RequestOptions reqOpts, CancellationToken ct)
        {
            if (timeoutSeconds > 8) timeoutSeconds = 8;
            if (reqOpts == null && url != null)
            {
                lock (ProbeCache) { Tuple<ProbeResult, DateTime> e; if (ProbeCache.TryGetValue(url, out e) && e.Item2 > DateTime.Now && e.Item1.Success) return e.Item1; }
            }
            ProbeResult result = new ProbeResult();
            result.OriginalUrl = url;
            result.FinalUrl = url;

            Uri uri;
            if (!Formatters.IsValidHttpUrl(url, out uri))
            {
                result.ErrorMessage = Loc.T("الرابط غير صالح. يجب أن يبدأ بـ http:// أو https://", "Invalid link. It must start with http:// or https://");
                return result;
            }

            bool headGaveConclusiveInfo = false;
            try
            {
                HttpWebRequest headReq = CreateRequest(url, timeoutSeconds, "HEAD", reqOpts);
                using (ct.Register(delegate { try { headReq.Abort(); } catch { } }))
                using (HttpWebResponse headResp = (HttpWebResponse)headReq.GetResponse())
                {
                    result.Success = true;
                    result.FinalUrl = headResp.ResponseUri != null ? headResp.ResponseUri.AbsoluteUri : url;
                    if (headResp.ContentLength >= 0) result.TotalBytes = headResp.ContentLength;
                    result.ContentType = headResp.ContentType;
                    result.ETag = headResp.Headers["ETag"];
                    result.LastModified = headResp.Headers["Last-Modified"];
                    result.SuggestedFileName = Formatters.ExtractFileNameFromHeadersOrUrl(headResp, result.FinalUrl);

                    string acceptRanges = headResp.Headers["Accept-Ranges"];
                    if (!string.IsNullOrEmpty(acceptRanges) && acceptRanges.IndexOf("bytes", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        result.SupportsRange = true;
                        headGaveConclusiveInfo = (result.TotalBytes > 0);
                    }
                    else if (!string.IsNullOrEmpty(acceptRanges) && acceptRanges.IndexOf("none", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        result.SupportsRange = false;
                        headGaveConclusiveInfo = true;
                    }
                    else if (result.TotalBytes > 0)
                    {
                        // Fast path: HEAD gave size; don't spend seconds on a second probe request
                        result.SupportsRange = true;
                        headGaveConclusiveInfo = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                result.ErrorMessage = Loc.T("تم إلغاء الفحص", "Scan cancelled");
                return result;
            }
            catch (WebException wex)
            {
                if (ct.IsCancellationRequested)
                {
                    result.ErrorMessage = Loc.T("تم إلغاء الفحص", "Scan cancelled");
                    return result;
                }
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    int code = (int)errResp.StatusCode;
                    try { errResp.Close(); } catch { }
                    // Fail fast on definitive auth/gone errors from HEAD
                    if (code == 401 || code == 403 || code == 404 || code == 410)
                    {
                        result.ErrorMessage = FormatHttpStatusArabic(code, errResp.StatusDescription);
                        return result;
                    }
                }
            }
            catch
            {
            }

            if (headGaveConclusiveInfo) { CacheProbe(url, reqOpts, result); return result; }

            // 2) Ranged GET probe (bytes=0-0)
            try
            {
                HttpWebRequest getReq = CreateRequest(result.FinalUrl ?? url, timeoutSeconds, "GET", reqOpts);
                getReq.AddRange(0, 0);
                using (ct.Register(delegate { try { getReq.Abort(); } catch { } }))
                using (HttpWebResponse getResp = (HttpWebResponse)getReq.GetResponse())
                {
                    result.Success = true;
                    result.FinalUrl = getResp.ResponseUri != null ? getResp.ResponseUri.AbsoluteUri : result.FinalUrl;
                    result.ContentType = getResp.ContentType;
                    if (string.IsNullOrEmpty(result.ETag)) result.ETag = getResp.Headers["ETag"];
                    if (string.IsNullOrEmpty(result.LastModified)) result.LastModified = getResp.Headers["Last-Modified"];
                    if (string.IsNullOrEmpty(result.SuggestedFileName) || result.SuggestedFileName == "download.bin")
                    {
                        result.SuggestedFileName = Formatters.ExtractFileNameFromHeadersOrUrl(getResp, result.FinalUrl);
                    }

                    if (getResp.StatusCode == HttpStatusCode.PartialContent)
                    {
                        result.SupportsRange = true;
                        long s, e, total;
                        if (Formatters.ParseContentRangeTotal(getResp.Headers["Content-Range"], out s, out e, out total))
                        {
                            if (total >= 0) result.TotalBytes = total;
                        }
                    }
                    else if (getResp.StatusCode == HttpStatusCode.OK)
                    {
                        result.SupportsRange = false;
                        if (getResp.ContentLength >= 0) result.TotalBytes = getResp.ContentLength;
                    }

                    try { getReq.Abort(); } catch { }
                }
            }
            catch (WebException wex)
            {
                if (ct.IsCancellationRequested)
                {
                    result.ErrorMessage = Loc.T("تم إلغاء الفحص", "Scan cancelled");
                    return result;
                }

                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    int code = (int)errResp.StatusCode;
                    if (code == 416)
                    {
                        long s, e, total;
                        string cr = errResp.Headers["Content-Range"];
                        if (Formatters.ParseContentRangeTotal(cr, out s, out e, out total) && total == 0)
                        {
                            result.Success = true;
                            result.TotalBytes = 0;
                            result.SupportsRange = false;
                            errResp.Close();
                            return result;
                        }
                        try { errResp.Close(); } catch { }
                        return ProbePlainGet(result, timeoutSeconds, reqOpts, ct);
                    }
                    if (!result.Success)
                    {
                        result.ErrorMessage = FormatHttpStatusArabic(code, errResp.StatusDescription);
                    }
                    try { errResp.Close(); } catch { }
                }
                else if (!result.Success)
                {
                    result.ErrorMessage = Loc.T("تعذر الاتصال بالخادم: ", "Couldn't connect to server: ") + wex.Message;
                }
            }
            catch (Exception ex)
            {
                if (!result.Success)
                    result.ErrorMessage = Loc.T("خطأ أثناء فحص الرابط: ", "Error while checking link: ") + ex.Message;
            }

            CacheProbe(url, reqOpts, result);
            return result;
        }
        private static void CacheProbe(string url, RequestOptions reqOpts, ProbeResult r)
        {
            if (reqOpts == null && url != null && r != null && r.Success)
                lock (ProbeCache) ProbeCache[url] = Tuple.Create(r, DateTime.Now.AddMinutes(5));
        }

        private ProbeResult ProbePlainGet(ProbeResult result, int timeoutSeconds, RequestOptions reqOpts, CancellationToken ct)
        {
            try
            {
                HttpWebRequest req = CreateRequest(result.FinalUrl ?? result.OriginalUrl, timeoutSeconds, "GET", reqOpts);
                using (ct.Register(delegate { try { req.Abort(); } catch { } }))
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    result.Success = true;
                    result.SupportsRange = false;
                    result.FinalUrl = resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : result.FinalUrl;
                    if (resp.ContentLength >= 0) result.TotalBytes = resp.ContentLength;
                    result.ContentType = resp.ContentType;
                    result.ETag = resp.Headers["ETag"];
                    result.LastModified = resp.Headers["Last-Modified"];
                    result.SuggestedFileName = Formatters.ExtractFileNameFromHeadersOrUrl(resp, result.FinalUrl);
                    try { req.Abort(); } catch { }
                }
            }
            catch (Exception ex)
            {
                result.ErrorMessage = Loc.T("تعذر الاتصال بالخادم: ", "Couldn't connect to server: ") + ex.Message;
            }
            return result;
        }

        public DownloadOutcome Execute(
            DownloadItem item,
            int timeoutSeconds,
            CancellationToken pauseToken,
            CancellationToken cancelToken,
            Action onProgressChanged)
        {
            DownloadOutcome outcome = new DownloadOutcome();
            object segListLock = new object();
            bool fallbackToSingleRequested = false;

            using (CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(pauseToken, cancelToken))
            {
                CancellationToken ct = linkedCts.Token;

                try
                {
                    if (string.IsNullOrWhiteSpace(item.SaveDirectory))
                        throw new InvalidOperationException(Loc.T("مجلد الحفظ غير محدد.", "Save folder not specified."));

                    if (!Directory.Exists(item.SaveDirectory))
                        Directory.CreateDirectory(item.SaveDirectory);

                    EnsureSafeTempDirectory(item);
                    Directory.CreateDirectory(item.TempDirectory);

                    if (item.Segments == null) item.Segments = new List<SegmentState>();
                    for (int s = 0; s < item.Segments.Count; s++)
                    {
                        if (item.Segments[s].SyncLock == null)
                            item.Segments[s].SyncLock = new object();
                    }

                    bool isResuming = item.Segments.Count > 0 ||
                                      File.Exists(Path.Combine(item.TempDirectory, "single.tmp"));

                    item.Status = DownloadStatus.Probing;
                    item.StatusMessage = isResuming ? Loc.T("جارٍ التحقق من الملف للاستكمال...", "Verifying file for resume...") : Loc.T("جارٍ فحص الرابط...", "Checking link...");
                    item.ErrorMessage = null;
                    item.LastUpdatedAt = DateTime.Now;
                    if (onProgressChanged != null) onProgressChanged();

                    var probeSw = System.Diagnostics.Stopwatch.StartNew();
                    ProbeResult probe;
                    if (!isResuming && item.ProbeFreshUntil > DateTime.Now && item.TotalBytes >= 0)
                    {
                        probe = new ProbeResult { Success = true, OriginalUrl = item.Url, FinalUrl = item.FinalUrl ?? item.Url,
                            TotalBytes = item.TotalBytes, SupportsRange = item.SupportsRange, ETag = item.ETag,
                            LastModified = item.LastModified, ContentType = item.ContentType, SuggestedFileName = item.FileName };
                        YtDlpEngine.LogLatency("direct-probe-skipped-fresh-hint " + item.Url);
                    }
                    else
                    {
                        probe = Probe(item.Url, timeoutSeconds, item.RequestOptions, ct);
                        YtDlpEngine.LogLatency("direct-probe " + probeSw.Elapsed.TotalSeconds.ToString("0.0") + "s " + item.Url);
                    }
                    if (ct.IsCancellationRequested)
                    {
                        return BuildInterruptedOutcome(item, pauseToken, cancelToken);
                    }
                    if (!probe.Success)
                    {
                        outcome.ErrorMessage = probe.ErrorMessage ?? Loc.T("تعذر فحص الرابط.", "Couldn't check link.");
                        return outcome;
                    }

                    if (isResuming)
                    {
                        bool changed = false;
                        if (item.TotalBytes >= 0 && probe.TotalBytes >= 0 && item.TotalBytes != probe.TotalBytes)
                            changed = true;
                        if (!string.IsNullOrEmpty(item.ETag) && !string.IsNullOrEmpty(probe.ETag) && item.ETag != probe.ETag)
                            changed = true;
                        if (!string.IsNullOrEmpty(item.LastModified) && !string.IsNullOrEmpty(probe.LastModified) && item.LastModified != probe.LastModified)
                            changed = true;

                        if (changed)
                        {
                            CleanOwnTempFiles(item, false);
                            item.Segments = new List<SegmentState>();
                            item.DownloadedBytes = 0;
                            item.DynamicSplitCount = 0;
                            item.StatusMessage = Loc.T("تغير الملف على الخادم — بدأ التنزيل من جديد بأمان", "File changed on server — download safely restarted");
                            isResuming = false;
                        }
                        else if (!probe.SupportsRange && item.DownloadedBytes > 0)
                        {
                            CleanOwnTempFiles(item, false);
                            item.Segments = new List<SegmentState>();
                            item.DownloadedBytes = 0;
                            item.DynamicSplitCount = 0;
                            item.StatusMessage = Loc.T("الخادم لا يدعم الاستكمال (Range) — أعيد التنزيل من البداية", "Server doesn't support resume (Range) — download restarted from the beginning");
                            isResuming = false;
                        }
                    }

                    item.FinalUrl = probe.FinalUrl ?? item.Url;
                    item.TotalBytes = probe.TotalBytes;
                    item.SupportsRange = probe.SupportsRange;
                    item.ETag = probe.ETag;
                    item.LastModified = probe.LastModified;
                    item.ContentType = probe.ContentType;
                    if (string.IsNullOrWhiteSpace(item.FileName) || item.FileName == "download.bin")
                    {
                        item.FileName = probe.SuggestedFileName;
                    }
                    else
                    {
                        item.FileName = Formatters.SanitizeFileName(item.FileName);
                    }
                    item.Category = Formatters.ClassifyCategory(item.FileName);

                    // Guard: a public link must not redirect into this PC / LAN.
                    Uri origUri, finalUri;
                    if (Uri.TryCreate(item.Url, UriKind.Absolute, out origUri) &&
                        Uri.TryCreate(item.FinalUrl, UriKind.Absolute, out finalUri) &&
                        !Formatters.IsPrivateOrLocalHost(origUri.Host) &&
                        Formatters.IsPrivateOrLocalHost(finalUri.Host))
                    {
                        outcome.ErrorMessage = Loc.T("تم إيقاف التنزيل: الرابط حوّل لعنوان محلي/داخلي.", "Download stopped: the link redirected to a local/internal address.");
                        return outcome;
                    }

                    // Guard: server returned an HTML page instead of the file.
                    string ctype = (probe.ContentType ?? "").ToLowerInvariant();
                    string fext = Path.GetExtension(item.FileName ?? "").ToLowerInvariant();
                    if (ctype.Contains("text/html") && fext != ".html" && fext != ".htm" && fext != ".xhtml")
                    {
                        outcome.ErrorMessage = Loc.T("أعاد الخادم صفحة HTML بدلًا من الملف — لم تُحفظ باسم الملف. قد يتطلب الرابط تسجيل الدخول.", "The server returned an HTML page instead of the file — it was not saved as the file. The link may need sign-in.");
                        return outcome;
                    }

                    // Disk-space precheck before writing anything.
                    if (item.TotalBytes > 0)
                    {
                        try
                        {
                            string root = Path.GetPathRoot(Path.GetFullPath(item.SaveDirectory));
                            DriveInfo drive = new DriveInfo(root);
                            long needed = item.TotalBytes - Math.Max(0, item.DownloadedBytes);
                            if (drive.IsReady && needed > 0 && drive.AvailableFreeSpace < needed)
                            {
                                outcome.ErrorMessage = string.Format(Loc.T("مساحة القرص غير كافية: يحتاج الملف إلى {0} والمتاح {1}.", "Not enough disk space: the file needs {0} and {1} is available."),
                                    Formatters.FormatBytes(needed), Formatters.FormatBytes(drive.AvailableFreeSpace));
                                return outcome;
                            }
                        }
                        catch { }
                    }

                    // Per-download speed limit (in addition to the global one).
                    item.ItemSpeedLimiter = new SpeedLimiter();
                    item.ItemSpeedLimiter.SetLimitKBps(item.SpeedLimitKBps);

                    bool useSegmented = false;
                    int desiredConns = item.RequestedConnections;
                    if (desiredConns < 1) desiredConns = 1;
                    if (desiredConns > 32) desiredConns = 32;

                    if (isResuming && item.UsedSegmentedMode && item.SupportsRange && item.TotalBytes > 0 && item.Segments.Count > 1)
                    {
                        useSegmented = true;
                        StateStorage.ReconcileProgressFromDisk(item);
                    }
                    else if (!isResuming && item.SupportsRange && item.TotalBytes >= MinSegmentSizeBytes * 2 && desiredConns > 1)
                    {
                        useSegmented = true;
                        int maxBySize = (int)(item.TotalBytes / MinSegmentSizeBytes);
                        if (maxBySize < 1) maxBySize = 1;
                        int segCount = Math.Min(desiredConns, maxBySize);
                        if (segCount < 2)
                        {
                            useSegmented = false;
                        }
                        else
                        {
                            item.Segments = BuildSegments(item.TotalBytes, segCount);
                            item.DownloadedBytes = 0;
                            item.DynamicSplitCount = 0;
                            item.ActiveSegmentCount = segCount;
                        }
                    }

                    if (!useSegmented)
                    {
                        item.UsedSegmentedMode = false;
                        item.ActiveSegmentCount = 1;
                        if (!isResuming)
                        {
                            item.Segments = new List<SegmentState>();
                        }
                    }
                    else
                    {
                        item.UsedSegmentedMode = true;
                        item.ActiveSegmentCount = item.Segments.Count;
                    }

                    // Handle 0-byte empty file cleanly
                    if (item.TotalBytes == 0)
                    {
                        string emptyPath = Formatters.GetUniqueFilePath(item.SaveDirectory, item.FileName);
                        using (FileStream fs = new FileStream(emptyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                        }
                        CleanOwnTempFiles(item, true);
                        item.SavedFilePath = emptyPath;
                        item.FileName = Path.GetFileName(emptyPath);
                        item.DownloadedBytes = 0;
                        RunPostCompletionChecks(item, onProgressChanged);
                        outcome.Success = true;
                        outcome.SavedFilePath = emptyPath;
                        return outcome;
                    }

                    item.Status = DownloadStatus.Downloading;
                    if (string.IsNullOrWhiteSpace(item.StatusMessage) ||
                        item.StatusMessage.StartsWith(Loc.T("جارٍ فحص", "Checking")) ||
                        item.StatusMessage.StartsWith(Loc.T("جارٍ التحقق", "Verifying")))
                    {
                        item.StatusMessage = useSegmented
                            ? string.Format(Loc.T("تنزيل مقسم ({0} اتصالات)", "Segmented download ({0} connections)"), item.Segments.Count)
                            : (item.SupportsRange ? Loc.T("اتصال واحد (يدعم الاستكمال)", "Single connection (resumable)") : Loc.T("اتصال واحد (الخادم لا يدعم Range)", "Single connection (server doesn't support Range)"));
                    }
                    if (onProgressChanged != null) onProgressChanged();

                    CancellationTokenSource monitorCts = new CancellationTokenSource();
                    Task monitorTask = StartSpeedMonitor(item, segListLock, monitorCts.Token, onProgressChanged);

                    try
                    {
                        if (useSegmented)
                        {
                            using (CancellationTokenSource segCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                Queue<SegmentState> workQueue = new Queue<SegmentState>();
                                lock (segListLock)
                                {
                                    for (int i = 0; i < item.Segments.Count; i++)
                                    {
                                        SegmentState s = item.Segments[i];
                                        if (s.Completed)
                                        {
                                            s.LiveStatus = SegmentStatus.Completed;
                                        }
                                        else
                                        {
                                            workQueue.Enqueue(s);
                                        }
                                    }
                                }

                                int workerCount = Math.Max(1, Math.Min(desiredConns, Math.Max(workQueue.Count, desiredConns)));
                                List<Task> tasks = new List<Task>();
                                int activeCount = 0;
                                Exception firstError = null;
                                object errLock = new object();

                                for (int w = 0; w < workerCount; w++)
                                {
                                    Task t = Task.Run(delegate
                                    {
                                        while (!segCts.Token.IsCancellationRequested)
                                        {
                                            SegmentState nextSeg = null;
                                            lock (segListLock)
                                            {
                                                if (workQueue.Count > 0)
                                                {
                                                    nextSeg = workQueue.Dequeue();
                                                }
                                                else if (DynamicSplittingEnabled)
                                                {
                                                    nextSeg = TryStealSplitSegmentLocked(item);
                                                }
                                            }

                                            if (nextSeg == null) break;

                                            Interlocked.Increment(ref activeCount);
                                            item.ActiveConnectionsLive = activeCount;
                                            try
                                            {
                                                bool serverIgnoredRange = DownloadSegmentWithRetry(item, nextSeg, timeoutSeconds, segCts.Token);
                                                if (serverIgnoredRange)
                                                {
                                                    lock (errLock) { fallbackToSingleRequested = true; }
                                                    segCts.Cancel();
                                                    break;
                                                }
                                            }
                                            catch (OperationCanceledException)
                                            {
                                                lock (nextSeg.SyncLock)
                                                {
                                                    if (!nextSeg.Completed)
                                                        nextSeg.LiveStatus = SegmentStatus.Paused;
                                                }
                                                break;
                                            }
                                            catch (Exception ex)
                                            {
                                                lock (nextSeg.SyncLock)
                                                {
                                                    nextSeg.LiveStatus = SegmentStatus.Failed;
                                                }
                                                lock (errLock)
                                                {
                                                    if (firstError == null) firstError = ex;
                                                }
                                                segCts.Cancel();
                                                break;
                                            }
                                            finally
                                            {
                                                int remaining = Interlocked.Decrement(ref activeCount);
                                                item.ActiveConnectionsLive = Math.Max(0, remaining);
                                                lock (segListLock)
                                                {
                                                    RecalculateDownloadedBytesLocked(item);
                                                }
                                            }
                                        }
                                    });
                                    tasks.Add(t);
                                }

                                Task.WaitAll(tasks.ToArray());

                                if (ct.IsCancellationRequested)
                                {
                                    return BuildInterruptedOutcome(item, pauseToken, cancelToken);
                                }

                                if (fallbackToSingleRequested)
                                {
                                    CleanOwnTempFiles(item, false);
                                    item.UsedSegmentedMode = false;
                                    item.SupportsRange = false;
                                    item.ActiveSegmentCount = 1;
                                    item.DynamicSplitCount = 0;
                                    item.Segments = new List<SegmentState>();
                                    item.DownloadedBytes = 0;
                                    item.StatusMessage = Loc.T("الخادم رفض تقسيم الطلب — التحويل تلقائيًا لاتصال واحد", "Server rejected segmented request — automatically switching to single connection");
                                    if (onProgressChanged != null) onProgressChanged();
                                    DownloadSingleWithRetry(item, timeoutSeconds, ct);
                                }
                                else if (firstError != null)
                                {
                                    throw firstError;
                                }
                            }
                        }
                        else
                        {
                            item.ActiveConnectionsLive = 1;
                            DownloadSingleWithRetry(item, timeoutSeconds, ct);
                            item.ActiveConnectionsLive = 0;
                        }
                    }
                    finally
                    {
                        monitorCts.Cancel();
                        try { monitorTask.Wait(500); } catch { }
                        monitorCts.Dispose();
                        item.SpeedBytesPerSecond = 0;
                        item.EtaSeconds = -1;
                        item.ActiveConnectionsLive = 0;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        return BuildInterruptedOutcome(item, pauseToken, cancelToken);
                    }

                    item.Status = DownloadStatus.Merging;
                    item.StatusMessage = item.UsedSegmentedMode ? Loc.T("جارٍ دمج الأجزاء...", "Merging segments...") : Loc.T("جارٍ حفظ الملف النهائي...", "Saving final file...");
                    if (onProgressChanged != null) onProgressChanged();

                    string finalPath = FinalizeDownload(item, ct);
                    if (ct.IsCancellationRequested)
                    {
                        return BuildInterruptedOutcome(item, pauseToken, cancelToken);
                    }

                    item.SavedFilePath = finalPath;
                    item.FileName = Path.GetFileName(finalPath);
                    item.Category = Formatters.ClassifyCategory(item.FileName);
                    item.CompletedAt = DateTime.Now;
                    item.LastUpdatedAt = DateTime.Now;

                    RunPostCompletionChecks(item, onProgressChanged);

                    string modeSummary = item.UsedSegmentedMode
                        ? (item.DynamicSplitCount > 0
                            ? string.Format(Loc.T("اكتمل ({0} أجزاء • تقسيم ذكي {1}x)", "Completed ({0} segments • smart split {1}x)"), item.ActiveSegmentCount, item.DynamicSplitCount)
                            : string.Format(Loc.T("اكتمل ({0} اتصالات)", "Completed ({0} connections)"), item.ActiveSegmentCount))
                        : Loc.T("اكتمل (اتصال واحد)", "Completed (single connection)");
                    item.StatusMessage = modeSummary;
                    outcome.Success = true;
                    outcome.SavedFilePath = finalPath;
                    return outcome;
                }
                catch (OperationCanceledException)
                {
                    return BuildInterruptedOutcome(item, pauseToken, cancelToken);
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        return BuildInterruptedOutcome(item, pauseToken, cancelToken);
                    }
                    StateStorage.ReconcileProgressFromDisk(item);
                    outcome.ErrorMessage = FormatFriendlyError(ex);
                    return outcome;
                }
            }
        }

        private SegmentState TryStealSplitSegmentLocked(DownloadItem item)
        {
            SegmentState donor = null;
            long largestRemaining = 0;

            for (int i = 0; i < item.Segments.Count; i++)
            {
                SegmentState s = item.Segments[i];
                if (s.SyncLock == null) s.SyncLock = new object();
                lock (s.SyncLock)
                {
                    if (s.Completed || s.LiveStatus != SegmentStatus.Downloading) continue;
                    long rem = s.RemainingBytes;
                    if (rem > largestRemaining)
                    {
                        largestRemaining = rem;
                        donor = s;
                    }
                }
            }

            long minToSplit = Math.Max(65536L, MinDynamicSplitBytes) * 2;
            if (donor == null || largestRemaining < minToSplit)
                return null;

            lock (donor.SyncLock)
            {
                if (donor.Completed) return null;
                long currentPos = donor.StartByte + donor.DownloadedBytes;
                long remaining = (donor.EndByte - currentPos) + 1;
                if (remaining < minToSplit) return null;

                long oldEnd = donor.EndByte;
                long splitPoint = currentPos + (remaining / 2) - 1;
                if (splitPoint < currentPos || splitPoint >= oldEnd) return null;

                int nextIdx = 0;
                for (int i = 0; i < item.Segments.Count; i++)
                {
                    if (item.Segments[i].Index >= nextIdx)
                        nextIdx = item.Segments[i].Index + 1;
                }

                donor.EndByte = splitPoint;

                SegmentState stolen = new SegmentState();
                stolen.Index = nextIdx;
                stolen.StartByte = splitPoint + 1;
                stolen.EndByte = oldEnd;
                stolen.DownloadedBytes = 0;
                stolen.Completed = false;
                stolen.LiveStatus = SegmentStatus.Pending;
                stolen.SyncLock = new object();

                item.Segments.Add(stolen);
                item.DynamicSplitCount++;
                item.ActiveSegmentCount = item.Segments.Count;
                return stolen;
            }
        }

        private void RunPostCompletionChecks(DownloadItem item, Action onProgressChanged)
        {
            // Mark-of-the-Web on every completed file.
            Formatters.WriteMarkOfTheWeb(item.SavedFilePath, item.FinalUrl ?? item.Url);

            // 1) SHA-256 always computed so it can be shown/copied;
            //    compared when the user supplied an expected hash.
            string expected = SecretStore.NormalizeSha256(item.ExpectedSha256);
            if (!string.IsNullOrEmpty(item.SavedFilePath) && File.Exists(item.SavedFilePath))
            {
                try
                {
                    item.StatusMessage = Loc.T("جارٍ التحقق من بصمة SHA-256...", "Verifying SHA-256 hash...");
                    if (onProgressChanged != null) onProgressChanged();
                    string actual = SecretStore.ComputeFileSha256(item.SavedFilePath);
                    item.ActualSha256 = actual;
                    item.ChecksumResult = string.IsNullOrEmpty(expected) ? ChecksumStatus.None
                        : (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
                        ? ChecksumStatus.Matched
                        : ChecksumStatus.Mismatch);
                }
                catch
                {
                    item.ChecksumResult = ChecksumStatus.Error;
                }
            }

            // 2) Optional Windows Defender scan
            if (AutoDefenderScan && !string.IsNullOrEmpty(item.SavedFilePath) && File.Exists(item.SavedFilePath))
            {
                item.DefenderResult = DefenderScanStatus.Scanning;
                item.StatusMessage = Loc.T("جارٍ فحص الملف بـ Windows Defender...", "Scanning file with Windows Defender...");
                if (onProgressChanged != null) onProgressChanged();
                DefenderScanOutcome scan = DefenderScanner.ScanFile(item.SavedFilePath, 60000);
                item.DefenderResult = scan.Status;
                item.DefenderMessage = scan.Message;
            }
        }

        private DownloadOutcome BuildInterruptedOutcome(DownloadItem item, CancellationToken pauseToken, CancellationToken cancelToken)
        {
            DownloadOutcome o = new DownloadOutcome();
            if (cancelToken.IsCancellationRequested)
            {
                o.WasCancelled = true;
                CleanOwnTempFiles(item, true);
                item.StatusMessage = Loc.T("تم إلغاء التنزيل", "Download cancelled");
            }
            else
            {
                o.WasPaused = true;
                StateStorage.ReconcileProgressFromDisk(item);
                item.StatusMessage = item.SupportsRange
                    ? Loc.T("متوقف مؤقتًا — يمكن الاستكمال من نفس النقطة", "Paused — can resume from the same point")
                    : Loc.T("متوقف مؤقتًا (الخادم لا يدعم الاستكمال، سيبدأ من جديد)", "Paused (server doesn't support resume; will restart)");
            }
            item.LastUpdatedAt = DateTime.Now;
            return o;
        }

        private static List<SegmentState> BuildSegments(long totalBytes, int count)
        {
            List<SegmentState> list = new List<SegmentState>(count);
            long baseSize = totalBytes / count;
            long remainder = totalBytes % count;
            long start = 0;

            for (int i = 0; i < count; i++)
            {
                long len = baseSize + (i < remainder ? 1 : 0);
                long end = start + len - 1;
                SegmentState s = new SegmentState();
                s.Index = i;
                s.StartByte = start;
                s.EndByte = end;
                s.DownloadedBytes = 0;
                s.Completed = false;
                s.LiveStatus = SegmentStatus.Pending;
                s.SyncLock = new object();
                list.Add(s);
                start = end + 1;
            }
            return list;
        }

        private bool DownloadSegmentWithRetry(DownloadItem item, SegmentState seg, int timeoutSeconds, CancellationToken ct)
        {
            if (seg.SyncLock == null) seg.SyncLock = new object();
            string partPath = Path.Combine(item.TempDirectory, "part_" + seg.Index + ".tmp");

            lock (seg.SyncLock)
            {
                long segLen = seg.TotalLength;
                if (File.Exists(partPath))
                {
                    long existing = new FileInfo(partPath).Length;
                    if (existing > segLen) existing = segLen;
                    seg.DownloadedBytes = existing;
                    if (existing >= segLen)
                    {
                        seg.Completed = true;
                        seg.LiveStatus = SegmentStatus.Completed;
                        return false;
                    }
                }
                else
                {
                    seg.DownloadedBytes = 0;
                }
            }

            int attempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                long rangeStart;
                long rangeEnd;
                long resumePos;
                lock (seg.SyncLock)
                {
                    if (seg.Completed || seg.DownloadedBytes >= seg.TotalLength)
                    {
                        seg.Completed = true;
                        seg.LiveStatus = SegmentStatus.Completed;
                        return false;
                    }
                    seg.LiveStatus = SegmentStatus.Downloading;
                    resumePos = seg.DownloadedBytes;
                    rangeStart = seg.StartByte + resumePos;
                    rangeEnd = seg.EndByte;
                }

                try
                {
                    HttpWebRequest req = CreateRequest(item.FinalUrl ?? item.Url, timeoutSeconds, "GET", item.RequestOptions);
                    req.AddRange(rangeStart, rangeEnd);

                    using (ct.Register(delegate { try { req.Abort(); } catch { } }))
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        if (resp.StatusCode == HttpStatusCode.OK)
                        {
                            try { req.Abort(); } catch { }
                            return true;
                        }
                        if (resp.StatusCode != HttpStatusCode.PartialContent)
                        {
                            throw new IOException(Loc.T("استجابة غير متوقعة من الخادم: HTTP ", "Unexpected server response: HTTP ") + (int)resp.StatusCode);
                        }

                        long crStart, crEnd, crTotal;
                        string crHeader = resp.Headers["Content-Range"];
                        if (!Formatters.ParseContentRangeTotal(crHeader, out crStart, out crEnd, out crTotal)
                            || crStart != rangeStart || crEnd < crStart || crEnd > rangeEnd
                            || (crTotal >= 0 && crTotal <= crEnd)
                            || (resp.ContentLength >= 0 && resp.ContentLength != crEnd - crStart + 1))
                        {
                            // A 206 whose Content-Range does not match
                            // the requested segment is not this segment;
                            // fall back instead of writing wrong bytes.
                            try { req.Abort(); } catch { }
                            return true;
                        }

                        using (Stream netStream = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(partPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
                        {
                            fs.Seek(resumePos, SeekOrigin.Begin);
                            byte[] buffer = new byte[DefaultBufferSize];
                            long flushCounter = 0;
                            bool done = false;

                            while (!done)
                            {
                                ct.ThrowIfCancellationRequested();
                                int maxRead;
                                lock (seg.SyncLock)
                                {
                                    long rem = seg.TotalLength - seg.DownloadedBytes;
                                    if (rem <= 0)
                                    {
                                        seg.Completed = true;
                                        seg.LiveStatus = SegmentStatus.Completed;
                                        break;
                                    }
                                    maxRead = (int)Math.Min(buffer.Length, rem);
                                }

                                int read = netStream.Read(buffer, 0, maxRead);
                                if (read <= 0) break;

                                if (SpeedLimiter != null)
                                {
                                    SpeedLimiter.Consume(read, ct);
                                            if (item.ItemSpeedLimiter != null) item.ItemSpeedLimiter.Consume(read, ct);
                                }

                                lock (seg.SyncLock)
                                {
                                    long allowed = seg.TotalLength - seg.DownloadedBytes;
                                    if (allowed <= 0)
                                    {
                                        seg.Completed = true;
                                        seg.LiveStatus = SegmentStatus.Completed;
                                        done = true;
                                    }
                                    else
                                    {
                                        int toWrite = (int)Math.Min(read, allowed);
                                        fs.Write(buffer, 0, toWrite);
                                        seg.DownloadedBytes += toWrite;
                                        flushCounter += toWrite;
                                        if (seg.DownloadedBytes >= seg.TotalLength)
                                        {
                                            seg.Completed = true;
                                            seg.LiveStatus = SegmentStatus.Completed;
                                            done = true;
                                        }
                                    }
                                }

                                if (flushCounter >= 262144)
                                {
                                    fs.Flush(false);
                                    flushCounter = 0;
                                }
                            }
                            fs.Flush(true);

                            // Keep part file exact length if dynamically shrunk
                            lock (seg.SyncLock)
                            {
                                long targetLen = seg.TotalLength;
                                if (fs.Length > targetLen)
                                {
                                    fs.SetLength(targetLen);
                                }
                                if (seg.DownloadedBytes >= targetLen)
                                {
                                    seg.Completed = true;
                                    seg.LiveStatus = SegmentStatus.Completed;
                                    return false;
                                }
                            }
                        }
                    }

                    throw new IOException(Loc.T("انقطع اتصال الجزء قبل اكتماله.", "Segment connection dropped before it completed."));
                }
                catch (OperationCanceledException)
                {
                    lock (seg.SyncLock)
                    {
                        if (!seg.Completed) seg.LiveStatus = SegmentStatus.Paused;
                    }
                    throw;
                }
                catch (WebException wex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        lock (seg.SyncLock) { if (!seg.Completed) seg.LiveStatus = SegmentStatus.Paused; }
                        throw new OperationCanceledException(ct);
                    }
                    int retryDelayMs = GetSmartRetryDelayMs(wex, attempt + 1);
                    if (retryDelayMs < 0) throw; // non-retryable (401/403/404/410)
                    attempt++;
                    if (attempt > MaxSegmentRetries) throw;
                    item.RetryCount++;
                    WaitDelay(retryDelayMs, ct);
                }
                catch (IOException)
                {
                    if (ct.IsCancellationRequested)
                    {
                        lock (seg.SyncLock) { if (!seg.Completed) seg.LiveStatus = SegmentStatus.Paused; }
                        throw new OperationCanceledException(ct);
                    }
                    attempt++;
                    if (attempt > MaxSegmentRetries) throw;
                    item.RetryCount++;
                    WaitDelay(ComputeBackoffMs(attempt), ct);
                }
            }
        }

        private void DownloadSingleWithRetry(DownloadItem item, int timeoutSeconds, CancellationToken ct)
        {
            string singlePath = Path.Combine(item.TempDirectory, "single.tmp");
            int attempt = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                bool canResumeOffset = false;
                long startOffset = 0;

                if (item.SupportsRange && File.Exists(singlePath))
                {
                    startOffset = new FileInfo(singlePath).Length;
                    if (item.TotalBytes > 0 && startOffset >= item.TotalBytes)
                    {
                        item.DownloadedBytes = item.TotalBytes;
                        return;
                    }
                    if (startOffset > 0)
                        canResumeOffset = true;
                }

                try
                {
                    HttpWebRequest req = CreateRequest(item.FinalUrl ?? item.Url, timeoutSeconds, "GET", item.RequestOptions);
                    if (canResumeOffset)
                    {
                        req.AddRange(startOffset);
                    }

                    using (ct.Register(delegate { try { req.Abort(); } catch { } }))
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        bool appendMode = false;
                        if (resp.StatusCode == HttpStatusCode.PartialContent)
                        {
                            long crStart, crEnd, crTotal;
                            string crHeader = resp.Headers["Content-Range"];
                            if (!Formatters.ParseContentRangeTotal(crHeader, out crStart, out crEnd, out crTotal)
                                || crStart != startOffset || crEnd < crStart
                                || (crTotal >= 0 && crTotal <= crEnd)
                                || (resp.ContentLength >= 0 && resp.ContentLength != crEnd - crStart + 1))
                            {
                                // A 206 starting anywhere but the resume
                                // offset is a slice of the file, never
                                // the whole file: refuse it and retry
                                // from the preserved partial instead of
                                // writing the slice as a complete file.
                                try { req.Abort(); } catch { }
                                throw new IOException(Loc.T(
                                    "أرسل الخادم نطاقًا غير مطابق لنقطة الاستكمال.",
                                    "Server sent a range that does not match the resume offset."));
                            }
                            appendMode = canResumeOffset;
                            if (crTotal >= 0) item.TotalBytes = crTotal;
                        }

                        if (!appendMode)
                        {
                            startOffset = 0;
                            item.DownloadedBytes = 0;
                            if (resp.StatusCode == HttpStatusCode.OK && resp.ContentLength >= 0)
                                item.TotalBytes = resp.ContentLength;
                        }

                        FileMode mode = appendMode ? FileMode.OpenOrCreate : FileMode.Create;
                        using (Stream netStream = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(singlePath, mode, FileAccess.Write, FileShare.Read))
                        {
                            if (appendMode) fs.Seek(startOffset, SeekOrigin.Begin);

                            long written = startOffset;
                            byte[] buffer = new byte[DefaultBufferSize];
                            long flushCounter = 0;

                            while (true)
                            {
                                ct.ThrowIfCancellationRequested();
                                int read = netStream.Read(buffer, 0, buffer.Length);
                                if (read <= 0) break;

                                if (SpeedLimiter != null)
                                {
                                    SpeedLimiter.Consume(read, ct);
                                            if (item.ItemSpeedLimiter != null) item.ItemSpeedLimiter.Consume(read, ct);
                                }

                                fs.Write(buffer, 0, read);
                                written += read;
                                item.DownloadedBytes = written;
                                flushCounter += read;
                                if (flushCounter >= 262144)
                                {
                                    fs.Flush(false);
                                    flushCounter = 0;
                                }
                            }
                            fs.Flush(true);
                            item.DownloadedBytes = written;
                            if (item.TotalBytes < 0)
                                item.TotalBytes = written;
                        }
                    }

                    if (item.TotalBytes > 0 && item.DownloadedBytes < item.TotalBytes)
                    {
                        throw new IOException(Loc.T("انقطع الاتصال قبل اكتمال الملف.", "Connection dropped before the file completed."));
                    }
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (WebException wex)
                {
                    if (ct.IsCancellationRequested)
                        throw new OperationCanceledException(ct);
                    int retryDelayMs = GetSmartRetryDelayMs(wex, attempt + 1);
                    if (retryDelayMs < 0) throw;
                    attempt++;
                    if (attempt > MaxSegmentRetries) throw;
                    item.RetryCount++;
                    WaitDelay(retryDelayMs, ct);
                }
                catch (IOException)
                {
                    if (ct.IsCancellationRequested)
                        throw new OperationCanceledException(ct);
                    attempt++;
                    if (attempt > MaxSegmentRetries) throw;
                    item.RetryCount++;
                    WaitDelay(ComputeBackoffMs(attempt), ct);
                }
            }
        }

        private string FinalizeDownload(DownloadItem item, CancellationToken ct)
        {
            string finalPath = Formatters.GetUniqueFilePath(item.SaveDirectory, item.FileName);

            if (item.UsedSegmentedMode && item.Segments != null && item.Segments.Count > 0)
            {
                string mergedPath = Path.Combine(item.TempDirectory, "merged.tmp");
                long totalWritten = 0;

                // CRITICAL: Always sort by StartByte so dynamically split segments merge in exact byte order!
                List<SegmentState> ordered = item.Segments
                    .OrderBy(delegate(SegmentState s) { return s.StartByte; })
                    .ToList();

                using (FileStream outFs = new FileStream(mergedPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buffer = new byte[DefaultBufferSize];
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        SegmentState seg = ordered[i];
                        string partPath = Path.Combine(item.TempDirectory, "part_" + seg.Index + ".tmp");
                        if (!File.Exists(partPath))
                            throw new IOException(Loc.T("ملف جزء مفقود: part_", "Missing segment file: part_") + seg.Index + ".tmp");

                        long expectedLen = seg.TotalLength;
                        long partLen = new FileInfo(partPath).Length;
                        if (partLen < expectedLen)
                            throw new IOException(string.Format(Loc.T("حجم الجزء {0} غير مكتمل ({1} من {2}).", "Segment {0} is incomplete ({1} of {2})."), seg.Index + 1, partLen, expectedLen));

                        long copiedFromPart = 0;
                        using (FileStream inFs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            while (copiedFromPart < expectedLen)
                            {
                                ct.ThrowIfCancellationRequested();
                                int toRead = (int)Math.Min(buffer.Length, expectedLen - copiedFromPart);
                                int read = inFs.Read(buffer, 0, toRead);
                                if (read <= 0) break;
                                outFs.Write(buffer, 0, read);
                                copiedFromPart += read;
                                totalWritten += read;
                            }
                        }
                    }
                    outFs.Flush(true);
                }

                if (item.TotalBytes > 0 && totalWritten != item.TotalBytes)
                {
                    throw new IOException(string.Format(Loc.T("حجم الملف المدموج ({0}) لا يطابق الحجم المتوقع ({1}).", "Merged file size ({0}) doesn't match expected size ({1})."), totalWritten, item.TotalBytes));
                }

                finalPath = Formatters.GetUniqueFilePath(item.SaveDirectory, item.FileName);
                File.Move(mergedPath, finalPath);
                item.DownloadedBytes = totalWritten;
            }
            else
            {
                string singlePath = Path.Combine(item.TempDirectory, "single.tmp");
                if (!File.Exists(singlePath))
                    throw new IOException(Loc.T("الملف المؤقت غير موجود.", "Temporary file not found."));

                finalPath = Formatters.GetUniqueFilePath(item.SaveDirectory, item.FileName);
                File.Move(singlePath, finalPath);
                item.DownloadedBytes = new FileInfo(finalPath).Length;
                if (item.TotalBytes < 0) item.TotalBytes = item.DownloadedBytes;
            }

            CleanOwnTempFiles(item, true);
            return finalPath;
        }

        private Task StartSpeedMonitor(DownloadItem item, object segListLock, CancellationToken ct, Action onProgressChanged)
        {
            return Task.Run(delegate
            {
                long lastBytes = GetCurrentDownloadedBytes(item, segListLock);
                DateTime lastTime = DateTime.UtcNow;
                double smoothedSpeed = 0;

                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        if (ct.WaitHandle.WaitOne(200))
                            break;
                    }
                    catch { break; }

                    long nowBytes = GetCurrentDownloadedBytes(item, segListLock);
                    DateTime nowTime = DateTime.UtcNow;
                    double elapsed = (nowTime - lastTime).TotalSeconds;
                    if (elapsed > 0.05)
                    {
                        long delta = nowBytes - lastBytes;
                        if (delta < 0) delta = 0;
                        double instSpeed = delta / elapsed;
                        smoothedSpeed = (smoothedSpeed <= 0.1)
                            ? instSpeed
                            : (smoothedSpeed * 0.65) + (instSpeed * 0.35);

                        item.DownloadedBytes = nowBytes;
                        item.SpeedBytesPerSecond = smoothedSpeed;
                        if (item.TotalBytes > 0 && smoothedSpeed > 1)
                        {
                            long remaining = item.TotalBytes - nowBytes;
                            item.EtaSeconds = remaining > 0 ? remaining / smoothedSpeed : 0;
                        }
                        else
                        {
                            item.EtaSeconds = -1;
                        }

                        lastBytes = nowBytes;
                        lastTime = nowTime;
                        item.LastUpdatedAt = DateTime.Now;
                        if (onProgressChanged != null) onProgressChanged();
                    }
                }
            });
        }

        private static long GetCurrentDownloadedBytes(DownloadItem item, object segListLock)
        {
            if (item.UsedSegmentedMode && item.Segments != null && item.Segments.Count > 0)
            {
                long sum = 0;
                lock (segListLock)
                {
                    for (int i = 0; i < item.Segments.Count; i++)
                    {
                        SegmentState s = item.Segments[i];
                        if (s.SyncLock != null)
                        {
                            lock (s.SyncLock) { sum += s.DownloadedBytes; }
                        }
                        else sum += s.DownloadedBytes;
                    }
                }
                return sum;
            }
            return item.DownloadedBytes;
        }

        private static void RecalculateDownloadedBytesLocked(DownloadItem item)
        {
            if (item.Segments == null || item.Segments.Count == 0) return;
            long sum = 0;
            for (int i = 0; i < item.Segments.Count; i++)
            {
                SegmentState s = item.Segments[i];
                if (s.SyncLock != null)
                {
                    lock (s.SyncLock) { sum += s.DownloadedBytes; }
                }
                else sum += s.DownloadedBytes;
            }
            item.DownloadedBytes = sum;
        }

        private static int GetSmartRetryDelayMs(WebException wex, int attempt)
        {
            HttpWebResponse r = wex.Response as HttpWebResponse;
            if (r != null)
            {
                int code = (int)r.StatusCode;
                if (code == 400 || code == 401 || code == 403 || code == 404 || code == 405 || code == 410 || code == 451)
                    return -1; // non-retryable

                string retryAfter = r.Headers["Retry-After"];
                if (!string.IsNullOrWhiteSpace(retryAfter))
                {
                    int sec;
                    if (int.TryParse(retryAfter.Trim(), out sec) && sec >= 0)
                        return Math.Max(200, Math.Min(sec, 120) * 1000);
                    DateTime when;
                    if (DateTime.TryParse(retryAfter, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AdjustToUniversal, out when))
                    {
                        double wait = (when - DateTime.UtcNow).TotalMilliseconds;
                        if (wait > 0) return (int)Math.Min(wait, 120000);
                    }
                }
            }
            return ComputeBackoffMs(attempt);
        }

        private static int ComputeBackoffMs(int attempt)
        {
            int baseMs = 300 * (1 << Math.Min(4, Math.Max(0, attempt - 1)));
            if (baseMs > 4000) baseMs = 4000;
            return baseMs;
        }

        private static void WaitDelay(int delayMs, CancellationToken ct)
        {
            if (ct.WaitHandle.WaitOne(delayMs))
                throw new OperationCanceledException(ct);
        }

        private static void EnsureSafeTempDirectory(DownloadItem item)
        {
            // Partials live in LocalAppData temp, never the save folder;
            // legacy partials are migrated so resume keeps its bytes.
            TempWorkspace.EnsurePartDir(item);
        }

        public static void CleanOwnTempFiles(DownloadItem item, bool removeDirectoryIfEmpty)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.TempDirectory)) return;
            try
            {
                string fullTemp = Path.GetFullPath(item.TempDirectory);
                string dirName = Path.GetFileName(fullTemp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(dirName) || (!dirName.StartsWith(".sharaf-part-", StringComparison.OrdinalIgnoreCase) && !dirName.StartsWith(".masar-part-", StringComparison.OrdinalIgnoreCase)))
                    return;

                if (!Directory.Exists(fullTemp)) return;

                string[] files = Directory.GetFiles(fullTemp);
                for (int i = 0; i < files.Length; i++)
                {
                    string fName = Path.GetFileName(files[i]);
                    if ((fName.StartsWith("part_", StringComparison.OrdinalIgnoreCase) && fName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) ||
                        fName.Equals("single.tmp", StringComparison.OrdinalIgnoreCase) ||
                        fName.Equals("merged.tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(files[i]); } catch { }
                    }
                }

                if (removeDirectoryIfEmpty)
                {
                    TempWorkspace.DeleteDir(fullTemp);
                }
            }
            catch { }
        }

        private static string FormatHttpStatusArabic(int code, string statusDesc)
        {
            switch (code)
            {
                case 401: return Loc.T("الخادم يطلب تسجيل دخول (HTTP 401 — Unauthorized)", "Server requires sign-in (HTTP 401 — Unauthorized)");
                case 403: return Loc.T("تم رفض الوصول للملف (HTTP 403 — Forbidden)", "Access to the file was denied (HTTP 403 — Forbidden)");
                case 404: return Loc.T("الملف غير موجود على الخادم (HTTP 404 — Not Found)", "File not found on server (HTTP 404 — Not Found)");
                case 410: return Loc.T("الرابط منتهي الصلاحية أو أُزيل (HTTP 410 — Gone)", "Link expired or removed (HTTP 410 — Gone)");
                case 429: return Loc.T("طلبات كثيرة جدًا على الخادم (HTTP 429 — Too Many Requests)", "Too many requests to the server (HTTP 429 — Too Many Requests)");
                case 500:
                case 502:
                case 503:
                case 504: return Loc.T("خطأ مؤقت من الخادم (HTTP ", "Temporary server error (HTTP ") + code + ")";
                default: return Loc.T("رد الخادم بخطأ HTTP ", "Server responded with HTTP error ") + code + ": " + statusDesc;
            }
        }

        private static string FormatFriendlyError(Exception ex)
        {
            if (ex == null) return Loc.T("حدث خطأ غير معروف.", "An unknown error occurred.");
            WebException wex = ex as WebException;
            if (wex != null)
            {
                HttpWebResponse r = wex.Response as HttpWebResponse;
                if (r != null)
                {
                    return FormatHttpStatusArabic((int)r.StatusCode, r.StatusDescription);
                }
                return Loc.T("خطأ في الشبكة: ", "Network error: ") + Formatters.RedactSecrets(wex.Message);
            }
            return Formatters.RedactSecrets(ex.Message);
        }
    }
}
