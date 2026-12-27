using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace SharafDownloader
{
    // All external download tools live in tools\ beside the exe.
    // UpdateTools downloads the latest official release of each useful
    // tool. Deliberately NOT included: mp4decrypt/Bento4 (DRM),
    // rtmpdump (deprecated, ffmpeg covers RTMP), mkvmerge (ffmpeg
    // merges), 7z (not needed to download), phantomjs (obsolete).
    // curl is built into Windows 10/11 (System32\curl.exe).
    public static class ToolsManager
    {
        public static string ToolsDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools"); }
        }
        public static string ToolPath(string name)
        {
            string p = Path.Combine(ToolsDir, name);
            return File.Exists(p) ? p : null;
        }
        public static string StreamlinkPath
        {
            get
            {
                string p = Path.Combine(ToolsDir, "streamlink", "bin", "streamlink.exe");
                return File.Exists(p) ? p : null;
            }
        }
        public static string TdLibDir
        {
            get { return Path.Combine(ToolsDir, "tdlib"); }
        }
        public static string TdJsonPath
        {
            get
            {
                string p = Path.Combine(TdLibDir, "tdjson.dll");
                return File.Exists(p) ? p : null;
            }
        }
        public static bool IsTdLibPresent
        {
            get
            {
                return TdJsonPath != null
                    && File.Exists(Path.Combine(TdLibDir, "libcrypto-3-x64.dll"))
                    && File.Exists(Path.Combine(TdLibDir, "libssl-3-x64.dll"))
                    && File.Exists(Path.Combine(TdLibDir, "libz.dll"));
            }
        }

        private static WebClient Client()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            WebClient c = new WebClient();
            c.Headers[HttpRequestHeader.UserAgent] = "SharafDownloader";
            return c;
        }
        private static void Download(string url, string dest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string tmp = dest + ".tmpdl";
            using (WebClient c = Client()) c.DownloadFile(url, tmp);
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
        }
        // Zip extraction via reflection: System.IO.Compression.FileSystem
        // is not in build2.bat references and the .bat cannot be edited.
        private static List<string> ExtractZip(string zipPath, string destDir, Func<string, bool> wanted)
        {
            List<string> extracted = new List<string>();
            Assembly asm = Assembly.Load("System.IO.Compression.FileSystem, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
            Type zipFile = asm.GetType("System.IO.Compression.ZipFile");
            object archive = zipFile.GetMethod("OpenRead").Invoke(null, new object[] { zipPath });
            try
            {
                System.Collections.IEnumerable entries = (System.Collections.IEnumerable)archive.GetType().GetProperty("Entries").GetValue(archive, null);
                foreach (object entry in entries)
                {
                    Type et = entry.GetType();
                    string fullName = (string)et.GetProperty("FullName").GetValue(entry, null);
                    if (fullName.EndsWith("/") || fullName.EndsWith("\\")) continue;
                    if (wanted != null && !wanted(fullName)) continue;
                    string dest = Path.Combine(destDir, fullName.Replace('/', '\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    string tmp = dest + ".tmpdl";
                    using (Stream src = (Stream)et.GetMethod("Open").Invoke(entry, null))
                    using (FileStream dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                        src.CopyTo(dst);
                    if (File.Exists(dest)) File.Delete(dest);
                    File.Move(tmp, dest);
                    extracted.Add(dest);
                }
            }
            finally { ((IDisposable)archive).Dispose(); }
            return extracted;
        }
        private static string FetchText(string url)
        {
            using (WebClient c = Client()) return c.DownloadString(url);
        }
        private static string VersionOf(string exe, string args)
        {
            if (exe == null || !File.Exists(exe)) return Loc.T("غير موجود", "missing");
            try
            {
                Process p = new Process();
                p.StartInfo.FileName = exe; p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false; p.StartInfo.CreateNoWindow = true;
                p.StartInfo.RedirectStandardOutput = true; p.StartInfo.RedirectStandardError = true;
                p.Start();
                string outText = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                foreach (string line in outText.Split('\n'))
                    if (line.Trim().Length > 0) return line.Trim();
                return Loc.T("موجود", "present");
            }
            catch (Exception ex) { return ex.Message; }
        }
        private static void Step(StringBuilder sb, string name, Action action, Func<string> version)
        {
            try { action(); sb.AppendLine("✓ " + name + ": " + version()); }
            catch (Exception ex) { sb.AppendLine("✗ " + name + ": " + ex.Message + " (" + version() + ")"); }
        }
        private static string TempZip(string name)
        {
            return Path.Combine(Path.GetTempPath(), "sharaf-tools-" + name + ".zip");
        }
        private static void ExtractWanted(string url, string zipName, string[] fileNames)
        {
            string zip = TempZip(zipName);
            using (WebClient c = Client()) c.DownloadFile(url, zip);
            string stage = Path.Combine(Path.GetTempPath(), "sharaf-tools-stage-" + zipName);
            try
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                ExtractZip(zip, stage, delegate(string fullName)
                {
                    string fn = Path.GetFileName(fullName);
                    foreach (string w in fileNames)
                        if (fn.Equals(w, StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                });
                foreach (string w in fileNames)
                {
                    string[] found = Directory.GetFiles(stage, w, SearchOption.AllDirectories);
                    if (found.Length == 0) throw new Exception(w + " not in archive");
                    string flat = Path.Combine(ToolsDir, w);
                    string tmp = flat + ".tmpdl";
                    File.Copy(found[0], tmp, true);
                    if (File.Exists(flat)) File.Delete(flat);
                    File.Move(tmp, flat);
                }
            }
            finally
            {
                try { File.Delete(zip); } catch { }
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            }
        }

        // TDLib (official Telegram client library) native binaries.
        // Telegram publishes no official Windows binary, so the app
        // fetches the pinned tdlib.native.win-x64 NuGet package (built
        // from official TDLib sources on GitHub Actions) and verifies
        // the package SHA-256 before extracting anything. Only the
        // four runtime DLLs are taken; nothing else in the package is
        // executed. Version + hash were verified when this was added.
        public const string TdLibVersion = "1.8.71";
        private const string TdLibPackageSha256 =
            "4135db43a402731a03316fcf3bec24859b6cd41a9a91ad077762e847f7ef1f9c";
        public static string EnsureTdLib()
        {
            if (IsTdLibPresent) return TdJsonPath;
            Directory.CreateDirectory(TdLibDir);
            string url = "https://api.nuget.org/v3-flatcontainer/tdlib.native.win-x64/"
                + TdLibVersion + "/tdlib.native.win-x64." + TdLibVersion + ".nupkg";
            string zip = TempZip("tdlib");
            using (WebClient c = Client()) c.DownloadFile(url, zip);
            try
            {
                string hash = SecretStore.ComputeFileSha256(zip);
                if (!string.Equals(hash, TdLibPackageSha256, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("TDLib package hash mismatch; refusing to extract.");
                string[] wanted = new string[] { "tdjson.dll", "libcrypto-3-x64.dll",
                    "libssl-3-x64.dll", "libz.dll" };
                string stage = Path.Combine(Path.GetTempPath(), "sharaf-tools-stage-tdlib");
                try
                {
                    if (Directory.Exists(stage)) Directory.Delete(stage, true);
                    ExtractZip(zip, stage, delegate(string fullName)
                    {
                        string fn = Path.GetFileName(fullName);
                        foreach (string w in wanted)
                            if (fn.Equals(w, StringComparison.OrdinalIgnoreCase)) return true;
                        return false;
                    });
                    foreach (string w in wanted)
                    {
                        string[] found = Directory.GetFiles(stage, w, SearchOption.AllDirectories);
                        if (found.Length == 0) throw new Exception(w + " not in TDLib package");
                        string dest = Path.Combine(TdLibDir, w);
                        string tmp = dest + ".tmpdl";
                        File.Copy(found[0], tmp, true);
                        if (File.Exists(dest)) File.Delete(dest);
                        File.Move(tmp, dest);
                    }
                }
                finally
                {
                    try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                }
            }
            finally { try { File.Delete(zip); } catch { } }
            if (!IsTdLibPresent) throw new Exception("TDLib binaries missing after extract.");
            return TdJsonPath;
        }

        public static string UpdateAll()
        {
            Directory.CreateDirectory(ToolsDir);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Loc.T("أدوات التنزيل:", "Download tools:"));

            Step(sb, "yt-dlp", delegate {
                Download("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
                    Path.Combine(ToolsDir, "yt-dlp.exe"));
            }, delegate { return VersionOf(ToolPath("yt-dlp.exe"), "--version"); });

            Step(sb, "ffmpeg + ffprobe", delegate {
                ExtractWanted("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                    "ffmpeg", new string[] { "ffmpeg.exe", "ffprobe.exe" });
            }, delegate { return VersionOf(ToolPath("ffmpeg.exe"), "-version") + " | " + VersionOf(ToolPath("ffprobe.exe"), "-version"); });

            Step(sb, "deno", delegate {
                ExtractWanted("https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip",
                    "deno", new string[] { "deno.exe" });
            }, delegate { return VersionOf(ToolPath("deno.exe"), "--version"); });

            Step(sb, "aria2c", delegate {
                ExtractWanted("https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip",
                    "aria2", new string[] { "aria2c.exe" });
            }, delegate { return VersionOf(ToolPath("aria2c.exe"), "--version"); });

            Step(sb, "gallery-dl", delegate {
                string url = null;
                try
                {
                    string html = FetchText("https://codeberg.org/mikf/gallery-dl/releases");
                    Match m = Regex.Match(html, @"/mikf/gallery-dl/releases/download/(v[0-9.]+)/gallery-dl\.exe");
                    if (m.Success) url = "https://codeberg.org/mikf/gallery-dl/releases/download/" + m.Groups[1].Value + "/gallery-dl.exe";
                }
                catch { }
                if (url == null) url = "https://codeberg.org/mikf/gallery-dl/releases/download/v1.32.22/gallery-dl.exe";
                Download(url, Path.Combine(ToolsDir, "gallery-dl.exe"));
            }, delegate { return VersionOf(ToolPath("gallery-dl.exe"), "--version"); });

            Step(sb, "AtomicParsley", delegate {
                ExtractWanted("https://github.com/wez/atomicparsley/releases/latest/download/AtomicParsleyWindows.zip",
                    "atomicparsley", new string[] { "AtomicParsley.exe" });
            }, delegate { return VersionOf(ToolPath("AtomicParsley.exe"), "--version"); });

            Step(sb, "streamlink", delegate {
                string html = FetchText("https://github.com/streamlink/windows-builds/releases");
                Match tag = Regex.Match(html, @"/streamlink/windows-builds/releases/tag/([0-9.]+-[0-9]+)");
                if (tag.Success)
                    html += FetchText("https://github.com/streamlink/windows-builds/releases/expanded_assets/" + tag.Groups[1].Value);
                Match m = Regex.Match(html, @"streamlink-([0-9.]+-[0-9]+)-py[0-9]+-x86_64\.zip");
                if (!m.Success) throw new Exception("latest portable zip not found");
                string url = "https://github.com/streamlink/windows-builds/releases/download/"
                    + m.Groups[1].Value + "/" + m.Value;
                string zip = TempZip("streamlink");
                using (WebClient c = Client()) c.DownloadFile(url, zip);
                try
                {
                    string stage = Path.Combine(ToolsDir, "streamlink-stage");
                    if (Directory.Exists(stage)) Directory.Delete(stage, true);
                    ExtractZip(zip, stage, null);
                    string found = null;
                    foreach (string f in Directory.GetFiles(stage, "streamlink.exe", SearchOption.AllDirectories))
                        { found = Path.GetDirectoryName(Path.GetDirectoryName(f)); break; }
                    if (found == null) throw new Exception("streamlink.exe not in zip");
                    string dest = Path.Combine(ToolsDir, "streamlink");
                    if (Directory.Exists(dest)) Directory.Delete(dest, true);
                    Directory.Move(found, dest);
                    try { Directory.Delete(stage, true); } catch { }
                }
                finally { try { File.Delete(zip); } catch { } }
            }, delegate { return VersionOf(StreamlinkPath, "--version"); });

            Step(sb, "TDLib (Telegram)", delegate {
                EnsureTdLib();
            }, delegate { return IsTdLibPresent ? TdLibVersion : Loc.T("غير موجود", "missing"); });

            string curl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
            sb.AppendLine("✓ curl (Windows): " + VersionOf(File.Exists(curl) ? curl : null, "--version"));
            return sb.ToString().Trim();
        }
    }
}
