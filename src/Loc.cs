using System;

namespace SharafDownloader
{
    public static class Loc
    {
        public static string CurrentLang = "ar";

        public static bool IsArabic
        {
            get { return !string.Equals(CurrentLang, "en", StringComparison.OrdinalIgnoreCase); }
        }

        public static void SetLanguage(string lang)
        {
            CurrentLang = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ar";
        }

        public static System.Windows.FlowDirection Direction
        {
            get { return IsArabic ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight; }
        }

        public static string T(string ar, string en)
        {
            return IsArabic ? ar : en;
        }

        // Tray menu + balloon notifications follow the WINDOWS display
        // language, not the app language (user order 2026-12-25).
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern ushort GetUserDefaultUILanguage();

        private static bool? _windowsIsArabic;

        public static bool WindowsIsArabic
        {
            get
            {
                if (_windowsIsArabic == null)
                {
                    bool ar = false;
                    try
                    {
                        // Primary language id 0x01 = Arabic.
                        ar = (GetUserDefaultUILanguage() & 0x3FF) == 0x01;
                    }
                    catch
                    {
                        try
                        {
                            ar = string.Equals(
                                System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName,
                                "ar", StringComparison.OrdinalIgnoreCase);
                        }
                        catch { }
                    }
                    _windowsIsArabic = ar;
                }
                return _windowsIsArabic.Value;
            }
        }

        public static string WindowsUiLanguageName
        {
            get
            {
                try
                {
                    return System.Globalization.CultureInfo.GetCultureInfo(
                        GetUserDefaultUILanguage()).Name;
                }
                catch { return WindowsIsArabic ? "ar" : "en"; }
            }
        }

        public static string WinT(string ar, string en)
        {
            return WindowsIsArabic ? ar : en;
        }

        public static string AppTitle
        {
            get { return "Sharaf Downloader"; }
        }

        public static string Status(DownloadStatus status)
        {
            switch (status)
            {
                case DownloadStatus.Queued: return T("في قائمة الانتظار", "Queued");
                case DownloadStatus.Probing: return T("جارٍ فحص الرابط...", "Probing URL...");
                case DownloadStatus.Downloading: return T("جارٍ التنزيل", "Downloading");
                case DownloadStatus.Merging: return T("جارٍ دمج الأجزاء...", "Merging parts...");
                case DownloadStatus.Paused: return T("متوقف مؤقتًا", "Paused");
                case DownloadStatus.Completed: return T("مكتمل", "Completed");
                case DownloadStatus.Failed: return T("فشل", "Failed");
                case DownloadStatus.Cancelled: return T("ملغي", "Cancelled");
                default: return status.ToString();
            }
        }

        public static string Priority(DownloadPriority priority)
        {
            switch (priority)
            {
                case DownloadPriority.High: return T("عالية", "High");
                case DownloadPriority.Low: return T("منخفضة", "Low");
                default: return T("متوسطة", "Normal");
            }
        }

        public static string PostAction(PostQueueAction action)
        {
            switch (action)
            {
                case PostQueueAction.Sleep: return T("نوم الجهاز", "Sleep");
                case PostQueueAction.Shutdown: return T("إيقاف التشغيل", "Shutdown");
                default: return T("لا شيء", "None");
            }
        }

        public static string Defender(DefenderScanStatus status)
        {
            switch (status)
            {
                case DefenderScanStatus.Clean: return T("فحص Defender: سليم", "Defender: Clean");
                case DefenderScanStatus.ThreatDetected: return T("فحص Defender: تهديد!", "Defender: Threat!");
                case DefenderScanStatus.Scanning: return T("جارٍ الفحص...", "Scanning...");
                case DefenderScanStatus.Unavailable: return T("فحص Defender: غير متاح", "Defender: Unavailable");
                case DefenderScanStatus.Error: return T("فحص Defender: خطأ", "Defender: Error");
                default: return T("لم يُفحص", "Not scanned");
            }
        }

        public static string CategoryDisplay(string canonicalCategory)
        {
            switch (canonicalCategory)
            {
                case "برامج": return T("برامج", "Programs");
                case "مضغوطات": return T("مضغوطات", "Archives");
                case "فيديو": return T("فيديو", "Video");
                case "صوت": return T("صوت", "Audio");
                case "مستندات": return T("مستندات", "Documents");
                case "صور": return T("صور", "Images");
                default: return T("أخرى", "Other");
            }
        }

        public static string QueueNameDisplay(QueueDefinition q)
        {
            if (q == null) return T("القائمة الرئيسية", "Main playlist");
            if (q.IsBuiltIn)
            {
                if (q.Id == "main" && (q.Name == "القائمة الرئيسية" || q.Name == "Main Queue" || q.Name == "Main playlist"))
                    return T("القائمة الرئيسية", "Main playlist");
                if (q.Id == "secondary" && (q.Name == "قائمة ثانوية" || q.Name == "Secondary Queue"))
                    return T("قائمة ثانوية", "Secondary Queue");
                if (q.Id == "nightly" && (q.Name == "قائمة ليلية (مجدولة)" || q.Name == "Nightly (Scheduled)"))
                    return T("قائمة ليلية (مجدولة)", "Nightly (Scheduled)");
            }
            return q.Name;
        }
    }
}
