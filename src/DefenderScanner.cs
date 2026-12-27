using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SharafDownloader
{
    public class DefenderScanOutcome
    {
        public DefenderScanStatus Status { get; set; }
        public int ExitCode { get; set; }
        public string Message { get; set; }
        public string ToolPath { get; set; }
    }

    public static class DefenderScanner
    {
        public static string FindMpCmdRunPath()
        {
            try
            {
                string platformRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "Microsoft", "Windows Defender", "Platform");
                if (Directory.Exists(platformRoot))
                {
                    string[] dirs = Directory.GetDirectories(platformRoot)
                        .OrderByDescending(delegate(string d) { return d; })
                        .ToArray();
                    for (int i = 0; i < dirs.Length; i++)
                    {
                        string candidate = Path.Combine(dirs[i], "MpCmdRun.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { }

            string fallback = @"C:\Program Files\Windows Defender\MpCmdRun.exe";
            if (File.Exists(fallback)) return fallback;
            return null;
        }

        public static DefenderScanOutcome ScanFile(string filePath, int timeoutMs)
        {
            DefenderScanOutcome result = new DefenderScanOutcome();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                result.Status = DefenderScanStatus.Error;
                result.Message = Loc.T("الملف غير موجود للفحص.", "File not found for scanning.");
                return result;
            }

            string toolPath = FindMpCmdRunPath();
            if (string.IsNullOrEmpty(toolPath))
            {
                result.Status = DefenderScanStatus.Unavailable;
                result.Message = Loc.T("أداة Windows Defender (MpCmdRun.exe) غير متاحة على الجهاز.", "Windows Defender tool (MpCmdRun.exe) is not available on this device.");
                return result;
            }
            result.ToolPath = toolPath;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = toolPath;
                psi.Arguments = "-Scan -ScanType 3 -DisableRemediation -File \"" + filePath + "\"";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;

                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        result.Status = DefenderScanStatus.Error;
                        result.Message = Loc.T("انتهت مهلة الفحص بـ Windows Defender.", "Windows Defender scan timed out.");
                        return result;
                    }

                    string stdout = "";
                    string stderr = "";
                    try { stdout = p.StandardOutput.ReadToEnd(); } catch { }
                    try { stderr = p.StandardError.ReadToEnd(); } catch { }

                    result.ExitCode = p.ExitCode;
                    if (p.ExitCode == 0)
                    {
                        result.Status = DefenderScanStatus.Clean;
                        result.Message = Loc.T("سليم — لم يكتشف Windows Defender أي تهديد.", "Clean — Windows Defender detected no threats.");
                    }
                    else if (p.ExitCode == 2)
                    {
                        result.Status = DefenderScanStatus.ThreatDetected;
                        result.Message = Loc.T("تحذير: اكتشف Windows Defender تهديدًا محتملًا في الملف!", "Warning: Windows Defender detected a potential threat in the file!");
                    }
                    else
                    {
                        string info = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                        info = (info ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
                        if (info.Length > 140) info = info.Substring(0, 140) + "...";
                        result.Status = DefenderScanStatus.Unavailable;
                        result.Message = string.Format(Loc.T("تعذر إتمام الفحص (رمز الخروج {0}){1}", "Couldn't complete the scan (exit code {0}){1}"),
                            p.ExitCode,
                            string.IsNullOrEmpty(info) ? "" : ": " + info);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Status = DefenderScanStatus.Unavailable;
                result.Message = Loc.T("تعذر تشغيل Windows Defender: ", "Couldn't run Windows Defender: ") + ex.Message;
            }
            return result;
        }
    }
}
