using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SharafDownloader
{
    public enum DownloadStatus
    {
        Queued = 0,
        Probing = 1,
        Downloading = 2,
        Merging = 3,
        Paused = 4,
        Completed = 5,
        Failed = 6,
        Cancelled = 7
    }

    public enum SegmentStatus
    {
        Pending = 0,
        Downloading = 1,
        Paused = 2,
        Completed = 3,
        Failed = 4
    }

    public enum DownloadPriority
    {
        Low = 0,
        Normal = 1,
        High = 2
    }

    public enum ProxyMode
    {
        SystemDefault = 0,
        Direct = 1,
        Custom = 2
    }

    public enum PostQueueAction
    {
        None = 0,
        Sleep = 1,
        Shutdown = 2
    }

    public enum DefenderScanStatus
    {
        NotScanned = 0,
        Scanning = 1,
        Clean = 2,
        ThreatDetected = 3,
        Unavailable = 4,
        Error = 5
    }

    public enum ChecksumStatus
    {
        None = 0,
        Pending = 1,
        Matched = 2,
        Mismatch = 3,
        Error = 4
    }

    [DataContract]
    public class HeaderEntry
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public string ProtectedValue { get; set; }
        [DataMember] public bool IsSensitive { get; set; }
        public string PlainValue { get; set; }

        public HeaderEntry Clone()
        {
            return new HeaderEntry
            {
                Name = Name,
                ProtectedValue = ProtectedValue,
                IsSensitive = IsSensitive,
                PlainValue = PlainValue
            };
        }
    }

    [DataContract]
    public class RequestOptions
    {
        [DataMember] public bool UseBasicAuth { get; set; }
        [DataMember] public string ProtectedAuthUsername { get; set; }
        [DataMember] public string ProtectedAuthPassword { get; set; }
        [DataMember] public string CustomUserAgent { get; set; }
        [DataMember] public string Referer { get; set; }
        [DataMember] public List<HeaderEntry> Headers { get; set; }
        // Netscape cookies exported by the extension from the user's own
        // signed-in browser session, DPAPI-protected at rest.
        [DataMember] public string ProtectedCookies { get; set; }
        // Page/permalink URL from the extension: if the primary URL is
        // an expired signed CDN link from a stale page, retry this.
        [DataMember] public string FallbackUrl { get; set; }
        // Separate DASH audio-track URL (Facebook/Instagram story):
        // merged into the video file by EnforceMediaFormat.
        [DataMember] public string AudioTrackUrl { get; set; }
        // Exact story segment length (FB story element duration): the
        // signed file can be the full linked video, longer than the
        // story; trim to this many seconds so the saved file is the
        // story the user opened, not the whole linked video.
        [DataMember] public double TrimSeconds { get; set; }

        public RequestOptions()
        {
            Headers = new List<HeaderEntry>();
        }

        public RequestOptions Clone()
        {
            RequestOptions c = new RequestOptions
            {
                UseBasicAuth = UseBasicAuth,
                ProtectedAuthUsername = ProtectedAuthUsername,
                ProtectedAuthPassword = ProtectedAuthPassword,
                CustomUserAgent = CustomUserAgent,
                Referer = Referer,
                ProtectedCookies = ProtectedCookies,
                FallbackUrl = FallbackUrl,
                AudioTrackUrl = AudioTrackUrl,
                TrimSeconds = TrimSeconds,
                Headers = new List<HeaderEntry>()
            };
            if (Headers != null)
            {
                for (int i = 0; i < Headers.Count; i++) c.Headers.Add(Headers[i].Clone());
            }
            return c;
        }
    }

    [DataContract]
    public class ProxySettings
    {
        [DataMember] public ProxyMode Mode { get; set; }
        [DataMember] public string Host { get; set; }
        [DataMember] public int Port { get; set; }
        [DataMember] public bool UseAuth { get; set; }
        [DataMember] public string ProtectedUsername { get; set; }
        [DataMember] public string ProtectedPassword { get; set; }

        public ProxySettings()
        {
            Mode = ProxyMode.SystemDefault;
            Host = "";
            Port = 8080;
        }

        public ProxySettings Clone()
        {
            return new ProxySettings
            {
                Mode = Mode,
                Host = Host,
                Port = Port,
                UseAuth = UseAuth,
                ProtectedUsername = ProtectedUsername,
                ProtectedPassword = ProtectedPassword
            };
        }
    }

    [DataContract]
    public class QueueDefinition
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public int MaxConcurrentDownloads { get; set; }
        [DataMember] public bool IsPaused { get; set; }
        [DataMember] public bool ScheduleEnabled { get; set; }
        [DataMember] public string StartTime { get; set; }
        [DataMember] public string StopTime { get; set; }
        [DataMember] public int DaysMask { get; set; }
        [DataMember] public PostQueueAction ActionOnComplete { get; set; }
        [DataMember] public bool IsBuiltIn { get; set; }
        [DataMember] public int SpeedLimitKBps { get; set; }
        [DataMember] public string SaveDirectory { get; set; }

        public QueueDefinition()
        {
            Id = "main";
            Name = "القائمة الرئيسية";
            MaxConcurrentDownloads = 2;
            DaysMask = 127;
            StartTime = "00:00";
            StopTime = "06:00";
            ActionOnComplete = PostQueueAction.None;
        }

        public QueueDefinition Clone()
        {
            return new QueueDefinition
            {
                Id = Id,
                Name = Name,
                MaxConcurrentDownloads = MaxConcurrentDownloads,
                IsPaused = IsPaused,
                ScheduleEnabled = ScheduleEnabled,
                StartTime = StartTime,
                StopTime = StopTime,
                DaysMask = DaysMask,
                ActionOnComplete = ActionOnComplete,
                IsBuiltIn = IsBuiltIn,
                SpeedLimitKBps = SpeedLimitKBps,
                SaveDirectory = SaveDirectory
            };
        }
    }

    [DataContract]
    public class SegmentState
    {
        [DataMember] public int Index { get; set; }
        [DataMember] public long StartByte { get; set; }
        [DataMember] public long EndByte { get; set; }
        [DataMember] public long DownloadedBytes { get; set; }
        [DataMember] public bool Completed { get; set; }
        public SegmentStatus LiveStatus { get; set; }
        public object SyncLock = new object();

        public long TotalLength
        {
            get { return EndByte < StartByte ? 0 : (EndByte - StartByte) + 1; }
        }

        public long RemainingBytes
        {
            get { long rem = TotalLength - DownloadedBytes; return rem > 0 ? rem : 0; }
        }

        public double ProgressRatio
        {
            get
            {
                long len = TotalLength;
                if (len <= 0) return Completed ? 1.0 : 0.0;
                double r = (double)DownloadedBytes / (double)len;
                if (r < 0) return 0;
                if (r > 1) return 1;
                return r;
            }
        }

        public SegmentState CloneSnapshot()
        {
            SegmentState sc = new SegmentState();
            if (SyncLock == null) SyncLock = new object();
            lock (SyncLock)
            {
                sc.Index = Index;
                sc.StartByte = StartByte;
                sc.EndByte = EndByte;
                sc.DownloadedBytes = DownloadedBytes;
                sc.Completed = Completed;
                sc.LiveStatus = LiveStatus;
            }
            return sc;
        }
    }

    [DataContract]
    public class DownloadItem
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Url { get; set; }
        [DataMember] public string FinalUrl { get; set; }
        [DataMember] public string MediaType { get; set; } // video | audio | null
        [DataMember] public string Quality { get; set; } // best | 1080 | 720 | 480 | 360
        [DataMember] public string SaveDirectory { get; set; }
        [DataMember] public string FileName { get; set; }
        [DataMember] public string SavedFilePath { get; set; }
        [DataMember] public string TempDirectory { get; set; }
        [DataMember] public string Category { get; set; }
        [DataMember] public string QueueId { get; set; }
        [DataMember] public DownloadPriority Priority { get; set; }
        [DataMember] public long TotalBytes { get; set; }
        [DataMember] public long DownloadedBytes { get; set; }
        [DataMember] public bool SupportsRange { get; set; }
        [DataMember] public bool UsedSegmentedMode { get; set; }
        [DataMember] public int RequestedConnections { get; set; }
        [DataMember] public int SpeedLimitKBps { get; set; }
        [DataMember] public int ActiveSegmentCount { get; set; }
        [DataMember] public int DynamicSplitCount { get; set; }
        [DataMember] public int RetryCount { get; set; }
        [DataMember] public string ETag { get; set; }
        [DataMember] public string LastModified { get; set; }
        [DataMember] public string ContentType { get; set; }
        [DataMember] public DownloadStatus Status { get; set; }
        [DataMember] public string StatusMessage { get; set; }
        [DataMember] public string ErrorMessage { get; set; }
        [DataMember] public int QueueOrder { get; set; }
        [DataMember] public DateTime CreatedAt { get; set; }
        [DataMember] public DateTime? CompletedAt { get; set; }
        [DataMember] public DateTime? LastUpdatedAt { get; set; }
        [DataMember] public string ExpectedSha256 { get; set; }
        [DataMember] public string ActualSha256 { get; set; }
        [DataMember] public ChecksumStatus ChecksumResult { get; set; }
        [DataMember] public DefenderScanStatus DefenderResult { get; set; }
        [DataMember] public string DefenderMessage { get; set; }
        [DataMember] public RequestOptions RequestOptions { get; set; }
        [DataMember] public List<SegmentState> Segments { get; set; }

        public double SpeedBytesPerSecond { get; set; }
        public double EtaSeconds { get; set; }
        public int ActiveConnectionsLive { get; set; }
        public SpeedLimiter ItemSpeedLimiter { get; set; }
        public DateTime ProbeFreshUntil { get; set; }

        public DownloadItem()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            TotalBytes = -1;
            RequestedConnections = 4;
            Status = DownloadStatus.Queued;
            Priority = DownloadPriority.Normal;
            QueueId = "main";
            Category = "أخرى";
            CreatedAt = DateTime.Now;
            Segments = new List<SegmentState>();
            RequestOptions = new RequestOptions();
            ChecksumResult = ChecksumStatus.None;
            DefenderResult = DefenderScanStatus.NotScanned;
        }

        public double ProgressPercent
        {
            get
            {
                if (Status == DownloadStatus.Completed) return 100.0;
                if (TotalBytes <= 0) return 0.0;
                double pct = ((double)DownloadedBytes / (double)TotalBytes) * 100.0;
                if (pct < 0) return 0;
                if (pct > 100) return 100;
                return pct;
            }
        }

        public DownloadItem CloneSnapshot()
        {
            DownloadItem copy = new DownloadItem
            {
                Id = Id, Url = Url, FinalUrl = FinalUrl, MediaType = MediaType, Quality = Quality, SaveDirectory = SaveDirectory,
                FileName = FileName, SavedFilePath = SavedFilePath, TempDirectory = TempDirectory,
                Category = Category, QueueId = QueueId, Priority = Priority, TotalBytes = TotalBytes,
                DownloadedBytes = DownloadedBytes, SupportsRange = SupportsRange,
                UsedSegmentedMode = UsedSegmentedMode, RequestedConnections = RequestedConnections, SpeedLimitKBps = SpeedLimitKBps,
                ActiveSegmentCount = ActiveSegmentCount, DynamicSplitCount = DynamicSplitCount,
                RetryCount = RetryCount, ETag = ETag, LastModified = LastModified,
                ContentType = ContentType, Status = Status, StatusMessage = StatusMessage,
                ErrorMessage = ErrorMessage, QueueOrder = QueueOrder, CreatedAt = CreatedAt,
                CompletedAt = CompletedAt, LastUpdatedAt = LastUpdatedAt,
                ExpectedSha256 = ExpectedSha256, ActualSha256 = ActualSha256,
                ChecksumResult = ChecksumResult, DefenderResult = DefenderResult,
                DefenderMessage = DefenderMessage,
                RequestOptions = RequestOptions != null ? RequestOptions.Clone() : new RequestOptions(),
                SpeedBytesPerSecond = SpeedBytesPerSecond, EtaSeconds = EtaSeconds,
                ActiveConnectionsLive = ActiveConnectionsLive,
                Segments = new List<SegmentState>()
            };
            if (Segments != null)
            {
                for (int i = 0; i < Segments.Count; i++)
                    copy.Segments.Add(Segments[i].CloneSnapshot());
            }
            return copy;
        }
    }

    [DataContract]
    public class AppSettings
    {
        [DataMember] public string Language { get; set; }
        [DataMember] public string DefaultSaveDirectory { get; set; }
        [DataMember] public int DefaultConnections { get; set; }
        [DataMember] public int MaxConcurrentDownloads { get; set; }
        [DataMember] public int TimeoutSeconds { get; set; }
        [DataMember] public int MaxRetries { get; set; }
        [DataMember] public bool DynamicSplittingEnabled { get; set; }
        [DataMember] public int GlobalSpeedLimitKBps { get; set; }
        [DataMember] public bool UseCategorySubfolders { get; set; }
        [DataMember] public bool ClipboardMonitoringEnabled { get; set; }
        [DataMember] public bool AutoDefenderScan { get; set; }
        [DataMember] public bool DarkMode { get; set; }
        [DataMember] public bool ShowNotifications { get; set; }
        [DataMember] public bool MinimizeToTray { get; set; }
        [DataMember] public bool BrowserBridgeEnabled { get; set; }
        [DataMember] public int BrowserBridgePort { get; set; }
        [DataMember] public string ProtectedBridgeToken { get; set; }
        [DataMember] public bool ExtensionAutoStartDownloads { get; set; }
        [DataMember] public string CookieBrowser { get; set; }
        // Browser auto-detection (2026-12-28): per-browser outcome
        // "brave=known;chrome=approved;edge=declined" plus whether the
        // first-run baseline was taken. A fresh install constructs
        // AppSettings with Initialized=true and no states, so every
        // detected browser prompts once. An existing install loading an
        // older state file gets Initialized=false (DataContract does not
        // run the constructor), so browsers already present are marked
        // "known" silently and only a later new browser prompts.
        [DataMember] public string BrowserExtensionStates { get; set; }
        [DataMember] public bool BrowserDetectionInitialized { get; set; }
        // Windows-start options: auto-open takes precedence over the
        // side-notification prompt. StartupOptionsSaved distinguishes
        // "never saved yet" (fall back to the HKCU Run entry, preserving
        // the pre-existing prompt choice) from an explicit both-off.
        [DataMember] public bool StartupAutoOpen { get; set; }
        [DataMember] public bool StartupPromptNotification { get; set; }
        [DataMember] public bool StartupOptionsSaved { get; set; }
        [DataMember] public ProxySettings Proxy { get; set; }
        [DataMember] public bool WatchFolderEnabled { get; set; }
        [DataMember] public string CollapsedNavSections { get; set; }
        [DataMember] public string CookiesFilePath { get; set; }
        [DataMember] public bool DisableSubtitles { get; set; }
        [DataMember] public bool DisableThumbnailMetadata { get; set; }
        // Telegram (TDLib) login, entered only inside the app. The API
        // hash, phone and database key are DPAPI-protected like every
        // other secret; the TDLib session itself lives under LocalAppData.
        [DataMember] public int TelegramApiId { get; set; }
        [DataMember] public string ProtectedTelegramApiHash { get; set; }
        [DataMember] public string ProtectedTelegramPhone { get; set; }
        [DataMember] public string ProtectedTelegramDbKey { get; set; }

        public AppSettings()
        {
            Language = "ar";
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string downloads = System.IO.Path.Combine(userProfile, "Downloads");
            DefaultSaveDirectory = System.IO.Directory.Exists(downloads) ? downloads : userProfile;
            DefaultConnections = 4;
            MaxConcurrentDownloads = 2;
            TimeoutSeconds = 30;
            MaxRetries = 5;
            DynamicSplittingEnabled = true;
            GlobalSpeedLimitKBps = 0;
            UseCategorySubfolders = false;
            ClipboardMonitoringEnabled = false;
            AutoDefenderScan = false;
            DarkMode = false;
            ShowNotifications = true;
            MinimizeToTray = true;
            BrowserBridgeEnabled = true;
            CookieBrowser = "edge";
            BrowserExtensionStates = "";
            BrowserDetectionInitialized = true;
            BrowserBridgePort = 47832;
            ExtensionAutoStartDownloads = true;
            StartupAutoOpen = false;
            StartupPromptNotification = false;
            StartupOptionsSaved = false;
            Proxy = new ProxySettings();
        }

        public AppSettings Clone()
        {
            return new AppSettings
            {
                Language = Language,
                DefaultSaveDirectory = DefaultSaveDirectory,
                DefaultConnections = DefaultConnections,
                MaxConcurrentDownloads = MaxConcurrentDownloads,
                TimeoutSeconds = TimeoutSeconds,
                MaxRetries = MaxRetries,
                DynamicSplittingEnabled = DynamicSplittingEnabled,
                GlobalSpeedLimitKBps = GlobalSpeedLimitKBps,
                UseCategorySubfolders = UseCategorySubfolders,
                ClipboardMonitoringEnabled = ClipboardMonitoringEnabled,
                AutoDefenderScan = AutoDefenderScan,
                DarkMode = DarkMode,
                ShowNotifications = ShowNotifications,
                MinimizeToTray = MinimizeToTray,
                BrowserBridgeEnabled = BrowserBridgeEnabled,
                BrowserBridgePort = BrowserBridgePort,
                ProtectedBridgeToken = ProtectedBridgeToken,
                ExtensionAutoStartDownloads = ExtensionAutoStartDownloads,
                CookieBrowser = CookieBrowser,
                BrowserExtensionStates = BrowserExtensionStates,
                BrowserDetectionInitialized = BrowserDetectionInitialized,
                StartupAutoOpen = StartupAutoOpen,
                StartupPromptNotification = StartupPromptNotification,
                StartupOptionsSaved = StartupOptionsSaved,
                WatchFolderEnabled = WatchFolderEnabled,
                CollapsedNavSections = CollapsedNavSections,
                CookiesFilePath = CookiesFilePath,
                DisableSubtitles = DisableSubtitles,
                DisableThumbnailMetadata = DisableThumbnailMetadata,
                TelegramApiId = TelegramApiId,
                ProtectedTelegramApiHash = ProtectedTelegramApiHash,
                ProtectedTelegramPhone = ProtectedTelegramPhone,
                ProtectedTelegramDbKey = ProtectedTelegramDbKey,
                Proxy = Proxy != null ? Proxy.Clone() : new ProxySettings()
            };
        }
    }

    [DataContract]
    public class PersistedState
    {
        [DataMember] public int SchemaVersion { get; set; }
        [DataMember] public AppSettings Settings { get; set; }
        [DataMember] public List<QueueDefinition> Queues { get; set; }
        [DataMember] public List<DownloadItem> Items { get; set; }

        public PersistedState()
        {
            SchemaVersion = 3;
            Settings = new AppSettings();
            Queues = CreateDefaultQueues();
            Items = new List<DownloadItem>();
        }

        public static List<QueueDefinition> CreateDefaultQueues()
        {
            return new List<QueueDefinition>
            {
                new QueueDefinition { Id = "main", Name = "القائمة الرئيسية", MaxConcurrentDownloads = 2, IsBuiltIn = true, DaysMask = 127 },
                new QueueDefinition { Id = "secondary", Name = "قائمة ثانوية", MaxConcurrentDownloads = 1, IsBuiltIn = true, DaysMask = 127 },
                new QueueDefinition { Id = "nightly", Name = "قائمة ليلية (مجدولة)", MaxConcurrentDownloads = 2, IsBuiltIn = true, ScheduleEnabled = false, StartTime = "01:00", StopTime = "06:00", DaysMask = 127 }
            };
        }
    }

    public class ProbeResult
    {
        public bool Success { get; set; }
        public string OriginalUrl { get; set; }
        public string FinalUrl { get; set; }
        public long TotalBytes { get; set; }
        public bool SupportsRange { get; set; }
        public string SuggestedFileName { get; set; }
        public string ETag { get; set; }
        public string LastModified { get; set; }
        public string ContentType { get; set; }
        public string ErrorMessage { get; set; }

        public ProbeResult() { TotalBytes = -1; }
    }
}
