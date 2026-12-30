using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace SharafDownloader
{
    // All download work-in-progress lives under
    // %LocalAppData%\SharafDownloader\temp — never in the save folder
    // (Downloads). Paused/failed resumable partials stay there safely;
    // success/cancel and stale/orphan folders are removed.
    public static class TempWorkspace
    {
        public static string Root
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SharafDownloader", "temp");
            }
        }

        public static string SafeId(string id)
        {
            string s = Regex.Replace(id ?? "", @"[^A-Za-z0-9_-]", "");
            return s.Length > 0 ? s : Guid.NewGuid().ToString("N");
        }

        public static string PartDir(DownloadItem item)
        {
            string dir = Path.Combine(Root, ".sharaf-part-" + SafeId(item != null ? item.Id : null));
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static string MediaDir(DownloadItem item)
        {
            string dir = Path.Combine(Root, ".sharaf-media-" + SafeId(item != null ? item.Id : null));
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static bool IsSharafTempName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return name.StartsWith(".sharaf-media-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(".sharaf-part-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith(".masar-part-", StringComparison.OrdinalIgnoreCase);
        }

        public static long DirSize(string dir)
        {
            long total = 0;
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
            }
            catch { }
            return total;
        }

        // Recursive delete with retries (a just-killed ffmpeg/yt-dlp may
        // hold a file for a moment). Only ever deletes .sharaf-* folders.
        public static bool DeleteDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !IsSharafTempName(dir)) return false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    if (!Directory.Exists(dir)) return true;
                    Directory.Delete(dir, true);
                    return !Directory.Exists(dir);
                }
                catch
                {
                    try
                    {
                        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                        {
                            try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                        }
                    }
                    catch { }
                    Thread.Sleep(250);
                }
            }
            return !Directory.Exists(dir);
        }

        // Returns true only when every file was moved (or safely
        // superseded by a larger copy already at the target). On a
        // partial move the source tree is left exactly as it is so
        // the caller must not delete it: the remaining partials are
        // the only copy of those bytes and a later start retries.
        private static bool MoveTree(string src, string dst)
        {
            bool complete = true;
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src))
            {
                string target = Path.Combine(dst, Path.GetFileName(f));
                try
                {
                    if (File.Exists(target))
                    {
                        // Keep the larger (more complete) partial.
                        if (new FileInfo(f).Length > new FileInfo(target).Length)
                        {
                            File.Delete(target);
                            File.Move(f, target);
                        }
                        else File.Delete(f);
                    }
                    else File.Move(f, target);
                }
                catch
                {
                    try { File.Copy(f, target, true); File.Delete(f); }
                    catch { complete = false; }
                }
            }
            foreach (string d in Directory.GetDirectories(src))
            {
                if (!MoveTree(d, Path.Combine(dst, Path.GetFileName(d))))
                    complete = false;
            }
            if (complete)
            {
                try { Directory.Delete(src, false); }
                catch { complete = Directory.Exists(src)
                    && Directory.GetFiles(src, "*", SearchOption.AllDirectories).Length == 0; }
            }
            return complete;
        }

        private static bool TreeHasFiles(string dir)
        {
            try
            {
                return Directory.Exists(dir)
                    && Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length > 0;
            }
            catch { return true; }
        }

        // Point item.TempDirectory at the LocalAppData part folder,
        // migrating any legacy partials out of the save folder so a
        // paused download still resumes from the same bytes.
        public static string EnsurePartDir(DownloadItem item)
        {
            string target = PartDir(item);
            string legacy = item.TempDirectory;
            if (!string.IsNullOrWhiteSpace(legacy)
                && !string.Equals(Path.GetFullPath(legacy).TrimEnd('\\'),
                                  Path.GetFullPath(target).TrimEnd('\\'),
                                  StringComparison.OrdinalIgnoreCase)
                && IsSharafTempName(legacy) && Directory.Exists(legacy))
            {
                bool moved = false;
                try { moved = MoveTree(legacy, target); } catch { }
                if (moved && !TreeHasFiles(legacy)) DeleteDir(legacy);
                else Log("legacy-part-kept partial-move " + legacy);
            }
            item.TempDirectory = target;
            return target;
        }

        // Migrate a legacy media staging folder (in the save folder) for
        // a resumable item into LocalAppData; returns the new dir.
        public static string EnsureMediaDir(DownloadItem item)
        {
            string target = MediaDir(item);
            string legacy = null;
            if (!string.IsNullOrWhiteSpace(item.SaveDirectory))
                legacy = Path.Combine(item.SaveDirectory, ".sharaf-media-" + SafeId(item.Id));
            if (legacy != null && Directory.Exists(legacy))
            {
                bool moved = false;
                try { moved = MoveTree(legacy, target); } catch { }
                if (moved && !TreeHasFiles(legacy)) DeleteDir(legacy);
                else Log("legacy-media-kept partial-move " + legacy);
            }
            return target;
        }

        public static void CleanupMedia(DownloadItem item)
        {
            if (item == null) return;
            DeleteDir(Path.Combine(Root, ".sharaf-media-" + SafeId(item.Id)));
            if (!string.IsNullOrWhiteSpace(item.SaveDirectory))
                DeleteDir(Path.Combine(item.SaveDirectory, ".sharaf-media-" + SafeId(item.Id)));
        }

        public static void CleanupPart(DownloadItem item)
        {
            if (item == null) return;
            DeleteDir(Path.Combine(Root, ".sharaf-part-" + SafeId(item.Id)));
            if (!string.IsNullOrWhiteSpace(item.TempDirectory)) DeleteDir(item.TempDirectory);
            if (!string.IsNullOrWhiteSpace(item.SaveDirectory))
                DeleteDir(Path.Combine(item.SaveDirectory, ".sharaf-part-" + SafeId(item.Id)));
        }

        public static void CleanupAll(DownloadItem item)
        {
            CleanupMedia(item);
            CleanupPart(item);
        }

        private static void Log(string line)
        {
            try
            {
                string dir = Path.GetDirectoryName(Root);
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "temp-cleanup.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + line + "\r\n");
            }
            catch { }
        }

        // Startup sweep: migrate resumable legacy folders out of save
        // folders, delete temp folders of completed/cancelled items and
        // orphans that belong to no item. Paused/queued/failed items keep
        // their partials (in LocalAppData) for resume/retry.
        public static void CleanupStale(List<DownloadItem> items)
        {
            try
            {
                var keepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var saveDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string downloads = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                saveDirs.Add(downloads);

                if (items != null)
                {
                    foreach (DownloadItem item in items)
                    {
                        if (item == null) continue;
                        if (!string.IsNullOrWhiteSpace(item.SaveDirectory)) saveDirs.Add(item.SaveDirectory);
                        bool resumable = item.Status == DownloadStatus.Paused
                            || item.Status == DownloadStatus.Queued
                            || item.Status == DownloadStatus.Failed
                            || item.Status == DownloadStatus.Downloading
                            || item.Status == DownloadStatus.Probing
                            || item.Status == DownloadStatus.Merging;
                        if (resumable)
                        {
                            keepIds.Add(SafeId(item.Id));
                            EnsurePartDir(item);
                            EnsureMediaDir(item);
                        }
                        else
                        {
                            CleanupAll(item);
                        }
                    }
                }

                int removed = 0;
                long freed = 0;
                var scanDirs = new List<string>(saveDirs);
                scanDirs.Add(Root);
                foreach (string baseDir in scanDirs)
                {
                    if (!Directory.Exists(baseDir)) continue;
                    string[] dirs;
                    try { dirs = Directory.GetDirectories(baseDir, ".sharaf-*"); }
                    catch { continue; }
                    foreach (string dir in dirs)
                    {
                        if (!IsSharafTempName(dir)) continue;
                        string name = Path.GetFileName(dir);
                        string id = name;
                        foreach (string p in new string[] { ".sharaf-media-", ".sharaf-part-", ".masar-part-" })
                            if (id.StartsWith(p, StringComparison.OrdinalIgnoreCase)) id = id.Substring(p.Length);
                        if (keepIds.Contains(id)) continue;
                        long size = DirSize(dir);
                        if (DeleteDir(dir)) { removed++; freed += size; }
                    }
                }
                Log("startup-sweep removed=" + removed + " freedBytes=" + freed + " keptResumable=" + keepIds.Count);
            }
            catch (Exception ex) { Log("startup-sweep-error " + ex.Message); }
        }
    }
}
