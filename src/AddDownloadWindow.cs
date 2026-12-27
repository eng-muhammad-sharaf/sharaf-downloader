using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SharafDownloader
{
    public class AddDownloadWindow : Window
    {
        private readonly QueueManager _queue;
        private readonly AppSettings _settings;
        private TextBox _urlBox;
        private TextBox _fileNameBox;
        private TextBox _folderBox;
        private ComboBox _connectionsBox;
        private ComboBox _queueBox;
        private ComboBox _priorityBox;
        private ComboBox _mediaTypeBox;
        private ComboBox _qualityBox;
        private StackPanel _qualityPanel;
        private TextBox _shaBox;
        private TextBox _refererBox;
        private TextBox _userAgentBox;
        private TextBox _customHeadersBox;
        private CheckBox _useAuthCheck;
        private TextBox _authUserBox;
        private PasswordBox _authPassBox;
        private Border _probeCard;
        private TextBlock _probeTitle;
        private TextBlock _probeDetail;
        private Button _probeBtn;
        private CancellationTokenSource _probeCts;
        private ProbeResult _lastProbe;
        private bool _userEditedFileName;
        private bool _userEditedFolder;

        public DownloadItem CreatedItem { get; private set; }

        public AddDownloadWindow(Window owner, QueueManager queue) : this(owner, queue, null)
        {
        }

        public AddDownloadWindow(Window owner, QueueManager queue, string initialUrl)
        {
            _queue = queue;
            _settings = queue.GetSettings();

            Owner = owner;
            Title = Loc.T("إضافة تنزيل جديد — Sharaf Downloader", "Add new download — Sharaf Downloader");
            Width = 600;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 760;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            ImageSource icon = UiTheme.LoadAppIconSource();
            if (icon != null) Icon = icon;

            BuildUi();
            if (!string.IsNullOrWhiteSpace(initialUrl))
            {
                _urlBox.Text = initialUrl.Trim();
            }
            Closing += delegate { CancelProbe(); };
            Loaded += delegate { _urlBox.Focus(); };
        }

        private void BuildUi()
        {
            UiTheme.InstallFluentStyles();
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel root = new StackPanel { Margin = new Thickness(20) };

            StackPanel header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(UiTheme.CreateAppLogo(32));
            header.Children.Add(new TextBlock { Text = Loc.T("إضافة تنزيل جديد", "Add new download"), FontSize = 18, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
            root.Children.Add(header);

            Border card = new Border { Background = UiTheme.BgSurface, BorderBrush = UiTheme.BorderLight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16) };
            StackPanel form = new StackPanel();

            form.Children.Add(MakeLabel(Loc.T("رابط التنزيل (HTTP / HTTPS):", "Download link (HTTP / HTTPS):")));
            Grid urlGrid = new Grid { Margin = new Thickness(0, 5, 0, 10) };
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            urlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _urlBox = UiTheme.CreateTextBox(true);
            _urlBox.TextChanged += delegate
            {
                _lastProbe = null;
                UpdateFileNameHintFromUrl();
                string u = (_urlBox.Text ?? "").Trim();
                if (u.StartsWith("http"))
                {
                    // Prefetch in background while user picks options:
                    // title (media) / probe (direct) ready at Start click.
                    YtDlpEngine.PrefetchTitle(u);
                    DownloadEngine.PrefetchProbe(u);
                    Task.Run(delegate
                    {
                        try
                        {
                            if (!YtDlpEngine.IsMediaUrl(u))
                            {
                                ProbeResult r = _queue.Engine.Probe(u, _settings.TimeoutSeconds, null, CancellationToken.None);
                                if (r != null && r.Success && (_urlBox.Text ?? "").Trim() == u) _lastProbe = r;
                            }
                        }
                        catch { }
                    });
                }
            };
            Grid.SetColumn(_urlBox, 0);
            urlGrid.Children.Add(_urlBox);

            Button pasteBtn = UiTheme.CreateButton(Loc.T("لصق", "Paste"), false, delegate
            {
                try { if (Clipboard.ContainsText()) _urlBox.Text = Clipboard.GetText().Trim(); } catch { }
            });
            pasteBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(pasteBtn, 1);
            urlGrid.Children.Add(pasteBtn);

            _probeBtn = UiTheme.CreateButton(Loc.T("فحص الرابط", "Check link"), false, OnProbeClicked);
            _probeBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(_probeBtn, 2);
            urlGrid.Children.Add(_probeBtn);
            form.Children.Add(urlGrid);

            _probeCard = new Border { Background = UiTheme.BgSubtle, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
            StackPanel probeStack = new StackPanel();
            _probeTitle = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.TextMain };
            _probeDetail = new TextBlock { FontSize = 11.5, Foreground = UiTheme.TextMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            probeStack.Children.Add(_probeTitle);
            probeStack.Children.Add(_probeDetail);
            _probeCard.Child = probeStack;
            form.Children.Add(_probeCard);

            form.Children.Add(MakeLabel(Loc.T("اسم الملف (اختياري):", "File name (optional):")));
            _fileNameBox = UiTheme.CreateTextBox(true);
            _fileNameBox.Margin = new Thickness(0, 5, 0, 10);
            _fileNameBox.KeyUp += delegate
            {
                _userEditedFileName = !string.IsNullOrWhiteSpace(_fileNameBox.Text);
                UpdateAutoFolder();
            };
            form.Children.Add(_fileNameBox);

            form.Children.Add(MakeLabel(Loc.T("مجلد الحفظ:", "Save folder:")));
            Grid folderGrid = new Grid { Margin = new Thickness(0, 5, 0, 10) };
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _folderBox = UiTheme.CreateTextBox(true);
            _folderBox.Text = _settings.DefaultSaveDirectory;
            _folderBox.KeyUp += delegate { _userEditedFolder = true; };
            Grid.SetColumn(_folderBox, 0);
            folderGrid.Children.Add(_folderBox);
            Button browseBtn = UiTheme.CreateButton(Loc.T("استعراض...", "Browse..."), false, OnBrowseFolder);
            browseBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(browseBtn, 1);
            folderGrid.Children.Add(browseBtn);
            form.Children.Add(folderGrid);

            // Queue / Priority / Connections row
            Grid optGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            optGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel p1 = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            p1.Children.Add(MakeLabel(Loc.T("قائمة الانتظار:", "Queue:")));
            _queueBox = UiTheme.CreateComboBox();
            _queueBox.Margin = new Thickness(0, 4, 0, 0);
            List<QueueDefinition> queues = _queue.GetQueuesSnapshot();
            for (int i = 0; i < queues.Count; i++)
                _queueBox.Items.Add(new ComboBoxItem { Content = Loc.QueueNameDisplay(queues[i]), Tag = queues[i].Id });
            if (_queueBox.Items.Count > 0) _queueBox.SelectedIndex = 0;
            p1.Children.Add(_queueBox);
            Grid.SetColumn(p1, 0);
            optGrid.Children.Add(p1);

            StackPanel p2 = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
            p2.Children.Add(MakeLabel(Loc.T("الأولوية:", "Priority:")));
            _priorityBox = UiTheme.CreateComboBox();
            _priorityBox.Margin = new Thickness(0, 4, 0, 0);
            _priorityBox.Items.Add(new ComboBoxItem { Content = Loc.T("عالية", "High"), Tag = DownloadPriority.High });
            _priorityBox.Items.Add(new ComboBoxItem { Content = Loc.T("متوسطة", "Medium"), Tag = DownloadPriority.Normal });
            _priorityBox.Items.Add(new ComboBoxItem { Content = Loc.T("منخفضة", "Low"), Tag = DownloadPriority.Low });
            _priorityBox.SelectedIndex = 1;
            p2.Children.Add(_priorityBox);
            Grid.SetColumn(p2, 1);
            optGrid.Children.Add(p2);

            StackPanel p3 = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            p3.Children.Add(MakeLabel(Loc.T("الاتصالات (تقسيم ذكي):", "Connections (smart split):")));
            _connectionsBox = UiTheme.CreateComboBox();
            _connectionsBox.Margin = new Thickness(0, 4, 0, 0);
            int[] choices = new int[] { 1, 2, 4, 8, 12, 16, 24, 32 };
            int sel = 2;
            for (int i = 0; i < choices.Length; i++)
            {
                _connectionsBox.Items.Add(choices[i]);
                if (choices[i] == _settings.DefaultConnections) sel = i;
            }
            _connectionsBox.SelectedIndex = sel;
            p3.Children.Add(_connectionsBox);
            Grid.SetColumn(p3, 2);
            optGrid.Children.Add(p3);
            form.Children.Add(optGrid);

            // Media type / quality row (YouTube, Facebook, Instagram, X...)
            Grid mediaGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            mediaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mediaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel mt = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            mt.Children.Add(MakeLabel(Loc.T("نوع التنزيل (لروابط الفيديو):", "Download type (for video links):")));
            _mediaTypeBox = UiTheme.CreateComboBox();
            _mediaTypeBox.Margin = new Thickness(0, 4, 0, 0);
            _mediaTypeBox.Items.Add(new ComboBoxItem { Content = Loc.T("فيديو", "Video"), Tag = "video" });
            _mediaTypeBox.Items.Add(new ComboBoxItem { Content = Loc.T("صوت فقط", "Audio only"), Tag = "audio" });
            _mediaTypeBox.SelectedIndex = 0;
            mt.Children.Add(_mediaTypeBox);
            Grid.SetColumn(mt, 0);
            mediaGrid.Children.Add(mt);
            _qualityPanel = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            _qualityPanel.Children.Add(MakeLabel(Loc.T("جودة الفيديو:", "Video quality:")));
            _qualityBox = UiTheme.CreateComboBox();
            _qualityBox.Margin = new Thickness(0, 4, 0, 0);
            _qualityBox.Items.Add(new ComboBoxItem { Content = Loc.T("أعلى جودة", "Best quality"), Tag = "best" });
            _qualityBox.Items.Add(new ComboBoxItem { Content = "1080p", Tag = "1080" });
            _qualityBox.Items.Add(new ComboBoxItem { Content = "720p", Tag = "720" });
            _qualityBox.Items.Add(new ComboBoxItem { Content = "480p", Tag = "480" });
            _qualityBox.Items.Add(new ComboBoxItem { Content = "360p", Tag = "360" });
            _qualityBox.SelectedIndex = 0;
            _qualityPanel.Children.Add(_qualityBox);
            Grid.SetColumn(_qualityPanel, 1);
            mediaGrid.Children.Add(_qualityPanel);
            _mediaTypeBox.SelectionChanged += delegate
            {
                ComboBoxItem c = _mediaTypeBox.SelectedItem as ComboBoxItem;
                _qualityPanel.Visibility = (c != null && (string)c.Tag == "audio") ? Visibility.Collapsed : Visibility.Visible;
            };
            form.Children.Add(mediaGrid);

            // Advanced Expander (SHA-256, Basic Auth, Custom Headers)
            Expander adv = new Expander();
            adv.Header = Loc.T("خيارات متقدمة (SHA-256 / تسجيل دخول / ترويسات مشفرة بواسطة DPAPI)", "Advanced options (SHA-256 / sign-in / DPAPI-encrypted headers)");
            adv.Foreground = UiTheme.Primary;
            adv.FontSize = 12;
            adv.FontWeight = FontWeights.SemiBold;
            adv.Margin = new Thickness(0, 4, 0, 0);

            StackPanel advPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            advPanel.Children.Add(MakeLabel(Loc.T("بصمة SHA-256 المتوقعة (اختياري للتحقق التلقائي):", "Expected SHA-256 hash (optional, for automatic verification):")));
            _shaBox = UiTheme.CreateTextBox(true);
            _shaBox.Margin = new Thickness(0, 4, 0, 8);
            advPanel.Children.Add(_shaBox);

            _useAuthCheck = UiTheme.CreateCheckBox(Loc.T("استخدام Basic Auth (تُحفظ مشفرة بـ Windows DPAPI)", "Use Basic Auth (stored encrypted with Windows DPAPI)"), false);
            advPanel.Children.Add(_useAuthCheck);

            Grid authGrid = new Grid { Margin = new Thickness(0, 4, 0, 8) };
            authGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            authGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel au = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            au.Children.Add(MakeLabel(Loc.T("اسم المستخدم:", "Username:")));
            _authUserBox = UiTheme.CreateTextBox(true);
            _authUserBox.Margin = new Thickness(0, 4, 0, 0);
            au.Children.Add(_authUserBox);
            Grid.SetColumn(au, 0);
            authGrid.Children.Add(au);

            StackPanel ap = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            ap.Children.Add(MakeLabel(Loc.T("كلمة المرور:", "Password:")));
            _authPassBox = UiTheme.CreatePasswordBox();
            _authPassBox.Margin = new Thickness(0, 4, 0, 0);
            ap.Children.Add(_authPassBox);
            Grid.SetColumn(ap, 1);
            authGrid.Children.Add(ap);
            advPanel.Children.Add(authGrid);

            Grid hr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            hr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel rf = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            rf.Children.Add(MakeLabel(Loc.T("Referer (اختياري):", "Referer (optional):")));
            _refererBox = UiTheme.CreateTextBox(true);
            _refererBox.Margin = new Thickness(0, 4, 0, 0);
            rf.Children.Add(_refererBox);
            Grid.SetColumn(rf, 0);
            hr.Children.Add(rf);

            StackPanel ua = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            ua.Children.Add(MakeLabel(Loc.T("User-Agent (اختياري):", "User-Agent (optional):")));
            _userAgentBox = UiTheme.CreateTextBox(true);
            _userAgentBox.Margin = new Thickness(0, 4, 0, 0);
            ua.Children.Add(_userAgentBox);
            Grid.SetColumn(ua, 1);
            hr.Children.Add(ua);
            advPanel.Children.Add(hr);

            advPanel.Children.Add(MakeLabel(Loc.T("ترويسات إضافية (سطر لكل ترويسة بصيغة Name: Value — تُشفَّر بواسطة DPAPI):", "Additional headers (one per line as Name: Value — encrypted with DPAPI):")));
            _customHeadersBox = UiTheme.CreateTextBox(true);
            _customHeadersBox.AcceptsReturn = true;
            _customHeadersBox.Height = 58;
            _customHeadersBox.VerticalContentAlignment = VerticalAlignment.Top;
            _customHeadersBox.Margin = new Thickness(0, 4, 0, 4);
            advPanel.Children.Add(_customHeadersBox);

            adv.Content = advPanel;
            form.Children.Add(adv);

            card.Child = form;
            root.Children.Add(card);

            // Footer
            Grid footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Button cancelBtn = UiTheme.CreateButton(Loc.T("إلغاء", "Cancel"), false, delegate { DialogResult = false; Close(); });
            cancelBtn.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(cancelBtn, 0);
            footer.Children.Add(cancelBtn);

            StackPanel actionBtns = new StackPanel { Orientation = Orientation.Horizontal };
            Button queueBtn = UiTheme.CreateButton(Loc.T("إضافة إلى قائمة الانتظار", "Add to queue"), false, delegate { Submit(false); });
            queueBtn.Margin = new Thickness(0, 0, 8, 0);
            actionBtns.Children.Add(queueBtn);
            actionBtns.Children.Add(UiTheme.CreateButton(Loc.T("ابدأ التنزيل الآن", "Start download now"), true, delegate { Submit(true); }));
            Grid.SetColumn(actionBtns, 1);
            footer.Children.Add(actionBtns);
            root.Children.Add(footer);

            sv.Content = root;
            Content = UiTheme.WrapWithFluentTitleBar(this, sv);
            KeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { DialogResult = false; Close(); } };
        }

        private TextBlock MakeLabel(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.TextMain };
        }

        private RequestOptions BuildRequestOptions()
        {
            RequestOptions ro = new RequestOptions();
            ro.Referer = (_refererBox.Text ?? "").Trim();
            ro.CustomUserAgent = (_userAgentBox.Text ?? "").Trim();
            if (_useAuthCheck.IsChecked == true)
            {
                ro.UseBasicAuth = true;
                ro.ProtectedAuthUsername = SecretStore.Protect(_authUserBox.Text ?? "");
                ro.ProtectedAuthPassword = SecretStore.Protect(_authPassBox.Password ?? "");
            }

            string rawHeaders = _customHeadersBox.Text ?? "";
            string[] lines = rawHeaders.Split(new string[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string name = lines[i].Substring(0, colon).Trim();
                string val = lines[i].Substring(colon + 1).Trim();
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(val)) continue;
                ro.Headers.Add(new HeaderEntry
                {
                    Name = name,
                    IsSensitive = true,
                    ProtectedValue = SecretStore.Protect(val)
                });
            }
            return ro;
        }

        private void UpdateFileNameHintFromUrl()
        {
            if (_userEditedFileName) return;
            Uri uri;
            if (Formatters.IsValidHttpUrl(_urlBox.Text, out uri))
            {
                string guessed = Formatters.ExtractFileNameFromHeadersOrUrl(null, uri.AbsoluteUri);
                if (!string.IsNullOrEmpty(guessed) && guessed != "download.bin")
                {
                    _fileNameBox.Text = guessed;
                    UpdateAutoFolder();
                }
            }
        }

        private void UpdateAutoFolder()
        {
            if (_userEditedFolder || !_settings.UseCategorySubfolders) return;
            string name = (_fileNameBox.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(name))
            {
                _folderBox.Text = Formatters.ResolveSaveDirectory(_settings.DefaultSaveDirectory, name, true);
            }
        }

        private void OnBrowseFolder(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = Loc.T("اختر مجلد حفظ التنزيل", "Choose download save folder");
                dlg.ShowNewFolderButton = true;
                if (!string.IsNullOrWhiteSpace(_folderBox.Text) && Directory.Exists(_folderBox.Text))
                    dlg.SelectedPath = _folderBox.Text;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    _folderBox.Text = dlg.SelectedPath;
                    _userEditedFolder = true;
                }
            }
        }

        private void CancelProbe()
        {
            if (_probeCts != null)
            {
                try { _probeCts.Cancel(); } catch { }
                try { _probeCts.Dispose(); } catch { }
                _probeCts = null;
            }
        }

        private void OnProbeClicked(object sender, RoutedEventArgs e)
        {
            string url = (_urlBox.Text ?? "").Trim();
            Uri uri;
            if (!Formatters.IsValidHttpUrl(url, out uri))
            {
                ShowProbeMessage(Loc.T("الرابط غير صالح", "Invalid link"), Loc.T("تأكد من أنه يبدأ بـ http:// أو https://", "Make sure it starts with http:// or https://"), UiTheme.RedSoft, UiTheme.Red);
                return;
            }

            CancelProbe();
            _probeCts = new CancellationTokenSource();
            CancellationToken ct = _probeCts.Token;
            RequestOptions reqOpts = BuildRequestOptions();
            _probeBtn.IsEnabled = false;
            ShowProbeMessage(Loc.T("جارٍ فحص الرابط...", "Checking link..."), Loc.T("يجري التحقق من حجم الملف ودعم Range من الخادم.", "Checking file size and Range support on the server."), UiTheme.BgSubtle, UiTheme.TextMain);

            Task.Run(delegate
            {
                ProbeResult res = _queue.Engine.Probe(url, _settings.TimeoutSeconds, reqOpts, ct);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _probeBtn.IsEnabled = true;
                    if (ct.IsCancellationRequested) return;
                    _lastProbe = res;
                    if (!res.Success)
                    {
                        ShowProbeMessage(Loc.T("تعذر فحص الرابط", "Couldn't check link"), res.ErrorMessage ?? Loc.T("خطأ غير معروف", "Unknown error"), UiTheme.RedSoft, UiTheme.Red);
                        return;
                    }
                    if (!_userEditedFileName || string.IsNullOrWhiteSpace(_fileNameBox.Text))
                    {
                        if (!string.IsNullOrWhiteSpace(res.SuggestedFileName))
                        {
                            _fileNameBox.Text = res.SuggestedFileName;
                            UpdateAutoFolder();
                        }
                    }

                    string sizeText = res.TotalBytes >= 0 ? Formatters.FormatBytes(res.TotalBytes) : Loc.T("غير معروف", "Unknown");
                    string rangeText = res.SupportsRange ? Loc.T("يدعم Range (تقسيم ديناميكي + استكمال)", "Supports Range (dynamic splitting + resume)") : Loc.T("لا يدعم Range (اتصال واحد)", "No Range support (single connection)");
                    string detail = string.Format(Loc.T("الحجم: {0}  •  التصنيف: {1}  •  الوضع: {2}", "Size: {0}  •  Category: {1}  •  Mode: {2}"), sizeText, Formatters.ClassifyCategory(_fileNameBox.Text), rangeText);
                    ShowProbeMessage(
                        res.SupportsRange ? Loc.T("الرابط جاهز للتنزيل المقسم الذكي", "Link is ready for smart segmented download") : Loc.T("الرابط جاهز للتنزيل باتصال واحد", "Link is ready for single-connection download"),
                        detail,
                        res.SupportsRange ? UiTheme.GreenSoft : UiTheme.AmberSoft,
                        res.SupportsRange ? UiTheme.Green : UiTheme.Amber);
                }));
            });
        }

        private void ShowProbeMessage(string title, string detail, Brush bg, Brush fg)
        {
            _probeCard.Visibility = Visibility.Visible;
            _probeCard.Background = bg;
            _probeTitle.Text = title;
            _probeTitle.Foreground = fg;
            _probeDetail.Text = detail;
            _probeDetail.Foreground = UiTheme.TextMain;
        }

        private void Submit(bool startImmediately)
        {
            string url = (_urlBox.Text ?? "").Trim();
            Uri uri;
            if (!Formatters.IsValidHttpUrl(url, out uri))
            {
                UiTheme.ShowMessage(this, Loc.T("من فضلك أدخل رابطًا صحيحًا يبدأ بـ http:// أو https://", "Please enter a valid link starting with http:// or https://"), Loc.T("رابط غير صالح", "Invalid link"), MessageBoxButton.OK, MessageBoxImage.Warning);
                _urlBox.Focus();
                return;
            }

            string folder = (_folderBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(folder))
            {
                UiTheme.ShowMessage(this, Loc.T("من فضلك اختر مجلد الحفظ.", "Please choose the save folder."), Loc.T("مجلد الحفظ مطلوب", "Save folder required"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string sha = (_shaBox.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(sha) && !SecretStore.IsValidSha256Hex(sha))
            {
                UiTheme.ShowMessage(this, Loc.T("يجب أن تكون بصمة SHA-256 مكونة من 64 حرفًا ست عشريًا (0-9, a-f).", "SHA-256 hash must be 64 hexadecimal characters (0-9, a-f)."), Loc.T("صيغة بصمة غير صحيحة", "Invalid hash format"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string fileName = (_fileNameBox.Text ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(fileName)) fileName = Formatters.SanitizeFileName(fileName);

            // Duplicate Detection!
            long hintBytes = _lastProbe != null ? _lastProbe.TotalBytes : -1;
            List<DownloadItem> dups = _queue.FindDuplicates(url, fileName, hintBytes);
            if (dups.Count > 0)
            {
                DownloadItem d = dups[0];
                MessageBoxResult dupRes = UiTheme.ShowMessage(this,
                    string.Format(Loc.T("تنبيه تكرار: يوجد تنزيل مشابه بالفعل في القائمة/السجل:\n• الملف: {0}\n• الحالة: {1}\n\nسيُنزَّل من جديد فعليًا كنسخة جديدة (2) ثم (3) ثم (4). هل تريد إضافته؟", "Duplicate alert: a similar download already exists in the queue/history:\n• File: {0}\n• Status: {1}\n\nIt will actually download again as a new copy (2), then (3), then (4). Add it?"),
                        d.FileName, Formatters.StatusToArabic(d.Status)),
                    Loc.T("كشف التكرار", "Duplicate detection"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (dupRes != MessageBoxResult.Yes) return;
            }

            try
            {
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                UiTheme.ShowMessage(this, Loc.T("تعذر إنشاء مجلد الحفظ أو الوصول إليه:\n", "Couldn't create/access the save folder:\n") + ex.Message, Loc.T("خطأ في المجلد", "Folder error"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            int conns = (_connectionsBox.SelectedItem is int) ? (int)_connectionsBox.SelectedItem : 4;
            string qId = "main";
            ComboBoxItem qi = _queueBox.SelectedItem as ComboBoxItem;
            if (qi != null && qi.Tag is string) qId = (string)qi.Tag;

            DownloadPriority prio = DownloadPriority.Normal;
            ComboBoxItem pi = _priorityBox.SelectedItem as ComboBoxItem;
            if (pi != null && pi.Tag is DownloadPriority) prio = (DownloadPriority)pi.Tag;

            RequestOptions reqOpts = BuildRequestOptions();
            if (YtDlpEngine.IsMediaUrl(url))
            {
                ComboBoxItem mt0 = _mediaTypeBox.SelectedItem as ComboBoxItem;
                if (mt0 != null && (string)mt0.Tag == "audio")
                {
                    if (string.IsNullOrWhiteSpace(fileName)) fileName = "audio.mp3";
                    else if (!fileName.ToLowerInvariant().EndsWith(".mp3"))
                        fileName = System.IO.Path.ChangeExtension(fileName, ".mp3");
                }
            }
            ComboBoxItem mtc0 = _mediaTypeBox != null ? _mediaTypeBox.SelectedItem as ComboBoxItem : null;
            ComboBoxItem qc0 = _qualityBox != null ? _qualityBox.SelectedItem as ComboBoxItem : null;
            QueueManager.PendingMediaType = mtc0 != null ? (string)mtc0.Tag : "video";
            QueueManager.PendingQuality = qc0 != null ? (string)qc0.Tag : "best";
            CreatedItem = _queue.AddDownload(url, folder, fileName, conns, startImmediately, _lastProbe, qId, prio, sha, reqOpts);
            if (CreatedItem != null && YtDlpEngine.IsMediaUrl(url))
            {
                ComboBoxItem mtc = _mediaTypeBox.SelectedItem as ComboBoxItem;
                ComboBoxItem qc = _qualityBox.SelectedItem as ComboBoxItem;
                CreatedItem.MediaType = mtc != null ? (string)mtc.Tag : "video";
                CreatedItem.Quality = qc != null ? (string)qc.Tag : "best";
                if (CreatedItem.MediaType == "audio" && string.IsNullOrWhiteSpace(fileName))
                    CreatedItem.FileName = "audio.mp3";
            }
            DialogResult = true;
            Close();
        }
    }
}
