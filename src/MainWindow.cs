using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SharafDownloader
{
    public enum NavFilterKind
    {
        Status,
        Category,
        Queue
    }

    public class NavSelection
    {
        public NavFilterKind Kind { get; set; }
        public string Value { get; set; }
        public string Title { get; set; }
    }

    public enum SortMode
    {
        Newest = 0,
        Oldest = 1,
        NameAsc = 2,
        SizeDesc = 3,
        ProgressDesc = 4,
        PriorityDesc = 5,
        Status = 6
    }

    public enum DateFilterMode
    {
        All = 0,
        Today = 1,
        Yesterday = 2,
        LastWeek = 3,
        LastMonth = 4,
        LastYear = 5
    }

    public class MainWindow : Window
    {
        private readonly QueueManager _queue;
        private readonly DispatcherTimer _uiTimer;
        private readonly DispatcherTimer _clipTimer;
        private System.Windows.Forms.NotifyIcon _trayIcon;
        private System.Windows.Forms.ContextMenuStrip _trayMenu;
        private bool _forceExit;
        private bool _trayHintShown;
        private readonly List<Window> _toastWindows = new List<Window>();

        private readonly List<Tuple<NavSelection, Button, TextBlock>> _navItems = new List<Tuple<NavSelection, Button, TextBlock>>();
        private NavSelection _currentNav = new NavSelection { Kind = NavFilterKind.Status, Value = "all", Title = "All Downloads" };
        private SortMode _sortMode = SortMode.Newest;
        private DateFilterMode _dateFilter = DateFilterMode.All;
        private string _searchQuery = "";
        private string _lastClipboardUrl = "";
        private volatile bool _dirty = true;

        private ListBox _listPanel;
        private ScrollViewer _autoScrollViewer;
        private Point _autoScrollAnchor;
        private DispatcherTimer _autoScrollTimer;
        private System.Windows.Documents.Adorner _autoScrollAdorner;
        private UIElement _autoScrollAdorned;
        private OutlineTextBlock _sectionTitle;
        private TextBlock _summaryStats;
        private TextBlock _emptyStateTitle;
        private TextBlock _emptyStateSub;
        private Border _emptyStateCard;
        private Button _clearHistoryBtn;
        private Button _pauseAllBtn;
        private Button _resumeAllBtn;
        private Button _themeBtn;
        private TextBox _searchBox;
        private TextBlock _statusFooter;
        private LocalBridgeServer _bridge;
        private string _lastRenderSignature = "";
        private readonly Dictionary<string, Grid> _barById = new Dictionary<string, Grid>();
        private readonly Dictionary<string, TextBlock> _metaById = new Dictionary<string, TextBlock>();
        // Performance caches: built cards and whole UI variants
        // (theme x language) are reused instead of rebuilt on every
        // command (theme/language/filter/sort/search/nav lag fix).
        private readonly Dictionary<string, Border> _cardCache = new Dictionary<string, Border>();
        private readonly Dictionary<string, UiVariant> _uiCache = new Dictionary<string, UiVariant>();
        private ComboBox _dateBox;
        private ComboBox _sortBox;
        private TextBox _quickUrl;
        private bool _syncingUi;
        private DispatcherTimer _searchTimer;
        private DispatcherTimer _prefetchTimer;
        private DispatcherTimer _browserDetectTimer;
        private bool _browserPromptShowing;
        private readonly HashSet<string> _browserPromptDeferred =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private class UiVariant
        {
            public FrameworkElement Root;
            public ListBox ListPanel;
            public OutlineTextBlock SectionTitle;
            public TextBlock SummaryStats;
            public TextBlock EmptyTitle;
            public TextBlock EmptySub;
            public Border EmptyCard;
            public Button ClearHistoryBtn;
            public Button PauseAllBtn;
            public Button ResumeAllBtn;
            public TextBox SearchBox;
            public TextBox QuickUrl;
            public ComboBox DateBox;
            public ComboBox SortBox;
            public TextBlock StatusFooter;
            public List<Tuple<NavSelection, Button, TextBlock>> NavItems;
            public string Signature;
        }

        public void AttachBridge(LocalBridgeServer bridge)
        {
            _bridge = bridge;
        }

        // One prompt per newly detected browser, only with the user's
        // approval does anything open; the final enable click stays in
        // the browser (see BrowserDetection). Browsers already present
        // when this feature first runs on an existing install are marked
        // known without prompting; declined browsers never prompt again.
        private void CheckForNewBrowsers()
        {
            if (_browserPromptShowing) return;
            List<DetectedBrowser> detected;
            try { detected = BrowserDetection.DetectInstalled(); }
            catch { return; }
            if (detected.Count == 0) return;

            AppSettings settings = _queue.GetSettings();
            Dictionary<string, string> states =
                BrowserDetection.ParseStates(settings.BrowserExtensionStates);

            if (!settings.BrowserDetectionInitialized)
            {
                for (int i = 0; i < detected.Count; i++)
                    if (!states.ContainsKey(detected[i].Id))
                        states[detected[i].Id] = "known";
                settings.BrowserExtensionStates = BrowserDetection.FormatStates(states);
                settings.BrowserDetectionInitialized = true;
                _queue.UpdateSettings(settings);
                return;
            }

            for (int i = 0; i < detected.Count; i++)
            {
                DetectedBrowser browser = detected[i];
                if (states.ContainsKey(browser.Id)) continue;
                if (_browserPromptDeferred.Contains(browser.Id)) continue;

                _browserPromptShowing = true;
                BrowserPromptResult result;
                try { result = BrowserDetection.ShowAddPrompt(this, browser); }
                finally { _browserPromptShowing = false; }

                if (result == BrowserPromptResult.Deferred)
                {
                    // Closed without choosing: stay quiet this session,
                    // ask again on a later run.
                    _browserPromptDeferred.Add(browser.Id);
                    continue;
                }

                states[browser.Id] = result == BrowserPromptResult.Approved
                    ? "approved" : "declined";
                settings.BrowserExtensionStates = BrowserDetection.FormatStates(states);
                _queue.UpdateSettings(settings);

                if (result == BrowserPromptResult.Approved)
                    BrowserDetection.OpenGuidedInstall(this, browser);
            }
        }

        public void OnBrowserDownloadQueued(DownloadItem item)
        {
            _dirty = true;
            RenderItems();
            // Added/start, completion and failure notifications are
            // raised centrally by QueueManager events below.
        }

        private void ApplyLanguageAndRebuild()
        {
            AppSettings s = _queue.GetSettings();
            Loc.SetLanguage(s.Language);
            Title = Loc.AppTitle;
            FlowDirection = FlowDirection.LeftToRight;
            if (_trayIcon != null)
            {
                try { _trayIcon.Text = Loc.AppTitle; } catch { }
            }
            _currentNav = new NavSelection { Kind = NavFilterKind.Status, Value = "all", Title = Loc.T("كل التنزيلات", "All Downloads") };
            RebuildForTheme();
        }

        public MainWindow(QueueManager queue)
        {
            _queue = queue;
            Loc.SetLanguage(_queue.GetSettings().Language);
            _currentNav.Title = Loc.T("كل التنزيلات", "All Downloads");
            UiTheme.ApplyTheme(_queue.GetSettings().DarkMode);

            Title = Loc.AppTitle;
            Width = 1140;
            Height = 720;
            MinWidth = 880;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FlowDirection = FlowDirection.LeftToRight;
            FontFamily = UiTheme.MainFont;

            ImageSource icon = UiTheme.LoadAppIconSource();
            if (icon != null) Icon = icon;

            _queue.StateChanged += delegate { _dirty = true; };
            _queue.DownloadAdded += OnDownloadAdded;
            _queue.DownloadCompleted += OnDownloadCompleted;
            _queue.DownloadFailed += OnDownloadFailed;
            _queue.QueuePostActionRequested += OnQueuePostActionRequested;

            InitTrayIcon();
            BuildUi();
            RenderItems();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _uiTimer.Tick += delegate
            {
                if (_dirty || _queue.ActiveCount > 0)
                {
                    _dirty = false;
                    RenderItems();
                }
            };
            _uiTimer.Start();

            _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _clipTimer.Tick += OnClipboardTick;
            _clipTimer.Start();

            // Browser auto-detection: first check a few seconds after
            // start (also when starting hidden in the tray), then every
            // minute so a browser installed/opened later is caught.
            _browserDetectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _browserDetectTimer.Tick += delegate
            {
                _browserDetectTimer.Interval = TimeSpan.FromSeconds(60);
                CheckForNewBrowsers();
            };
            _browserDetectTimer.Start();

            AllowDrop = true;
            DragOver += OnDragOverFiles;
            Drop += OnDropFiles;
            Closing += OnWindowClosing;
            Closed += delegate { foreach (Window t in _toastWindows.ToArray()) { try { t.Close(); } catch { } } _toastWindows.Clear(); CleanupTray(); };
            KeyDown += OnKeyDown;
            PreviewMouseDown += OnAutoScrollMouseDown;
            PreviewMouseWheel += delegate { StopAutoScroll(); };
            Loaded += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate { UiTheme.PrewarmOtherTheme(); PrewarmVariantsStepwise(); }), DispatcherPriority.ApplicationIdle);
            };
        }

        private void InitTrayIcon()
        {
            try
            {
                _trayIcon = new System.Windows.Forms.NotifyIcon();
                _trayIcon.Icon = UiTheme.LoadTrayIcon();
                _trayIcon.Text = "Sharaf Downloader";
                _trayIcon.Visible = true;
                _trayIcon.MouseClick += delegate(object sender, System.Windows.Forms.MouseEventArgs e)
                {
                    if (e.Button == System.Windows.Forms.MouseButtons.Left)
                        Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                };
                _trayIcon.DoubleClick += delegate
                {
                    Dispatcher.BeginInvoke(new Action(RestoreFromTray));
                };

                System.Windows.Forms.ContextMenuStrip menu = new System.Windows.Forms.ContextMenuStrip();
                menu.ShowImageMargin = false;
                menu.RightToLeft = Loc.WindowsIsArabic
                    ? System.Windows.Forms.RightToLeft.Yes
                    : System.Windows.Forms.RightToLeft.No;
                menu.Items.Add(Loc.WinT("فتح Sharaf Downloader", "Open Sharaf Downloader"), null, delegate { Dispatcher.BeginInvoke(new Action(RestoreFromTray)); });
                menu.Items.Add(Loc.WinT("تنزيل جديد", "New download"), null, delegate { Dispatcher.BeginInvoke(new Action(delegate { RestoreFromTray(); OpenAddDialog(null); })); });
                menu.Items.Add(Loc.WinT("إيقاف كل التنزيلات", "Pause all downloads"), null, delegate { _queue.PauseAll(); RenderItems(); });
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add(Loc.WinT("خروج", "Quit"), null, delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _forceExit = true;
                        Close();
                        // If the window was never shown (tray start),
                        // Close may not raise Closed; shut down directly
                        // unless Quit was cancelled (_forceExit reset).
                        if (_forceExit && Application.Current != null)
                            Application.Current.Shutdown();
                    }));
                });
                _trayMenu = menu;
                StyleTrayMenu();
                _trayIcon.ContextMenuStrip = menu;
            }
            catch { }
        }

        // Tray menu in the app identity (navy/gold or papyrus/gold),
        // refreshed on every theme rebuild from BuildUi.
        private void StyleTrayMenu()
        {
            if (_trayMenu == null) return;
            try
            {
                System.Drawing.Color bg = UiTheme.IsDarkMode
                    ? System.Drawing.Color.FromArgb(14, 33, 64)
                    : System.Drawing.Color.FromArgb(255, 249, 232);
                System.Drawing.Color fg = UiTheme.IsDarkMode
                    ? System.Drawing.Color.FromArgb(247, 240, 220)
                    : System.Drawing.Color.FromArgb(20, 38, 63);
                System.Drawing.Color hover = UiTheme.IsDarkMode
                    ? System.Drawing.Color.FromArgb(42, 36, 16)
                    : System.Drawing.Color.FromArgb(243, 231, 195);
                _trayMenu.BackColor = bg;
                _trayMenu.ForeColor = fg;
                _trayMenu.Font = new System.Drawing.Font("Segoe UI", 9.5f);
                _trayMenu.Renderer = new TrayMenuRenderer(bg, hover);
                foreach (System.Windows.Forms.ToolStripItem item in _trayMenu.Items)
                {
                    item.BackColor = bg;
                    item.ForeColor = fg;
                    item.Padding = new System.Windows.Forms.Padding(6, 4, 18, 4);
                }
            }
            catch { }
        }

        private class TrayMenuRenderer : System.Windows.Forms.ToolStripProfessionalRenderer
        {
            private readonly System.Drawing.Color _bg;
            private readonly System.Drawing.Color _hover;
            public TrayMenuRenderer(System.Drawing.Color bg, System.Drawing.Color hover)
            {
                _bg = bg;
                _hover = hover;
            }
            protected override void OnRenderToolStripBackground(System.Windows.Forms.ToolStripRenderEventArgs e)
            {
                using (System.Drawing.SolidBrush b = new System.Drawing.SolidBrush(_bg))
                    e.Graphics.FillRectangle(b, e.AffectedBounds);
            }
            protected override void OnRenderMenuItemBackground(System.Windows.Forms.ToolStripItemRenderEventArgs e)
            {
                System.Drawing.Rectangle r = new System.Drawing.Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
                using (System.Drawing.SolidBrush b = new System.Drawing.SolidBrush(e.Item.Selected ? _hover : _bg))
                    e.Graphics.FillRectangle(b, r);
            }
            protected override void OnRenderSeparator(System.Windows.Forms.ToolStripSeparatorRenderEventArgs e)
            {
                int y = e.Item.Height / 2;
                using (System.Drawing.Pen p = new System.Drawing.Pen(_hover))
                    e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
            }
        }

        public void RestoreFromTray()
        {
            // Used by tray click and by a second launch signalling the
            // single running instance: always surface THIS window.
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Focus();
            // Brief Topmost toggle reliably brings the existing window to
            // the front when another process asked for it.
            bool wasTopmost = Topmost;
            Topmost = true;
            Topmost = wasTopmost;
            Activate();
        }

        private void CleanupTray()
        {
            if (_trayIcon != null)
            {
                try { _trayIcon.Visible = false; _trayIcon.Dispose(); } catch { }
                _trayIcon = null;
            }
        }

        // Custom two-second toast. Windows balloon tips ignore the
        // requested duration on Windows 11 (they linger in the
        // notification centre), so the app draws its own small
        // bottom-right toast and closes it after exactly ~2000 ms.
        // Only three events use it: added/starting, completed, failed.
        private void ShowNotification(string title, string text, System.Windows.Forms.ToolTipIcon icon)
        {
            AppSettings s = _queue.GetSettings();
            if (!s.ShowNotifications) return;
            Dispatcher.BeginInvoke(new Action(delegate { ShowToast(title, text, icon); }));
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private void ShowToast(string title, string text, System.Windows.Forms.ToolTipIcon icon)
        {
            try
            {
                bool dark = UiTheme.IsDarkMode;
                Brush bg = new SolidColorBrush(dark ? Color.FromRgb(14, 33, 64) : Color.FromRgb(255, 249, 232));
                Brush fg = new SolidColorBrush(dark ? Color.FromRgb(247, 240, 220) : Color.FromRgb(20, 38, 63));
                Brush accent = icon == System.Windows.Forms.ToolTipIcon.Error
                    ? new SolidColorBrush(Color.FromRgb(220, 80, 80))
                    : new SolidColorBrush(Color.FromRgb(212, 175, 55));
                string symbol = icon == System.Windows.Forms.ToolTipIcon.Error ? "✕"
                    : (icon == System.Windows.Forms.ToolTipIcon.Warning ? "!" : "✓");
                if (title.IndexOf("بدأ", StringComparison.Ordinal) >= 0 ||
                    title.IndexOf("started", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("added", StringComparison.OrdinalIgnoreCase) >= 0)
                    symbol = "↓";

                Grid grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                TextBlock sym = new TextBlock
                {
                    Text = symbol, FontSize = 18, FontWeight = FontWeights.Bold,
                    Foreground = accent, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(sym, 0); grid.Children.Add(sym);
                StackPanel texts = new StackPanel { Margin = new Thickness(2, 0, 4, 0) };
                texts.Children.Add(new TextBlock
                {
                    Text = title, FontSize = 13, FontWeight = FontWeights.Bold,
                    Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis
                });
                texts.Children.Add(new TextBlock
                {
                    Text = text ?? "", FontSize = 11.5, Foreground = fg, Opacity = 0.85,
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34,
                    TextWrapping = TextWrapping.Wrap
                });
                Grid.SetColumn(texts, 1); grid.Children.Add(texts);

                Border border = new Border
                {
                    Background = bg, BorderBrush = accent, BorderThickness = new Thickness(1.2),
                    CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 8, 12, 8),
                    Child = grid
                };
                Window toast = new Window
                {
                    Content = border, Width = 340, SizeToContent = SizeToContent.Height,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false, Topmost = true, ShowActivated = false,
                    AllowsTransparency = true, Background = Brushes.Transparent,
                    FlowDirection = Loc.WindowsIsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    FontFamily = UiTheme.MainFont
                };
                _toastWindows.Add(toast);
                DateTime shownAt = DateTime.Now;
                toast.Loaded += delegate
                {
                    shownAt = DateTime.Now;
                    PositionToasts();
                    try
                    {
                        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(toast).Handle;
                        // HWND_TOPMOST, SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE
                        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    }
                    catch { }
                    LogToast(title, "shown", 0);
                };
                toast.Show();
                PositionToasts();

                DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
                timer.Tick += delegate
                {
                    timer.Stop();
                    double ms = (DateTime.Now - shownAt).TotalMilliseconds;
                    _toastWindows.Remove(toast);
                    try { toast.Close(); } catch { }
                    PositionToasts();
                    LogToast(title, "closed", ms);
                };
                timer.Start();
            }
            catch { }
        }

        private void PositionToasts()
        {
            try
            {
                Rect area = SystemParameters.WorkArea;
                double y = area.Bottom - 14;
                for (int i = _toastWindows.Count - 1; i >= 0; i--)
                {
                    Window t = _toastWindows[i];
                    double h = t.ActualHeight > 0 ? t.ActualHeight : 64;
                    y -= h;
                    t.Left = area.Right - t.Width - 14;
                    t.Top = y;
                    y -= 8;
                }
            }
            catch { }
        }

        private static void LogToast(string title, string phase, double ms)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SharafDownloader");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "notifications.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " toast-" + phase +
                    (phase == "closed" ? " " + ms.ToString("0") + "ms" : "") +
                    " " + title + "\r\n");
            }
            catch { }
        }

        private void OnDownloadAdded(DownloadItem item)
        {
            ShowNotification(Loc.WinT("بدأ التنزيل", "Download started"),
                item.FileName, System.Windows.Forms.ToolTipIcon.Info);
        }

        private void OnDownloadCompleted(DownloadItem item)
        {
            string extra = "";
            if (item.ChecksumResult == ChecksumStatus.Mismatch) extra = Loc.WinT(" — تحذير: بصمة SHA-256 غير مطابقة!", " — Warning: SHA-256 hash mismatch!");
            else if (item.DefenderResult == DefenderScanStatus.ThreatDetected) extra = Loc.WinT(" — تحذير: Defender اكتشف تهديدًا!", " — Warning: Defender detected a threat!");
            ShowNotification(Loc.WinT("اكتمل التنزيل", "Download completed"), item.FileName + extra,
                (item.ChecksumResult == ChecksumStatus.Mismatch || item.DefenderResult == DefenderScanStatus.ThreatDetected)
                    ? System.Windows.Forms.ToolTipIcon.Warning
                    : System.Windows.Forms.ToolTipIcon.Info);
        }

        private void OnDownloadFailed(DownloadItem item)
        {
            ShowNotification(Loc.WinT("فشل التنزيل", "Download failed"), item.FileName + "\n" + (item.ErrorMessage ?? ""), System.Windows.Forms.ToolTipIcon.Error);
        }

        private void OnQueuePostActionRequested(QueueDefinition q, PostQueueAction action)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                RestoreFromTray();
                PowerCountdownWindow dlg = new PowerCountdownWindow(this, Loc.QueueNameDisplay(q), action);
                dlg.ShowDialog();
            }));
        }

        private void OnClipboardTick(object sender, EventArgs e)
        {
            AppSettings s = _queue.GetSettings();
            if (!s.ClipboardMonitoringEnabled) return;
            try
            {
                if (!Clipboard.ContainsText()) return;
                string txt = (Clipboard.GetText() ?? "").Trim();
                if (txt == _lastClipboardUrl || txt.Length > 2048) return;
                if (!Formatters.LooksLikeDownloadableUrl(txt)) return;

                _lastClipboardUrl = txt;

                RestoreFromTray();
                MessageBoxResult res = UiTheme.ShowMessage(this,
                    Loc.T("تم نسخ رابط قابل للتنزيل للحافظة:\n", "Downloadable link copied to clipboard:\n") + txt + Loc.T("\n\nهل تريد إضافته إلى Sharaf Downloader؟", "\n\nDo you want to add it to Sharaf Downloader?"),
                    Loc.T("مراقبة الحافظة — Sharaf Downloader", "Clipboard monitoring — Sharaf Downloader"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res == MessageBoxResult.Yes)
                {
                    OpenAddDialog(txt);
                }
            }
            catch { }
        }

        private void RebuildForTheme()
        {
            string prevSearch = _searchQuery;
            BuildUi();
            if (_searchBox != null && !string.IsNullOrEmpty(prevSearch))
                _searchBox.Text = prevSearch;
            RenderItems();
        }


        // Build the other theme/language UI variants once at idle
        // (synchronously, so nothing intermediate ever paints), making
        // the first real toggle a cache restore like the rest.
        private void PrewarmVariantsStepwise()
        {
            // One variant per idle tick (600ms apart) so startup never
            // freezes in one long block; each step restores whatever
            // theme/language is current at that moment.
            var missing = new List<Tuple<bool, string>>();
            bool[] darks = new bool[] { true, false };
            string[] langs = new string[] { "en", "ar" };
            for (int d = 0; d < darks.Length; d++)
                for (int l = 0; l < langs.Length; l++)
                    if (!_uiCache.ContainsKey((darks[d] ? "dark" : "light") + "|" + langs[l]))
                        missing.Add(Tuple.Create(darks[d], langs[l]));
            if (missing.Count == 0) return;
            DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(600) };
            int idx = 0;
            timer.Tick += delegate
            {
                try
                {
                    if (idx >= missing.Count) { timer.Stop(); return; }
                    Tuple<bool, string> v = missing[idx++];
                    if (!_uiCache.ContainsKey((v.Item1 ? "dark" : "light") + "|" + v.Item2))
                    {
                        bool origDark = UiTheme.IsDarkMode;
                        bool origArabic = Loc.IsArabic;
                        string origTitle = _currentNav.Title;
                        UiTheme.ApplyTheme(v.Item1);
                        Loc.SetLanguage(v.Item2);
                        _currentNav.Title = Loc.T("كل التنزيلات", "All Downloads");
                        BuildUi();
                        _lastRenderSignature = "";
                        RenderItems();
                        UiTheme.ApplyTheme(origDark);
                        Loc.SetLanguage(origArabic ? "ar" : "en");
                        _currentNav.Title = origTitle;
                        BuildUi();
                        RenderItems();
                    }
                    if (idx >= missing.Count) timer.Stop();
                }
                catch { timer.Stop(); }
            };
            timer.Start();
        }

        private string UiVariantKey()
        {
            return (UiTheme.IsDarkMode ? "dark" : "light") + "|" + (Loc.IsArabic ? "ar" : "en");
        }

        private static void DetachFromParent(FrameworkElement el)
        {
            Panel parent = el.Parent as Panel;
            if (parent != null) parent.Children.Remove(el);
            Decorator deco = el.Parent as Decorator;
            if (deco != null) deco.Child = null;
            ContentControl cc = el.Parent as ContentControl;
            if (cc != null) cc.Content = null;
        }

        private void ClearUiCache()
        {
            // The cached cards live inside the cached variants' list
            // panels. Clearing only the variants left those cards with
            // a logical parent (the discarded list), so re-adding them
            // to the rebuilt list threw "Element already has a logical
            // parent" and left the downloads area empty (Queues dialog
            // close, 2026-12-28). Drop every element cache together
            // and force a full render against the new list.
            _uiCache.Clear();
            _cardCache.Clear();
            _barById.Clear();
            _metaById.Clear();
            _lastRenderSignature = "";
        }

        private void BuildUi()
        {
            UiTheme.InstallFluentStyles();
            StyleTrayMenu();
            Background = UiTheme.BgApp;
            UiVariant cached;
            if (_uiCache.TryGetValue(UiVariantKey(), out cached))
            {
                _listPanel = cached.ListPanel;
                _sectionTitle = cached.SectionTitle;
                _summaryStats = cached.SummaryStats;
                _emptyStateTitle = cached.EmptyTitle;
                _emptyStateSub = cached.EmptySub;
                _emptyStateCard = cached.EmptyCard;
                _clearHistoryBtn = cached.ClearHistoryBtn;
                _pauseAllBtn = cached.PauseAllBtn;
                _resumeAllBtn = cached.ResumeAllBtn;
                _searchBox = cached.SearchBox;
                _quickUrl = cached.QuickUrl;
                _dateBox = cached.DateBox;
                _sortBox = cached.SortBox;
                _statusFooter = cached.StatusFooter;
                _navItems.Clear();
                _navItems.AddRange(cached.NavItems);
                _lastRenderSignature = cached.Signature ?? "";
                cached.Root.FlowDirection = Loc.Direction;
                DetachFromParent(cached.Root);
                Content = UiTheme.WrapWithFluentTitleBar(this, cached.Root);
                _syncingUi = true;
                try
                {
                    if (_dateBox != null) _dateBox.SelectedIndex = (int)_dateFilter;
                    if (_sortBox != null) _sortBox.SelectedIndex = (int)_sortMode;
                    if (_searchBox != null && (_searchBox.Text ?? "") != _searchQuery) _searchBox.Text = _searchQuery;
                }
                finally { _syncingUi = false; }
                if (_sectionTitle != null) _sectionTitle.Text = _currentNav.Title;
                HighlightSelectedNav();
                return;
            }
            _navItems.Clear();

            DockPanel root = new DockPanel { LastChildFill = true, FlowDirection = Loc.Direction };

            // TOP HEADER
            Border headerBar = new Border
            {
                Background = UiTheme.BgSurface,
                BorderBrush = UiTheme.BorderLight,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(18, 2, 18, 2),
                // His order: header row positions always as the English
                // layout (logo, words, Horus head, buttons) even in
                // Arabic — only the button text translates, places and
                // order never mirror. Rest of the app stays RTL Arabic.
                FlowDirection = FlowDirection.LeftToRight
            };
            DockPanel.SetDock(headerBar, Dock.Top);

            Grid headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(UiTheme.CreateAppLogo(32));
            StackPanel bt = new StackPanel { Margin = new Thickness(12, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            // SH-style double-outline heavy-gold capitals (his SH image).
            // Heading sits in the middle: logo tile, then the words, then
            // the Horus head on the other side (RTL mirrors the row).
            bt.Children.Add(UiTheme.CreateWordmark("Sharaf Downloader", 24, false, UiTheme.BgSurface));
            brand.Children.Add(bt);
            // Icon + words together exactly centred in the header;
            // crowned Horus head at BOTH far ends facing inward
            // toward the centre (left one mirrored; the artwork
            // faces left, so the right one is as drawn). Fixed
            // positions in Arabic too (header is forced LTR).
            brand.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(brand, 1);
            headerGrid.Children.Add(brand);
            try
            {
                string falconPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", UiTheme.IsDarkMode ? "horus-head-dark.png" : "horus-head-light.png");
                Func<bool, System.Windows.Controls.Image> makeHead = mirror =>
                {
                    var img = new System.Windows.Controls.Image
                    {
                        Source = UiTheme.LoadCachedImage(falconPath),
                        Width = 25,
                        Height = 37,
                        Stretch = System.Windows.Media.Stretch.Uniform,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (mirror)
                    {
                        img.RenderTransformOrigin = new Point(0.5, 0.5);
                        img.RenderTransform = new System.Windows.Media.ScaleTransform(-1, 1);
                    }
                    return img;
                };
                var headLeft = makeHead(true);
                headLeft.Margin = new Thickness(42, 0, 0, 0);
                headLeft.HorizontalAlignment = HorizontalAlignment.Left;
                Grid.SetColumn(headLeft, 0);
                headerGrid.Children.Add(headLeft);
                var headRight = makeHead(false);
                headRight.Margin = new Thickness(0, 0, 42, 0);
                headRight.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(headRight, 2);
                headerGrid.Children.Add(headRight);
            }
            catch { }

            _summaryStats = new TextBlock { Visibility = Visibility.Collapsed };

            StackPanel topActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            Button batchBtn = UiTheme.CreateButton(Loc.T("استيراد جماعي", "Batch import"), false, delegate { OpenBatchDialog(); });
            batchBtn.Margin = new Thickness(0, 0, 6, 0);
            topActions.Children.Add(batchBtn);

            _pauseAllBtn = UiTheme.CreateButton(Loc.T("إيقاف الكل", "Pause all"), false, delegate { _queue.PauseAll(); RenderItems(); });
            _pauseAllBtn.Margin = new Thickness(0, 0, 6, 0);
            topActions.Children.Add(_pauseAllBtn);

            _resumeAllBtn = UiTheme.CreateButton(Loc.T("تشغيل الكل", "Start all"), false, delegate { _queue.ResumeQueue(); });
            _resumeAllBtn.Margin = new Thickness(0, 0, 6, 0);
            topActions.Children.Add(_resumeAllBtn);

            // Delete all (user order 2026-12-28): small button beside
            // Start all; clears the whole list only, files untouched.
            Button deleteAllBtn = UiTheme.CreateButton(Loc.T("حذف الكل", "Delete all"), false, OnDeleteAll);
            deleteAllBtn.Margin = new Thickness(0, 0, 6, 0);
            deleteAllBtn.Padding = new Thickness(8, 4, 8, 4);
            deleteAllBtn.FontSize = 11.5;
            deleteAllBtn.ToolTip = Loc.T("يزيل كل العناصر من القائمة فقط دون حذف ملفاتك", "Removes every item from the list only, without deleting your files");
            topActions.Children.Add(deleteAllBtn);

            Button queuesBtn = UiTheme.CreateButton(Loc.T("القوائم والجدولة", "Queues & scheduling"), false, delegate { OpenQueueManagerDialog(); });
            queuesBtn.Margin = new Thickness(0, 0, 6, 0);
            topActions.Children.Add(queuesBtn);




            // Batch/Pause/Start/Queues moved down to the link row
            // (user order 2026-12-25); header keeps logo + words +
            // Horus head only.
            headerBar.Child = headerGrid;

            // Pharaonic scarab strip (under title bar, as in mockup)
            Border scarabBar = new Border
            {
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(0, 0, 0, 2),
                Padding = new Thickness(0),
                // Strip drawing is fixed: identical in Arabic and
                // English, right side the exact mirror of the left.
                FlowDirection = FlowDirection.LeftToRight
            };
            DockPanel.SetDock(scarabBar, Dock.Top);
            try
            {
                // User-supplied strip, complete vertically (sun disc to scarab legs,
                // nothing cropped): winged scarab centred at natural proportions,
                // side glyph bands repeat (mirrored) to fill the full width.
                string themeSuffix = UiTheme.IsDarkMode ? "dark" : "light";
                string assetsDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");
                double stripHeight = 70;
                Grid stripGrid = new Grid { Height = stripHeight };
                stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Func<string, bool, Border> sideBand = (file, anchorRight) =>
                {
                    var bmp = UiTheme.LoadCachedImage(System.IO.Path.Combine(assetsDir, file));
                    double tileWidth = stripHeight * bmp.PixelWidth / bmp.PixelHeight;
                    var brush = new System.Windows.Media.ImageBrush(bmp)
                    {
                        TileMode = System.Windows.Media.TileMode.FlipX,
                        ViewportUnits = System.Windows.Media.BrushMappingMode.Absolute,
                        Viewport = new Rect(0, 0, tileWidth, stripHeight),
                        Stretch = System.Windows.Media.Stretch.Fill,
                        AlignmentX = anchorRight ? System.Windows.Media.AlignmentX.Right : System.Windows.Media.AlignmentX.Left,
                        AlignmentY = System.Windows.Media.AlignmentY.Center
                    };
                    return new Border { Background = brush };
                };
                Border leftBand = sideBand("strip-left-" + themeSuffix + ".png", true);
                Grid.SetColumn(leftBand, 0);
                stripGrid.Children.Add(leftBand);
                var centerImage = new System.Windows.Controls.Image
                {
                    Source = UiTheme.LoadCachedImage(System.IO.Path.Combine(assetsDir, "strip-center-" + themeSuffix + ".png")),
                    Height = stripHeight,
                    Margin = new Thickness(-9, 0, -9, 0),
                    Stretch = System.Windows.Media.Stretch.Uniform
                };
                Grid.SetColumn(centerImage, 1);
                stripGrid.Children.Add(centerImage);
                Border rightBand = sideBand("strip-right-" + themeSuffix + ".png", false);
                Grid.SetColumn(rightBand, 2);
                stripGrid.Children.Add(rightBand);
                scarabBar.Child = stripGrid;
            }
            catch
            {
                scarabBar.Child = new TextBlock { Text = "𓆣", FontSize = 34, Foreground = UiTheme.Primary, HorizontalAlignment = HorizontalAlignment.Center };
            }
            root.Children.Add(scarabBar);
            root.Children.Add(headerBar);

            // URL quick bar (as in mockup)
            Border urlBar = new Border
            {
                Background = UiTheme.BgApp,
                Padding = new Thickness(18, 10, 18, 4)
            };
            DockPanel.SetDock(urlBar, Dock.Top);
            Grid urlGrid = new Grid();
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBox quickUrl = UiTheme.CreateTextBox(true);
            _quickUrl = quickUrl;
            quickUrl.TextChanged += delegate
            {
                if (_prefetchTimer == null)
                {
                    _prefetchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                    _prefetchTimer.Tick += delegate
                    {
                        _prefetchTimer.Stop();
                        string u = (_quickUrl.Text ?? "").Trim();
                        if (u.StartsWith("http")) { YtDlpEngine.PrefetchTitle(u); DownloadEngine.PrefetchProbe(u); }
                    };
                }
                _prefetchTimer.Stop(); _prefetchTimer.Start();
            };
            quickUrl.FontSize = 14;
            quickUrl.Padding = new Thickness(10, 0, 10, 0);
            quickUrl.Height = 44;
            quickUrl.VerticalContentAlignment = VerticalAlignment.Center;
            // Wings only (user order 2026-12-25: «الجناحات بس») from his
            // winged-scarab artwork, faint gold watermark spanning the
            // link box, no other drawings; text stays readable on top.
            quickUrl.Background = Brushes.Transparent;
            quickUrl.BorderThickness = new Thickness(0);
            Grid quickHost = new Grid { Height = 44 };
            try
            {
                string wingsPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "assets", "wings-" + (UiTheme.IsDarkMode ? "dark" : "light") + ".png");
                quickHost.Children.Add(new System.Windows.Controls.Image
                {
                    Source = UiTheme.LoadCachedImage(wingsPath),
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = UiTheme.IsDarkMode ? 0.30 : 0.34,
                    IsHitTestVisible = false,
                    Width = 200,
                    Height = 42
                });
            }
            catch { }
            quickHost.Children.Add(quickUrl);
            Border quickBorder = new Border
            {
                Child = quickHost,
                Background = UiTheme.BgSurface,
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            };
            Grid.SetColumn(quickBorder, 0);
            urlGrid.Children.Add(quickBorder);
            Button dlBtn = UiTheme.CreateButton(Loc.T("تنزيل", "Download"), true,
                delegate { OpenAddDialog(quickUrl.Text); });
            StackPanel dlContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            // His exact logo mark (calligraphic «ش», sweeping stroke, stem,
            // download triangle, chevron) extracted from the app icon,
            // frame/square removed, recolored white like the button text.
            try
            {
                string markPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "logo-mark-white.png");
                dlContent.Children.Add(new System.Windows.Controls.Image
                {
                    Source = UiTheme.LoadCachedImage(markPath),
                    Width = 36,
                    Height = 33,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 9, 0)
                });
            }
            catch { }
            dlContent.Children.Add(new TextBlock
            {
                Text = Loc.T("تنزيل", "Download"),
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            });
            dlBtn.Content = dlContent;
            dlBtn.Margin = new Thickness(8, 0, 0, 0);
            dlBtn.Padding = new Thickness(16, 7, 16, 7);
            dlBtn.FontWeight = FontWeights.Bold;
            Grid.SetColumn(dlBtn, 1);
            urlGrid.Children.Add(dlBtn);
            // Moved-down header actions beside Download, same order:
            // Batch import, Pause all, Start all, Queues & scheduling.
            // Link box (star column) shrinks to make room. Row order
            // stays [link][Download][actions] in both languages;
            // Arabic only translates the button text.
            urlGrid.FlowDirection = FlowDirection.LeftToRight;
            topActions.Margin = new Thickness(8, 0, 0, 0);
            foreach (Button b in topActions.Children) b.Height = 44;
            Grid.SetColumn(topActions, 2);
            urlGrid.Children.Add(topActions);
            urlBar.Child = urlGrid;
            root.Children.Add(urlBar);

            // Right side strip: settings gear + language scroll
            Border sideStrip = new Border
            {
                Width = 52,
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(1, 0, 0, 0)
            };
            DockPanel.SetDock(sideStrip, Dock.Right);
            StackPanel stripStack = new StackPanel { Margin = new Thickness(6, 14, 6, 6) };
            FontFamily fluentIcons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            Button gearBtn = UiTheme.CreateButton("\uE713", false, delegate { OpenSettingsDialog(); });
            gearBtn.FontFamily = fluentIcons; gearBtn.Foreground = UiTheme.Primary;
            gearBtn.FontSize = 18; gearBtn.Padding = new Thickness(0); gearBtn.Width = 40; gearBtn.Height = 58;
            gearBtn.ToolTip = Loc.T("الإعدادات", "Settings");
            gearBtn.Margin = new Thickness(0, 0, 0, 12);
            stripStack.Children.Add(gearBtn);
            Button scrollBtn = UiTheme.CreateButton("\uE774", false, delegate { });
            scrollBtn.FontFamily = fluentIcons; scrollBtn.Foreground = UiTheme.Primary;
            scrollBtn.FontSize = 18; scrollBtn.Padding = new Thickness(0); scrollBtn.Width = 40; scrollBtn.Height = 58;
            scrollBtn.ToolTip = Loc.T("اللغة", "Language");
            ContextMenu scrollMenu = new ContextMenu { Background = UiTheme.BgSurface, Foreground = UiTheme.TextMain, BorderBrush = UiTheme.Primary, BorderThickness = new Thickness(1) };
            MenuItem sEn = new MenuItem { Header = "English", IsChecked = !Loc.IsArabic };
            MenuItem sAr = new MenuItem { Header = "عربي", IsChecked = Loc.IsArabic };
            sEn.Click += delegate { SetLanguage("en"); };
            sAr.Click += delegate { SetLanguage("ar"); };
            if (Loc.IsArabic) { scrollMenu.Items.Add(sAr); scrollMenu.Items.Add(sEn); }
            else { scrollMenu.Items.Add(sEn); scrollMenu.Items.Add(sAr); }
            scrollBtn.ContextMenu = scrollMenu;
            scrollBtn.Click += delegate { scrollMenu.PlacementTarget = scrollBtn; scrollMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; scrollMenu.HorizontalOffset = Loc.IsArabic ? 0 : -160; scrollMenu.VerticalOffset = 4; scrollMenu.IsOpen = true; };
            stripStack.Children.Add(scrollBtn);
            Button themeStripBtn = UiTheme.CreateButton(UiTheme.IsDarkMode ? "\uE706" : "\uE708", false, OnToggleTheme);
            themeStripBtn.FontFamily = fluentIcons; themeStripBtn.Foreground = UiTheme.Primary;
            themeStripBtn.FontSize = 18; themeStripBtn.Padding = new Thickness(0); themeStripBtn.Width = 40; themeStripBtn.Height = 58;
            themeStripBtn.ToolTip = Loc.T("تبديل الوضع الفاتح / الداكن", "Toggle Light / Dark");
            themeStripBtn.Margin = new Thickness(0, 12, 0, 0);
            stripStack.Children.Add(themeStripBtn);
            Button speedBtn = UiTheme.CreateButton("", false, delegate { });
            // Hollow bolt: gold outline only, like the outline glyphs above it
            // (gear/globe/theme), transparent inside, same visual size.
            System.Windows.Shapes.Path boltPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 9.5,0.8 L 2.2,11.2 L 6.4,11.2 L 4.6,19.2 L 12.4,7.6 L 8.0,7.6 Z"),
                Stroke = UiTheme.Primary,
                StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                Stretch = Stretch.Uniform,
                Width = 12.5,
                Height = 17,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            speedBtn.Content = boltPath;
            speedBtn.FontSize = 18; speedBtn.Padding = new Thickness(0); speedBtn.Width = 40; speedBtn.Height = 58;
            speedBtn.Foreground = UiTheme.Primary;
            speedBtn.ToolTip = Loc.T("\u062D\u062F \u0627\u0644\u0633\u0631\u0639\u0629", "Speed limit");
            speedBtn.Margin = new Thickness(0, 12, 0, 0);
            speedBtn.Click += delegate
            {
                int[] limits = new int[] { 0, 128, 256, 512, 1024, 2048, 5120 };
                string[] limitLabels = new string[] { Loc.T("\u063A\u064A\u0631 \u0645\u062D\u062F\u0648\u062F", "Unlimited"), "128 KB/s", "256 KB/s", "512 KB/s", "1 MB/s", "2 MB/s", "5 MB/s" };
                int curLimit = _queue.GetSettings().GlobalSpeedLimitKBps;
                ContextMenu speedMenu = new ContextMenu { Background = UiTheme.BgSurface, Foreground = UiTheme.TextMain, BorderBrush = UiTheme.Primary, BorderThickness = new Thickness(1) };
                for (int i = 0; i < limits.Length; i++)
                {
                    int limit = limits[i];
                    MenuItem item = new MenuItem { Header = limitLabels[i], IsChecked = limits[i] == curLimit };
                    item.Click += delegate { _queue.SetGlobalSpeedLimitKBps(limit); };
                    speedMenu.Items.Add(item);
                }
                speedBtn.ContextMenu = speedMenu;
                speedMenu.PlacementTarget = speedBtn;
                speedMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                speedMenu.HorizontalOffset = Loc.IsArabic ? 0 : -160;
                speedMenu.VerticalOffset = 4;
                speedMenu.IsOpen = true;
            };
            stripStack.Children.Add(speedBtn);

            // Horus statue (his winged Horus falcon artwork) anchored at
            // the bottom of the rail, below the four icon buttons, so the
            // lower rail space is filled harmoniously. Natural aspect
            // (Uniform, never stretched), gold divider above and a small
            // pedestal line below, theme-matched artwork dark/light.
            // Decorative only: no hit-testing, icons unchanged.
            DockPanel stripDock = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(stripStack, Dock.Top);
            stripDock.Children.Add(stripStack);
            try
            {
                string statuePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", UiTheme.IsDarkMode ? "horus-falcon-dark.png" : "horus-falcon-light.png");
                StackPanel statueStack = new StackPanel
                {
                    Margin = new Thickness(5, 0, 5, 8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsHitTestVisible = false
                };
                statueStack.Children.Add(new Border
                {
                    Height = 1,
                    Width = 30,
                    Background = UiTheme.Primary,
                    Opacity = 0.55,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 10)
                });
                statueStack.Children.Add(new System.Windows.Controls.Image
                {
                    Source = UiTheme.LoadCachedImage(statuePath),
                    Width = 42,
                    Height = 41,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = 0.95
                });
                statueStack.Children.Add(new Border
                {
                    Height = 2,
                    Width = 34,
                    Background = UiTheme.Primary,
                    Opacity = 0.75,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 7, 0, 3)
                });
                statueStack.Children.Add(new Border
                {
                    Height = 1,
                    Width = 24,
                    Background = UiTheme.Primary,
                    Opacity = 0.5,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                DockPanel.SetDock(statueStack, Dock.Bottom);
                stripDock.Children.Add(statueStack);
            }
            catch { }
            sideStrip.Child = stripDock;
            root.Children.Add(sideStrip);

            // BOTTOM STATUS BAR (speed limit lives in the side strip)
            Border footerBar = new Border
            {
                Background = UiTheme.BgSurface,
                BorderBrush = UiTheme.BorderLight,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 6, 16, 6)
            };
            DockPanel.SetDock(footerBar, Dock.Bottom);
            Grid footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _statusFooter = new TextBlock { Visibility = Visibility.Collapsed, FontSize = 11.5, Foreground = UiTheme.TextMuted, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_statusFooter, 0);
            footerGrid.Children.Add(_statusFooter);

            footerBar.Child = footerGrid;
            // Footer bar not added: its only visible control (speed limit)
            // moved to the side strip; the status text stays hidden.

            // RIGHT SIDEBAR (Dock.Left in RTL)
            Border sidebar = new Border
            {
                Width = 225,
                Background = UiTheme.BgSidebar,
                BorderBrush = UiTheme.BorderLight,
                BorderThickness = new Thickness(0, 0, 1, 0)
            };
            DockPanel.SetDock(sidebar, Dock.Left);
            ScrollViewer sideScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel navStack = new StackPanel { Margin = new Thickness(10, 12, 10, 12) };

            StackPanel statusItems = AddNavSection(navStack, "status", Loc.T("الحالة", "Status"));
            AddNavItem(statusItems, NavFilterKind.Status, "all", Loc.T("كل التنزيلات", "All downloads"));
            AddNavItem(statusItems, NavFilterKind.Status, "downloading", Loc.T("قيد التنزيل", "Downloading"));
            AddNavItem(statusItems, NavFilterKind.Status, "queued", Loc.T("قائمة الانتظار", "Queue"));
            AddNavItem(statusItems, NavFilterKind.Status, "paused", Loc.T("متوقف مؤقتًا", "Paused"));
            AddNavItem(statusItems, NavFilterKind.Status, "completed", Loc.T("مكتمل", "Completed"));
            AddNavItem(statusItems, NavFilterKind.Status, "failed", Loc.T("فشل / ملغي", "Failed / cancelled"));

            StackPanel queueItems = AddNavSection(navStack, "queues", Loc.T("القوائم", "Queues"));
            List<QueueDefinition> queues = _queue.GetQueuesSnapshot();
            for (int i = 0; i < queues.Count; i++)
            {
                AddNavItem(queueItems, NavFilterKind.Queue, queues[i].Id, Loc.QueueNameDisplay(queues[i]) + (queues[i].ScheduleEnabled ? " ⏰" : ""));
            }

            StackPanel categoryItems = AddNavSection(navStack, "categories", Loc.T("التصنيفات", "Categories"));
            for (int i = 0; i < Formatters.AllCategories.Length; i++)
            {
                AddNavItem(categoryItems, NavFilterKind.Category, Formatters.AllCategories[i], Loc.CategoryDisplay(Formatters.AllCategories[i]));
            }

            sideScroll.Content = navStack;
            sidebar.Child = sideScroll;
            root.Children.Add(sidebar);

            // MAIN AREA
            DockPanel mainArea = new DockPanel { Margin = new Thickness(18, 14, 18, 10), LastChildFill = true };

            Grid toolbar = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            DockPanel.SetDock(toolbar, Dock.Top);

            // Same SH-style double-outline heavy gold as the header;
            // Arabic heading in elegant Arabic display, same treatment.
            _sectionTitle = UiTheme.CreateWordmark(_currentNav.Title, Loc.IsArabic ? 38 : 22, Loc.IsArabic, UiTheme.BgApp);
            // Eye of Horus (his artwork, gold, transparent) beside the
            // downloads heading; RTL mirrors it beside the Arabic title.
            StackPanel sectionHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            try
            {
                string eyePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", UiTheme.IsDarkMode ? "eye-of-horus-dark.png" : "eye-of-horus-light.png");
                sectionHead.Children.Add(new System.Windows.Controls.Image
                {
                    Source = UiTheme.LoadCachedImage(eyePath),
                    Width = 38,
                    Height = 35,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    // Arabic: spacious gap from the Eye — he asked
                    // to move it further still («ابعدها كمان عن عين
                    // حورس», 2026-12-25), word shifted left 128 via title margin, Eye anchored unmoved.
                    Margin = Loc.IsArabic ? new Thickness(0) : new Thickness(0, 0, 12, 0)
                });
            }
            catch { }
            // Only the WORD moves left, Eye stays anchored at its
            // original fixed position («انت ليه حركت عين حورس»):
            // right margin on the title pushes it away from Eye.
            if (Loc.IsArabic)
            {
                _sectionTitle.Margin = new Thickness(0, 0, 128, 0);
                // Margin alone did not open a visible gap on his
                // screen (word still touched the Eye curl in his
                // 2026-12-25 photo): shift the WORD itself left,
                // Eye untouched («حركها حته بسيطه شمال ومتحركش
                // عين حورس»). RTL parent mirrors X, so +34
                // renders as a physical shift LEFT.
                _sectionTitle.RenderTransform = new System.Windows.Media.TranslateTransform(34, 0);
            }
            sectionHead.Children.Add(_sectionTitle);
            Grid.SetColumn(sectionHead, 0);
            toolbar.Children.Add(sectionHead);

            StackPanel toolsRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _clearHistoryBtn = UiTheme.CreateSmallButton(Loc.T("مسح السجل", "Clear history"), UiTheme.BgSurface, UiTheme.TextMuted, UiTheme.BorderLight, OnClearHistory);
            _clearHistoryBtn.ToolTip = Loc.T("يزيل السجلات من القائمة فقط دون حذف ملفاتك", "Removes records from the list only, without deleting your files");
            _clearHistoryBtn.Margin = new Thickness(0, 0, 8, 0);
            toolsRight.Children.Add(_clearHistoryBtn);

            // Date filter (his order 2026-12-25): Today / Yesterday /
            // Last week / Last month / Last year, beside the sort box.
            // "All" first so the filter can be cleared. Eye/word/falcon
            // untouched; session-only like the sort choice.
            ComboBox dateBox = UiTheme.CreateComboBox();
            _dateBox = dateBox;
            dateBox.Width = 104;
            dateBox.Margin = new Thickness(0, 0, 8, 0);
            dateBox.ToolTip = Loc.T("فلترة حسب تاريخ التنزيل", "Filter by download date");
            dateBox.Items.Add(new ComboBoxItem { Content = Loc.T("الكل", "All"), Tag = DateFilterMode.All });
            dateBox.Items.Add(new ComboBoxItem { Content = Loc.T("اليوم", "Today"), Tag = DateFilterMode.Today });
            dateBox.Items.Add(new ComboBoxItem { Content = Loc.T("أمس", "Yesterday"), Tag = DateFilterMode.Yesterday });
            dateBox.Items.Add(new ComboBoxItem { Content = Loc.T("الأسبوع الماضي", "Last week"), Tag = DateFilterMode.LastWeek });
            dateBox.Items.Add(new ComboBoxItem { Content = Loc.T("الشهر الماضي", "Last month"), Tag = DateFilterMode.LastMonth });
            dateBox.Items.Add(new ComboBoxItem { Content = Loc.T("العام الماضي", "Last year"), Tag = DateFilterMode.LastYear });
            dateBox.SelectedIndex = (int)_dateFilter;
            dateBox.SelectionChanged += delegate
            {
                if (_syncingUi) return;
                ComboBoxItem cbi = dateBox.SelectedItem as ComboBoxItem;
                if (cbi != null && cbi.Tag is DateFilterMode) { _dateFilter = (DateFilterMode)cbi.Tag; RenderItems(); }
            };
            toolsRight.Children.Add(dateBox);

            ComboBox sortBox = UiTheme.CreateComboBox();
            _sortBox = sortBox;
            sortBox.Width = 112;
            sortBox.Margin = new Thickness(0, 0, 8, 0);
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الأحدث أولًا", "Newest first"), Tag = SortMode.Newest });
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الأقدم أولًا", "Oldest first"), Tag = SortMode.Oldest });
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الاسم (أ-ي)", "Name (A-Z)"), Tag = SortMode.NameAsc });
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الأكبر حجمًا", "Largest size"), Tag = SortMode.SizeDesc });
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الأعلى تقدمًا", "Highest progress"), Tag = SortMode.ProgressDesc });
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الأولوية", "Priority"), Tag = SortMode.PriorityDesc });
            sortBox.Items.Add(new ComboBoxItem { Content = Loc.T("الحالة", "Status"), Tag = SortMode.Status });
            sortBox.SelectedIndex = (int)_sortMode;
            sortBox.SelectionChanged += delegate
            {
                if (_syncingUi) return;
                ComboBoxItem cbi = sortBox.SelectedItem as ComboBoxItem;
                if (cbi != null && cbi.Tag is SortMode) { _sortMode = (SortMode)cbi.Tag; RenderItems(); }
            };
            toolsRight.Children.Add(sortBox);

            Border searchWrap = new Border { Background = UiTheme.InputBrush(), BorderBrush = UiTheme.InputBorderBrush(), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
            Grid searchGrid = new Grid();
            _searchBox = UiTheme.CreateTextBox(false);
            _searchBox.Width = 132;
            _searchBox.BorderThickness = new Thickness(0);
            _searchBox.Background = Brushes.Transparent;
            TextBlock ph = new TextBlock { Text = Loc.T("بحث بالاسم أو الرابط أو التصنيف...", "Search by name, link or category..."), Foreground = UiTheme.TextSubtle, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), IsHitTestVisible = false };
            _searchBox.TextChanged += delegate
            {
                ph.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
                if (_syncingUi) { _searchQuery = (_searchBox.Text ?? "").Trim(); return; }
                // Debounce: one render after typing pauses, not per key.
                if (_searchTimer == null)
                {
                    _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
                    _searchTimer.Tick += delegate
                    {
                        _searchTimer.Stop();
                        _searchQuery = (_searchBox.Text ?? "").Trim();
                        RenderItems();
                    };
                }
                _searchTimer.Stop();
                _searchTimer.Start();
            };
            searchGrid.Children.Add(ph);
            searchGrid.Children.Add(_searchBox);
            searchWrap.Child = searchGrid;
            toolsRight.Children.Add(searchWrap);

            Grid.SetColumn(toolsRight, 2);
            toolbar.Children.Add(toolsRight);
            // His order 2026-12-25 (screenshot 1010.png, red frame):
            // the header row (Eye + ALL DOWNLOADS + All + Newest first
            // + Search) gets its OWN gold rectangular frame alone.
            Border headerFrame = new Border
            {
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(8),
                Background = UiTheme.BgApp,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            toolbar.Margin = new Thickness(0);
            headerFrame.Child = toolbar;
            DockPanel.SetDock(headerFrame, Dock.Top);
            mainArea.Children.Add(headerFrame);

            // Virtualized downloads list: only visible cards are laid
            // out/rendered (48 cards in a plain StackPanel cost ~200ms
            // of layout on every command). Same look: transparent,
            // no selection, cards stretch full width.
            _listPanel = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_listPanel, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(_listPanel, ScrollBarVisibility.Auto);
            ScrollViewer.SetCanContentScroll(_listPanel, true);
            VirtualizingPanel.SetIsVirtualizing(_listPanel, true);
            VirtualizingPanel.SetVirtualizationMode(_listPanel, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_listPanel, ScrollUnit.Pixel);
            Style itemStyle = new Style(typeof(ListBoxItem));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(Control.MarginProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(UIElement.FocusableProperty, false));
            itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            ControlTemplate itemTpl = new ControlTemplate(typeof(ListBoxItem));
            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            itemTpl.VisualTree = presenter;
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, itemTpl));
            _listPanel.ItemContainerStyle = itemStyle;
            Grid sc = new Grid();
            sc.Children.Add(_listPanel);

            _emptyStateCard = new Border { Background = UiTheme.Translucent(UiTheme.BgSurface, 0xE0), BorderBrush = UiTheme.BorderLight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(32, 46, 32, 46), Margin = new Thickness(0, 14, 0, 0) };
            StackPanel es = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            es.Children.Add(UiTheme.CreateAppLogo(46));
            _emptyStateTitle = new TextBlock { Text = Loc.T("لا توجد تنزيلات هنا حاليًا", "No downloads here yet"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 5) };
            _emptyStateSub = new TextBlock { Text = Loc.T("انقر «+ تنزيل جديد» (Ctrl+N) أو «استيراد جماعي» (Ctrl+B).", "Press \"+ New download\" (Ctrl+N) or \"Batch import\" (Ctrl+B)."), FontSize = 12.5, Foreground = UiTheme.TextMuted, HorizontalAlignment = HorizontalAlignment.Center };
            es.Children.Add(_emptyStateTitle);
            es.Children.Add(_emptyStateSub);
            Button ea = UiTheme.CreateButton(Loc.T("+ إضافة تنزيل جديد", "+ Add new download"), true, delegate { OpenAddDialog(null); });
            ea.Margin = new Thickness(0, 16, 0, 0);
            ea.HorizontalAlignment = HorizontalAlignment.Center;
            es.Children.Add(ea);
            _emptyStateCard.Child = es;
            sc.Children.Add(_emptyStateCard);

            // His order 2026-12-25 (screenshot 1010.png, yellow frame):
            // pharaonic background confined EXACTLY to the downloads
            // cards area only (not header row/sidebar/rail), inside its
            // own gold frame surrounding it on both sides, top and
            // bottom; cards squeezed inward by the frame padding.
            Border downloadsFrame = new Border
            {
                Background = UiTheme.AppBackgroundBrush(),
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Child = sc
            };
            mainArea.Children.Add(downloadsFrame);
            root.Children.Add(mainArea);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);

            HighlightSelectedNav();
            _uiCache[UiVariantKey()] = new UiVariant
            {
                Root = root,
                ListPanel = _listPanel,
                SectionTitle = _sectionTitle,
                SummaryStats = _summaryStats,
                EmptyTitle = _emptyStateTitle,
                EmptySub = _emptyStateSub,
                EmptyCard = _emptyStateCard,
                ClearHistoryBtn = _clearHistoryBtn,
                PauseAllBtn = _pauseAllBtn,
                ResumeAllBtn = _resumeAllBtn,
                SearchBox = _searchBox,
                QuickUrl = _quickUrl,
                DateBox = _dateBox,
                SortBox = _sortBox,
                StatusFooter = _statusFooter,
                NavItems = new List<Tuple<NavSelection, Button, TextBlock>>(_navItems),
                Signature = _lastRenderSignature
            };
        }

        // Section heading with its own gold arrow: collapses/expands only
        // the items under this heading. State remembered in settings.
        private StackPanel AddNavSection(StackPanel parent, string key, string text)
        {
            StackPanel items = new StackPanel();
            string collapsedCsv = _queue.GetSettings().CollapsedNavSections ?? "";
            bool collapsed = ("," + collapsedCsv + ",").Contains("," + key + ",");
            TextBlock arrow = new TextBlock
            {
                Text = collapsed ? (Loc.IsArabic ? "\u25C2" : "\u25B8") : "\u25BE",
                FontSize = 12,
                Foreground = UiTheme.Primary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid hg = new Grid();
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock title = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.TextSubtle,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(title, 0);
            hg.Children.Add(title);
            Grid.SetColumn(arrow, 1);
            hg.Children.Add(arrow);
            Button header = new Button
            {
                Content = hg,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(10, 10, 10, 4),
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Focusable = false
            };
            ControlTemplate headerTpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory headerBd = new FrameworkElementFactory(typeof(Border));
            headerBd.Name = "hbd";
            headerBd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            headerBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            headerBd.SetValue(Border.PaddingProperty, new Thickness(4, 2, 4, 2));
            headerBd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            headerTpl.VisualTree = headerBd;
            // Same simple subtle hover/pressed as normal nav items: soft
            // themed tint only, never a white/bright flash.
            Trigger headerHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            headerHover.Setters.Add(new Setter(Border.BackgroundProperty, UiTheme.BgSubtle, "hbd"));
            headerTpl.Triggers.Add(headerHover);
            Trigger headerPressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            headerPressed.Setters.Add(new Setter(Border.BackgroundProperty, UiTheme.PrimarySoft, "hbd"));
            headerTpl.Triggers.Add(headerPressed);
            header.Template = headerTpl;
            items.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            header.Click += delegate
            {
                bool nowCollapsed = items.Visibility == Visibility.Visible;
                items.Visibility = nowCollapsed ? Visibility.Collapsed : Visibility.Visible;
                arrow.Text = nowCollapsed ? (Loc.IsArabic ? "\u25C2" : "\u25B8") : "\u25BE";
                AppSettings s = _queue.GetSettings();
                System.Collections.Generic.List<string> keys = new System.Collections.Generic.List<string>(
                    (s.CollapsedNavSections ?? "").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
                if (nowCollapsed) { if (!keys.Contains(key)) keys.Add(key); }
                else keys.Remove(key);
                s.CollapsedNavSections = string.Join(",", keys.ToArray());
                _queue.UpdateSettings(s);
                ClearUiCache();
            };
            parent.Children.Add(header);
            parent.Children.Add(items);
            return items;
        }

        private void AddNavItem(StackPanel parent, NavFilterKind kind, string value, string label)
        {
            Button btn = new Button
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 2),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock nameTxt = new TextBlock { Text = label, FontFamily = UiTheme.MainFont, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(nameTxt, 0);
            g.Children.Add(nameTxt);

            TextBlock countTxt = new TextBlock { Text = "0", FontFamily = UiTheme.MainFont, FontSize = 11, Foreground = UiTheme.TextMuted };
            Border pill = new Border { Background = UiTheme.BgSubtle, CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 1, 6, 1), Child = countTxt, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pill, 1);
            g.Children.Add(pill);

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory navGrid = new FrameworkElementFactory(typeof(Grid));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            bd.SetValue(Border.PaddingProperty, new Thickness(12, 6, 8, 6));
            bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            navGrid.AppendChild(bd);
            // Win11 navigation accent indicator for the selected item
            FrameworkElementFactory bar = new FrameworkElementFactory(typeof(Border));
            bar.Name = "bar";
            bar.SetValue(Border.WidthProperty, 3.0);
            bar.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
            bar.SetValue(Border.BackgroundProperty, UiTheme.Primary);
            bar.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            bar.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 7, 0, 7));
            bar.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            navGrid.AppendChild(bar);
            tpl.VisualTree = navGrid;
            Trigger navHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            navHover.Setters.Add(new Setter(Border.BackgroundProperty, UiTheme.BgSubtle, "bd"));
            tpl.Triggers.Add(navHover);
            Trigger navActive = new Trigger { Property = FrameworkElement.TagProperty, Value = "active" };
            navActive.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "bar"));
            tpl.Triggers.Add(navActive);
            btn.Template = tpl;
            btn.Content = g;

            NavSelection sel = new NavSelection { Kind = kind, Value = value, Title = label };
            btn.Click += delegate
            {
                _currentNav = sel;
                HighlightSelectedNav();
                RenderItems();
            };

            _navItems.Add(Tuple.Create(sel, btn, countTxt));
            parent.Children.Add(btn);
        }

        private void HighlightSelectedNav()
        {
            for (int i = 0; i < _navItems.Count; i++)
            {
                var tup = _navItems[i];
                bool active = (tup.Item1.Kind == _currentNav.Kind && tup.Item1.Value == _currentNav.Value);
                tup.Item2.Background = active ? UiTheme.PrimarySoft : Brushes.Transparent;
                tup.Item2.Foreground = active ? UiTheme.TextMain : UiTheme.TextMain;
                tup.Item2.Tag = active ? "active" : null;
            }
            _sectionTitle.Text = _currentNav.Title;
            _clearHistoryBtn.Visibility = (_currentNav.Kind == NavFilterKind.Status && (_currentNav.Value == "history" || _currentNav.Value == "completed"))
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void RenderItems()
        {
            List<DownloadItem> all = _queue.GetItemsSnapshot();
            AppSettings s = _queue.GetSettings();
            Dictionary<string, string> queueNames = new Dictionary<string, string>();
            List<QueueDefinition> queues = _queue.GetQueuesSnapshot();
            for (int i = 0; i < queues.Count; i++) queueNames[queues[i].Id] = Loc.QueueNameDisplay(queues[i]);

            int active = 0, queued = 0, paused = 0, completed = 0, failed = 0, history = 0;
            double totalSpeed = 0;
            for (int i = 0; i < all.Count; i++)
            {
                DownloadItem it = all[i];
                if (it.Status == DownloadStatus.Downloading || it.Status == DownloadStatus.Probing || it.Status == DownloadStatus.Merging)
                { active++; totalSpeed += it.SpeedBytesPerSecond; }
                else if (it.Status == DownloadStatus.Queued) queued++;
                else if (it.Status == DownloadStatus.Paused) paused++;
                else if (it.Status == DownloadStatus.Completed) { completed++; history++; }
                else if (it.Status == DownloadStatus.Failed) failed++;
                else if (it.Status == DownloadStatus.Cancelled) { failed++; history++; }
            }

            // Update sidebar counts
            for (int i = 0; i < _navItems.Count; i++)
            {
                var tup = _navItems[i];
                int c = 0;
                if (tup.Item1.Kind == NavFilterKind.Status)
                {
                    if (tup.Item1.Value == "all") c = all.Count;
                    else if (tup.Item1.Value == "downloading") c = active;
                    else if (tup.Item1.Value == "queued") c = queued;
                    else if (tup.Item1.Value == "paused") c = paused;
                    else if (tup.Item1.Value == "completed") c = completed;
                    else if (tup.Item1.Value == "failed") c = failed;
                    else if (tup.Item1.Value == "history") c = history;
                }
                else if (tup.Item1.Kind == NavFilterKind.Queue)
                {
                    for (int j = 0; j < all.Count; j++) if (all[j].QueueId == tup.Item1.Value) c++;
                }
                else if (tup.Item1.Kind == NavFilterKind.Category)
                {
                    for (int j = 0; j < all.Count; j++) if (all[j].Category == tup.Item1.Value) c++;
                }
                tup.Item3.Text = c.ToString();
            }

            if (active > 0)
            {
                _summaryStats.Text = string.Format(Loc.T("نشط: {0}  •  السرعة الكلية: {1}{2}", "Active: {0}  •  Total speed: {1}{2}"),
                    active, Formatters.FormatSpeed(totalSpeed),
                    s.GlobalSpeedLimitKBps > 0 ? Loc.T(" (محددة: ", " (selected: ") + s.GlobalSpeedLimitKBps + " KB/s)" : "");
                _summaryStats.Foreground = UiTheme.Primary;
            }
            else
            {
                _summaryStats.Text = string.Format(Loc.T("في الانتظار: {0}  •  مكتمل: {1}  •  مراقبة الحافظة: {2}", "Queued: {0}  •  Completed: {1}  •  Clipboard monitoring: {2}"),
                    queued, completed, s.ClipboardMonitoringEnabled ? Loc.T("مفعلة", "Enabled") : Loc.T("متوقفة", "Paused"));
                _summaryStats.Foreground = UiTheme.TextMuted;
            }

            _pauseAllBtn.IsEnabled = active > 0;
            _resumeAllBtn.IsEnabled = queued > 0;

            IEnumerable<DownloadItem> filtered = all.Where(delegate(DownloadItem x)
            {
                if (_currentNav.Kind == NavFilterKind.Status)
                {
                    if (_currentNav.Value == "downloading")
                        return x.Status == DownloadStatus.Downloading || x.Status == DownloadStatus.Probing || x.Status == DownloadStatus.Merging;
                    if (_currentNav.Value == "queued") return x.Status == DownloadStatus.Queued;
                    if (_currentNav.Value == "paused") return x.Status == DownloadStatus.Paused;
                    if (_currentNav.Value == "completed") return x.Status == DownloadStatus.Completed;
                    if (_currentNav.Value == "failed") return x.Status == DownloadStatus.Failed || x.Status == DownloadStatus.Cancelled;
                    if (_currentNav.Value == "history") return x.Status == DownloadStatus.Completed || x.Status == DownloadStatus.Cancelled;
                    return true;
                }
                if (_currentNav.Kind == NavFilterKind.Queue) return x.QueueId == _currentNav.Value;
                if (_currentNav.Kind == NavFilterKind.Category) return x.Category == _currentNav.Value;
                return true;
            });

            if (_dateFilter != DateFilterMode.All)
            {
                DateTime today = DateTime.Today;
                filtered = filtered.Where(delegate(DownloadItem x)
                {
                    DateTime d = x.CreatedAt.Date;
                    switch (_dateFilter)
                    {
                        case DateFilterMode.Today: return d == today;
                        case DateFilterMode.Yesterday: return d == today.AddDays(-1);
                        case DateFilterMode.LastWeek: return d >= today.AddDays(-6) && d <= today;
                        case DateFilterMode.LastMonth: return d >= today.AddDays(-29) && d <= today;
                        case DateFilterMode.LastYear: return d >= today.AddDays(-364) && d <= today;
                        default: return true;
                    }
                });
            }

            if (!string.IsNullOrWhiteSpace(_searchQuery))
            {
                string q = _searchQuery;
                filtered = filtered.Where(delegate(DownloadItem x)
                {
                    return (x.FileName != null && x.FileName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                           (x.Url != null && x.Url.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                           (x.Category != null && x.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                });
            }

            List<DownloadItem> sorted = ApplySort(filtered).ToList();

            // Fast path: same cards, only progress changed -> update bars/text in place
            System.Text.StringBuilder sig = new System.Text.StringBuilder();
            sig.Append(_currentNav.Kind).Append(_currentNav.Value).Append(_sortMode).Append(_dateFilter).Append(_searchQuery);
            for (int i = 0; i < sorted.Count; i++)
                sig.Append('|').Append(sorted[i].Id).Append(':').Append((int)sorted[i].Status).Append(':').Append(sorted[i].FileName);
            string signature = sig.ToString();
            if (signature == _lastRenderSignature && _listPanel.Items.Count == sorted.Count && sorted.Count > 0)
            {
                for (int i = 0; i < sorted.Count; i++)
                {
                    DownloadItem it = sorted[i];
                    Grid fg;
                    if (_barById.TryGetValue(UiVariantKey() + "|" + it.Id, out fg) && fg.ColumnDefinitions.Count >= 1)
                    {
                        double ratio = Math.Max(0.001, Math.Min(0.999, it.ProgressPercent / 100.0));
                        fg.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
                        if (fg.ColumnDefinitions.Count > 1)
                            fg.ColumnDefinitions[1].Width = new GridLength(1 - ratio, GridUnitType.Star);
                    }
                    TextBlock metaTb;
                    if (_metaById.TryGetValue(UiVariantKey() + "|" + it.Id, out metaTb))
                    {
                        List<string> m = new List<string>();
                        m.Add(it.TotalBytes >= 0
                            ? string.Format(Loc.T("{0} من {1} ({2:0.0}%)", "{0} of {1} ({2:0.0}%)"), Formatters.FormatBytes(it.DownloadedBytes), Formatters.FormatBytes(it.TotalBytes), it.ProgressPercent)
                            : Formatters.FormatBytes(it.DownloadedBytes));
                        if (it.Status == DownloadStatus.Downloading)
                        {
                            m.Add(Loc.T("السرعة: ", "Speed: ") + Formatters.FormatSpeed(it.SpeedBytesPerSecond));
                            m.Add(Loc.T("المتبقي: ", "Remaining: ") + Formatters.FormatEta(it.EtaSeconds));
                        }
                        metaTb.Text = string.Join("  \u2022  ", m);
                    }
                }
                return;
            }
            _lastRenderSignature = signature;
            UiVariant curVar;
            if (_uiCache.TryGetValue(UiVariantKey(), out curVar)) curVar.Signature = signature;

            _listPanel.Items.Clear();
            if (sorted.Count == 0)
            {
                _emptyStateCard.Visibility = Visibility.Visible;
                _emptyStateTitle.Text = !string.IsNullOrWhiteSpace(_searchQuery)
                    ? Loc.T("لا توجد نتائج مطابقة للبحث", "No results match your search")
                    : (_dateFilter != DateFilterMode.All
                        ? Loc.T("لا توجد تنزيلات في هذه الفترة", "No downloads in this period")
                        : Loc.T("لا توجد تنزيلات في هذا القسم", "No downloads in this section"));
            }
            else
            {
                _emptyStateCard.Visibility = Visibility.Collapsed;
                for (int i = 0; i < sorted.Count; i++)
                {
                    string qName = queueNames.ContainsKey(sorted[i].QueueId) ? queueNames[sorted[i].QueueId] : Loc.T("رئيسية", "Main");
                    _listPanel.Items.Add(GetOrBuildCard(sorted[i], qName, i, sorted.Count));
                }
            }

            _statusFooter.Text = string.Format(
                Loc.T("الإجمالي: {0}  |  نشط: {1}  |  انتظار: {2}  |  مكتمل: {3}  |  تقسيم ديناميكي: {4}", "Total: {0}  |  Active: {1}  |  Queued: {2}  |  Completed: {3}  |  Dynamic split: {4}"),
                all.Count, active, queued, completed, s.DynamicSplittingEnabled ? Loc.T("مفعل", "Enabled") : Loc.T("متوقف", "Stopped"));
        }

        private IEnumerable<DownloadItem> ApplySort(IEnumerable<DownloadItem> items)
        {
            switch (_sortMode)
            {
                case SortMode.Oldest:
                    return items.OrderBy(delegate(DownloadItem x) { return x.CreatedAt; });
                case SortMode.NameAsc:
                    return items.OrderBy(delegate(DownloadItem x) { return x.FileName ?? ""; });
                case SortMode.SizeDesc:
                    return items.OrderByDescending(delegate(DownloadItem x) { return x.TotalBytes; });
                case SortMode.ProgressDesc:
                    return items.OrderByDescending(delegate(DownloadItem x) { return x.ProgressPercent; });
                case SortMode.PriorityDesc:
                    return items.OrderByDescending(delegate(DownloadItem x) { return (int)x.Priority; }).ThenBy(delegate(DownloadItem x) { return x.QueueOrder; });
                case SortMode.Status:
                    return items.OrderBy(delegate(DownloadItem x) { return (int)x.Status; });
                default:
                    return items.OrderByDescending(delegate(DownloadItem x) { return x.CreatedAt; });
            }
        }

        private Border GetOrBuildCard(DownloadItem item, string queueName, int idx, int total)
        {
            string key = UiVariantKey() + "|" + item.Id + "|" + (int)item.Status + "|" +
                (item.FileName ?? "") + "|" + queueName + "|" + (int)item.Priority + "|" +
                (item.Category ?? "") + "|" + item.ActiveSegmentCount + "|" + item.DynamicSplitCount + "|" +
                item.RetryCount + "|" + (int)item.ChecksumResult + "|" + (int)item.DefenderResult + "|" +
                (item.StatusMessage ?? "");
            Border card;
            // A cached card still parented to a discarded list panel
            // can never be re-added to the current one; rebuild it
            // instead of throwing and emptying the downloads area.
            if (_cardCache.TryGetValue(key, out card) && card.Parent != null)
            {
                _cardCache.Remove(key);
                card = null;
            }
            if (card != null)
            {
                // Refresh live progress/meta on the reused card.
                Grid fg;
                if (_barById.TryGetValue(UiVariantKey() + "|" + item.Id, out fg) && fg.ColumnDefinitions.Count >= 1)
                {
                    double ratio = Math.Max(0.001, Math.Min(0.999, item.ProgressPercent / 100.0));
                    fg.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
                    if (fg.ColumnDefinitions.Count > 1)
                        fg.ColumnDefinitions[1].Width = new GridLength(1 - ratio, GridUnitType.Star);
                }
                return card;
            }
            card = BuildDownloadCard(item, queueName, idx, total);
            if (_cardCache.Count > 600) _cardCache.Clear();
            _cardCache[key] = card;
            return card;
        }

        private Border BuildDownloadCard(DownloadItem item, string queueName, int idx, int total)
        {
            Border card = new Border
            {
                Background = UiTheme.Translucent(UiTheme.BgSurface, 0xE0),
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 8)
            };

            Grid outer = new Grid();
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border iconBadge = UiTheme.CreateFileTypeBadge(item.FileName);
            iconBadge.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(iconBadge, 0);
            outer.Children.Add(iconBadge);

            StackPanel mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            // Title + Badges
            WrapPanel titleRow = new WrapPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = item.FileName ?? Loc.T("ملف", "File"),
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.TextMain,
                Margin = new Thickness(0, 0, 8, 2),
                VerticalAlignment = VerticalAlignment.Center
            });

            AddBadgeWithGap(titleRow, Formatters.StatusToArabic(item.Status), UiTheme.GetStatusBg(item.Status), UiTheme.GetStatusFg(item.Status));
            if (item.Priority == DownloadPriority.High) AddBadgeWithGap(titleRow, Loc.T("أولوية عالية", "High priority"), UiTheme.RedSoft, UiTheme.Red);
            else if (item.Priority == DownloadPriority.Low) AddBadgeWithGap(titleRow, Loc.T("أولوية منخفضة", "Low priority"), UiTheme.BgSubtle, UiTheme.TextMuted);

            AddBadgeWithGap(titleRow, Loc.CategoryDisplay(item.Category ?? "أخرى"), UiTheme.BgSubtle, UiTheme.TextMuted);
            AddBadgeWithGap(titleRow, queueName, UiTheme.BgSubtle, UiTheme.TextSubtle);

            if (item.UsedSegmentedMode && item.ActiveSegmentCount > 1)
            {
                string segTxt = item.DynamicSplitCount > 0
                    ? string.Format(Loc.T("{0} أجزاء • ذكي {1}x", "{0} segments • smart {1}x"), item.ActiveSegmentCount, item.DynamicSplitCount)
                    : string.Format(Loc.T("مقسم • {0}", "Segmented • {0}"), item.ActiveSegmentCount);
                AddBadgeWithGap(titleRow, segTxt, UiTheme.PrimarySoft, UiTheme.Primary);
            }
            if (item.RetryCount > 0) AddBadgeWithGap(titleRow, Loc.T("إعادة: ", "Retry: ") + item.RetryCount, UiTheme.AmberSoft, UiTheme.Amber);
            if (item.ChecksumResult == ChecksumStatus.Matched) AddBadgeWithGap(titleRow, "SHA-256 ✓", UiTheme.GreenSoft, UiTheme.Green);
            else if (item.ChecksumResult == ChecksumStatus.Mismatch) AddBadgeWithGap(titleRow, "SHA-256 ✕", UiTheme.RedSoft, UiTheme.Red);
            if (item.DefenderResult == DefenderScanStatus.Clean) AddBadgeWithGap(titleRow, "Defender ✓", UiTheme.GreenSoft, UiTheme.Green);
            else if (item.DefenderResult == DefenderScanStatus.ThreatDetected) AddBadgeWithGap(titleRow, Loc.T("Defender تهديد!", "Defender: threat!"), UiTheme.RedSoft, UiTheme.Red);

            mid.Children.Add(titleRow);

            mid.Children.Add(new TextBlock
            {
                Text = item.Url,
                FlowDirection = FlowDirection.LeftToRight,
                TextAlignment = TextAlignment.Right,
                FontSize = 11,
                Foreground = UiTheme.TextSubtle,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 6)
            });

            if (item.Status != DownloadStatus.Cancelled)
            {
                Grid barHost = new Grid { Height = 7, Margin = new Thickness(0, 0, 0, 3) };
                barHost.Children.Add(new Border { Background = UiTheme.BgSubtle, CornerRadius = new CornerRadius(3.5) });
                double ratio = Math.Max(0, Math.Min(1, item.ProgressPercent / 100.0));
                if (true)
                {
                    Grid fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, ratio), GridUnitType.Star) });
                    if (ratio < 0.999) fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
                    Border fill = new Border
                    {
                        CornerRadius = new CornerRadius(3.5),
                        Background = item.Status == DownloadStatus.Completed ? UiTheme.Green
                            : (item.Status == DownloadStatus.Paused ? UiTheme.Amber
                            : (item.Status == DownloadStatus.Failed ? UiTheme.Red : UiTheme.Primary))
                    };
                    Grid.SetColumn(fill, 0);
                    fg.Children.Add(fill);
                    barHost.Children.Add(fg);
                    _barById[UiVariantKey() + "|" + item.Id] = fg;
                }
                mid.Children.Add(barHost);

                // Multi-segment mini strip (sorted by StartByte so dynamic splits visually align!)
                if (item.UsedSegmentedMode && item.Segments != null && item.Segments.Count > 1 && item.Status != DownloadStatus.Completed)
                {
                    List<SegmentState> ordered = item.Segments.OrderBy(delegate(SegmentState s) { return s.StartByte; }).ToList();
                    Grid strip = new Grid { Height = 4, Margin = new Thickness(0, 0, 0, 4) };
                    for (int si = 0; si < ordered.Count; si++)
                    {
                        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        SegmentState seg = ordered[si];
                        Border st = new Border { Background = UiTheme.SlateSoft, CornerRadius = new CornerRadius(2), Margin = new Thickness(si == 0 ? 0 : 2, 0, 0, 0) };
                        double sr = seg.ProgressRatio;
                        if (sr > 0.005)
                        {
                            Grid sg = new Grid();
                            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(sr, GridUnitType.Star) });
                            if (sr < 0.999) sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - sr, GridUnitType.Star) });
                            Border sf = new Border { CornerRadius = new CornerRadius(2), Background = seg.Completed ? UiTheme.Green : (item.Status == DownloadStatus.Paused ? UiTheme.Amber : UiTheme.PrimaryHover) };
                            Grid.SetColumn(sf, 0);
                            sg.Children.Add(sf);
                            st.Child = sg;
                        }
                        Grid.SetColumn(st, si);
                        strip.Children.Add(st);
                    }
                    mid.Children.Add(strip);
                }
            }

            List<string> meta = new List<string>();
            meta.Add(item.TotalBytes >= 0
                ? string.Format(Loc.T("{0} من {1} ({2:0.0}%)", "{0} of {1} ({2:0.0}%)"), Formatters.FormatBytes(item.DownloadedBytes), Formatters.FormatBytes(item.TotalBytes), item.ProgressPercent)
                : Formatters.FormatBytes(item.DownloadedBytes));
            if (item.Status == DownloadStatus.Downloading)
            {
                meta.Add(Loc.T("السرعة: ", "Speed: ") + Formatters.FormatSpeed(item.SpeedBytesPerSecond));
                meta.Add(Loc.T("المتبقي: ", "Remaining: ") + Formatters.FormatEta(item.EtaSeconds));
            }
            else if (item.Status != DownloadStatus.Completed && !string.IsNullOrWhiteSpace(item.StatusMessage))
            {
                meta.Add(item.StatusMessage);
            }

            TextBlock metaBlock = new TextBlock
            {
                Text = string.Join("  •  ", meta),
                FontSize = 11.5,
                Foreground = item.Status == DownloadStatus.Failed ? UiTheme.Red : UiTheme.TextMuted,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            _metaById[UiVariantKey() + "|" + item.Id] = metaBlock;

            // Date/time on the opposite side of the size/percentage line.
            // Grid follows flow direction: col 0 = percentage side (left EN / right AR),
            // col 1 = opposite side (right EN / left AR).
            Grid metaRow = new Grid();
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(metaBlock, 0);
            metaRow.Children.Add(metaBlock);
            TextBlock dateBlock = new TextBlock
            {
                Text = Formatters.FormatDownloadDateTime(item.CreatedAt),
                FontSize = 11.5,
                Foreground = UiTheme.TextMuted,
                Margin = Loc.IsArabic ? new Thickness(0, 0, 12, 0) : new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            };
            Grid.SetColumn(dateBlock, 1);
            metaRow.Children.Add(dateBlock);
            mid.Children.Add(metaRow);

            Grid.SetColumn(mid, 1);
            outer.Children.Add(mid);

            // Actions
            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            string id = item.Id;

            if (item.Status == DownloadStatus.Downloading || item.Status == DownloadStatus.Probing || item.Status == DownloadStatus.Merging)
            {
                AddActionBtn(actions, Loc.T("إيقاف", "Pause"), UiTheme.AmberSoft, UiTheme.Amber, delegate { _queue.PauseItem(id); RenderItems(); });
                AddActionBtn(actions, Loc.T("إلغاء", "Cancel"), UiTheme.RedSoft, UiTheme.Red, delegate { _queue.CancelItem(id); RenderItems(); });
            }
            else if (item.Status == DownloadStatus.Paused)
            {
                AddActionBtn(actions, Loc.T("استكمال", "Resume"), UiTheme.Primary, UiTheme.PrimaryText, delegate { _queue.StartItem(id, true); });
                AddActionBtn(actions, Loc.T("تحديث رابط", "Update link"), UiTheme.BgSubtle, UiTheme.TextMain, delegate { OpenRefreshUrl(item); });
                AddActionBtn(actions, Loc.T("إلغاء", "Cancel"), UiTheme.RedSoft, UiTheme.Red, delegate { _queue.CancelItem(id); RenderItems(); });
            }
            else if (item.Status == DownloadStatus.Queued)
            {
                AddActionBtn(actions, Loc.T("ابدأ", "Start"), UiTheme.Primary, UiTheme.PrimaryText, delegate { _queue.StartItem(id, true); });
                AddActionBtn(actions, Loc.T("إلغاء", "Cancel"), UiTheme.RedSoft, UiTheme.Red, delegate { _queue.CancelItem(id); RenderItems(); });
            }
            else if (item.Status == DownloadStatus.Completed)
            {
                AddActionBtn(actions, Loc.T("فتح", "Open"), UiTheme.BgSurface, UiTheme.TextMain, delegate { OpenFileForItem(item); });
                AddActionBtn(actions, "📁", UiTheme.PrimarySoft, UiTheme.Primary, delegate { OpenFolderForItem(item); });
                AddActionBtn(actions, "🗑", UiTheme.BgSubtle, UiTheme.TextMuted, delegate { _queue.RemoveFromListOnly(id); });
            }
            else
            {
                AddActionBtn(actions, Loc.T("إعادة", "Retry"), UiTheme.Primary, UiTheme.PrimaryText, delegate { _queue.StartItem(id, true); });
                if (item.Status == DownloadStatus.Failed)
                    AddActionBtn(actions, Loc.T("تحديث رابط", "Update link"), UiTheme.BgSubtle, UiTheme.TextMain, delegate { OpenRefreshUrl(item); });
                AddActionBtn(actions, "🗑", UiTheme.BgSubtle, UiTheme.TextMuted, delegate { _queue.RemoveFromListOnly(id); });
            }

            Button moreBtn = UiTheme.CreateSmallButton("⋮", UiTheme.BgSubtle, UiTheme.TextMain, UiTheme.BorderLight, null);
            moreBtn.Click += delegate { OpenItemContextMenu(moreBtn, item); };
            actions.Children.Add(moreBtn);

            Grid.SetColumn(actions, 2);
            outer.Children.Add(actions);

            card.Child = outer;
            return card;
        }

        private void AddBadgeWithGap(WrapPanel panel, string text, Brush bg, Brush fg)
        {
            Border b = UiTheme.CreateBadge(text, bg, fg);
            b.Margin = new Thickness(0, 0, 5, 2);
            panel.Children.Add(b);
        }

        private void AddActionBtn(StackPanel panel, string text, Brush bg, Brush fg, RoutedEventHandler onClick)
        {
            Button b = UiTheme.CreateSmallButton(text, bg, fg, bg == UiTheme.BgSurface ? UiTheme.BorderLight : bg, onClick);
            b.Margin = new Thickness(0, 0, 5, 0);
            panel.Children.Add(b);
        }

        private void OpenItemContextMenu(Button anchor, DownloadItem item)
        {
            ContextMenu cm = new ContextMenu { FlowDirection = Loc.Direction };

            MenuItem details = new MenuItem { Header = Loc.T("التفاصيل / SHA-256 / Defender", "Details / SHA-256 / Defender") };
            details.Click += delegate { new ItemDetailsWindow(this, _queue, item).ShowDialog(); _dirty = true; RenderItems(); };
            cm.Items.Add(details);

            if (item.Status == DownloadStatus.Paused || item.Status == DownloadStatus.Failed)
            {
                MenuItem refresh = new MenuItem { Header = Loc.T("تحديث الرابط (استكمال رابط منتهي)", "Update link (resume an expired link)") };
                refresh.Click += delegate { OpenRefreshUrl(item); };
                cm.Items.Add(refresh);
            }

            MenuItem copyUrl = new MenuItem { Header = Loc.T("نسخ الرابط", "Copy link") };
            copyUrl.Click += delegate { try { Clipboard.SetText(item.Url); } catch { } };
            cm.Items.Add(copyUrl);

            if (!string.IsNullOrEmpty(item.ActualSha256))
            {
                MenuItem copySha = new MenuItem { Header = Loc.T("نسخ بصمة SHA-256", "Copy SHA-256 hash") };
                string sha = item.ActualSha256;
                copySha.Click += delegate { try { Clipboard.SetText(sha); } catch { } };
                cm.Items.Add(copySha);
            }

            MenuItem speedMenu = new MenuItem { Header = Loc.T("حد سرعة لهذا التنزيل", "Speed limit for this download") };
            int[] speedOpts = new int[] { 0, 128, 256, 512, 1024, 2048, 5120 };
            for (int si = 0; si < speedOpts.Length; si++)
            {
                int lim = speedOpts[si];
                MenuItem so = new MenuItem
                {
                    Header = lim == 0 ? Loc.T("بدون حد", "Unlimited") : (lim >= 1024 ? (lim / 1024) + " MB/s" : lim + " KB/s"),
                    IsChecked = item.SpeedLimitKBps == lim
                };
                so.Click += delegate { _queue.SetItemSpeedLimitKBps(item.Id, lim); };
                speedMenu.Items.Add(so);
            }
            cm.Items.Add(speedMenu);

            MenuItem prioMenu = new MenuItem { Header = Loc.T("تغيير الأولوية", "Change priority") };
            MenuItem pHigh = new MenuItem { Header = Loc.T("عالية", "High") }; pHigh.Click += delegate { _queue.SetItemPriority(item.Id, DownloadPriority.High); };
            MenuItem pNorm = new MenuItem { Header = Loc.T("متوسطة", "Medium") }; pNorm.Click += delegate { _queue.SetItemPriority(item.Id, DownloadPriority.Normal); };
            MenuItem pLow = new MenuItem { Header = Loc.T("منخفضة", "Low") }; pLow.Click += delegate { _queue.SetItemPriority(item.Id, DownloadPriority.Low); };
            prioMenu.Items.Add(pHigh); prioMenu.Items.Add(pNorm); prioMenu.Items.Add(pLow);
            cm.Items.Add(prioMenu);

            MenuItem moveMenu = new MenuItem { Header = Loc.T("نقل إلى قائمة انتظار أخرى", "Move to another queue") };
            List<QueueDefinition> queues = _queue.GetQueuesSnapshot();
            for (int i = 0; i < queues.Count; i++)
            {
                string qId = queues[i].Id;
                MenuItem qi = new MenuItem { Header = Loc.QueueNameDisplay(queues[i]), IsChecked = (item.QueueId == qId) };
                qi.Click += delegate { _queue.MoveItemToQueue(item.Id, qId); };
                moveMenu.Items.Add(qi);
            }
            cm.Items.Add(moveMenu);

            if (item.Status == DownloadStatus.Queued)
            {
                cm.Items.Add(new Separator());
                MenuItem up = new MenuItem { Header = Loc.T("تقديم في الترتيب ▲", "Move up ▲") }; up.Click += delegate { _queue.MoveQueueOrder(item.Id, true); };
                MenuItem dn = new MenuItem { Header = Loc.T("تأخير في الترتيب ▼", "Move down ▼") }; dn.Click += delegate { _queue.MoveQueueOrder(item.Id, false); };
                cm.Items.Add(up); cm.Items.Add(dn);
            }

            cm.PlacementTarget = anchor;
            cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            cm.HorizontalOffset = Loc.IsArabic ? 0 : -230;
            cm.VerticalOffset = 4;
            cm.IsOpen = true;
        }

        private void SetLanguage(string lang)
        {
            AppSettings s = _queue.GetSettings();
            if (s.Language == lang) return;
            s.Language = lang;
            _queue.UpdateSettings(s);
            ApplyLanguageAndRebuild();
        }

        private void OnToggleTheme(object sender, RoutedEventArgs e)
        {
            AppSettings s = _queue.GetSettings();
            s.DarkMode = !s.DarkMode;
            _queue.UpdateSettings(s);
            UiTheme.ApplyTheme(s.DarkMode);
            RebuildForTheme();
        }

        private void OpenAddDialog(string initialUrl)
        {
            AddDownloadWindow dlg = new AddDownloadWindow(this, _queue, initialUrl);
            if (dlg.ShowDialog() == true) { _dirty = true; RenderItems(); }
        }

        private void OpenBatchDialog()
        {
            BatchImportWindow dlg = new BatchImportWindow(this, _queue);
            if (dlg.ShowDialog() == true) { _dirty = true; RenderItems(); }
        }

        private void OpenQueueManagerDialog()
        {
            QueueManagerWindow dlg = new QueueManagerWindow(this, _queue);
            dlg.ShowDialog();
            ClearUiCache();
            RebuildForTheme(); // refresh sidebar queue names
        }

        private void OpenRefreshUrl(DownloadItem item)
        {
            RefreshUrlWindow dlg = new RefreshUrlWindow(this, _queue, item);
            if (dlg.ShowDialog() == true) { _dirty = true; RenderItems(); }
        }

        private void OpenSettingsDialog()
        {
            SettingsWindow dlg = new SettingsWindow(this, _queue);
            if (dlg.ShowDialog() == true)
            {
                if (dlg.LanguageChanged) ApplyLanguageAndRebuild();
                else if (dlg.ThemeChanged) RebuildForTheme();
                else { _dirty = true; RenderItems(); }
                if (dlg.BridgeChanged && _bridge != null)
                {
                    AppSettings bs = _queue.GetSettings();
                    try
                    {
                        _bridge.Stop();
                        if (bs.BrowserBridgeEnabled) _bridge.Start(bs.BrowserBridgePort);
                    }
                    catch { }
                }
            }
        }

        private void OpenFolderForItem(DownloadItem item)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(item.SavedFilePath) && File.Exists(item.SavedFilePath))
                    Process.Start("explorer.exe", "/select,\"" + item.SavedFilePath + "\"");
                else if (!string.IsNullOrWhiteSpace(item.SaveDirectory) && Directory.Exists(item.SaveDirectory))
                    Process.Start("explorer.exe", "\"" + item.SaveDirectory + "\"");
            }
            catch (Exception ex) { UiTheme.ShowMessage(this, Loc.T("تعذر فتح المجلد:\n", "Couldn't open folder:\n") + ex.Message, Loc.T("خطأ", "Error"), MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void OpenFileForItem(DownloadItem item)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(item.SavedFilePath) && File.Exists(item.SavedFilePath))
                    Process.Start(new ProcessStartInfo(item.SavedFilePath) { UseShellExecute = true });
                else
                    UiTheme.ShowMessage(this, Loc.T("الملف غير موجود في المسار المحفوظ.", "File not found at the saved path."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex) { UiTheme.ShowMessage(this, Loc.T("تعذر فتح الملف:\n", "Couldn't open file:\n") + ex.Message, Loc.T("خطأ", "Error"), MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void OnDeleteAll(object sender, RoutedEventArgs e)
        {
            MessageBoxResult res = UiTheme.ShowMessage(this,
                Loc.T("هل تريد حذف كل العناصر من القائمة؟\nالتنزيلات الجارية ستُلغى، وملفاتك على الجهاز لن تُحذف أبدًا.", "Delete every item from the list?\nActive downloads will be cancelled, and your files on this device will never be deleted."),
                Loc.T("حذف الكل", "Delete all"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes) { _queue.DeleteAllListOnly(); RenderItems(); }
        }

        // Middle-button autoscroll (user order 2026-12-28): press the
        // wheel button, anchor marker appears, moving the mouse away
        // scrolls faster in that direction; any click/Esc/wheel stops.
        private void OnAutoScrollMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_autoScrollTimer != null && _autoScrollTimer.IsEnabled)
            {
                StopAutoScroll();
                e.Handled = true;
                return;
            }
            if (e.ChangedButton != MouseButton.Middle) return;
            ScrollViewer sv = FindAncestorScrollViewer(e.OriginalSource as DependencyObject);
            if (sv == null && _listPanel != null) sv = FindDescendantScrollViewer(_listPanel);
            if (sv == null || sv.ScrollableHeight <= 0) return;
            _autoScrollViewer = sv;
            _autoScrollAnchor = e.GetPosition(this);
            ShowAutoScrollMarker(_autoScrollAnchor);
            Cursor = Cursors.ScrollAll;
            if (_autoScrollTimer == null)
            {
                _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _autoScrollTimer.Tick += AutoScrollTick;
            }
            _autoScrollTimer.Start();
            e.Handled = true;
        }

        private void AutoScrollTick(object sender, EventArgs e)
        {
            if (_autoScrollViewer == null) { StopAutoScroll(); return; }
            Point pos = Mouse.GetPosition(this);
            double dy = pos.Y - _autoScrollAnchor.Y;
            double dead = 14;
            if (Math.Abs(dy) <= dead) return;
            double speed = Math.Sign(dy) * Math.Min(90, Math.Pow(Math.Abs(dy) - dead, 1.35) * 0.55);
            _autoScrollViewer.ScrollToVerticalOffset(_autoScrollViewer.VerticalOffset + speed);
        }

        private void StopAutoScroll()
        {
            if (_autoScrollTimer != null) _autoScrollTimer.Stop();
            _autoScrollViewer = null;
            Cursor = null;
            if (_autoScrollAdorner != null && _autoScrollAdorned != null)
            {
                try
                {
                    System.Windows.Documents.AdornerLayer layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(_autoScrollAdorned);
                    if (layer != null) layer.Remove(_autoScrollAdorner);
                }
                catch { }
            }
            _autoScrollAdorner = null;
            _autoScrollAdorned = null;
        }

        private void ShowAutoScrollMarker(Point anchor)
        {
            try
            {
                UIElement root = Content as UIElement;
                if (root == null) return;
                System.Windows.Documents.AdornerLayer layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(root);
                if (layer == null) return;
                _autoScrollAdorned = root;
                _autoScrollAdorner = new AutoScrollMarkerAdorner(root, anchor);
                layer.Add(_autoScrollAdorner);
            }
            catch { }
        }

        private class AutoScrollMarkerAdorner : System.Windows.Documents.Adorner
        {
            private readonly Point _anchor;
            public AutoScrollMarkerAdorner(UIElement adorned, Point anchor) : base(adorned)
            {
                _anchor = anchor;
                IsHitTestVisible = false;
            }
            protected override void OnRender(DrawingContext dc)
            {
                double r = 13;
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(235, 255, 249, 232)),
                    new Pen(UiTheme.Primary, 1.6), _anchor, r, r);
                dc.DrawEllipse(UiTheme.Primary, null, _anchor, 2.4, 2.4);
                Pen p = new Pen(UiTheme.Primary, 1.8);
                dc.DrawLine(p, new Point(_anchor.X, _anchor.Y - 10), new Point(_anchor.X, _anchor.Y - 5));
                dc.DrawLine(p, new Point(_anchor.X, _anchor.Y + 5), new Point(_anchor.X, _anchor.Y + 10));
                dc.DrawLine(p, new Point(_anchor.X - 10, _anchor.Y), new Point(_anchor.X - 5, _anchor.Y));
                dc.DrawLine(p, new Point(_anchor.X + 5, _anchor.Y), new Point(_anchor.X + 10, _anchor.Y));
            }
        }

        private static ScrollViewer FindAncestorScrollViewer(DependencyObject d)
        {
            while (d != null)
            {
                ScrollViewer sv = d as ScrollViewer;
                if (sv != null) return sv;
                d = VisualTreeHelper.GetParent(d);
            }
            return null;
        }

        private static ScrollViewer FindDescendantScrollViewer(DependencyObject d)
        {
            if (d == null) return null;
            ScrollViewer sv = d as ScrollViewer;
            if (sv != null) return sv;
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++)
            {
                ScrollViewer r = FindDescendantScrollViewer(VisualTreeHelper.GetChild(d, i));
                if (r != null) return r;
            }
            return null;
        }

        private void OnClearHistory(object sender, RoutedEventArgs e)
        {
            MessageBoxResult res = UiTheme.ShowMessage(this,
                Loc.T("هل تريد مسح سجل التنزيلات المكتملة والملغاة من القائمة فقط؟\nملفاتك على الجهاز لن تُحذف أبدًا.", "Do you want to clear completed and cancelled downloads from the list only?\nYour files on this device will never be deleted."),
                Loc.T("مسح السجل", "Clear history"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes) _queue.ClearHistoryListOnly();
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _autoScrollTimer != null && _autoScrollTimer.IsEnabled) { StopAutoScroll(); e.Handled = true; return; }
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.N) { e.Handled = true; OpenAddDialog(null); }
                else if (e.Key == Key.B) { e.Handled = true; OpenBatchDialog(); }
                else if (e.Key == Key.F && _searchBox != null) { e.Handled = true; _searchBox.Focus(); }
                else if (e.Key == Key.D) { e.Handled = true; OnToggleTheme(null, null); }
                else if (e.Key == Key.OemComma) { e.Handled = true; OpenSettingsDialog(); }
                else if (e.Key == Key.V && !(Keyboard.FocusedElement is TextBox))
                {
                    e.Handled = true;
                    string clip = "";
                    try { if (Clipboard.ContainsText()) clip = Clipboard.GetText().Trim(); } catch { }
                    OpenAddDialog(string.IsNullOrEmpty(clip) ? null : clip);
                }
                else if (e.Key == Key.J)
                {
                    e.Handled = true;
                    try
                    {
                        string dir = _queue.GetSettings().DefaultSaveDirectory;
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            Process.Start("explorer.exe", "\"" + dir + "\"");
                    }
                    catch { }
                }
                else if (e.Key == Key.P && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    e.Handled = true;
                    _queue.PauseAll();
                }
            }
            else if (e.Key == Key.F5)
            {
                e.Handled = true;
                _queue.ResumeQueue();
                _dirty = true;
                RenderItems();
            }
        }

        private void OnDragOverFiles(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDropFiles(object sender, DragEventArgs e)
        {
            try
            {
                List<string> urls = new List<string>();
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null)
                    {
                        for (int i = 0; i < files.Length; i++)
                        {
                            string ext = Path.GetExtension(files[i]).ToLowerInvariant();
                            if ((ext == ".txt" || ext == ".url" || ext == ".m3u") && File.Exists(files[i]))
                            {
                                int inv, dup;
                                urls.AddRange(Formatters.ParseBatchUrls(File.ReadAllText(files[i]), out inv, out dup));
                            }
                        }
                    }
                }
                else if (e.Data.GetDataPresent(DataFormats.Text))
                {
                    string text = e.Data.GetData(DataFormats.Text) as string;
                    int inv, dup;
                    urls.AddRange(Formatters.ParseBatchUrls(text ?? "", out inv, out dup));
                }
                if (urls.Count == 1) OpenAddDialog(urls[0]);
                else if (urls.Count > 1)
                {
                    AppSettings s = _queue.GetSettings();
                    int added = 0;
                    for (int i = 0; i < urls.Count; i++)
                    {
                        _queue.AddDownload(urls[i], s.DefaultSaveDirectory, null, s.DefaultConnections, true, null);
                        added++;
                    }
                    UiTheme.ShowMessage(this,
                        string.Format(Loc.T("تمت إضافة {0} رابط من السحب والإفلات.", "Added {0} link(s) from drag & drop."), added),
                        "Sharaf Downloader", MessageBoxButton.OK, MessageBoxImage.Information);
                    _dirty = true;
                    RenderItems();
                }
            }
            catch { }
            e.Handled = true;
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // X never exits (like Muse): the window hides to the tray and
            // the app keeps running. Full exit is only via tray Quit/خروج,
            // which sets _forceExit before closing.
            if (!_forceExit)
            {
                e.Cancel = true;
                Hide();
                _trayHintShown = true;
                // No background-running notification (completion/failure only).
                return;
            }

            if (_queue.ActiveCount > 0)
            {
                MessageBoxResult res = UiTheme.ShowMessage(this,
                    Loc.T("توجد تنزيلات قيد التشغيل حاليًا. إذا أغلقت البرنامج فستُوقف مؤقتًا ويُحفظ التقدم لاستكمالها لاحقًا.\nهل تريد إغلاق البرنامج؟", "Downloads are currently running. If you close the program, they'll be paused and progress saved for later resume.\nDo you want to close the program?"),
                    Loc.T("إغلاق Sharaf Downloader", "Close Sharaf Downloader"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (res != MessageBoxResult.Yes)
                {
                    // Quit was cancelled: X must hide to tray again, not
                    // exit on the next click.
                    _forceExit = false;
                    e.Cancel = true;
                    return;
                }
            }

            _uiTimer.Stop();
            _clipTimer.Stop();
            if (_browserDetectTimer != null) _browserDetectTimer.Stop();
            _queue.PauseAllAndWait(4000);
            _queue.FlushDeferredSave();
        }
    }
}
