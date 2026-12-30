using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SharafDownloader
{
    public class ActiveDownloadHandle
    {
        public CancellationTokenSource PauseCts { get; set; }
        public CancellationTokenSource CancelCts { get; set; }
        public Task WorkerTask { get; set; }
        public DateTime StopRequestedAtUtc;
        public string StopKind;
    }

    public class QueueManager : IDisposable
    {
        public static string PendingMediaType;
        public static string PendingQuality;
        private readonly object _lock = new object();
        private readonly StateStorage _storage;
        private readonly DownloadEngine _engine;
        private readonly PersistedState _state;
        private readonly Dictionary<string, ActiveDownloadHandle> _active = new Dictionary<string, ActiveDownloadHandle>();
        private readonly Dictionary<string, bool> _scheduleActiveLast = new Dictionary<string, bool>();
        private DateTime _lastSaveTime = DateTime.MinValue;
        private System.Threading.Timer _schedulerTimer;
        private System.Threading.Timer _deferredSaveTimer;
        private bool _savePending;
        private bool _disposed;

        public event Action StateChanged;
        public event Action<DownloadItem> DownloadAdded;
        public event Action<DownloadItem> DownloadCompleted;
        public event Action<DownloadItem> DownloadFailed;
        public event Action<QueueDefinition, PostQueueAction> QueuePostActionRequested;

        public DownloadEngine Engine
        {
            get { return _engine; }
        }

        public QueueManager(StateStorage storage, DownloadEngine engine)
        {
            _storage = storage;
            _engine = engine;
            _state = _storage.Load();
            // Temp work lives in LocalAppData; migrate resumable legacy
            // folders out of save folders and sweep stale/orphan ones.
            TempWorkspace.CleanupStale(_state.Items);
            ApplySettingsToEngine();
            _schedulerTimer = new System.Threading.Timer(OnSchedulerTick, null, 2000, 1000);
        }

        private void ApplySettingsToEngine()
        {
            lock (_lock)
            {
                _engine.DynamicSplittingEnabled = _state.Settings.DynamicSplittingEnabled;
                _engine.MaxSegmentRetries = Math.Max(0, Math.Min(15, _state.Settings.MaxRetries));
                _engine.AutoDefenderScan = _state.Settings.AutoDefenderScan;
                _engine.SpeedLimiter.SetLimitKBps(_state.Settings.GlobalSpeedLimitKBps);
                _engine.ProxySettings = _state.Settings.Proxy != null ? _state.Settings.Proxy.Clone() : new ProxySettings();
                TdLibEngine.Configure(_state.Settings);
            }
        }

        public AppSettings GetSettings()
        {
            lock (_lock) { return _state.Settings.Clone(); }
        }

        public void UpdateSettings(AppSettings updated)
        {
            if (updated == null) return;
            lock (_lock)
            {
                if (updated.DefaultConnections < 1) updated.DefaultConnections = 1;
                if (updated.DefaultConnections > 32) updated.DefaultConnections = 32;
                if (updated.MaxConcurrentDownloads < 1) updated.MaxConcurrentDownloads = 1;
                if (updated.MaxConcurrentDownloads > 6) updated.MaxConcurrentDownloads = 6;
                if (updated.TimeoutSeconds < 5) updated.TimeoutSeconds = 5;
                if (updated.TimeoutSeconds > 180) updated.TimeoutSeconds = 180;
                if (updated.MaxRetries < 0) updated.MaxRetries = 0;
                if (updated.MaxRetries > 15) updated.MaxRetries = 15;
                if (updated.GlobalSpeedLimitKBps < 0) updated.GlobalSpeedLimitKBps = 0;
                if (updated.Proxy == null) updated.Proxy = new ProxySettings();

                _state.Settings = updated.Clone();

                // Sync main queue concurrency with global setting for intuitive UX
                QueueDefinition mainQ = FindQueueLocked("main");
                if (mainQ != null) mainQ.MaxConcurrentDownloads = updated.MaxConcurrentDownloads;

                ApplySettingsToEngine();
                SaveImmediateLocked();
            }
            TryStartNextQueued();
            RaiseStateChanged();
        }

        public void SetGlobalSpeedLimitKBps(int kbps)
        {
            lock (_lock)
            {
                _state.Settings.GlobalSpeedLimitKBps = Math.Max(0, kbps);
                _engine.SpeedLimiter.SetLimitKBps(_state.Settings.GlobalSpeedLimitKBps);
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        // ====== Named Queues ======
        public List<QueueDefinition> GetQueuesSnapshot()
        {
            lock (_lock)
            {
                List<QueueDefinition> copy = new List<QueueDefinition>(_state.Queues.Count);
                for (int i = 0; i < _state.Queues.Count; i++)
                    copy.Add(_state.Queues[i].Clone());
                return copy;
            }
        }

        public QueueDefinition GetQueueSnapshot(string queueId)
        {
            lock (_lock)
            {
                QueueDefinition q = FindQueueLocked(queueId);
                return q != null ? q.Clone() : null;
            }
        }

        public QueueDefinition AddOrUpdateQueue(QueueDefinition queue)
        {
            if (queue == null || string.IsNullOrWhiteSpace(queue.Name)) return null;
            QueueDefinition result;
            lock (_lock)
            {
                QueueDefinition existing = FindQueueLocked(queue.Id);
                if (existing == null)
                {
                    if (string.IsNullOrWhiteSpace(queue.Id))
                        queue.Id = "q-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                    queue.MaxConcurrentDownloads = Math.Max(1, Math.Min(6, queue.MaxConcurrentDownloads));
                    _state.Queues.Add(queue.Clone());
                    existing = FindQueueLocked(queue.Id);
                }
                else
                {
                    existing.Name = queue.Name.Trim();
                    existing.MaxConcurrentDownloads = Math.Max(1, Math.Min(6, queue.MaxConcurrentDownloads));
                    existing.ScheduleEnabled = queue.ScheduleEnabled;
                    existing.StartTime = queue.StartTime;
                    existing.StopTime = queue.StopTime;
                    existing.DaysMask = queue.DaysMask;
                    existing.ActionOnComplete = queue.ActionOnComplete;
                    existing.SpeedLimitKBps = Math.Max(0, queue.SpeedLimitKBps);
                    existing.SaveDirectory = queue.SaveDirectory;
                    existing.IsPaused = queue.IsPaused;
                }
                SaveImmediateLocked();
                result = existing.Clone();
            }
            TryStartNextQueued();
            RaiseStateChanged();
            return result;
        }

        public void SetQueuePaused(string queueId, bool paused)
        {
            List<ActiveDownloadHandle> toPause = new List<ActiveDownloadHandle>();
            lock (_lock)
            {
                QueueDefinition q = FindQueueLocked(queueId);
                if (q == null) return;
                q.IsPaused = paused;
                if (paused)
                {
                    for (int i = 0; i < _state.Items.Count; i++)
                    {
                        DownloadItem it = _state.Items[i];
                        if (it.QueueId == queueId && _active.ContainsKey(it.Id))
                        {
                            toPause.Add(_active[it.Id]);
                            it.Status = DownloadStatus.Paused; it.SpeedBytesPerSecond = 0; it.EtaSeconds = -1;
                            _active[it.Id].StopRequestedAtUtc = DateTime.UtcNow; _active[it.Id].StopKind = "pause";
                        }
                    }
                }
                SaveImmediateLocked();
            }
            for (int i = 0; i < toPause.Count; i++)
            {
                try { toPause[i].PauseCts.Cancel(); } catch { }
            }
            if (!paused) TryStartNextQueued();
            RaiseStateChanged();
        }

        public void ClearQueuePostAction(string queueId)
        {
            lock (_lock)
            {
                QueueDefinition q = FindQueueLocked(queueId);
                if (q != null)
                {
                    q.ActionOnComplete = PostQueueAction.None;
                    SaveImmediateLocked();
                }
            }
            RaiseStateChanged();
        }

        public bool DeleteCustomQueue(string queueId)
        {
            lock (_lock)
            {
                QueueDefinition q = FindQueueLocked(queueId);
                if (q == null || q.IsBuiltIn) return false;
                for (int i = 0; i < _state.Items.Count; i++)
                {
                    if (_state.Items[i].QueueId == queueId)
                        _state.Items[i].QueueId = "main";
                }
                _state.Queues.Remove(q);
                SaveImmediateLocked();
            }
            RaiseStateChanged();
            return true;
        }

        public void EvaluateScheduleAt(DateTime localNow)
        {
            List<string> toStart = new List<string>();
            List<string> toPause = new List<string>();

            lock (_lock)
            {
                for (int i = 0; i < _state.Queues.Count; i++)
                {
                    QueueDefinition q = _state.Queues[i];
                    if (!q.ScheduleEnabled) continue;

                    bool inWindow = Formatters.IsNowInScheduleWindow(q, localNow);
                    bool wasInWindow;
                    _scheduleActiveLast.TryGetValue(q.Id, out wasInWindow);

                    if (inWindow && !wasInWindow)
                    {
                        _scheduleActiveLast[q.Id] = true;
                        toStart.Add(q.Id);
                    }
                    else if (!inWindow && wasInWindow)
                    {
                        _scheduleActiveLast[q.Id] = false;
                        toPause.Add(q.Id);
                    }
                }
            }

            for (int i = 0; i < toStart.Count; i++) SetQueuePaused(toStart[i], false);
            for (int i = 0; i < toPause.Count; i++) SetQueuePaused(toPause[i], true);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);

        private DateTime _lastWatchPoll = DateTime.MinValue;

        // Watch folder: .txt files with links dropped into
        // <save folder>\SharafWatch are added automatically, then renamed .done.
        private void PollWatchFolder()
        {
            try
            {
                if ((DateTime.Now - _lastWatchPoll).TotalSeconds < 5) return;
                _lastWatchPoll = DateTime.Now;
                AppSettings s = GetSettings();
                if (!s.WatchFolderEnabled || string.IsNullOrWhiteSpace(s.DefaultSaveDirectory)) return;
                string watchDir = System.IO.Path.Combine(s.DefaultSaveDirectory, "SharafWatch");
                if (!System.IO.Directory.Exists(watchDir))
                {
                    System.IO.Directory.CreateDirectory(watchDir);
                    return;
                }
                string[] files = System.IO.Directory.GetFiles(watchDir, "*.txt");
                for (int i = 0; i < files.Length; i++)
                {
                    if (files[i].EndsWith(".done.txt", StringComparison.OrdinalIgnoreCase)) continue;
                    int inv, dup;
                    System.Collections.Generic.List<string> urls =
                        Formatters.ParseBatchUrls(System.IO.File.ReadAllText(files[i]), out inv, out dup);
                    for (int u = 0; u < urls.Count; u++)
                    {
                        AddDownload(urls[u], s.DefaultSaveDirectory, null, s.DefaultConnections, true, null);
                    }
                    try { System.IO.File.Move(files[i], files[i] + ".done.txt"); } catch { }
                }
            }
            catch { }
        }

        private void OnSchedulerTick(object state)
        {
            PollWatchFolder();
            try
            {
                // Keep the PC awake while downloads are active; release after.
                if (ActiveCount > 0) SetThreadExecutionState(0x80000000 | 0x00000001);
                else SetThreadExecutionState(0x80000000);
            }
            catch { }
            if (_disposed) return;
            try
            {
                EvaluateScheduleAt(DateTime.Now);
            }
            catch { }
        }

        // ====== Items & Duplicates ======
        public List<DownloadItem> GetItemsSnapshot()
        {
            lock (_lock)
            {
                List<DownloadItem> copy = new List<DownloadItem>(_state.Items.Count);
                for (int i = 0; i < _state.Items.Count; i++)
                {
                    _state.Items[i].Category = Formatters.ClassifyCategory(_state.Items[i].FileName);
                    copy.Add(_state.Items[i].CloneSnapshot());
                }
                return copy;
            }
        }

        public DownloadItem GetItemSnapshot(string id)
        {
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                return item != null ? item.CloneSnapshot() : null;
            }
        }

        public List<DownloadItem> FindDuplicates(string url, string fileName, long totalBytes)
        {
            List<DownloadItem> matches = new List<DownloadItem>();
            string normUrl = (url ?? "").Trim();
            string normName = (fileName ?? "").Trim();

            lock (_lock)
            {
                for (int i = 0; i < _state.Items.Count; i++)
                {
                    DownloadItem it = _state.Items[i];
                    if (it.Status == DownloadStatus.Cancelled) continue;

                    bool sameUrl = !string.IsNullOrEmpty(normUrl) &&
                        (string.Equals(it.Url, normUrl, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(it.FinalUrl, normUrl, StringComparison.OrdinalIgnoreCase));
                    bool sameNameAndSize = !string.IsNullOrEmpty(normName) &&
                        totalBytes > 0 && it.TotalBytes == totalBytes &&
                        string.Equals(it.FileName, normName, StringComparison.OrdinalIgnoreCase);

                    if (sameUrl || sameNameAndSize)
                    {
                        matches.Add(it.CloneSnapshot());
                    }
                }
            }
            return matches;
        }

        public int ActiveCount
        {
            get { lock (_lock) { return _active.Count; } }
        }

        public bool IsQueuePaused
        {
            get
            {
                lock (_lock)
                {
                    for (int i = 0; i < _state.Queues.Count; i++)
                    {
                        if (!_state.Queues[i].IsPaused) return false;
                    }
                    return true;
                }
            }
        }

        public DownloadItem AddDownload(
            string url,
            string saveDirectory,
            string fileName,
            int connections,
            bool startImmediately,
            ProbeResult probeHint)
        {
            return AddDownload(url, saveDirectory, fileName, connections, startImmediately, probeHint, "main", DownloadPriority.Normal, null, null);
        }

        public DownloadItem AddDownload(
            string url,
            string saveDirectory,
            string fileName,
            int connections,
            bool startImmediately,
            ProbeResult probeHint,
            string queueId,
            DownloadPriority priority,
            string expectedSha256,
            RequestOptions requestOptions)
        {
            DownloadItem item = new DownloadItem();
            item.Url = url.Trim();
            item.FinalUrl = (probeHint != null && !string.IsNullOrEmpty(probeHint.FinalUrl)) ? probeHint.FinalUrl : item.Url;
            item.FileName = string.IsNullOrWhiteSpace(fileName)
                ? ((probeHint != null && !string.IsNullOrWhiteSpace(probeHint.SuggestedFileName)) ? probeHint.SuggestedFileName : "download.bin")
                : Formatters.SanitizeFileName(fileName);
            item.Category = Formatters.ClassifyCategory(item.FileName);
            item.SaveDirectory = saveDirectory.Trim();
            item.RequestedConnections = Math.Max(1, Math.Min(32, connections));
            item.Priority = priority;
            item.QueueId = string.IsNullOrWhiteSpace(queueId) ? "main" : queueId;
            item.ExpectedSha256 = SecretStore.NormalizeSha256(expectedSha256);
            item.ChecksumResult = string.IsNullOrEmpty(item.ExpectedSha256) ? ChecksumStatus.None : ChecksumStatus.Pending;
            item.RequestOptions = requestOptions != null ? requestOptions.Clone() : new RequestOptions();
            item.Status = DownloadStatus.Queued;
            item.StatusMessage = startImmediately ? Loc.T("جارٍ البدء...", "Starting...") : Loc.T("في قائمة الانتظار", "Queued");
            if (PendingMediaType != null) { item.MediaType = PendingMediaType; item.Quality = PendingQuality; PendingMediaType = null; PendingQuality = null; }
            item.CreatedAt = DateTime.Now;
            item.LastUpdatedAt = DateTime.Now;

            if (probeHint != null && probeHint.Success)
            {
                item.TotalBytes = probeHint.TotalBytes;
                item.SupportsRange = probeHint.SupportsRange;
                item.ETag = probeHint.ETag;
                item.LastModified = probeHint.LastModified;
                item.ContentType = probeHint.ContentType;
                item.ProbeFreshUntil = DateTime.Now.AddMinutes(5);
            }

            lock (_lock)
            {
                if (FindQueueLocked(item.QueueId) == null)
                    item.QueueId = _state.Queues[0].Id;

                int maxOrder = 0;
                for (int i = 0; i < _state.Items.Count; i++)
                {
                    if (_state.Items[i].QueueOrder > maxOrder)
                        maxOrder = _state.Items[i].QueueOrder;
                }
                QueueDefinition targetQ = FindQueueLocked(item.QueueId);
                if (targetQ != null)
                {
                    if (!string.IsNullOrWhiteSpace(targetQ.SaveDirectory))
                        item.SaveDirectory = targetQ.SaveDirectory.Trim();
                    if (item.SpeedLimitKBps <= 0 && targetQ.SpeedLimitKBps > 0)
                        item.SpeedLimitKBps = targetQ.SpeedLimitKBps;
                }
                item.QueueOrder = maxOrder + 1;
                _state.Items.Insert(0, item);
                SaveImmediateLocked();
            }

            if (startImmediately)
            {
                StartItem(item.Id, true);
            }
            else
            {
                TryStartNextQueued();
            }

            RaiseStateChanged();
            DownloadItem addedSnap = item.CloneSnapshot();
            if (DownloadAdded != null) { try { DownloadAdded(addedSnap); } catch { } }
            return addedSnap;
        }

        // Browser-upload path (Telegram Web): the extension captures the
        // media stream inside the user's signed-in Telegram session and
        // uploads the bytes to the localhost bridge in chunks. The item
        // is created already Downloading (never queued for URL fetching,
        // because a web.telegram.org chat URL identifies no single file).
        public DownloadItem AddBrowserUpload(string url, string saveDirectory, string fileName,
            string mediaType, string quality, long totalBytes, double trimSeconds = 0)
        {
            DownloadItem item = new DownloadItem();
            item.Url = url; item.FinalUrl = url;
            item.FileName = Formatters.SanitizeFileName(string.IsNullOrWhiteSpace(fileName) ? "telegram-video.mp4" : fileName);
            item.Category = Formatters.ClassifyCategory(item.FileName);
            item.SaveDirectory = saveDirectory;
            item.RequestedConnections = 1;
            item.Priority = DownloadPriority.Normal;
            item.QueueId = "main";
            item.MediaType = mediaType; item.Quality = quality;
            if (trimSeconds > 0 && trimSeconds < 3600) item.RequestOptions.TrimSeconds = trimSeconds;
            item.TotalBytes = totalBytes > 0 ? totalBytes : -1;
            item.Status = DownloadStatus.Downloading;
            item.StatusMessage = Loc.T("جارٍ الاستلام من المتصفح...", "Receiving from browser...");
            item.CreatedAt = DateTime.Now; item.LastUpdatedAt = DateTime.Now;
            lock (_lock)
            {
                int maxOrder = 0;
                foreach (DownloadItem it in _state.Items) if (it.QueueOrder > maxOrder) maxOrder = it.QueueOrder;
                item.QueueOrder = maxOrder + 1;
                _state.Items.Insert(0, item);
                SaveImmediateLocked();
            }
            RaiseStateChanged();
            DownloadItem addedSnap = item.CloneSnapshot();
            if (DownloadAdded != null) { try { DownloadAdded(addedSnap); } catch { } }
            return addedSnap;
        }

        // Attach a browser upload to an EXISTING item (pasted t.me link
        // handed to the extension): same card, no duplicate entry.
        public DownloadItem AttachBrowserUpload(string id, string url, string saveDirectory,
            string fileName, string mediaType, string quality, long totalBytes, double trimSeconds = 0)
        {
            DownloadItem snap = null;
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null || item.Status == DownloadStatus.Completed
                    || item.Status == DownloadStatus.Cancelled) return null;
                if (!string.IsNullOrWhiteSpace(url)) item.FinalUrl = url;
                if (!string.IsNullOrWhiteSpace(fileName))
                    item.FileName = Formatters.SanitizeFileName(fileName);
                if (!string.IsNullOrWhiteSpace(saveDirectory)) item.SaveDirectory = saveDirectory;
                if (!string.IsNullOrWhiteSpace(mediaType)) item.MediaType = mediaType;
                if (!string.IsNullOrWhiteSpace(quality)) item.Quality = quality;
                item.Category = Formatters.ClassifyCategory(item.FileName);
                item.TotalBytes = totalBytes > 0 ? totalBytes : -1;
                if (trimSeconds > 0 && trimSeconds < 3600) item.RequestOptions.TrimSeconds = trimSeconds;
                item.DownloadedBytes = 0;
                item.ErrorMessage = null;
                item.Status = DownloadStatus.Downloading;
                item.StatusMessage = Loc.T("جارٍ الاستلام من جلسة Telegram Web...",
                                           "Receiving from your Telegram Web session...");
                item.LastUpdatedAt = DateTime.Now;
                SaveImmediateLocked();
                snap = item.CloneSnapshot();
            }
            RaiseStateChanged();
            return snap;
        }

        public DownloadStatus? GetItemStatus(string id)
        {
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                return item == null ? (DownloadStatus?)null : item.Status;
            }
        }

        public void UpdateBrowserUploadProgress(string id, long received, long total)
        {
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;
                item.DownloadedBytes = received;
                if (total > 0) item.TotalBytes = total;
                item.LastUpdatedAt = DateTime.Now;
            }
            ThrottledSaveAndNotify();
        }

        public DownloadItem CompleteBrowserUpload(string id, string tempPath)
        {
            DownloadItem item;
            lock (_lock) { item = FindItemLocked(id); }
            if (item == null) return null;
            DownloadOutcome outcome = new DownloadOutcome();
            try
            {
                Directory.CreateDirectory(item.SaveDirectory);
                string dest = Formatters.GetUniqueFilePath(item.SaveDirectory, item.FileName);
                File.Move(tempPath, dest);
                outcome.Success = true; outcome.SavedFilePath = dest;
                long len = new FileInfo(dest).Length;
                item.TotalBytes = len; item.DownloadedBytes = len;
            }
            catch (Exception ex) { outcome.ErrorMessage = ex.Message; }
            if (outcome.Success)
                outcome = YtDlpEngine.EnforceMediaFormat(item, outcome,
                    CancellationToken.None, CancellationToken.None, delegate { ThrottledSaveAndNotify(); }, true);
            DownloadItem snap = null; bool completed = false;
            lock (_lock)
            {
                if (outcome.Success)
                {
                    Formatters.WriteMarkOfTheWeb(outcome.SavedFilePath, item.Url);
                    item.Status = DownloadStatus.Completed;
                    item.SavedFilePath = outcome.SavedFilePath;
                    item.FileName = Path.GetFileName(outcome.SavedFilePath);
                    item.Category = Formatters.ClassifyCategory(item.FileName);
                    item.ErrorMessage = null;
                    item.StatusMessage = Loc.T("اكتمل التنزيل", "Download completed");
                    item.SpeedBytesPerSecond = 0; item.EtaSeconds = 0;
                    completed = true;
                }
                else
                {
                    item.Status = DownloadStatus.Failed;
                    item.ErrorMessage = outcome.ErrorMessage ?? Loc.T("فشل التنزيل", "Download failed");
                    item.StatusMessage = item.ErrorMessage;
                }
                if (item.RequestOptions != null)
                    item.RequestOptions.ProtectedCookies = null;
                item.LastUpdatedAt = DateTime.Now;
                SaveImmediateLocked();
                snap = item.CloneSnapshot();
            }
            RaiseStateChanged();
            if (completed && DownloadCompleted != null) { try { DownloadCompleted(snap); } catch { } }
            if (!completed && DownloadFailed != null) { try { DownloadFailed(snap); } catch { } }
            // Wake a pasted-link worker waiting on this upload; it must
            // not set status or fire the notification a second time.
            YtDlpEngine.NotifyTelegramUpload(id, outcome);
            return snap;
        }

        public void FailBrowserUpload(string id, string error)
        {
            DownloadItem snap = null;
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;
                item.Status = DownloadStatus.Failed;
                item.ErrorMessage = error; item.StatusMessage = error;
                if (item.RequestOptions != null)
                    item.RequestOptions.ProtectedCookies = null;
                item.LastUpdatedAt = DateTime.Now;
                SaveImmediateLocked();
                snap = item.CloneSnapshot();
            }
            RaiseStateChanged();
            if (DownloadFailed != null) { try { DownloadFailed(snap); } catch { } }
            YtDlpEngine.NotifyTelegramUpload(id,
                new DownloadOutcome { ErrorMessage = error });
        }

        public bool UpdateDownloadUrlForResume(string id, string newUrl, RequestOptions updatedOptions, bool restartIfServerChanged)
        {
            Uri uri;
            if (!Formatters.IsValidHttpUrl(newUrl, out uri)) return false;

            lock (_lock)
            {
                if (_active.ContainsKey(id)) return false;
                DownloadItem item = FindItemLocked(id);
                if (item == null || item.Status == DownloadStatus.Completed) return false;

                item.Url = uri.AbsoluteUri;
                item.FinalUrl = uri.AbsoluteUri;
                if (updatedOptions != null) item.RequestOptions = updatedOptions.Clone();
                // Allow matching by file size when refreshing an expired signed URL whose ETag may rotate
                if (!restartIfServerChanged)
                {
                    item.ETag = null;
                    item.LastModified = null;
                }
                item.ErrorMessage = null;
                item.Status = DownloadStatus.Paused;
                item.StatusMessage = Loc.T("تم تحديث الرابط — جاهز للاستكمال", "Link updated — ready to resume");
                item.LastUpdatedAt = DateTime.Now;
                SaveImmediateLocked();
            }
            RaiseStateChanged();
            return true;
        }

        public void SetItemPriority(string id, DownloadPriority priority)
        {
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;
                item.Priority = priority;
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        public void SetItemSpeedLimitKBps(string id, int kbps)
        {
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;
                item.SpeedLimitKBps = Math.Max(0, kbps);
                if (item.ItemSpeedLimiter != null) item.ItemSpeedLimiter.SetLimitKBps(item.SpeedLimitKBps);
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        public void MoveItemToQueue(string id, string targetQueueId)
        {
            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null || FindQueueLocked(targetQueueId) == null) return;
                item.QueueId = targetQueueId;
                SaveImmediateLocked();
            }
            TryStartNextQueued();
            RaiseStateChanged();
        }

        public bool VerifyItemSha256(string id, string expectedSha256)
        {
            DownloadItem snap = GetItemSnapshot(id);
            if (snap == null || string.IsNullOrEmpty(snap.SavedFilePath) || !System.IO.File.Exists(snap.SavedFilePath))
                return false;

            string normExpected = SecretStore.NormalizeSha256(expectedSha256);
            string actual = SecretStore.ComputeFileSha256(snap.SavedFilePath);

            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return false;
                item.ActualSha256 = actual;
                if (!string.IsNullOrEmpty(normExpected))
                {
                    item.ExpectedSha256 = normExpected;
                    item.ChecksumResult = string.Equals(actual, normExpected, StringComparison.OrdinalIgnoreCase)
                        ? ChecksumStatus.Matched
                        : ChecksumStatus.Mismatch;
                }
                else if (!string.IsNullOrEmpty(item.ExpectedSha256))
                {
                    item.ChecksumResult = string.Equals(actual, item.ExpectedSha256, StringComparison.OrdinalIgnoreCase)
                        ? ChecksumStatus.Matched
                        : ChecksumStatus.Mismatch;
                }
                else
                {
                    item.ChecksumResult = ChecksumStatus.None;
                }
                SaveImmediateLocked();
            }
            RaiseStateChanged();
            return string.IsNullOrEmpty(normExpected) || string.Equals(actual, normExpected, StringComparison.OrdinalIgnoreCase);
        }

        public DefenderScanOutcome RunDefenderScanForItem(string id)
        {
            DownloadItem snap = GetItemSnapshot(id);
            if (snap == null || string.IsNullOrEmpty(snap.SavedFilePath))
            {
                return new DefenderScanOutcome { Status = DefenderScanStatus.Error, Message = Loc.T("الملف غير متاح للفحص.", "File is not available for scanning.") };
            }

            lock (_lock)
            {
                DownloadItem it = FindItemLocked(id);
                if (it != null) it.DefenderResult = DefenderScanStatus.Scanning;
            }
            RaiseStateChanged();

            DefenderScanOutcome scan = DefenderScanner.ScanFile(snap.SavedFilePath, 60000);
            lock (_lock)
            {
                DownloadItem it = FindItemLocked(id);
                if (it != null)
                {
                    it.DefenderResult = scan.Status;
                    it.DefenderMessage = scan.Message;
                    SaveImmediateLocked();
                }
            }
            RaiseStateChanged();
            return scan;
        }

        public bool StartItem(string id, bool bypassConcurrencyLimit)
        {
            DownloadItem target = null;
            int timeoutSeconds = 30;
            ActiveDownloadHandle handle = null;

            lock (_lock)
            {
                if (_disposed) return false;
                target = FindItemLocked(id);
                if (target == null) return false;
                if (_active.ContainsKey(id)) return false;
                if (target.Status == DownloadStatus.Completed) return false;

                QueueDefinition q = FindQueueLocked(target.QueueId);
                int qLimit = q != null ? q.MaxConcurrentDownloads : _state.Settings.MaxConcurrentDownloads;
                int activeInQueue = CountActiveInQueueLocked(target.QueueId);

                if (!bypassConcurrencyLimit && (activeInQueue >= qLimit || (q != null && q.IsPaused)))
                {
                    target.Status = DownloadStatus.Queued;
                    target.StatusMessage = (q != null && q.IsPaused) ? Loc.T("القائمة متوقفة مؤقتًا", "Queue is paused") : Loc.T("في قائمة الانتظار", "Queued");
                    SaveImmediateLocked();
                    return false;
                }

                if (target.Status == DownloadStatus.Cancelled)
                {
                    target.Segments = new List<SegmentState>();
                    target.DownloadedBytes = 0;
                    target.DynamicSplitCount = 0;
                    target.RetryCount = 0;
                    target.ErrorMessage = null;
                    target.SavedFilePath = null;
                }

                target.Status = DownloadStatus.Probing;
                target.ErrorMessage = null;
                target.LastUpdatedAt = DateTime.Now;
                timeoutSeconds = _state.Settings.TimeoutSeconds;

                handle = new ActiveDownloadHandle();
                handle.PauseCts = new CancellationTokenSource();
                handle.CancelCts = new CancellationTokenSource();
                _active[id] = handle;
                SaveImmediateLocked();
            }

            RaiseStateChanged();

            DownloadItem runItem = target;
            ActiveDownloadHandle runHandle = handle;
            runHandle.WorkerTask = Task.Run(delegate
            {
                try
                {
                DateTime runStarted = DateTime.UtcNow;
                YtDlpEngine.CookieBrowser = _state.Settings.CookieBrowser;
                YtDlpEngine.CookiesFilePath = _state.Settings.CookiesFilePath;
                YtDlpEngine.EmbedSubtitles = !_state.Settings.DisableSubtitles;
                YtDlpEngine.EmbedThumbnailMetadata = !_state.Settings.DisableThumbnailMetadata;
                bool isTelegramPage = runItem.Url != null
                    && System.Text.RegularExpressions.Regex.IsMatch(runItem.Url,
                        @"^https?://(t\.me|telegram\.me|web\.telegram\.org)/",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                DownloadOutcome outcome = ((runItem.MediaType != "image" || isTelegramPage)
                    && YtDlpEngine.IsMediaUrl(runItem.Url))
                    ? YtDlpEngine.Execute(
                        runItem,
                        runHandle.PauseCts.Token,
                        runHandle.CancelCts.Token,
                        delegate { ThrottledSaveAndNotify(); })
                    : _engine.Execute(
                        runItem,
                        timeoutSeconds,
                        runHandle.PauseCts.Token,
                        runHandle.CancelCts.Token,
                        delegate { ThrottledSaveAndNotify(); });

                // Video always MP4 (picture+sound), Audio always MP3
                // (audio-only) — also for direct segmented media files.
                if (outcome.Success && !outcome.WasPaused && !outcome.WasCancelled
                    && !outcome.AlreadyHandled)
                    outcome = YtDlpEngine.EnforceMediaFormat(runItem, outcome,
                        runHandle.PauseCts.Token, runHandle.CancelCts.Token,
                        delegate { ThrottledSaveAndNotify(); }, true);

                // Tiny/fast files: briefly show moving progress before completing
                if (outcome.Success && !outcome.AlreadyHandled && (DateTime.UtcNow - runStarted).TotalMilliseconds < 900 && runItem.TotalBytes > 0)
                {
                    runItem.Status = DownloadStatus.Downloading;
                    double[] steps = new double[] { 0.25, 0.55, 0.85 };
                    for (int si = 0; si < steps.Length; si++)
                    {
                        runItem.DownloadedBytes = (long)(runItem.TotalBytes * steps[si]);
                        ThrottledSaveAndNotify();
                        System.Threading.Thread.Sleep(220);
                    }
                    runItem.DownloadedBytes = runItem.TotalBytes;
                    ThrottledSaveAndNotify();
                }

                // Files without extension (e.g. Bing images): detect real type and rename.
                // Image downloads too: Instagram/Facebook CDN names can say .png
                // while the bytes are JPEG — the saved extension must match.
                if (outcome.Success && !outcome.AlreadyHandled && !string.IsNullOrWhiteSpace(outcome.SavedFilePath)
                    && (string.IsNullOrEmpty(Path.GetExtension(outcome.SavedFilePath)) || Path.GetExtension(outcome.SavedFilePath).Length > 6
                        || runItem.MediaType == "image")
                    && File.Exists(outcome.SavedFilePath))
                {
                    try
                    {
                        byte[] head = new byte[16];
                        using (FileStream fs = File.OpenRead(outcome.SavedFilePath))
                            fs.Read(head, 0, head.Length);
                        string ext = null;
                        if (head[0] == 0xFF && head[1] == 0xD8) ext = ".jpg";
                        else if (head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47) ext = ".png";
                        else if (head[0] == 0x47 && head[1] == 0x49 && head[2] == 0x46) ext = ".gif";
                        else if (head[0] == 0x52 && head[1] == 0x49 && head[8] == 0x57 && head[9] == 0x45) ext = ".webp";
                        else if (head[4] == 0x66 && head[5] == 0x74 && head[6] == 0x79 && head[7] == 0x70) ext = ".mp4";
                        else if (head[0] == 0x25 && head[1] == 0x50 && head[2] == 0x44 && head[3] == 0x46) ext = ".pdf";
                        else if (head[0] == 0x42 && head[1] == 0x4D) ext = ".bmp";
                        else if (head[0] == 0x00 && head[1] == 0x00 && head[2] == 0x01 && head[3] == 0x00) ext = ".ico";
                        else if (head[4] == 0x66 && head[8] == 0x61 && head[9] == 0x76 && head[10] == 0x69 && head[11] == 0x66) ext = ".avif";
                        else if (head[0] == 0x49 && head[1] == 0x44 && head[2] == 0x33) ext = ".mp3";
                        else if (head[0] == 0xFF && (head[1] == 0xFB || head[1] == 0xF3 || head[1] == 0xF2)) ext = ".mp3";
                        else if (head[0] == 0x52 && head[1] == 0x49 && head[8] == 0x57 && head[9] == 0x41) ext = ".wav";
                        else if (head[0] == 0x66 && head[1] == 0x4C && head[2] == 0x61 && head[3] == 0x43) ext = ".flac";
                        else if (head[0] == 0x4F && head[1] == 0x67 && head[2] == 0x67 && head[3] == 0x53) ext = ".ogg";
                        else if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3) ext = ".mkv";
                        else if (head[0] == 0x52 && head[1] == 0x49 && head[8] == 0x41 && head[9] == 0x56) ext = ".avi";
                        else if (head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04) ext = ".zip";
                        else if (head[0] == 0x52 && head[1] == 0x61 && head[2] == 0x72 && head[3] == 0x21) ext = ".rar";
                        else if (head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC && head[3] == 0xAF) ext = ".7z";
                        else if (head[0] == 0x1F && head[1] == 0x8B) ext = ".gz";
                        else if (head[0] == 0x4D && head[1] == 0x5A) ext = ".exe";
                        else if (head[0] == 0xD0 && head[1] == 0xCF && head[2] == 0x11 && head[3] == 0xE0) ext = ".msi";
                        else if (head[0] == 0x43 && head[1] == 0x44 && head[2] == 0x30 && head[3] == 0x30) ext = ".iso";
                        string curExt = Path.GetExtension(outcome.SavedFilePath).ToLowerInvariant();
                        if (curExt == ".jpeg") curExt = ".jpg";
                        if (ext != null && ext != curExt)
                        {
                            string baseName = string.IsNullOrEmpty(curExt) || curExt.Length > 6
                                ? Path.GetFileName(outcome.SavedFilePath)
                                : Path.GetFileNameWithoutExtension(outcome.SavedFilePath);
                            string newPath = Formatters.GetUniqueFilePath(
                                Path.GetDirectoryName(outcome.SavedFilePath),
                                baseName + ext);
                            File.Move(outcome.SavedFilePath, newPath);
                            outcome.SavedFilePath = newPath;
                            runItem.FileName = Path.GetFileName(newPath);
                        }
                    }
                    catch { }
                }

                DownloadItem completedSnap = null;
                DownloadItem failedSnap = null;
                QueueDefinition postActionQueue = null;
                PostQueueAction postActionToTrigger = PostQueueAction.None;

                lock (_lock)
                {
                    if (_active.ContainsKey(id))
                        _active.Remove(id);

                    if (outcome.AlreadyHandled)
                    {
                        // Browser-upload completion already set the final
                        // status and fired completed/failed exactly once.
                    }
                    else if (outcome.Success)
                    {
                        Formatters.WriteMarkOfTheWeb(outcome.SavedFilePath, runItem.FinalUrl ?? runItem.Url);
                        runItem.Status = DownloadStatus.Completed;
                        runItem.SavedFilePath = outcome.SavedFilePath;
                        runItem.ErrorMessage = null;
                        runItem.SpeedBytesPerSecond = 0;
                        runItem.EtaSeconds = 0;
                        completedSnap = runItem.CloneSnapshot();

                        // Check if this queue finished all its queued/active items and has a one-shot post action
                        QueueDefinition q = FindQueueLocked(runItem.QueueId);
                        if (q != null && q.ActionOnComplete != PostQueueAction.None && !HasPendingOrActiveInQueueLocked(q.Id))
                        {
                            postActionQueue = q.Clone();
                            postActionToTrigger = q.ActionOnComplete;
                            q.ActionOnComplete = PostQueueAction.None; // reset one-shot safely!
                        }
                    }
                    else if (outcome.WasCancelled)
                    {
                        runItem.Status = DownloadStatus.Cancelled;
                        runItem.SpeedBytesPerSecond = 0;
                        runItem.EtaSeconds = -1;
                        runItem.DownloadedBytes = 0;
                        runItem.Segments = new List<SegmentState>();
                    }
                    else if (outcome.WasPaused)
                    {
                        runItem.Status = DownloadStatus.Paused;
                        runItem.SpeedBytesPerSecond = 0;
                        runItem.EtaSeconds = -1;
                    }
                    else
                    {
                        runItem.Status = DownloadStatus.Failed;
                        runItem.ErrorMessage = outcome.ErrorMessage ?? Loc.T("فشل التنزيل", "Download failed");
                        runItem.StatusMessage = runItem.ErrorMessage;
                        runItem.SpeedBytesPerSecond = 0;
                        runItem.EtaSeconds = -1;
                        failedSnap = runItem.CloneSnapshot();
                    }

                    // Finished (success/failure/cancel): session
                    // cookies have served their purpose and must not
                    // stay in state.json/backups. Pause keeps them:
                    // resume/retry of this same item may need them.
                    // A later manual retry falls back to the browser
                    // cookie source; a fresh extension click exports
                    // fresh cookies again.
                    if (!outcome.AlreadyHandled && !outcome.WasPaused
                        && runItem.RequestOptions != null)
                        runItem.RequestOptions.ProtectedCookies = null;

                    runItem.LastUpdatedAt = DateTime.Now;
                    SaveImmediateLocked();
                }

                // Auto-clean temp work: success/cancel remove everything;
                // failure removes media staging but keeps a resumable
                // direct partial; pause keeps both for resume.
                if (outcome.Success || outcome.WasCancelled)
                    TempWorkspace.CleanupAll(runItem);
                else if (!outcome.WasPaused)
                {
                    TempWorkspace.CleanupMedia(runItem);
                    bool resumablePartial = runItem.DownloadedBytes > 0
                        && runItem.Segments != null && runItem.Segments.Count > 0;
                    if (!resumablePartial) TempWorkspace.CleanupPart(runItem);
                }

                if (runHandle.StopRequestedAtUtc != DateTime.MinValue)
                    YtDlpEngine.LogLatency("stop-" + runHandle.StopKind + "-worker-exited " + (DateTime.UtcNow - runHandle.StopRequestedAtUtc).TotalMilliseconds.ToString("0") + "ms " + runItem.FileName);
                try { runHandle.PauseCts.Dispose(); } catch { }
                try { runHandle.CancelCts.Dispose(); } catch { }

                RaiseStateChanged();

                if (completedSnap != null && DownloadCompleted != null)
                {
                    try { DownloadCompleted(completedSnap); } catch { }
                }
                if (failedSnap != null && DownloadFailed != null)
                {
                    try { DownloadFailed(failedSnap); } catch { }
                }

                TryStartNextQueued();

                if (postActionQueue != null && postActionToTrigger != PostQueueAction.None && QueuePostActionRequested != null)
                {
                    try { QueuePostActionRequested(postActionQueue, postActionToTrigger); } catch { }
                }
                }
                catch (Exception ex)
                {
                    // A worker exception must never leak its
                    // concurrency slot or leave the item spinning:
                    // release _active and fail the item visibly.
                    lock (_lock)
                    {
                        ActiveDownloadHandle current;
                        if (_active.TryGetValue(id, out current) && current == runHandle)
                            _active.Remove(id);
                        if (FindItemLocked(id) == runItem
                            && runItem.Status != DownloadStatus.Completed
                            && runItem.Status != DownloadStatus.Paused
                            && runItem.Status != DownloadStatus.Cancelled)
                        {
                            runItem.Status = DownloadStatus.Failed;
                            runItem.ErrorMessage = Formatters.RedactSecrets(ex.Message);
                            runItem.StatusMessage = runItem.ErrorMessage;
                            runItem.SpeedBytesPerSecond = 0;
                            runItem.EtaSeconds = -1;
                            if (runItem.RequestOptions != null)
                                runItem.RequestOptions.ProtectedCookies = null;
                        }
                        runItem.LastUpdatedAt = DateTime.Now;
                        SaveImmediateLocked();
                    }
                    RaiseStateChanged();
                }
                finally
                {
                    lock (_lock)
                    {
                        ActiveDownloadHandle current;
                        if (_active.TryGetValue(id, out current) && current == runHandle)
                            _active.Remove(id);
                    }
                    TryStartNextQueued();
                }
            });

            return true;
        }

        public void PauseItem(string id)
        {
            ActiveDownloadHandle handle = null;
            bool changed = false;

            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;

                if (_active.TryGetValue(id, out handle))
                {
                    // Instant: UI state flips now; worker aborts in background,
                    // partial file stays on disk for resume.
                    item.Status = DownloadStatus.Paused;
                    item.StatusMessage = Loc.T("متوقف مؤقتًا — يمكن الاستكمال من نفس النقطة", "Paused — can resume from the same point");
                    item.SpeedBytesPerSecond = 0; item.EtaSeconds = -1; item.LastUpdatedAt = DateTime.Now;
                    handle.StopRequestedAtUtc = DateTime.UtcNow; handle.StopKind = "pause";
                    try { handle.PauseCts.Cancel(); } catch { }
                    SaveImmediateLocked();
                    changed = true;
                }
                else if (item.Status == DownloadStatus.Queued)
                {
                    item.Status = DownloadStatus.Paused;
                    item.StatusMessage = Loc.T("متوقف مؤقتًا", "Paused");
                    item.LastUpdatedAt = DateTime.Now;
                    SaveImmediateLocked();
                    changed = true;
                }
            }

            if (changed) RaiseStateChanged();
        }

        public void CancelItem(string id)
        {
            ActiveDownloadHandle handle = null;
            bool changed = false;

            lock (_lock)
            {
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;

                if (_active.TryGetValue(id, out handle))
                {
                    item.Status = DownloadStatus.Cancelled;
                    item.StatusMessage = Loc.T("تم إلغاء التنزيل", "Download cancelled");
                    item.SpeedBytesPerSecond = 0; item.EtaSeconds = -1; item.LastUpdatedAt = DateTime.Now;
                    handle.StopRequestedAtUtc = DateTime.UtcNow; handle.StopKind = "cancel";
                    try { handle.CancelCts.Cancel(); } catch { }
                    SaveImmediateLocked();
                    changed = true;
                }
                else if (item.Status != DownloadStatus.Completed && item.Status != DownloadStatus.Cancelled)
                {
                    TempWorkspace.CleanupAll(item);
                    item.Status = DownloadStatus.Cancelled;
                    item.StatusMessage = Loc.T("تم إلغاء التنزيل", "Download cancelled");
                    item.DownloadedBytes = 0;
                    item.Segments = new List<SegmentState>();
                    item.SpeedBytesPerSecond = 0;
                    item.EtaSeconds = -1;
                    item.LastUpdatedAt = DateTime.Now;
                    SaveImmediateLocked();
                    changed = true;
                }
            }

            if (changed)
            {
                RaiseStateChanged();
                TryStartNextQueued();
            }
        }

        public void PauseAll()
        {
            List<ActiveDownloadHandle> handles = new List<ActiveDownloadHandle>();
            lock (_lock)
            {
                for (int i = 0; i < _state.Queues.Count; i++)
                    _state.Queues[i].IsPaused = true;

                foreach (KeyValuePair<string, ActiveDownloadHandle> kv in _active)
                {
                    handles.Add(kv.Value);
                    DownloadItem it = FindItemLocked(kv.Key);
                    if (it != null && it.Status != DownloadStatus.Completed)
                    {
                        it.Status = DownloadStatus.Paused;
                        it.StatusMessage = Loc.T("متوقف مؤقتًا — يمكن الاستكمال من نفس النقطة", "Paused — can resume from the same point");
                        it.SpeedBytesPerSecond = 0; it.EtaSeconds = -1; it.LastUpdatedAt = DateTime.Now;
                    }
                    kv.Value.StopRequestedAtUtc = DateTime.UtcNow; kv.Value.StopKind = "pause-all";
                }
                for (int i = 0; i < handles.Count; i++)
                {
                    try { handles[i].PauseCts.Cancel(); } catch { }
                }
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        public void ResumeQueue()
        {
            lock (_lock)
            {
                for (int i = 0; i < _state.Queues.Count; i++)
                    _state.Queues[i].IsPaused = false;
                SaveImmediateLocked();
            }
            TryStartNextQueued();
            RaiseStateChanged();
        }

        public void MoveQueueOrder(string id, bool moveUp)
        {
            lock (_lock)
            {
                List<DownloadItem> queued = _state.Items
                    .Where(delegate(DownloadItem x) { return x.Status == DownloadStatus.Queued; })
                    .OrderByDescending(delegate(DownloadItem x) { return (int)x.Priority; })
                    .ThenBy(delegate(DownloadItem x) { return x.QueueOrder; })
                    .ToList();

                int idx = queued.FindIndex(delegate(DownloadItem x) { return x.Id == id; });
                if (idx < 0) return;
                int swapIdx = moveUp ? idx - 1 : idx + 1;
                if (swapIdx < 0 || swapIdx >= queued.Count) return;

                int tmp = queued[idx].QueueOrder;
                queued[idx].QueueOrder = queued[swapIdx].QueueOrder;
                queued[swapIdx].QueueOrder = tmp;
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        public void RemoveFromListOnly(string id)
        {
            lock (_lock)
            {
                if (_active.ContainsKey(id)) return;
                DownloadItem item = FindItemLocked(id);
                if (item == null) return;
                TempWorkspace.CleanupAll(item);
                _state.Items.Remove(item);
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        public void ClearHistoryListOnly()
        {
            lock (_lock)
            {
                foreach (DownloadItem x in _state.Items)
                {
                    if (x.Status == DownloadStatus.Completed || x.Status == DownloadStatus.Cancelled)
                        TempWorkspace.CleanupAll(x);
                }
                _state.Items.RemoveAll(delegate(DownloadItem x)
                {
                    return x.Status == DownloadStatus.Completed || x.Status == DownloadStatus.Cancelled;
                });
                SaveImmediateLocked();
            }
            RaiseStateChanged();
        }

        // Delete all (user order 2026-12-28): remove every item from
        // the list only. Downloaded files are never deleted; active
        // downloads are cancelled first, temp work cleaned.
        public void DeleteAllListOnly()
        {
            List<ActiveDownloadHandle> handles = new List<ActiveDownloadHandle>();
            List<DownloadItem> items = new List<DownloadItem>();
            lock (_lock)
            {
                foreach (KeyValuePair<string, ActiveDownloadHandle> kv in _active)
                {
                    kv.Value.StopRequestedAtUtc = DateTime.UtcNow;
                    kv.Value.StopKind = "cancel";
                    handles.Add(kv.Value);
                }
                items.AddRange(_state.Items);
                _state.Items.Clear();
                SaveImmediateLocked();
            }
            // Cancel first and give workers a bounded moment to exit
            // (their process trees are killed synchronously) BEFORE
            // deleting temp folders they may still be writing to.
            foreach (ActiveDownloadHandle h in handles)
            {
                try { h.CancelCts.Cancel(); } catch { }
            }
            List<Task> tasks = new List<Task>();
            foreach (ActiveDownloadHandle h in handles)
                if (h.WorkerTask != null) tasks.Add(h.WorkerTask);
            if (tasks.Count > 0)
            {
                try { Task.WaitAll(tasks.ToArray(), 3000); } catch { }
            }
            foreach (DownloadItem x in items) TempWorkspace.CleanupAll(x);
            RaiseStateChanged();
        }

        public void PauseAllAndWait(int timeoutMs)
        {
            Task[] tasks;
            lock (_lock)
            {
                List<Task> taskList = new List<Task>();
                foreach (KeyValuePair<string, ActiveDownloadHandle> kv in _active)
                {
                    try { kv.Value.PauseCts.Cancel(); } catch { }
                    if (kv.Value.WorkerTask != null)
                        taskList.Add(kv.Value.WorkerTask);
                }
                tasks = taskList.ToArray();
            }

            if (tasks.Length > 0)
            {
                try { Task.WaitAll(tasks, timeoutMs); } catch { }
            }

            lock (_lock) { SaveImmediateLocked(); }
        }

        public bool WaitForItemCompletion(string id, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                lock (_lock)
                {
                    DownloadItem item = FindItemLocked(id);
                    if (item == null) return false;
                    if (!_active.ContainsKey(id) &&
                        (item.Status == DownloadStatus.Completed ||
                         item.Status == DownloadStatus.Paused ||
                         item.Status == DownloadStatus.Failed ||
                         item.Status == DownloadStatus.Cancelled))
                    {
                        return true;
                    }
                }
                Thread.Sleep(50);
            }
            return false;
        }

        public void TryStartNextQueued()
        {
            List<string> toStart = new List<string>();
            lock (_lock)
            {
                if (_disposed) return;

                for (int qi = 0; qi < _state.Queues.Count; qi++)
                {
                    QueueDefinition q = _state.Queues[qi];
                    if (q.IsPaused) continue;

                    int activeInQ = CountActiveInQueueLocked(q.Id);
                    int slots = q.MaxConcurrentDownloads - activeInQ;
                    if (slots <= 0) continue;

                    List<DownloadItem> queued = _state.Items
                        .Where(delegate(DownloadItem x)
                        {
                            return x.QueueId == q.Id && x.Status == DownloadStatus.Queued && !_active.ContainsKey(x.Id);
                        })
                        .OrderByDescending(delegate(DownloadItem x) { return (int)x.Priority; })
                        .ThenBy(delegate(DownloadItem x) { return x.QueueOrder; })
                        .ToList();

                    for (int i = 0; i < queued.Count && i < slots; i++)
                    {
                        toStart.Add(queued[i].Id);
                    }
                }
            }

            for (int i = 0; i < toStart.Count; i++)
            {
                StartItem(toStart[i], false);
            }
        }

        private int CountActiveInQueueLocked(string queueId)
        {
            int count = 0;
            for (int i = 0; i < _state.Items.Count; i++)
            {
                DownloadItem it = _state.Items[i];
                if (it.QueueId == queueId && _active.ContainsKey(it.Id))
                    count++;
            }
            return count;
        }

        private bool HasPendingOrActiveInQueueLocked(string queueId)
        {
            for (int i = 0; i < _state.Items.Count; i++)
            {
                DownloadItem it = _state.Items[i];
                if (it.QueueId != queueId) continue;
                if (_active.ContainsKey(it.Id) || it.Status == DownloadStatus.Queued)
                    return true;
            }
            return false;
        }

        private QueueDefinition FindQueueLocked(string id)
        {
            for (int i = 0; i < _state.Queues.Count; i++)
            {
                if (_state.Queues[i].Id == id) return _state.Queues[i];
            }
            return null;
        }

        private DownloadItem FindItemLocked(string id)
        {
            for (int i = 0; i < _state.Items.Count; i++)
            {
                if (_state.Items[i].Id == id) return _state.Items[i];
            }
            return null;
        }

        private void ThrottledSaveAndNotify()
        {
            lock (_lock)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _lastSaveTime).TotalMilliseconds >= 1200)
                {
                    _lastSaveTime = now;
                    try { _storage.Save(_state); } catch { }
                }
            }
            RaiseStateChanged();
        }

        // Deferred coalesced save: serializing+writing state took
        // ~43ms on the UI thread (theme/language/settings felt laggy).
        // Schedule one write 250ms after the last change; flushed on
        // Dispose so closing never loses it.
        private void SaveImmediateLocked()
        {
            _savePending = true;
            if (_deferredSaveTimer == null)
                _deferredSaveTimer = new System.Threading.Timer(delegate { FlushDeferredSave(); }, null, 250, System.Threading.Timeout.Infinite);
            else
                _deferredSaveTimer.Change(250, System.Threading.Timeout.Infinite);
        }

        public void FlushDeferredSave()
        {
            lock (_lock)
            {
                if (!_savePending) return;
                _savePending = false;
                _lastSaveTime = DateTime.UtcNow;
                try { _storage.Save(_state); } catch { }
            }
        }

        private void RaiseStateChanged()
        {
            Action handler = StateChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            if (_schedulerTimer != null)
            {
                try { _schedulerTimer.Dispose(); } catch { }
                _schedulerTimer = null;
            }
            FlushDeferredSave();
            PauseAllAndWait(5000);
        }
    }
}
