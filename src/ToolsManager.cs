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
            c.Headers[HttpRequestHeader.UserAgent] = AppInfo.UserAgent;
            return c;
        }
        // Pinned tool versions + SHA-256 of the downloaded artifact
        // (the exe itself, or the zip it is extracted from). A pin
        // with a hash is verified BEFORE the live file is replaced
        // and before the tool is ever run; a mismatch aborts that
        // tool's update and leaves the previous version in place.
        //
        // Honest state of the table: only TDLib has a trusted hash
        // available in the code/audit, so only TDLib is hash-pinned
        // today. The other tools are fetched from their official
        // latest-release URLs (aria2 and the gallery-dl fallback are
        // version-pinned in the URL) and have NO trusted hash here;
        // inventing one would either break every future update or
        // bless an unverified binary, so their Sha256 stays null
        // until a hash is taken from the publisher through a
        // trusted channel and recorded here with its version. They
        // still get the .bak/rollback replace below, so a failed or
        // corrupt update never destroys the working tool.
        public class ToolPin
        {
            public string Name;
            public string Version;   // null = track latest official release
            public string Sha256;    // null = no trusted hash recorded yet
            public ToolPin(string name, string version, string sha256)
            {
                Name = name; Version = version; Sha256 = sha256;
            }
        }
        private static readonly ToolPin[] Pins = new ToolPin[]
        {
            new ToolPin("yt-dlp", null, null),
            new ToolPin("ffmpeg", null, null),
            new ToolPin("deno", null, null),
            new ToolPin("aria2c", "1.37.0", null),
            new ToolPin("gallery-dl", null, null),
            new ToolPin("AtomicParsley", null, null),
            new ToolPin("streamlink", null, null),
            new ToolPin("tdlib", TdLibVersion, TdLibPackageSha256),
        };
        public static ToolPin PinFor(string name)
        {
            foreach (ToolPin pin in Pins)
                if (pin.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return pin;
            return null;
        }
        private static void VerifyPin(string path, ToolPin pin, string label)
        {
            if (pin == null || string.IsNullOrEmpty(pin.Sha256)) return;
            string hash = SecretStore.ComputeFileSha256(path);
            if (!string.Equals(hash, pin.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new Exception(label + " SHA-256 mismatch; refusing to install.");
        }
        // Replace dest with the already-staged file, keeping the
        // previous version as dest.bak. Any failure after the old
        // file is touched restores it from the .bak, so a broken
        // update can never leave a missing/half-written tool.
        private static void ReplaceWithBackup(string stagedPath, string dest, ToolPin pin, string label)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            VerifyPin(stagedPath, pin, label);
            string bak = dest + ".bak";
            bool hadDest = File.Exists(dest);
            if (hadDest) File.Copy(dest, bak, true);
            try
            {
                if (hadDest) File.Delete(dest);
                File.Move(stagedPath, dest);
                VerifyPin(dest, pin, label);
            }
            catch
            {
                try { if (File.Exists(dest)) File.Delete(dest); } catch { }
                if (hadDest && File.Exists(bak))
                {
                    try { File.Copy(bak, dest, true); } catch { }
                }
                throw;
            }
        }
        private static void InstallFile(string sourcePath, string dest, ToolPin pin, string label)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string tmp = dest + ".tmpdl";
            File.Copy(sourcePath, tmp, true);
            try { ReplaceWithBackup(tmp, dest, pin, label); }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
        private static void Download(string url, string dest, ToolPin pin, string label)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string tmp = dest + ".tmpdl";
            using (WebClient c = Client()) c.DownloadFile(url, tmp);
            try { ReplaceWithBackup(tmp, dest, pin, label); }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }
        // Resolve a zip entry name inside destDir, or null when it
        // escapes (../, rooted, drive or UNC paths). Windows paths
        // compare case-insensitively.
        internal static string SafeEntryPath(string destDir, string entryName)
        {
            if (string.IsNullOrEmpty(entryName)) return null;
            string rel = entryName.Replace('/', '\\');
            if (Path.IsPathRooted(rel)) return null;
            string root = Path.GetFullPath(destDir);
            string full = Path.GetFullPath(Path.Combine(root, rel));
            string prefix = root.TrimEnd('\\') + "\\";
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            return full;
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
                    // Zip Slip: reject the whole archive if ANY entry
                    // would land outside the destination folder,
                    // even an entry the wanted filter would skip.
                    string dest = SafeEntryPath(destDir, fullName);
                    if (dest == null)
                        throw new InvalidDataException("Zip entry escapes destination: " + fullName);
                    if (wanted != null && !wanted(fullName)) continue;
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
        private static void ExtractWanted(string url, string zipName, string[] fileNames, ToolPin pin)
        {
            string zip = TempZip(zipName);
            using (WebClient c = Client()) c.DownloadFile(url, zip);
            string stage = Path.Combine(Path.GetTempPath(), "sharaf-tools-stage-" + zipName);
            try
            {
                VerifyPin(zip, pin, zipName);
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
                    // Archive hash (when pinned) was verified above;
                    // the live exe still gets .bak/rollback replace.
                    InstallFile(found[0], Path.Combine(ToolsDir, w), null, w);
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
        private static readonly string[] TdLibDlls = new string[]
            { "tdjson.dll", "libcrypto-3-x64.dll", "libssl-3-x64.dll", "libz.dll" };
        private static string TdLibManifestPath
        {
            get { return Path.Combine(TdLibDir, "tdlib.sha256.txt"); }
        }
        // The manifest records the SHA-256 of each DLL as extracted
        // from the hash-verified package, so later starts can verify
        // the DLLs already on disk instead of trusting mere presence.
        private static bool VerifyTdLibManifest()
        {
            try
            {
                if (!File.Exists(TdLibManifestPath)) return false;
                Dictionary<string, string> recorded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(TdLibManifestPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) recorded[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                string version;
                if (!recorded.TryGetValue("version", out version) || version != TdLibVersion) return false;
                foreach (string dll in TdLibDlls)
                {
                    string expected;
                    string path = Path.Combine(TdLibDir, dll);
                    if (!recorded.TryGetValue(dll, out expected) || !File.Exists(path)) return false;
                    if (!string.Equals(SecretStore.ComputeFileSha256(path), expected,
                            StringComparison.OrdinalIgnoreCase)) return false;
                }
                return true;
            }
            catch { return false; }
        }
        private static void WriteTdLibManifest(Dictionary<string, string> hashes)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("version=" + TdLibVersion);
            foreach (string dll in TdLibDlls) sb.AppendLine(dll + "=" + hashes[dll]);
            string tmp = TdLibManifestPath + ".tmpdl";
            File.WriteAllText(tmp, sb.ToString());
            if (File.Exists(TdLibManifestPath)) File.Delete(TdLibManifestPath);
            File.Move(tmp, TdLibManifestPath);
        }
        public static string EnsureTdLib()
        {
            return EnsureTdLib(false);
        }
        // strict (explicit "update tools"): any verification or
        // reinstall failure is reported. Non-strict (normal Telegram
        // use): a legacy install that predates the manifest is
        // re-verified against the pinned package once; if that
        // cannot run (offline, DLL locked by the running client)
        // the existing DLLs keep working and the fact is logged,
        // instead of breaking Telegram. A manifest that exists but
        // does NOT match is never silently trusted in either mode.
        public static string EnsureTdLib(bool strict)
        {
            if (IsTdLibPresent && VerifyTdLibManifest()) return TdJsonPath;
            bool hadManifest = File.Exists(TdLibManifestPath);
            try
            {
                Directory.CreateDirectory(TdLibDir);
                string url = "https://api.nuget.org/v3-flatcontainer/tdlib.native.win-x64/"
                    + TdLibVersion + "/tdlib.native.win-x64." + TdLibVersion + ".nupkg";
                string zip = TempZip("tdlib");
                using (WebClient c = Client()) c.DownloadFile(url, zip);
                try
                {
                    VerifyPin(zip, PinFor("tdlib"), "TDLib package");
                    string stage = Path.Combine(Path.GetTempPath(), "sharaf-tools-stage-tdlib");
                    try
                    {
                        if (Directory.Exists(stage)) Directory.Delete(stage, true);
                        ExtractZip(zip, stage, delegate(string fullName)
                        {
                            string fn = Path.GetFileName(fullName);
                            foreach (string w in TdLibDlls)
                                if (fn.Equals(w, StringComparison.OrdinalIgnoreCase)) return true;
                            return false;
                        });
                        Dictionary<string, string> hashes = new Dictionary<string, string>();
                        foreach (string w in TdLibDlls)
                        {
                            string[] found = Directory.GetFiles(stage, w, SearchOption.AllDirectories);
                            if (found.Length == 0) throw new Exception(w + " not in TDLib package");
                            hashes[w] = SecretStore.ComputeFileSha256(found[0]);
                            string dest = Path.Combine(TdLibDir, w);
                            // Identical bytes already installed: keep
                            // the file (it may be loaded/locked); the
                            // comparison itself is the verification.
                            if (File.Exists(dest)
                                && string.Equals(SecretStore.ComputeFileSha256(dest), hashes[w],
                                    StringComparison.OrdinalIgnoreCase))
                                continue;
                            InstallFile(found[0], dest, null, w);
                        }
                        WriteTdLibManifest(hashes);
                    }
                    finally
                    {
                        try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                    }
                }
                finally { try { File.Delete(zip); } catch { } }
            }
            catch (Exception ex)
            {
                if (!strict && !hadManifest && IsTdLibPresent)
                {
                    SecretStore.LogSecurityEvent(
                        "tdlib legacy DLLs kept without manifest verification: "
                        + Formatters.RedactSecrets(ex.Message));
                    return TdJsonPath;
                }
                throw;
            }
            if (!IsTdLibPresent || !VerifyTdLibManifest())
                throw new Exception("TDLib binaries missing or unverified after extract.");
            return TdJsonPath;
        }

        public static string UpdateAll()
        {
            Directory.CreateDirectory(ToolsDir);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Loc.T("أدوات التنزيل:", "Download tools:"));

            Step(sb, "yt-dlp", delegate {
                Download("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe",
                    Path.Combine(ToolsDir, "yt-dlp.exe"), PinFor("yt-dlp"), "yt-dlp");
            }, delegate { return VersionOf(ToolPath("yt-dlp.exe"), "--version"); });

            Step(sb, "ffmpeg + ffprobe", delegate {
                ExtractWanted("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                    "ffmpeg", new string[] { "ffmpeg.exe", "ffprobe.exe" }, PinFor("ffmpeg"));
            }, delegate { return VersionOf(ToolPath("ffmpeg.exe"), "-version") + " | " + VersionOf(ToolPath("ffprobe.exe"), "-version"); });

            Step(sb, "deno", delegate {
                ExtractWanted("https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip",
                    "deno", new string[] { "deno.exe" }, PinFor("deno"));
            }, delegate { return VersionOf(ToolPath("deno.exe"), "--version"); });

            Step(sb, "aria2c", delegate {
                ExtractWanted("https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip",
                    "aria2", new string[] { "aria2c.exe" }, PinFor("aria2c"));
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
                Download(url, Path.Combine(ToolsDir, "gallery-dl.exe"), PinFor("gallery-dl"), "gallery-dl");
            }, delegate { return VersionOf(ToolPath("gallery-dl.exe"), "--version"); });

            Step(sb, "AtomicParsley", delegate {
                ExtractWanted("https://github.com/wez/atomicparsley/releases/latest/download/AtomicParsleyWindows.zip",
                    "atomicparsley", new string[] { "AtomicParsley.exe" }, PinFor("AtomicParsley"));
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
                VerifyPin(zip, PinFor("streamlink"), "streamlink");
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
                    string bak = dest + ".bak";
                    if (Directory.Exists(bak)) Directory.Delete(bak, true);
                    bool hadDest = Directory.Exists(dest);
                    if (hadDest) Directory.Move(dest, bak);
                    try
                    {
                        Directory.Move(found, dest);
                        if (!File.Exists(Path.Combine(dest, "bin", "streamlink.exe")))
                            throw new Exception("streamlink.exe missing after install");
                    }
                    catch
                    {
                        try { if (Directory.Exists(dest)) Directory.Delete(dest, true); } catch { }
                        if (hadDest && Directory.Exists(bak))
                        {
                            try { Directory.Move(bak, dest); } catch { }
                        }
                        throw;
                    }
                    try { Directory.Delete(stage, true); } catch { }
                }
                finally { try { File.Delete(zip); } catch { } }
            }, delegate { return VersionOf(StreamlinkPath, "--version"); });

            Step(sb, "TDLib (Telegram)", delegate {
                EnsureTdLib(true);
            }, delegate { return IsTdLibPresent ? TdLibVersion : Loc.T("غير موجود", "missing"); });

            sb.AppendLine(Loc.T(
                "ملاحظة: TDLib وحده مثبّت ببصمة SHA-256 موثوقة؛ باقي الأدوات تُجلب من إصداراتها الرسمية الأخيرة بلا بصمة مسجلة بعد، مع حفظ النسخة السابقة .bak والرجوع إليها عند أي فشل.",
                "Note: only TDLib is pinned to a trusted SHA-256; the other tools come from their official latest releases with no recorded hash yet, keeping the previous version as .bak with rollback on failure."));
            string curl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
            sb.AppendLine("✓ curl (Windows): " + VersionOf(File.Exists(curl) ? curl : null, "--version"));
            return sb.ToString().Trim();
        }
    }
}
