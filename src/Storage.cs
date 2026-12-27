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

                try
                {
                    if (!File.Exists(StateFilePath))
                    {
                        PersistedState fresh = new PersistedState();
                        EnsureBridgeToken(fresh.Settings);
                        return fresh;
                    }

                    byte[] bytes = File.ReadAllBytes(StateFilePath);
                    if (bytes.Length == 0)
                    {
                        PersistedState fresh = new PersistedState();
                        EnsureBridgeToken(fresh.Settings);
                        return fresh;
                    }

                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(PersistedState));
                    using (MemoryStream ms = new MemoryStream(bytes))
                    {
                        PersistedState loaded = serializer.ReadObject(ms) as PersistedState;
                        if (loaded == null) return new PersistedState();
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
                        EnsureBridgeToken(loaded.Settings);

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

                        loaded.SchemaVersion = 3;
                        return loaded;
                    }
                }
                catch
                {
                    try
                    {
                        if (File.Exists(StateFilePath))
                        {
                            string backup = StateFilePath + ".bak." + DateTime.Now.ToString("yyyyMMddHHmmss");
                            File.Copy(StateFilePath, backup, true);
                        }
                    }
                    catch { }
                    PersistedState fresh = new PersistedState();
                    EnsureBridgeToken(fresh.Settings);
                    return fresh;
                }
            }
        }

        private static void EnsureBridgeToken(AppSettings settings)
        {
            if (settings == null) return;
            string current = SecretStore.Unprotect(settings.ProtectedBridgeToken);
            if (string.IsNullOrEmpty(current) || current.Length < 32)
            {
                settings.ProtectedBridgeToken = SecretStore.Protect(SecretStore.GenerateRandomTokenHex(32));
            }
        }

        public void Save(PersistedState state)
        {
            lock (_lock)
            {
                string dir = Path.GetDirectoryName(StateFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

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
                try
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
            }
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
