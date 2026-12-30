using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace SharafDownloader
{
    public class SettingsWindow : Window
    {
        private readonly QueueManager _queue;
        private TextBox _folderBox;
        private ComboBox _connBox;
        private ComboBox _concurrentBox;
        private ComboBox _timeoutBox;
        private ComboBox _retriesBox;
        private TextBox _speedLimitBox;
        private CheckBox _dynamicSplitCheck;
        private CheckBox _categoryFoldersCheck;
        private CheckBox _clipboardCheck;
        private CheckBox _defenderCheck;
        private CheckBox _darkModeCheck;
        private CheckBox _notifyCheck;
        private CheckBox _startupAutoCheck;
        private CheckBox _startupCheck;
        private ComboBox _proxyModeBox;
        private TextBox _proxyHostBox;
        private TextBox _proxyPortBox;
        private CheckBox _proxyAuthCheck;
        private TextBox _proxyUserBox;
        private PasswordBox _proxyPassBox;
        private ComboBox _languageBox;
        private CheckBox _bridgeCheck;
        private ComboBox _cookieBrowserBox;
        private TextBox _cookiesFileBox;
        private CheckBox _subtitlesCheck;
        private CheckBox _thumbMetaCheck;
        private TextBox _bridgePortBox;
        private PasswordBox _bridgeTokenBox;
        private TextBox _bridgeTokenPlainBox;
        private CheckBox _showTokenCheck;
        private CheckBox _extensionAutoStartCheck;
        private CheckBox _watchFolderCheck;
        private bool _tokenRegenerated;

        public bool ThemeChanged { get; private set; }
        public bool LanguageChanged { get; private set; }
        public bool BridgeChanged { get; private set; }

        public SettingsWindow(Window owner, QueueManager queue)
        {
            _queue = queue;
            AppSettings s = queue.GetSettings();

            Owner = owner;
            Title = Loc.T("الإعدادات — Sharaf Downloader", "Settings — Sharaf Downloader");
            Width = 620;
            Height = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            ImageSource icon = UiTheme.LoadAppIconSource();
            if (icon != null) Icon = icon;

            BuildUi(s);
        }

        private void BuildUi(AppSettings s)
        {
            UiTheme.InstallFluentStyles();
            DockPanel root = new DockPanel { Margin = new Thickness(18) };

            TextBlock title = new TextBlock { Text = Loc.T("إعدادات Sharaf Downloader", "Sharaf Downloader Settings"), FontSize = 18, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain, Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(title, Dock.Top);
            root.Children.Add(title);

            StackPanel footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
            Button saveBtn = UiTheme.CreateButton(Loc.T("حفظ الإعدادات", "Save settings"), true, OnSave);
            saveBtn.Margin = new Thickness(0, 0, 8, 0);
            footer.Children.Add(saveBtn);
            footer.Children.Add(UiTheme.CreateButton(Loc.T("إلغاء", "Cancel"), false, delegate { Close(); }));
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            TabControl tabs = new TabControl();
            tabs.Background = UiTheme.BgSurface;
            tabs.BorderBrush = UiTheme.BorderLight;

            // TAB 1: General & Engine
            ScrollViewer t1Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel t1 = new StackPanel { Margin = new Thickness(14) };
            t1.Children.Add(MakeLabel(Loc.T("اللغة / Language:", "Language / اللغة:")));
            _languageBox = UiTheme.CreateComboBox();
            _languageBox.Margin = new Thickness(0, 6, 0, 12);
            _languageBox.Items.Add(new ComboBoxItem { Content = "العربية (Arabic)", Tag = "ar" });
            _languageBox.Items.Add(new ComboBoxItem { Content = "English (الإنجليزية)", Tag = "en" });
            _languageBox.SelectedIndex = string.Equals(s.Language, "en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            t1.Children.Add(_languageBox);
            t1.Children.Add(MakeLabel(Loc.T("مجلد الحفظ الافتراضي:", "Default save folder:")));
            Grid folderGrid = new Grid { Margin = new Thickness(0, 5, 0, 10) };
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _folderBox = UiTheme.CreateTextBox(true);
            _folderBox.Text = s.DefaultSaveDirectory;
            Grid.SetColumn(_folderBox, 0);
            folderGrid.Children.Add(_folderBox);
            Button browse = UiTheme.CreateButton(Loc.T("استعراض...", "Browse..."), false, delegate
            {
                using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    if (Directory.Exists(_folderBox.Text)) dlg.SelectedPath = _folderBox.Text;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) _folderBox.Text = dlg.SelectedPath;
                }
            });
            browse.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(browse, 1);
            folderGrid.Children.Add(browse);
            t1.Children.Add(folderGrid);

            _connBox = AddComboRow(t1, Loc.T("العدد الافتراضي للاتصالات (التنزيل المقسم):", "Default number of connections (segmented download):"), new int[] { 1, 2, 4, 8, 12, 16, 24, 32 }, s.DefaultConnections);
            _concurrentBox = AddComboRow(t1, Loc.T("أقصى عدد تنزيلات متزامنة (القائمة الرئيسية):", "Max concurrent downloads (main queue):"), new int[] { 1, 2, 3, 4, 5, 6 }, s.MaxConcurrentDownloads);
            _timeoutBox = AddComboRow(t1, Loc.T("مهلة انتظار الخادم (ثانية):", "Server timeout (seconds):"), new int[] { 15, 30, 45, 60, 90, 120 }, s.TimeoutSeconds);
            _retriesBox = AddComboRow(t1, Loc.T("عدد إعادة المحاولات التلقائية الذكية:", "Smart automatic retry count:"), new int[] { 0, 2, 3, 5, 8, 10 }, s.MaxRetries);

            Grid sg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock sl = MakeLabel(Loc.T("حد السرعة الكلي (KB/s — اكتب 0 لإلغاء الحد):", "Total speed limit (KB/s — enter 0 for no limit):"));
            sl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(sl, 0);
            sg.Children.Add(sl);
            _speedLimitBox = UiTheme.CreateTextBox(true);
            _speedLimitBox.Width = 100;
            _speedLimitBox.Text = s.GlobalSpeedLimitKBps.ToString();
            Grid.SetColumn(_speedLimitBox, 1);
            sg.Children.Add(_speedLimitBox);
            t1.Children.Add(sg);

            _dynamicSplitCheck = UiTheme.CreateCheckBox(Loc.T("تفعيل التقسيم الديناميكي الذكي (إعادة توزيع الأجزاء البطيئة)", "Enable smart dynamic splitting (redistribute slow segments)"), s.DynamicSplittingEnabled);
            _categoryFoldersCheck = UiTheme.CreateCheckBox(Loc.T("تنظيم التنزيلات تلقائيًا في مجلدات فرعية حسب النوع (برامج/فيديو/مضغوطات...)", "Automatically organize downloads into subfolders by type (Programs/Video/Archives...)"), s.UseCategorySubfolders);
            t1.Children.Add(_dynamicSplitCheck);
            t1.Children.Add(_categoryFoldersCheck);

            StackPanel exportRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            Button exportBtn = UiTheme.CreateButton(Loc.T("تصدير الإعدادات", "Export settings"), false, OnExportSettings);
            Button importBtn = UiTheme.CreateButton(Loc.T("استيراد الإعدادات", "Import settings"), false, OnImportSettings);
            importBtn.Margin = new Thickness(8, 0, 0, 0);
            exportRow.Children.Add(exportBtn);
            exportRow.Children.Add(importBtn);
            t1.Children.Add(exportRow);

            t1Scroll.Content = t1;
            tabs.Items.Add(new TabItem { Header = Loc.T("عام والمحرك", "General & engine"), Content = t1Scroll });

            // TAB 2: Experience, Clipboard & Security
            StackPanel t2 = new StackPanel { Margin = new Thickness(14) };
            _darkModeCheck = UiTheme.CreateCheckBox(Loc.T("الوضع الداكن (إلغاء التحديد = الوضع الفاتح)", "Dark mode (unchecked = Light) — each press toggles"), s.DarkMode);
            _clipboardCheck = UiTheme.CreateCheckBox(Loc.T("مراقبة الحافظة للروابط القابلة للتنزيل (اختياري — يسألك قبل الإضافة)", "Monitor clipboard for downloadable links (optional — asks before adding)"), s.ClipboardMonitoringEnabled);
            _notifyCheck = UiTheme.CreateCheckBox(Loc.T("إظهار إشعار لمدة ثانيتين عند بدء التنزيل أو اكتماله أو فشله", "Show a two-second notification when a download starts, completes or fails"), s.ShowNotifications);
            // Two Windows-start options, auto-open first: if it is checked the
            // program opens directly at Windows start; only when it is NOT
            // checked does the side-notification question below apply.
            // Before these options were ever saved, fall back to the existing
            // HKCU Run entry so the user's current choice is preserved.
            string runMode = GetStartupRunMode();
            bool autoInit = s.StartupOptionsSaved ? s.StartupAutoOpen : runMode == "auto";
            bool promptInit = s.StartupOptionsSaved ? s.StartupPromptNotification : runMode == "prompt";
            _startupAutoCheck = UiTheme.CreateCheckBox(Loc.T("عند بدء تشغيل Windows، فتح البرنامج تلقائيًا في منطقة الإشعارات بجانب الساعة", "When Windows starts, open the program automatically in the tray beside the clock"), autoInit);
            _startupCheck = UiTheme.CreateCheckBox(Loc.T("عند بدء تشغيل Windows، إرسال إشعار جانبي يسأل عما إذا كان ينبغي فتح البرنامج", "When Windows starts, send me a side notification asking whether to open the program"), promptInit);
            // Auto-open wins: grey the prompt option while it is checked,
            // without clearing its saved value.
            _startupCheck.IsEnabled = !autoInit;
            _startupAutoCheck.Checked += delegate { _startupCheck.IsEnabled = false; };
            _startupAutoCheck.Unchecked += delegate { _startupCheck.IsEnabled = true; };
            _defenderCheck = UiTheme.CreateCheckBox(Loc.T("فحص الملفات تلقائيًا بـ Windows Defender بعد التنزيل (بدون حذف تلقائي)", "Automatically scan files with Windows Defender after download (no automatic deletion)"), s.AutoDefenderScan);
            t2.Children.Add(_darkModeCheck);
            t2.Children.Add(_clipboardCheck);
            t2.Children.Add(_notifyCheck);
            t2.Children.Add(_startupAutoCheck);
            t2.Children.Add(_startupCheck);
            t2.Children.Add(_defenderCheck);
            _watchFolderCheck = UiTheme.CreateCheckBox(Loc.T("مراقبة مجلد SharafWatch داخل مجلد الحفظ: تُنزَّل تلقائيًا روابط أي ملف .txt", "Watch the SharafWatch folder inside the save folder: any .txt file with links downloads automatically"), s.WatchFolderEnabled);
            t2.Children.Add(_watchFolderCheck);

            string defenderPath = DefenderScanner.FindMpCmdRunPath();
            Border note = new Border { Background = UiTheme.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 12, 0, 0) };
            note.Child = new TextBlock
            {
                Text = Loc.T("حالة Windows Defender: ", "Windows Defender status: ") + (defenderPath != null ? Loc.T("متاح (", "Available (") + defenderPath + ")" : Loc.T("غير متاح", "Unavailable")) +
                       Loc.T("\n\nملف الحالة والسجل:\n", "\n\nState and history file:\n") + StateStorage.GetDefaultStatePath() +
                       Loc.T("\nتُحفظ كلمات المرور والرموز والترويسات مشفرة بواسطة Windows DPAPI، ولا تُحذف أي ملفات للمستخدم.", "\nPasswords, tokens and headers are stored encrypted with Windows DPAPI, and no user files are ever deleted."),
                FontSize = 11.5,
                Foreground = UiTheme.Primary,
                TextWrapping = TextWrapping.Wrap
            };
            t2.Children.Add(note);
            tabs.Items.Add(new TabItem { Header = Loc.T("الواجهة والأمان", "Interface & security"), Content = t2 });

            // TAB 3: Proxy
            ProxySettings ps = s.Proxy ?? new ProxySettings();
            StackPanel t3 = new StackPanel { Margin = new Thickness(14) };
            t3.Children.Add(MakeLabel(Loc.T("وضع الخادم الوكيل:", "Proxy mode:")));
            _proxyModeBox = UiTheme.CreateComboBox();
            _proxyModeBox.Margin = new Thickness(0, 6, 0, 12);
            _proxyModeBox.Items.Add(new ComboBoxItem { Content = Loc.T("إعدادات ويندوز الافتراضية", "Windows default settings"), Tag = ProxyMode.SystemDefault });
            _proxyModeBox.Items.Add(new ComboBoxItem { Content = Loc.T("اتصال مباشر (بدون خادم وكيل)", "Direct connection (no proxy)"), Tag = ProxyMode.Direct });
            _proxyModeBox.Items.Add(new ComboBoxItem { Content = Loc.T("خادم وكيل HTTP مخصص", "Custom HTTP proxy"), Tag = ProxyMode.Custom });
            _proxyModeBox.SelectedIndex = (int)ps.Mode;
            t3.Children.Add(_proxyModeBox);

            Grid pg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            pg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel ph = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            ph.Children.Add(MakeLabel(Loc.T("العنوان (Host):", "Host:")));
            _proxyHostBox = UiTheme.CreateTextBox(true);
            _proxyHostBox.Text = ps.Host ?? "";
            _proxyHostBox.Margin = new Thickness(0, 4, 0, 0);
            ph.Children.Add(_proxyHostBox);
            Grid.SetColumn(ph, 0);
            pg.Children.Add(ph);

            StackPanel pp = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            pp.Children.Add(MakeLabel(Loc.T("المنفذ (Port):", "Port:")));
            _proxyPortBox = UiTheme.CreateTextBox(true);
            _proxyPortBox.Text = (ps.Port > 0 ? ps.Port : 8080).ToString();
            _proxyPortBox.Margin = new Thickness(0, 4, 0, 0);
            pp.Children.Add(_proxyPortBox);
            Grid.SetColumn(pp, 1);
            pg.Children.Add(pp);
            t3.Children.Add(pg);

            _proxyAuthCheck = UiTheme.CreateCheckBox(Loc.T("الخادم الوكيل يتطلب اسم مستخدم وكلمة مرور (مشفرة بـ DPAPI)", "Proxy requires a username and password (encrypted with DPAPI)"), ps.UseAuth);
            t3.Children.Add(_proxyAuthCheck);

            Grid pag = new Grid { Margin = new Thickness(0, 6, 0, 8) };
            pag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel pu = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            pu.Children.Add(MakeLabel(Loc.T("اسم المستخدم:", "Username:")));
            _proxyUserBox = UiTheme.CreateTextBox(true);
            _proxyUserBox.Text = SecretStore.Unprotect(ps.ProtectedUsername);
            _proxyUserBox.Margin = new Thickness(0, 4, 0, 0);
            pu.Children.Add(_proxyUserBox);
            Grid.SetColumn(pu, 0);
            pag.Children.Add(pu);

            StackPanel ppass = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            ppass.Children.Add(MakeLabel(Loc.T("كلمة المرور:", "Password:")));
            _proxyPassBox = UiTheme.CreatePasswordBox();
            _proxyPassBox.Password = SecretStore.Unprotect(ps.ProtectedPassword);
            _proxyPassBox.Margin = new Thickness(0, 4, 0, 0);
            ppass.Children.Add(_proxyPassBox);
            Grid.SetColumn(ppass, 1);
            pag.Children.Add(ppass);
            t3.Children.Add(pag);

            tabs.Items.Add(new TabItem { Header = Loc.T("الخادم الوكيل", "Proxy"), Content = t3 });

            // TAB 4: Browser extension bridge
            ScrollViewer t4Scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel t4 = new StackPanel { Margin = new Thickness(14) };
            _bridgeCheck = UiTheme.CreateCheckBox(
                Loc.T("تفعيل ربط إضافة المتصفح (Brave / Chrome / Edge)", "Enable browser extension link (Brave / Chrome / Edge)"),
                s.BrowserBridgeEnabled);
            t4.Children.Add(_bridgeCheck);
            _extensionAutoStartCheck = UiTheme.CreateCheckBox(
                Loc.T("بدء التنزيلات القادمة من الإضافة مباشرة", "Start downloads sent from the extension immediately"),
                s.ExtensionAutoStartDownloads);
            t4.Children.Add(_extensionAutoStartCheck);
            t4.Children.Add(MakeLabel(Loc.T("تنزيل مقاطع الفيديو التي تتطلب تسجيل الدخول من متصفح:", "Download login-required videos using cookies from:")));
            _cookieBrowserBox = UiTheme.CreateComboBox();
            string[] cookieBrowsers = new string[] { "edge", "chrome", "brave", "firefox", "none" };
            string[] cookieLabels = new string[] { "Microsoft Edge", "Google Chrome", "Brave", "Mozilla Firefox", Loc.T("بدون تسجيل دخول", "No login cookies") };
            for (int ci = 0; ci < cookieBrowsers.Length; ci++)
                _cookieBrowserBox.Items.Add(new ComboBoxItem { Content = cookieLabels[ci], Tag = cookieBrowsers[ci] });
            _cookieBrowserBox.SelectedIndex = 0;
            for (int ci = 0; ci < cookieBrowsers.Length; ci++)
                if (cookieBrowsers[ci] == (s.CookieBrowser ?? "edge")) _cookieBrowserBox.SelectedIndex = ci;
            t4.Children.Add(_cookieBrowserBox);
            t4.Children.Add(MakeLabel(Loc.T("أو ملف cookies.txt من حسابك (اختياري — له الأولوية):", "Or a cookies.txt file from your own account (optional — takes priority):")));
            _cookiesFileBox = UiTheme.CreateTextBox(true);
            _cookiesFileBox.Text = s.CookiesFilePath ?? "";
            _cookiesFileBox.Margin = new Thickness(0, 4, 0, 4);
            t4.Children.Add(_cookiesFileBox);
            _subtitlesCheck = UiTheme.CreateCheckBox(Loc.T("تنزيل الترجمة العربية/الإنجليزية ودمجها إن توفرت", "Download and embed Arabic/English subtitles when available"), !s.DisableSubtitles);
            t4.Children.Add(_subtitlesCheck);
            _thumbMetaCheck = UiTheme.CreateCheckBox(Loc.T("دمج الصورة المصغرة والبيانات والفصول", "Embed thumbnail, metadata and chapters"), !s.DisableThumbnailMetadata);
            t4.Children.Add(_thumbMetaCheck);
            Button updateToolsBtn = null;
            updateToolsBtn = UiTheme.CreateButton(Loc.T("تحديث كل أدوات التنزيل (yt-dlp، ffmpeg، aria2، gallery-dl، streamlink...)", "Update all download tools (yt-dlp, ffmpeg, aria2, gallery-dl, streamlink...)"), false, delegate
            {
                updateToolsBtn.IsEnabled = false;
                updateToolsBtn.Content = Loc.T("جارٍ تحديث الأدوات...", "Updating tools...");
                System.Threading.Thread th = new System.Threading.Thread(new System.Threading.ThreadStart(delegate
                {
                    string result = YtDlpEngine.UpdateTools();
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        updateToolsBtn.IsEnabled = true;
                        updateToolsBtn.Content = Loc.T("تحديث كل أدوات التنزيل (yt-dlp، ffmpeg، aria2، gallery-dl، streamlink...)", "Update all download tools (yt-dlp, ffmpeg, aria2, gallery-dl, streamlink...)");
                        UiTheme.ShowMessage(this, result, Loc.T("تحديث الأدوات", "Update tools"), MessageBoxButton.OK, MessageBoxImage.Information);
                    }));
                }));
                th.IsBackground = true; th.Start();
            });
            updateToolsBtn.Margin = new Thickness(0, 8, 0, 4);
            t4.Children.Add(updateToolsBtn);

            // Telegram (TDLib): the user's own login inside the app is
            // the robust path for "Media is too big" posts and private
            // t.me/c links, which neither the embed page nor Telegram
            // Web extension capture can fetch reliably.
            t4.Children.Add(MakeLabel(Loc.T(
                "تيليجرام: سجّل دخولك بحسابك داخل البرنامج لتنزيل الفيديوهات الكبيرة وروابط القنوات الخاصة:",
                "Telegram: sign in with your own account inside the app to download large videos and private channel links:")));
            Button telegramBtn = UiTheme.CreateButton(
                Loc.T("تسجيل دخول تيليجرام (TDLib)...", "Telegram login (TDLib)..."),
                false, delegate
                {
                    TelegramLoginWindow dlg = new TelegramLoginWindow(this, _queue);
                    dlg.ShowDialog();
                });
            telegramBtn.Margin = new Thickness(0, 6, 0, 4);
            telegramBtn.HorizontalAlignment = HorizontalAlignment.Left;
            t4.Children.Add(telegramBtn);

            Grid bg = new Grid { Margin = new Thickness(0, 8, 0, 10) };
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock bl = MakeLabel(Loc.T("منفذ الربط المحلي (Port):", "Local link port:"));
            bl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(bl, 0);
            bg.Children.Add(bl);
            _bridgePortBox = UiTheme.CreateTextBox(true);
            _bridgePortBox.Width = 100;
            _bridgePortBox.Text = (s.BrowserBridgePort > 0 ? s.BrowserBridgePort : 47832).ToString();
            Grid.SetColumn(_bridgePortBox, 1);
            bg.Children.Add(_bridgePortBox);
            t4.Children.Add(bg);

            t4.Children.Add(MakeLabel(Loc.T("مفتاح الربط (الصقه في إعدادات الإضافة):", "Link key (paste it into the extension settings):")));
            Grid tg = new Grid { Margin = new Thickness(0, 6, 0, 8) };
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // Pairing key masked by default (PasswordBox), with an
            // explicit Show toggle; copy/regenerate/save always use
            // whichever field is currently visible.
            _bridgeTokenBox = UiTheme.CreatePasswordBox();
            _bridgeTokenBox.Password = SecretStore.Unprotect(s.ProtectedBridgeToken);
            Grid.SetColumn(_bridgeTokenBox, 0);
            tg.Children.Add(_bridgeTokenBox);
            _bridgeTokenPlainBox = UiTheme.CreateTextBox(true);
            _bridgeTokenPlainBox.IsReadOnly = true;
            _bridgeTokenPlainBox.Visibility = Visibility.Collapsed;
            Grid.SetColumn(_bridgeTokenPlainBox, 0);
            tg.Children.Add(_bridgeTokenPlainBox);
            _showTokenCheck = UiTheme.CreateCheckBox(Loc.T("إظهار", "Show"), false);
            _showTokenCheck.Margin = new Thickness(8, 0, 0, 0);
            _showTokenCheck.VerticalAlignment = VerticalAlignment.Center;
            _showTokenCheck.Checked += delegate
            {
                _bridgeTokenPlainBox.Text = _bridgeTokenBox.Password ?? "";
                _bridgeTokenBox.Visibility = Visibility.Collapsed;
                _bridgeTokenPlainBox.Visibility = Visibility.Visible;
            };
            _showTokenCheck.Unchecked += delegate
            {
                _bridgeTokenBox.Password = _bridgeTokenPlainBox.Text ?? "";
                _bridgeTokenPlainBox.Visibility = Visibility.Collapsed;
                _bridgeTokenBox.Visibility = Visibility.Visible;
            };
            Grid.SetColumn(_showTokenCheck, 1);
            tg.Children.Add(_showTokenCheck);
            Button copyTokenBtn = UiTheme.CreateButton(Loc.T("نسخ", "Copy"), false, delegate
            {
                try { Clipboard.SetText(BridgeTokenText()); } catch { }
            });
            copyTokenBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(copyTokenBtn, 2);
            tg.Children.Add(copyTokenBtn);
            Button regenBtn = UiTheme.CreateButton(Loc.T("مفتاح جديد", "New key"), false, delegate
            {
                string fresh = SecretStore.GenerateRandomTokenHex(32);
                _bridgeTokenBox.Password = fresh;
                _bridgeTokenPlainBox.Text = fresh;
                _tokenRegenerated = true;
            });
            regenBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(regenBtn, 3);
            tg.Children.Add(regenBtn);
            t4.Children.Add(tg);

            Border bridgeNote = new Border { Background = UiTheme.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 8, 0, 0) };
            bridgeNote.Child = new TextBlock
            {
                Text = Loc.T(
                    "توجد الإضافة في مجلد browser-extension بجانب البرنامج. يعمل الربط على جهازك فقط (127.0.0.1) وبمفتاح سري، فلا يستطيع أي موقع إرسال أوامر إلى البرنامج. أبقِ البرنامج مفتوحًا أثناء استخدام الإضافة.",
                    "The extension is in the browser-extension folder next to the program. The link works only on your PC (127.0.0.1) with a secret key, so no website can command the program. Keep the program open while using the extension."),
                FontSize = 11.5,
                Foreground = UiTheme.Primary,
                TextWrapping = TextWrapping.Wrap
            };
            t4.Children.Add(bridgeNote);
            t4Scroll.Content = t4;
            tabs.Items.Add(new TabItem { Header = Loc.T("المتصفح", "Browser"), Content = t4Scroll });

            root.Children.Add(tabs);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);
            KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };
        }

        private string BridgeTokenText()
        {
            if (_showTokenCheck != null && _showTokenCheck.IsChecked == true)
                return _bridgeTokenPlainBox.Text ?? "";
            return _bridgeTokenBox.Password ?? "";
        }

        private TextBlock MakeLabel(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.TextMain };
        }

        private ComboBox AddComboRow(StackPanel parent, string label, int[] options, int current)
        {
            Grid g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock lbl = MakeLabel(label);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(lbl, 0);
            g.Children.Add(lbl);
            ComboBox cb = UiTheme.CreateComboBox();
            cb.Width = 90;
            int sel = 0;
            for (int i = 0; i < options.Length; i++)
            {
                cb.Items.Add(options[i]);
                if (options[i] == current) sel = i;
            }
            cb.SelectedIndex = sel;
            Grid.SetColumn(cb, 1);
            g.Children.Add(cb);
            parent.Children.Add(g);
            return cb;
        }

        private void OnExportSettings(object sender, RoutedEventArgs e)
        {
            try
            {
                SaveFileDialog dlg = new SaveFileDialog
                {
                    Filter = "JSON (*.json)|*.json",
                    FileName = "sharaf-downloader-settings.json"
                };
                if (dlg.ShowDialog(this) != true) return;
                AppSettings s = _queue.GetSettings();
                // Never export secrets: bridge token and proxy credentials stay here.
                s.ProtectedBridgeToken = null;
                s.ProtectedTelegramApiHash = null;
                s.ProtectedTelegramPhone = null;
                s.ProtectedTelegramDbKey = null;
                if (s.Proxy != null) { s.Proxy.ProtectedUsername = null; s.Proxy.ProtectedPassword = null; }
                System.Runtime.Serialization.Json.DataContractJsonSerializer ser =
                    new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
                using (MemoryStream ms = new MemoryStream())
                {
                    using (System.Xml.XmlDictionaryWriter w = System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonWriter(ms, System.Text.Encoding.UTF8, true, true, "  "))
                    {
                        ser.WriteObject(w, s);
                        w.Flush();
                    }
                    File.WriteAllBytes(dlg.FileName, ms.ToArray());
                }
                UiTheme.ShowMessage(this, Loc.T("تم تصدير الإعدادات (دون كلمات مرور أو مفاتيح).", "Settings exported (without passwords or keys)."), "Sharaf Downloader", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                UiTheme.ShowMessage(this, Formatters.RedactSecrets(ex.Message), "Sharaf Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnImportSettings(object sender, RoutedEventArgs e)
        {
            try
            {
                OpenFileDialog dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
                if (dlg.ShowDialog(this) != true) return;
                AppSettings imported;
                System.Runtime.Serialization.Json.DataContractJsonSerializer ser =
                    new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
                using (FileStream fs = File.OpenRead(dlg.FileName))
                    imported = ser.ReadObject(fs) as AppSettings;
                if (imported == null) throw new InvalidOperationException(Loc.T("ملف إعدادات غير صالح.", "Invalid settings file."));
                AppSettings current = _queue.GetSettings();
                // Keep this PC's secrets; imported file must not replace them.
                imported.ProtectedBridgeToken = current.ProtectedBridgeToken;
                imported.ProtectedTelegramApiHash = current.ProtectedTelegramApiHash;
                imported.ProtectedTelegramPhone = current.ProtectedTelegramPhone;
                imported.ProtectedTelegramDbKey = current.ProtectedTelegramDbKey;
                if (imported.TelegramApiId <= 0) imported.TelegramApiId = current.TelegramApiId;
                if (imported.Proxy != null && current.Proxy != null)
                {
                    imported.Proxy.ProtectedUsername = current.Proxy.ProtectedUsername;
                    imported.Proxy.ProtectedPassword = current.Proxy.ProtectedPassword;
                }
                _queue.UpdateSettings(imported);
                UiTheme.ShowMessage(this, Loc.T("تم استيراد الإعدادات. أغلق الإعدادات ثم افتحها مجددًا لرؤية القيم الجديدة.", "Settings imported. Close and reopen Settings to see the new values."), "Sharaf Downloader", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                UiTheme.ShowMessage(this, Formatters.RedactSecrets(ex.Message), "Sharaf Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            string folder = (_folderBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(folder))
            {
                UiTheme.ShowMessage(this, Loc.T("من فضلك اختر مجلد حفظ افتراضي صحيح.", "Please choose a valid default save folder."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int speedLimit = 0;
            if (!int.TryParse((_speedLimitBox.Text ?? "0").Trim(), out speedLimit) || speedLimit < 0)
            {
                UiTheme.ShowMessage(this, Loc.T("يجب أن يكون حد السرعة رقمًا موجبًا أو 0.", "Speed limit must be a positive number or 0."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int proxyPort = 8080;
            int.TryParse((_proxyPortBox.Text ?? "8080").Trim(), out proxyPort);
            if (proxyPort <= 0 || proxyPort > 65535) proxyPort = 8080;

            int bridgePort = 47832;
            if (!int.TryParse((_bridgePortBox.Text ?? "47832").Trim(), out bridgePort) || bridgePort <= 0 || bridgePort > 65535)
            {
                UiTheme.ShowMessage(this,
                    Loc.T("يجب أن يكون منفذ ربط المتصفح رقمًا بين 1 و65535.", "The browser link port must be a number between 1 and 65535."),
                    Loc.T("تنبيه", "Notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AppSettings updated = _queue.GetSettings();
            bool wasDark = updated.DarkMode;
            string oldLanguage = updated.Language;
            bool oldBridgeEnabled = updated.BrowserBridgeEnabled;
            int oldBridgePort = updated.BrowserBridgePort;

            ComboBoxItem langItem = _languageBox.SelectedItem as ComboBoxItem;
            updated.Language = (langItem != null && langItem.Tag is string) ? (string)langItem.Tag : "ar";
            updated.BrowserBridgeEnabled = _bridgeCheck.IsChecked == true;
            ComboBoxItem cookieItem = _cookieBrowserBox.SelectedItem as ComboBoxItem;
            updated.CookieBrowser = cookieItem != null ? (string)cookieItem.Tag : "edge";
            updated.CookiesFilePath = (_cookiesFileBox.Text ?? "").Trim();
            updated.DisableSubtitles = _subtitlesCheck.IsChecked != true;
            updated.DisableThumbnailMetadata = _thumbMetaCheck.IsChecked != true;
            updated.BrowserBridgePort = bridgePort;
            updated.ExtensionAutoStartDownloads = _extensionAutoStartCheck.IsChecked == true;
            if (_tokenRegenerated && !string.IsNullOrWhiteSpace(BridgeTokenText()))
                updated.ProtectedBridgeToken = SecretStore.Protect(BridgeTokenText().Trim());
            LanguageChanged = !string.Equals(oldLanguage, updated.Language, StringComparison.OrdinalIgnoreCase);
            BridgeChanged = oldBridgeEnabled != updated.BrowserBridgeEnabled ||
                            oldBridgePort != updated.BrowserBridgePort || _tokenRegenerated;

            updated.DefaultSaveDirectory = folder;
            if (_connBox.SelectedItem is int) updated.DefaultConnections = (int)_connBox.SelectedItem;
            if (_concurrentBox.SelectedItem is int) updated.MaxConcurrentDownloads = (int)_concurrentBox.SelectedItem;
            if (_timeoutBox.SelectedItem is int) updated.TimeoutSeconds = (int)_timeoutBox.SelectedItem;
            if (_retriesBox.SelectedItem is int) updated.MaxRetries = (int)_retriesBox.SelectedItem;
            updated.GlobalSpeedLimitKBps = speedLimit;
            updated.DynamicSplittingEnabled = _dynamicSplitCheck.IsChecked == true;
            updated.UseCategorySubfolders = _categoryFoldersCheck.IsChecked == true;
            updated.DarkMode = _darkModeCheck.IsChecked == true;
            updated.ClipboardMonitoringEnabled = _clipboardCheck.IsChecked == true;
            updated.ShowNotifications = _notifyCheck.IsChecked == true;
            updated.MinimizeToTray = true;
            updated.StartupAutoOpen = _startupAutoCheck.IsChecked == true;
            updated.StartupPromptNotification = _startupCheck.IsChecked == true;
            updated.StartupOptionsSaved = true;
            SetStartupMode(updated.StartupAutoOpen, updated.StartupPromptNotification);
            updated.AutoDefenderScan = _defenderCheck.IsChecked == true;
            updated.WatchFolderEnabled = _watchFolderCheck.IsChecked == true;

            ComboBoxItem pmi = _proxyModeBox.SelectedItem as ComboBoxItem;
            ProxyMode mode = (pmi != null && pmi.Tag is ProxyMode) ? (ProxyMode)pmi.Tag : ProxyMode.SystemDefault;
            updated.Proxy = new ProxySettings
            {
                Mode = mode,
                Host = (_proxyHostBox.Text ?? "").Trim(),
                Port = proxyPort,
                UseAuth = _proxyAuthCheck.IsChecked == true,
                ProtectedUsername = _proxyAuthCheck.IsChecked == true ? SecretStore.Protect(_proxyUserBox.Text ?? "") : null,
                ProtectedPassword = _proxyAuthCheck.IsChecked == true ? SecretStore.Protect(_proxyPassBox.Password ?? "") : null
            };

            _queue.UpdateSettings(updated);
            if (wasDark != updated.DarkMode)
            {
                UiTheme.ApplyTheme(updated.DarkMode);
                ThemeChanged = true;
            }
            DialogResult = true;
            Close();
        }
        // Current HKCU Run mode: "auto", "prompt", or null (no entry).
        private static string GetStartupRunMode()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    string value = k != null ? k.GetValue("SharafDownloader") as string : null;
                    if (string.IsNullOrWhiteSpace(value)) return null;
                    if (value.IndexOf("--startup-auto", StringComparison.OrdinalIgnoreCase) >= 0) return "auto";
                    return "prompt";
                }
            }
            catch { return null; }
        }

        // Auto-open takes precedence: both checked still registers --startup-auto.
        private static void SetStartupMode(bool autoOpen, bool promptNotification)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (k == null) return;
                    string exe = "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"";
                    if (autoOpen) k.SetValue("SharafDownloader", exe + " --startup-auto");
                    else if (promptNotification) k.SetValue("SharafDownloader", exe + " --startup-prompt");
                    else k.DeleteValue("SharafDownloader", false);
                }
            }
            catch { }
        }

    }
}
