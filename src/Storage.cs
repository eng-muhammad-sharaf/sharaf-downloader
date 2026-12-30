using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace SharafDownloader
{
    public class StateStorage
    {
        private readonly object _lock = new object();
        // Set when Load found state files but none of them parsed:
        // the first Save must preserve the unreadable original
        // instead of silently overwriting it with a fresh state.
        private bool _preserveOriginalOnSave;
        private bool _cookiePurgeScanDone;
        public string StateFilePath { get; private set; }
        public string LegacyStateFilePath { get; set; }
        public bool MigratedFromLegacy { get; private set; }

        public StateStorage() : this(GetDefaultStatePath(), GetLegacyMasarStatePath())
        {
        }

        public StateStorage(string stateFilePath) : this(stateFilePath, null)
        {
        }

        public StateStorage(string stateFilePath, string legacyStateFilePath)
        {
            StateFilePath = stateFilePath;
            LegacyStateFilePath = legacyStateFilePath;
        }

        public static string GetDefaultStatePath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "SharafDownloader", "state.json");
        }

        public static string GetLegacyMasarStatePath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "Masar", "state.json");
        }

        private void TryMigrateFromLegacyLocked()
        {
            if (File.Exists(StateFilePath)) return;
            if (string.IsNullOrWhiteSpace(LegacyStateFilePath) || !File.Exists(LegacyStateFilePath)) return;

            try
            {
                string targetDir = Path.GetDirectoryName(StateFilePath);
                if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
                    Directory.CreateDirectory(targetDir);

                // Safe READ-ONLY copy migration — never deletes or modifies old Masar state!
                File.Copy(LegacyStateFilePath, StateFilePath, false);
                MigratedFromLegacy = true;
            }
            catch
            {
            }
        }

        public PersistedState Load()
        {
            lock (_lock)
            {
                TryMigrateFromLegacyLocked();

                PersistedState loaded;
                if (TryLoadStateFile(StateFilePath, out loaded))
                {
                    EnsureBridgeToken(loaded.Settings);
                    return loaded;
                }

                // Main state missing/empty/corrupt: try the rotating
                // backups before giving up, newest first. Previously
                // any error returned a fresh empty state and the next
                // save overwrote the original file with it.
                bool anyStateFile = File.Exists(StateFilePath)
                    && new FileInfo(StateFilePath).Length > 0;
                if (anyStateFile)
                {
                    try
                    {
                        string corruptCopy = StateFilePath + ".bak."
                            + DateTime.Now.ToString("yyyyMMddHHmmss");
                        File.Copy(StateFilePath, corruptCopy, true);
                    }
                    catch { }
                }
                string[] backups = new string[]
                {
                    StateFilePath + ".bak1", StateFilePath + ".bak2",
                    StateFilePath + ".bak3", StateFilePath + ".bak4",
                    StateFilePath + ".old"
                };
                foreach (string backup in backups)
                {
                    if (File.Exists(backup) && new FileInfo(backup).Length > 0)
                        anyStateFile = true;
                    if (TryLoadStateFile(backup, out loaded))
                    {
                        SecretStore.LogSecurityEvent(
                            "state.json unreadable; restored from " + Path.GetFileName(backup));
                        EnsureBridgeToken(loaded.Settings);
                        return loaded;
                    }
                }

                if (anyStateFile)
                {
                    // Nothing parsed. Keep the unreadable original:
                    // the first Save copies it aside before writing,
                    // so an empty fresh state never erases it.
                    _preserveOriginalOnSave = true;
                    SecretStore.LogSecurityEvent(
                        "state.json and backups unreadable; original will be preserved on first save");
                }
                PersistedState fresh = new PersistedState();
                EnsureBridgeToken(fresh.Settings);
                return fresh;
            }
        }

        private bool TryLoadStateFile(string path, out PersistedState loaded)
        {
            loaded = null;
            try
            {
                if (!File.Exists(path)) return false;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0) return false;
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(PersistedState));
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    loaded = serializer.ReadObject(ms) as PersistedState;
                }
                if (loaded == null) return false;
                if (loaded.Settings == null) loaded.Settings = new AppSettings();
                if (string.IsNullOrWhiteSpace(loaded.Settings.Language)) loaded.Settings.Language = "ar";
                if (loaded.Settings.Proxy == null) loaded.Settings.Proxy = new ProxySettings();
                if (loaded.Settings.MaxRetries < 0) loaded.Settings.MaxRetries = 5;
                if (loaded.Settings.DefaultConnections < 1) loaded.Settings.DefaultConnections = 4;
                if (loaded.Settings.TimeoutSeconds < 5) loaded.Settings.TimeoutSeconds = 30;
                if (loaded.Settings.MaxConcurrentDownloads < 1) loaded.Settings.MaxConcurrentDownloads = 2;
                if (loaded.Settings.BrowserBridgePort <= 0 || loaded.Settings.BrowserBridgePort > 65535)
                {
                    loaded.Settings.BrowserBridgePort = 47832;
                    loaded.Settings.BrowserBridgeEnabled = true;
                }

                if (loaded.Queues == null || loaded.Queues.Count == 0)
                {
                    loaded.Queues = PersistedState.CreateDefaultQueues();
                    loaded.Queues[0].MaxConcurrentDownloads = loaded.Settings.MaxConcurrentDownloads;
                }

                if (loaded.Items == null) loaded.Items = new List<DownloadItem>();

                for (int i = 0; i < loaded.Items.Count; i++)
                {
                    DownloadItem item = loaded.Items[i];
                    if (item.Segments == null) item.Segments = new List<SegmentState>();
                    for (int s = 0; s < item.Segments.Count; s++)
                    {
                        if (item.Segments[s].SyncLock == null) item.Segments[s].SyncLock = new object();
                    }
                    if (item.RequestOptions == null) item.RequestOptions = new RequestOptions();
                    if (item.RequestOptions.Headers == null) item.RequestOptions.Headers = new List<HeaderEntry>();
                    if (string.IsNullOrWhiteSpace(item.QueueId)) item.QueueId = "main";
                    if (string.IsNullOrWhiteSpace(item.Category))
                        item.Category = Formatters.ClassifyCategory(item.FileName);

                    bool queueExists = false;
                    for (int q = 0; q < loaded.Queues.Count; q++)
                    {
                        if (loaded.Queues[q].Id == item.QueueId) { queueExists = true; break; }
                    }
                    if (!queueExists) item.QueueId = loaded.Queues[0].Id;

                    if (item.Status == DownloadStatus.Downloading ||
                        item.Status == DownloadStatus.Probing ||
                        item.Status == DownloadStatus.Merging)
                    {
                        item.Status = DownloadStatus.Paused;
                        if (string.IsNullOrWhiteSpace(item.StatusMessage))
                            item.StatusMessage = Loc.T("تم إيقافه مؤقتًا عند إغلاق البرنامج — جاهز للاستكمال", "Paused when app closed — ready to resume");
                    }
                    if (item.Status == DownloadStatus.Paused)
                    {
                        ReconcileProgressFromDisk(item);
                    }
                }

                // Session cookies belong to a live item only: a
                // finished item (success/failure/cancel) must not
                // keep carrying them in state or its backups. The
                // first Save after this also purges old backups.
                foreach (DownloadItem item in loaded.Items)
                {
                    if ((item.Status == DownloadStatus.Completed
                            || item.Status == DownloadStatus.Failed
                            || item.Status == DownloadStatus.Cancelled)
                        && item.RequestOptions != null)
                        item.RequestOptions.ProtectedCookies = null;
                }

                loaded.SchemaVersion = 3;
                return true;
            }
            catch
            {
                loaded = null;
                return false;
            }
        }

        private static void EnsureBridgeToken(AppSettings settings)
        {
            if (settings == null) return;
            string current;
            if (!SecretStore.TryUnprotect(settings.ProtectedBridgeToken, out current))
            {
                // DPAPI could not decrypt the stored token. Keep it
                // exactly as stored: rotating here would silently
                // break the already-paired extension, and the token
                // may decrypt fine once DPAPI recovers.
                SecretStore.LogSecurityEvent(
                    "bridge token DPAPI decrypt failed; stored token kept unchanged");
                return;
            }
            if (string.IsNullOrEmpty(current) || current.Length < 32)
            {
                try
                {
                    settings.ProtectedBridgeToken =
                        SecretStore.Protect(SecretStore.GenerateRandomTokenHex(32));
                }
                catch (Exception ex)
                {
                    SecretStore.LogSecurityEvent(
                        "bridge token generation failed; stored token kept: "
                        + Formatters.RedactSecrets(ex.Message));
                }
            }
        }

        public void Save(PersistedState state)
        {
            lock (_lock)
            {
                string dir = Path.GetDirectoryName(StateFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                if (_preserveOriginalOnSave)
                {
                    _preserveOriginalOnSave = false;
                    try
                    {
                        if (File.Exists(StateFilePath) && new FileInfo(StateFilePath).Length > 0)
                        {
                            string preserved = StateFilePath + ".corrupt."
                                + DateTime.Now.ToString("yyyyMMddHHmmss");
                            if (File.Exists(preserved))
                                preserved += "." + Guid.NewGuid().ToString("N").Substring(0, 8);
                            File.Copy(StateFilePath, preserved, false);
                            SecretStore.LogSecurityEvent(
                                "unreadable state preserved as " + Path.GetFileName(preserved));
                        }
                    }
                    catch { }
                }

                // Strip session cookies from finished items before
                // serializing, and remember to purge the rotating
                // backups that still carry them.
                bool strippedCookies = false;
                bool activeCookies = false;
                if (state.Items != null)
                {
                    foreach (DownloadItem item in state.Items)
                    {
                        if (item.RequestOptions == null
                            || string.IsNullOrEmpty(item.RequestOptions.ProtectedCookies))
                            continue;
                        if (item.Status == DownloadStatus.Completed
                            || item.Status == DownloadStatus.Failed
                            || item.Status == DownloadStatus.Cancelled)
                        {
                            item.RequestOptions.ProtectedCookies = null;
                            strippedCookies = true;
                        }
                        else activeCookies = true;
                    }
                }
                bool purgeCookieBackups = strippedCookies;
                if (!_cookiePurgeScanDone)
                {
                    _cookiePurgeScanDone = true;
                    // One-time scan for cookies left in state/backups
                    // by older builds (finished items already had
                    // theirs stripped at Load, so only the files on
                    // disk can still carry them).
                    if (!activeCookies && StateFilesContainProtectedCookies())
                        purgeCookieBackups = true;
                }

                if (state.Items != null)
                {
                    for (int i = 0; i < state.Items.Count; i++)
                    {
                        RequestOptions ro = state.Items[i].RequestOptions;
                        if (ro != null && ro.Headers != null)
                        {
                            for (int h = 0; h < ro.Headers.Count; h++)
                            {
                                HeaderEntry he = ro.Headers[h];
                                if (!string.IsNullOrEmpty(he.PlainValue) && string.IsNullOrEmpty(he.ProtectedValue))
                                {
                                    he.ProtectedValue = SecretStore.Protect(he.PlainValue);
                                    he.IsSensitive = true;
                                }
                            }
                        }
                    }
                }

                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(PersistedState));
                byte[] jsonBytes;
                using (MemoryStream ms = new MemoryStream())
                {
                    using (XmlDictionaryWriter writer = JsonReaderWriterFactory.CreateJsonWriter(ms, Encoding.UTF8, true, true, "  "))
                    {
                        serializer.WriteObject(writer, state);
                        writer.Flush();
                    }
                    jsonBytes = ms.ToArray();
                }

                // Rotating state backups (keep 4, at most one per hour).
                // Skipped on a cookie-purge save so the pre-purge file
                // is not copied into the backups we are about to clear.
                try
                {
                    if (!purgeCookieBackups)
                    {
                    string bak1 = StateFilePath + ".bak1";
                    bool due = !File.Exists(bak1) ||
                        (DateTime.Now - File.GetLastWriteTime(bak1)).TotalHours >= 1;
                    if (due && File.Exists(StateFilePath))
                    {
                        for (int i = 4; i >= 2; i--)
                        {
                            string src = StateFilePath + ".bak" + (i - 1);
                            string dst = StateFilePath + ".bak" + i;
                            if (File.Exists(src)) File.Copy(src, dst, true);
                        }
                        File.Copy(StateFilePath, bak1, true);
                    }
                    }
                }
                catch { }

                string tempPath = StateFilePath + ".tmp";
                using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(jsonBytes, 0, jsonBytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(StateFilePath))
                {
                    string backupPath = StateFilePath + ".old";
                    try
                    {
                        File.Replace(tempPath, StateFilePath, backupPath, true);
                    }
                    catch
                    {
                        File.Copy(tempPath, StateFilePath, true);
                        try { File.Delete(tempPath); } catch { }
                    }
                }
                else
                {
                    File.Move(tempPath, StateFilePath);
                }

                if (purgeCookieBackups) PurgeCookieBackupsLocked();
            }
        }

        private bool StateFilesContainProtectedCookies()
        {
            string[] paths = new string[]
            {
                StateFilePath, StateFilePath + ".bak1", StateFilePath + ".bak2",
                StateFilePath + ".bak3", StateFilePath + ".bak4", StateFilePath + ".old"
            };
            foreach (string path in paths)
                if (FileContainsProtectedCookies(path)) return true;
            return false;
        }

        private static bool FileContainsProtectedCookies(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                string text = File.ReadAllText(path);
                int idx = 0;
                while (true)
                {
                    idx = text.IndexOf("\"ProtectedCookies\"", idx, StringComparison.Ordinal);
                    if (idx < 0) return false;
                    int colon = text.IndexOf(':', idx);
                    if (colon < 0) return false;
                    int i = colon + 1;
                    while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                    // A quoted non-empty value means cookies are stored.
                    if (i + 1 < text.Length && text[i] == '"' && text[i + 1] != '"')
                        return true;
                    idx = colon + 1;
                }
            }
            catch { return false; }
        }

        // Delete rotating backups/.old/timestamp copies that may
        // carry a finished item's session cookies. The .corrupt.*
        // preservation copy is kept: it is the last-resort recovery
        // of an unreadable state and its cookies stay DPAPI-sealed.
        private void PurgeCookieBackupsLocked()
        {
            string[] paths = new string[]
            {
                StateFilePath + ".bak1", StateFilePath + ".bak2",
                StateFilePath + ".bak3", StateFilePath + ".bak4", StateFilePath + ".old"
            };
            foreach (string path in paths)
            {
                // Only backups actually carrying cookies are removed;
                // clean backups stay available for state recovery.
                try
                {
                    if (FileContainsProtectedCookies(path)) File.Delete(path);
                }
                catch { }
            }
            try
            {
                string dir = Path.GetDirectoryName(StateFilePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    foreach (string path in Directory.GetFiles(
                        dir, Path.GetFileName(StateFilePath) + ".bak.*"))
                    {
                        if (FileContainsProtectedCookies(path))
                        {
                            try { File.Delete(path); } catch { }
                        }
                    }
                }
            }
            catch { }
        }

        public static void ReconcileProgressFromDisk(DownloadItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.TempDirectory)) return;
            if (!Directory.Exists(item.TempDirectory)) return;

            if (item.Segments != null && item.Segments.Count > 0)
            {
                long sum = 0;
                for (int i = 0; i < item.Segments.Count; i++)
                {
                    SegmentState seg = item.Segments[i];
                    if (seg.SyncLock == null) seg.SyncLock = new object();
                    lock (seg.SyncLock)
                    {
                        string partPath = Path.Combine(item.TempDirectory, "part_" + seg.Index + ".tmp");
                        if (File.Exists(partPath))
                        {
                            long len = new FileInfo(partPath).Length;
                            long maxLen = seg.TotalLength;
                            if (maxLen > 0 && len > maxLen)
                            {
                                try
                                {
                                    using (FileStream fs = new FileStream(partPath, FileMode.Open, FileAccess.Write, FileShare.None))
                                    {
                                        fs.SetLength(maxLen);
                                    }
                                    len = maxLen;
                                }
                                catch { len = maxLen; }
                            }
                            seg.DownloadedBytes = len;
                            seg.Completed = (maxLen > 0 && len >= maxLen);
                            seg.LiveStatus = seg.Completed ? SegmentStatus.Completed : SegmentStatus.Paused;
                        }
                        else
                        {
                            seg.DownloadedBytes = 0;
                            seg.Completed = false;
                            seg.LiveStatus = SegmentStatus.Pending;
                        }
                        sum += seg.DownloadedBytes;
                    }
                }
                item.DownloadedBytes = sum;
            }
            else
            {
                string singlePath = Path.Combine(item.TempDirectory, "single.tmp");
                if (File.Exists(singlePath))
                {
                    long len = new FileInfo(singlePath).Length;
                    if (item.TotalBytes > 0 && len > item.TotalBytes) len = item.TotalBytes;
                    item.DownloadedBytes = len;
                }
            }
        }
    }
}
