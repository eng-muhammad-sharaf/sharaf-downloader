namespace SharafDownloader
{
    // Single source of truth for the program version inside src/.
    // The bridge status endpoint, every User-Agent the program sends
    // for itself, and any future version display must read this
    // constant instead of carrying their own copy of the number
    // (the bridge and the direct-download User-Agent previously
    // still said an old version). Release packaging outside src/ (installer,
    // extension manifests, VERSION file) is bumped to match at
    // release time; nothing in src/ may hard-code another version.
    public static class AppInfo
    {
        public const string Version = "2.51.7";

        public const string UserAgent =
            "SharafDownloader/" + Version + " (Windows NT 10.0; Win64; x64)";
    }
}
