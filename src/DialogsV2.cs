using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SharafDownloader
{
    // ================= 1. Batch Import Window =================
    public class BatchImportWindow : Window
    {
        private readonly QueueManager _queue;
        private readonly AppSettings _settings;
        private TextBox _urlsBox;
        private TextBox _folderBox;
        private ComboBox _queueBox;
        private ComboBox _priorityBox;
        private ComboBox _connBox;
        private CheckBox _skipDuplicates;
        private CheckBox _startNow;
        private TextBlock _summaryTxt;

        public int AddedCount { get; private set; }

        public BatchImportWindow(Window owner, QueueManager queue)
        {
            _queue = queue;
            _settings = queue.GetSettings();

            Owner = owner;
            Title = Loc.T("استيراد وتنزيل جماعي — Sharaf Downloader", "Batch import & download — Sharaf Downloader");
            Width = 600;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            ImageSource icon = UiTheme.LoadAppIconSource();
            if (icon != null) Icon = icon;

            BuildUi();
        }

        private void BuildUi()
        {
            UiTheme.InstallFluentStyles();
            StackPanel root = new StackPanel();
            root.Margin = new Thickness(20);

            TextBlock title = new TextBlock();
            title.Text = Loc.T("تنزيلات جماعية واستيراد روابط", "Batch downloads & link import");
            title.FontSize = 18;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = UiTheme.TextMain;
            title.Margin = new Thickness(0, 0, 0, 12);
            root.Children.Add(title);

            Border card = new Border();
            card.Background = UiTheme.BgSurface;
            card.BorderBrush = UiTheme.BorderLight;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(8);
            card.Padding = new Thickness(16);
            StackPanel form = new StackPanel();

            Grid hdr = new Grid();
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock lbl = MakeLabel(Loc.T("الصق الروابط (رابط في كل سطر — الأسطر التي تبدأ بـ # تُتجاهل):", "Paste links (one per line — lines starting with # are ignored):"));
            lbl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(lbl, 0);
            hdr.Children.Add(lbl);

            Button importTxtBtn = UiTheme.CreateSmallButton(Loc.T("استيراد من ملف .txt", "Import from .txt file"), UiTheme.PrimarySoft, UiTheme.Primary, UiTheme.PrimarySoft, OnImportFile);
            Grid.SetColumn(importTxtBtn, 1);
            hdr.Children.Add(importTxtBtn);
            form.Children.Add(hdr);

            _urlsBox = UiTheme.CreateTextBox(true);
            _urlsBox.AcceptsReturn = true;
            _urlsBox.Height = 160;
            _urlsBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _urlsBox.VerticalContentAlignment = VerticalAlignment.Top;
            _urlsBox.Margin = new Thickness(0, 6, 0, 6);
            _urlsBox.TextChanged += delegate { UpdatePreview(); };
            form.Children.Add(_urlsBox);

            _summaryTxt = new TextBlock();
            _summaryTxt.FontSize = 12;
            _summaryTxt.Foreground = UiTheme.TextMuted;
            _summaryTxt.Margin = new Thickness(0, 0, 0, 12);
            _summaryTxt.Text = Loc.T("صالح: 0  •  غير صالح: 0  •  مكرر: 0", "Valid: 0  •  Invalid: 0  •  Duplicate: 0");
            form.Children.Add(_summaryTxt);

            form.Children.Add(MakeLabel(Loc.T("مجلد الحفظ:", "Save folder:")));
            Grid fg = new Grid();
            fg.Margin = new Thickness(0, 6, 0, 12);
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _folderBox = UiTheme.CreateTextBox(true);
            _folderBox.Text = _settings.DefaultSaveDirectory;
            Grid.SetColumn(_folderBox, 0);
            fg.Children.Add(_folderBox);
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
            fg.Children.Add(browse);
            form.Children.Add(fg);

            Grid opts = new Grid();
            opts.Margin = new Thickness(0, 0, 0, 8);
            opts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            opts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            opts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel p1 = new StackPanel();
            p1.Margin = new Thickness(0, 0, 6, 0);
            p1.Children.Add(MakeLabel(Loc.T("قائمة الانتظار:", "Queue:")));
            _queueBox = UiTheme.CreateComboBox();
            _queueBox.Margin = new Thickness(0, 4, 0, 0);
            List<QueueDefinition> queues = _queue.GetQueuesSnapshot();
            for (int i = 0; i < queues.Count; i++)
                _queueBox.Items.Add(new ComboBoxItem { Content = Loc.QueueNameDisplay(queues[i]), Tag = queues[i].Id });
            if (_queueBox.Items.Count > 0) _queueBox.SelectedIndex = 0;
            p1.Children.Add(_queueBox);
            Grid.SetColumn(p1, 0);
            opts.Children.Add(p1);

            StackPanel p2 = new StackPanel();
            p2.Margin = new Thickness(3, 0, 3, 0);
            p2.Children.Add(MakeLabel(Loc.T("الأولوية:", "Priority:")));
            _priorityBox = UiTheme.CreateComboBox();
            _priorityBox.Margin = new Thickness(0, 4, 0, 0);
            _priorityBox.Items.Add(new ComboBoxItem { Content = Loc.T("عالية", "High"), Tag = DownloadPriority.High });
            _priorityBox.Items.Add(new ComboBoxItem { Content = Loc.T("متوسطة", "Medium"), Tag = DownloadPriority.Normal });
            _priorityBox.Items.Add(new ComboBoxItem { Content = Loc.T("منخفضة", "Low"), Tag = DownloadPriority.Low });
            _priorityBox.SelectedIndex = 1;
            p2.Children.Add(_priorityBox);
            Grid.SetColumn(p2, 1);
            opts.Children.Add(p2);

            StackPanel p3 = new StackPanel();
            p3.Margin = new Thickness(6, 0, 0, 0);
            p3.Children.Add(MakeLabel(Loc.T("الاتصالات لكل ملف:", "Connections per file:")));
            _connBox = UiTheme.CreateComboBox();
            _connBox.Margin = new Thickness(0, 4, 0, 0);
            int[] choices = new int[] { 1, 2, 4, 8, 12, 16, 24, 32 };
            int sel = 2;
            for (int i = 0; i < choices.Length; i++)
            {
                _connBox.Items.Add(choices[i]);
                if (choices[i] == _settings.DefaultConnections) sel = i;
            }
            _connBox.SelectedIndex = sel;
            p3.Children.Add(_connBox);
            Grid.SetColumn(p3, 2);
            opts.Children.Add(p3);
            form.Children.Add(opts);

            _skipDuplicates = UiTheme.CreateCheckBox(Loc.T("تخطي الروابط المكررة الموجودة بالفعل في القائمة/السجل", "Skip duplicate links already in the queue/history"), false);
            _startNow = UiTheme.CreateCheckBox(Loc.T("ابدأ تشغيل القائمة مباشرة بعد الإضافة", "Start the queue immediately after adding"), false);
            form.Children.Add(_skipDuplicates);
            form.Children.Add(_startNow);

            card.Child = form;
            root.Children.Add(card);

            StackPanel footer = new StackPanel();
            footer.Orientation = Orientation.Horizontal;
            footer.HorizontalAlignment = HorizontalAlignment.Left;
            footer.Margin = new Thickness(0, 14, 0, 0);

            Button addAll = UiTheme.CreateButton(Loc.T("إضافة الكل إلى القائمة", "Add all to queue"), true, OnAddAll);
            addAll.Margin = new Thickness(0, 0, 8, 0);
            footer.Children.Add(addAll);
            footer.Children.Add(UiTheme.CreateButton(Loc.T("إلغاء", "Cancel"), false, delegate { DialogResult = false; Close(); }));
            root.Children.Add(footer);

            Content = UiTheme.WrapWithFluentTitleBar(this, root);
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };
        }

        private TextBlock MakeLabel(string text)
        {
            return new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.TextMain };
        }

        private void OnImportFile(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.OpenFileDialog dlg = new System.Windows.Forms.OpenFileDialog())
            {
                dlg.Filter = Loc.T("ملفات نصية (*.txt)|*.txt|كل الملفات (*.*)|*.*", "Text files (*.txt)|*.txt|All files (*.*)|*.*");
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    try
                    {
                        string text = File.ReadAllText(dlg.FileName);
                        _urlsBox.Text = string.IsNullOrWhiteSpace(_urlsBox.Text) ? text : (_urlsBox.Text + "\r\n" + text);
                    }
                    catch (Exception ex)
                    {
                        UiTheme.ShowMessage(this, Loc.T("تعذر قراءة الملف:\n", "Couldn't read file:\n") + ex.Message, Loc.T("خطأ", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void UpdatePreview()
        {
            int invalid, dupInput;
            List<string> valid = Formatters.ParseBatchUrls(_urlsBox.Text, out invalid, out dupInput);
            _summaryTxt.Text = string.Format(Loc.T("روابط صالحة: {0}  •  غير صالحة: {1}  •  مكررة بالنص: {2}", "Valid links: {0}  •  Invalid: {1}  •  Exact duplicates: {2}"), valid.Count, invalid, dupInput);
        }

        private void OnAddAll(object sender, RoutedEventArgs e)
        {
            int invalid, dupInput;
            List<string> urls = Formatters.ParseBatchUrls(_urlsBox.Text, out invalid, out dupInput);
            if (urls.Count == 0)
            {
                UiTheme.ShowMessage(this, Loc.T("لا توجد روابط صالحة للإضافة.", "No valid links to add."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string baseDir = (_folderBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                UiTheme.ShowMessage(this, Loc.T("من فضلك اختر مجلد الحفظ.", "Please choose the save folder."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string qId = "main";
            ComboBoxItem qi = _queueBox.SelectedItem as ComboBoxItem;
            if (qi != null && qi.Tag is string) qId = (string)qi.Tag;

            DownloadPriority prio = DownloadPriority.Normal;
            ComboBoxItem pi = _priorityBox.SelectedItem as ComboBoxItem;
            if (pi != null && pi.Tag is DownloadPriority) prio = (DownloadPriority)pi.Tag;

            int conns = (_connBox.SelectedItem is int) ? (int)_connBox.SelectedItem : 4;
            bool skipDup = _skipDuplicates.IsChecked == true;
            bool start = _startNow.IsChecked == true;

            int added = 0;
            int skipped = 0;
            for (int i = 0; i < urls.Count; i++)
            {
                string url = urls[i];
                if (skipDup && _queue.FindDuplicates(url, null, -1).Count > 0)
                {
                    skipped++;
                    continue;
                }
                string guessedName = Formatters.ExtractFileNameFromHeadersOrUrl(null, url);
                string targetDir = Formatters.ResolveSaveDirectory(baseDir, guessedName, _settings.UseCategorySubfolders);
                _queue.AddDownload(url, targetDir, guessedName, conns, start, null, qId, prio, null, null);
                added++;
            }

            AddedCount = added;
            UiTheme.ShowMessage(this,
                string.Format(Loc.T("تمت إضافة {0} رابط بنجاح.{1}", "Added {0} link(s) successfully.{1}"), added, skipped > 0 ? Loc.T("\nتم تخطي ", "\nSkipped ") + skipped + Loc.T(" رابط مكرر.", " duplicate link(s).") : ""),
                Loc.T("الاستيراد الجماعي", "Batch import"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
    }

    // ================= 2. Queue & Scheduler Manager Window =================
    public class QueueManagerWindow : Window
    {
        private readonly QueueManager _queue;
        private ListBox _queuesList;
        private TextBox _nameBox;
        private ComboBox _maxConcBox;
        private CheckBox _pausedCheck;
        private CheckBox _scheduleCheck;
        private TextBox _startTimeBox;
        private TextBox _stopTimeBox;
        private ComboBox _postActionBox;
        private TextBox _queueSpeedBox;
        private TextBox _queueFolderBox;
        private Button _deleteBtn;
        private QueueDefinition _selected;

        public QueueManagerWindow(Window owner, QueueManager queue)
        {
            _queue = queue;
            Owner = owner;
            Title = Loc.T("إدارة قوائم الانتظار والجدولة — Sharaf Downloader", "Queue & Scheduling Manager — Sharaf Downloader");
            Width = 640;
            Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            ImageSource icon = UiTheme.LoadAppIconSource();
            if (icon != null) Icon = icon;

            BuildUi();
            ReloadList(null);
        }

        private void BuildUi()
        {
            UiTheme.InstallFluentStyles();
            DockPanel root = new DockPanel();
            root.Margin = new Thickness(18);

            TextBlock title = new TextBlock();
            title.Text = Loc.T("قوائم الانتظار المتعددة والجدولة", "Multiple queues & scheduling");
            title.FontSize = 18;
            title.FontWeight = FontWeights.Bold;
            title.Foreground = UiTheme.TextMain;
            title.Margin = new Thickness(0, 0, 0, 12);
            DockPanel.SetDock(title, Dock.Top);
            root.Children.Add(title);

            StackPanel footer = new StackPanel();
            footer.Orientation = Orientation.Horizontal;
            footer.HorizontalAlignment = HorizontalAlignment.Left;
            footer.Margin = new Thickness(0, 12, 0, 0);
            footer.Children.Add(UiTheme.CreateButton(Loc.T("إغلاق", "Close"), false, delegate { Close(); }));
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            Grid body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border leftCard = new Border { Background = UiTheme.BgSurface, BorderBrush = UiTheme.BorderLight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10) };
            DockPanel lp = new DockPanel();
            Button newQ = UiTheme.CreateButton(Loc.T("+ قائمة جديدة", "+ New queue"), true, delegate
            {
                QueueDefinition created = _queue.AddOrUpdateQueue(new QueueDefinition
                {
                    Id = "q-" + Guid.NewGuid().ToString("N").Substring(0, 6),
                    Name = Loc.T("قائمة مخصصة", "Custom queue"),
                    MaxConcurrentDownloads = 1,
                    DaysMask = 127
                });
                ReloadList(created != null ? created.Id : null);
            });
            newQ.Margin = new Thickness(0, 8, 0, 0);
            DockPanel.SetDock(newQ, Dock.Bottom);
            lp.Children.Add(newQ);

            _queuesList = new ListBox();
            _queuesList.BorderThickness = new Thickness(0);
            _queuesList.Background = Brushes.Transparent;
            _queuesList.SelectionChanged += delegate { OnQueueSelected(); };
            lp.Children.Add(_queuesList);
            leftCard.Child = lp;
            Grid.SetColumn(leftCard, 0);
            body.Children.Add(leftCard);

            Border rightCard = new Border { Background = UiTheme.BgSurface, BorderBrush = UiTheme.BorderLight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16) };
            StackPanel form = new StackPanel();

            form.Children.Add(MakeLabel(Loc.T("اسم القائمة:", "Queue name:")));
            _nameBox = UiTheme.CreateTextBox(false);
            _nameBox.Margin = new Thickness(0, 4, 0, 10);
            form.Children.Add(_nameBox);

            Grid row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock cl = MakeLabel(Loc.T("أقصى عدد تنزيلات متزامنة:", "Max concurrent downloads:"));
            cl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cl, 0);
            row.Children.Add(cl);
            _maxConcBox = UiTheme.CreateComboBox();
            _maxConcBox.Width = 80;
            for (int i = 1; i <= 6; i++) _maxConcBox.Items.Add(i);
            Grid.SetColumn(_maxConcBox, 1);
            row.Children.Add(_maxConcBox);
            form.Children.Add(row);

            _pausedCheck = UiTheme.CreateCheckBox(Loc.T("إيقاف هذه القائمة مؤقتًا", "Pause this queue"), false);
            form.Children.Add(_pausedCheck);

            form.Children.Add(MakeLabel(Loc.T("حد سرعة القائمة (KB/s — 0 بدون حد):", "Queue speed limit (KB/s — 0 = unlimited):")));
            _queueSpeedBox = UiTheme.CreateTextBox(true);
            _queueSpeedBox.Margin = new Thickness(0, 4, 0, 10);
            form.Children.Add(_queueSpeedBox);

            form.Children.Add(MakeLabel(Loc.T("مجلد حفظ القائمة (فارغ = الافتراضي):", "Queue save folder (empty = default):")));
            _queueFolderBox = UiTheme.CreateTextBox(true);
            _queueFolderBox.Margin = new Thickness(0, 4, 0, 10);
            form.Children.Add(_queueFolderBox);

            Border sep = new Border { Height = 1, Background = UiTheme.BorderLight, Margin = new Thickness(0, 8, 0, 8) };
            form.Children.Add(sep);

            _scheduleCheck = UiTheme.CreateCheckBox(Loc.T("تفعيل الجدولة التلقائية (تشغيل وإيقاف يومي)", "Enable automatic scheduling (daily start/stop)"), false);
            form.Children.Add(_scheduleCheck);

            Grid times = new Grid { Margin = new Thickness(0, 6, 0, 10) };
            times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            times.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel st = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            st.Children.Add(MakeLabel(Loc.T("وقت البدء (HH:mm):", "Start time (HH:mm):")));
            _startTimeBox = UiTheme.CreateTextBox(true);
            _startTimeBox.Margin = new Thickness(0, 4, 0, 0);
            st.Children.Add(_startTimeBox);
            Grid.SetColumn(st, 0);
            times.Children.Add(st);

            StackPanel sp = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            sp.Children.Add(MakeLabel(Loc.T("وقت الإيقاف (HH:mm):", "Stop time (HH:mm):")));
            _stopTimeBox = UiTheme.CreateTextBox(true);
            _stopTimeBox.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(_stopTimeBox);
            Grid.SetColumn(sp, 1);
            times.Children.Add(sp);
            form.Children.Add(times);

            form.Children.Add(MakeLabel(Loc.T("إجراء لمرة واحدة بعد اكتمال هذه القائمة (باختيار صريح):", "One-time action after this queue completes (explicit choice):")));
            _postActionBox = UiTheme.CreateComboBox();
            _postActionBox.Margin = new Thickness(0, 4, 0, 12);
            _postActionBox.Items.Add(new ComboBoxItem { Content = Loc.T("لا شيء (افتراضي)", "None (default)"), Tag = PostQueueAction.None });
            _postActionBox.Items.Add(new ComboBoxItem { Content = Loc.T("نوم الجهاز (مع عداد إلغاء 60 ثانية)", "Sleep (with 60-second cancel countdown)"), Tag = PostQueueAction.Sleep });
            _postActionBox.Items.Add(new ComboBoxItem { Content = Loc.T("إيقاف التشغيل (مع عداد إلغاء 60 ثانية)", "Shut down (with 60-second cancel countdown)"), Tag = PostQueueAction.Shutdown });
            form.Children.Add(_postActionBox);

            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal };
            Button saveBtn = UiTheme.CreateButton(Loc.T("حفظ تعديلات القائمة", "Save queue changes"), true, OnSaveQueue);
            saveBtn.Margin = new Thickness(0, 0, 8, 0);
            btns.Children.Add(saveBtn);

            _deleteBtn = UiTheme.CreateSmallButton(Loc.T("حذف القائمة", "Delete queue"), UiTheme.RedSoft, UiTheme.Red, UiTheme.RedSoft, OnDeleteQueue);
            btns.Children.Add(_deleteBtn);
            form.Children.Add(btns);

            rightCard.Child = form;
            Grid.SetColumn(rightCard, 2);
            body.Children.Add(rightCard);

            root.Children.Add(body);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);
        }

        private TextBlock MakeLabel(string t)
        {
            return new TextBlock { Text = t, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.TextMain };
        }

        private void ReloadList(string selectId)
        {
            _queuesList.Items.Clear();
            List<QueueDefinition> list = _queue.GetQueuesSnapshot();
            int selIdx = 0;
            for (int i = 0; i < list.Count; i++)
            {
                ListBoxItem lbi = new ListBoxItem
                {
                    Content = Loc.QueueNameDisplay(list[i]) + (list[i].ScheduleEnabled ? " ⏰" : "") + (list[i].IsPaused ? Loc.T(" (موقوفة)", " (paused)") : ""),
                    Tag = list[i],
                    Padding = new Thickness(8, 6, 8, 6),
                    Foreground = UiTheme.TextMain
                };
                _queuesList.Items.Add(lbi);
                if (!string.IsNullOrEmpty(selectId) && list[i].Id == selectId) selIdx = i;
            }
            if (_queuesList.Items.Count > 0) _queuesList.SelectedIndex = selIdx;
        }

        private void OnQueueSelected()
        {
            ListBoxItem lbi = _queuesList.SelectedItem as ListBoxItem;
            if (lbi == null) return;
            _selected = lbi.Tag as QueueDefinition;
            if (_selected == null) return;

            _nameBox.Text = _selected.Name;
            _maxConcBox.SelectedItem = Math.Max(1, Math.Min(6, _selected.MaxConcurrentDownloads));
            _pausedCheck.IsChecked = _selected.IsPaused;
            _scheduleCheck.IsChecked = _selected.ScheduleEnabled;
            _startTimeBox.Text = _selected.StartTime ?? "01:00";
            _stopTimeBox.Text = _selected.StopTime ?? "06:00";
            _postActionBox.SelectedIndex = (int)_selected.ActionOnComplete;
            _queueSpeedBox.Text = _selected.SpeedLimitKBps.ToString();
            _queueFolderBox.Text = _selected.SaveDirectory ?? "";
            _deleteBtn.IsEnabled = !_selected.IsBuiltIn;
        }

        private void OnSaveQueue(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            if (string.IsNullOrWhiteSpace(_nameBox.Text))
            {
                UiTheme.ShowMessage(this, Loc.T("اسم القائمة لا يمكن أن يكون فارغًا.", "Queue name cannot be empty."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            TimeSpan dummy;
            if (_scheduleCheck.IsChecked == true && !Formatters.TryParseTimeOfDay(_startTimeBox.Text, out dummy))
            {
                UiTheme.ShowMessage(this, Loc.T("صيغة وقت البدء غير صحيحة. استخدم HH:mm مثل 01:30", "Invalid start time format. Use HH:mm, e.g. 01:30"), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _selected.Name = _nameBox.Text.Trim();
            if (_maxConcBox.SelectedItem is int) _selected.MaxConcurrentDownloads = (int)_maxConcBox.SelectedItem;
            _selected.IsPaused = _pausedCheck.IsChecked == true;
            _selected.ScheduleEnabled = _scheduleCheck.IsChecked == true;
            _selected.StartTime = (_startTimeBox.Text ?? "").Trim();
            _selected.StopTime = (_stopTimeBox.Text ?? "").Trim();
            ComboBoxItem pi = _postActionBox.SelectedItem as ComboBoxItem;
            _selected.ActionOnComplete = (pi != null && pi.Tag is PostQueueAction) ? (PostQueueAction)pi.Tag : PostQueueAction.None;

            int qSpeed;
            _selected.SpeedLimitKBps = int.TryParse((_queueSpeedBox.Text ?? "0").Trim(), out qSpeed) ? Math.Max(0, qSpeed) : 0;
            _selected.SaveDirectory = (_queueFolderBox.Text ?? "").Trim();
            _queue.AddOrUpdateQueue(_selected);
            ReloadList(_selected.Id);
            UiTheme.ShowMessage(this, Loc.T("تم حفظ إعدادات القائمة.", "Queue settings saved."), Loc.T("Sharaf Downloader", "Sharaf Downloader"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnDeleteQueue(object sender, RoutedEventArgs e)
        {
            if (_selected == null || _selected.IsBuiltIn) return;
            if (_queue.DeleteCustomQueue(_selected.Id))
            {
                ReloadList("main");
            }
        }
    }

    // ================= 3. Refresh Expired URL Dialog =================
    public class RefreshUrlWindow : Window
    {
        private readonly QueueManager _queue;
        private readonly DownloadItem _item;
        private TextBox _urlBox;
        private CheckBox _resumeAfter;

        public RefreshUrlWindow(Window owner, QueueManager queue, DownloadItem item)
        {
            _queue = queue;
            _item = item;
            Owner = owner;
            Title = Loc.T("تحديث رابط منتهي — Sharaf Downloader", "Update expired link — Sharaf Downloader");
            Width = 520;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            StackPanel root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = Loc.T("استكمال من رابط جديد لنفس الملف", "Resume from a new link for the same file"), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain, Margin = new Thickness(0, 0, 0, 8) });
            root.Children.Add(new TextBlock
            {
                Text = string.Format(Loc.T("الملف: {0}\nالتقدم المحفوظ: {1} من {2}\nالصق الرابط الجديد وسيستكمل Sharaf Downloader من البايت نفسه إذا كان حجم الملف متطابقًا.", "File: {0}\nSaved progress: {1} of {2}\nPaste the new link and Sharaf Downloader will resume from the same byte if the file size matches."),
                    item.FileName, Formatters.FormatBytes(item.DownloadedBytes), Formatters.FormatBytes(item.TotalBytes)),
                FontSize = 12,
                Foreground = UiTheme.TextMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            _urlBox = UiTheme.CreateTextBox(true);
            _urlBox.Text = item.Url;
            _urlBox.Margin = new Thickness(0, 0, 0, 10);
            root.Children.Add(_urlBox);

            _resumeAfter = UiTheme.CreateCheckBox(Loc.T("استكمال التنزيل فورًا بعد تحديث الرابط", "Resume download immediately after updating the link"), true);
            root.Children.Add(_resumeAfter);

            StackPanel footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
            Button ok = UiTheme.CreateButton(Loc.T("تحديث الرابط", "Update link"), true, delegate
            {
                Uri uri;
                if (!Formatters.IsValidHttpUrl(_urlBox.Text, out uri))
                {
                    UiTheme.ShowMessage(this, Loc.T("الرابط الجديد غير صالح.", "The new link is invalid."), Loc.T("تنبيه", "Alert"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (_queue.UpdateDownloadUrlForResume(_item.Id, uri.AbsoluteUri, null, false))
                {
                    if (_resumeAfter.IsChecked == true) _queue.StartItem(_item.Id, true);
                    DialogResult = true;
                    Close();
                }
            });
            ok.Margin = new Thickness(0, 0, 8, 0);
            footer.Children.Add(ok);
            footer.Children.Add(UiTheme.CreateButton(Loc.T("إلغاء", "Cancel"), false, delegate { Close(); }));
            root.Children.Add(footer);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);
        }
    }

    // ================= 4. Details & SHA-256 / Defender Window =================
    public class ItemDetailsWindow : Window
    {
        private readonly QueueManager _queue;
        private readonly string _itemId;
        private TextBox _expectedHashBox;
        private TextBlock _hashResultTxt;
        private TextBlock _defenderTxt;

        public ItemDetailsWindow(Window owner, QueueManager queue, DownloadItem item)
        {
            _queue = queue;
            _itemId = item.Id;

            Owner = owner;
            Title = Loc.T("تفاصيل التنزيل — ", "Download details — ") + item.FileName;
            Width = 580;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            BuildUi(item);
        }

        private void BuildUi(DownloadItem it)
        {
            UiTheme.InstallFluentStyles();
            StackPanel root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = it.FileName, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });

            Border card = new Border { Background = UiTheme.BgSurface, BorderBrush = UiTheme.BorderLight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16) };
            StackPanel sp = new StackPanel();

            AddInfoRow(sp, Loc.T("الحالة:", "Status:"), Formatters.StatusToArabic(it.Status) + (string.IsNullOrEmpty(it.StatusMessage) ? "" : " — " + it.StatusMessage));
            AddInfoRow(sp, Loc.T("الحجم:", "Size:"), Formatters.FormatBytes(it.DownloadedBytes) + " / " + Formatters.FormatBytes(it.TotalBytes));
            AddInfoRow(sp, Loc.T("التصنيف / الأولوية:", "Category / Priority:"), Loc.CategoryDisplay(it.Category) + "  •  " + Formatters.PriorityToArabic(it.Priority));
            AddInfoRow(sp, Loc.T("الوضع:", "Mode:"), it.UsedSegmentedMode ? string.Format(Loc.T("مقسم ({0} أجزاء، تقسيم ذكي: {1}، إعادة محاولة: {2})", "Segmented ({0} segments, smart split: {1}, retry: {2})"), it.ActiveSegmentCount, it.DynamicSplitCount, it.RetryCount) : string.Format(Loc.T("اتصال واحد (إعادة محاولة: {0})", "Single connection (retry: {0})"), it.RetryCount));
            AddInfoRow(sp, "ETag:", string.IsNullOrEmpty(it.ETag) ? "-" : it.ETag);
            AddInfoRow(sp, Loc.T("المسار:", "Path:"), string.IsNullOrEmpty(it.SavedFilePath) ? it.SaveDirectory : it.SavedFilePath);

            TextBox urlCopy = UiTheme.CreateTextBox(true);
            urlCopy.Text = it.Url;
            urlCopy.IsReadOnly = true;
            urlCopy.Margin = new Thickness(0, 6, 0, 10);
            sp.Children.Add(urlCopy);

            // SHA-256 verification
            Border sep = new Border { Height = 1, Background = UiTheme.BorderLight, Margin = new Thickness(0, 4, 0, 10) };
            sp.Children.Add(sep);
            sp.Children.Add(new TextBlock { Text = Loc.T("التحقق من سلامة الملف (SHA-256):", "File integrity check (SHA-256):"), FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain });

            Grid hg = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _expectedHashBox = UiTheme.CreateTextBox(true);
            _expectedHashBox.Text = it.ExpectedSha256 ?? "";
            Grid.SetColumn(_expectedHashBox, 0);
            hg.Children.Add(_expectedHashBox);
            Button verifyBtn = UiTheme.CreateButton(Loc.T("احسب وتحقق", "Calculate & verify"), true, OnVerifyHash);
            verifyBtn.IsEnabled = it.Status == DownloadStatus.Completed && !string.IsNullOrEmpty(it.SavedFilePath) && File.Exists(it.SavedFilePath);
            verifyBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(verifyBtn, 1);
            hg.Children.Add(verifyBtn);
            sp.Children.Add(hg);

            _hashResultTxt = new TextBlock { FontSize = 11.5, Foreground = UiTheme.TextMuted, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight, TextAlignment = TextAlignment.Right };
            if (!string.IsNullOrEmpty(it.ActualSha256))
            {
                _hashResultTxt.Text = "SHA-256: " + it.ActualSha256 + (it.ChecksumResult == ChecksumStatus.Matched ? "  [MATCH]" : (it.ChecksumResult == ChecksumStatus.Mismatch ? "  [MISMATCH!]" : ""));
                _hashResultTxt.Foreground = it.ChecksumResult == ChecksumStatus.Matched ? UiTheme.Green : (it.ChecksumResult == ChecksumStatus.Mismatch ? UiTheme.Red : UiTheme.TextMuted);
            }
            sp.Children.Add(_hashResultTxt);

            // Windows Defender scan
            Border sep2 = new Border { Height = 1, Background = UiTheme.BorderLight, Margin = new Thickness(0, 10, 0, 10) };
            sp.Children.Add(sep2);
            Grid dg = new Grid();
            dg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _defenderTxt = new TextBlock { Text = string.IsNullOrEmpty(it.DefenderMessage) ? Formatters.DefenderStatusToArabic(it.DefenderResult) : it.DefenderMessage, FontSize = 12, Foreground = UiTheme.TextMuted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_defenderTxt, 0);
            dg.Children.Add(_defenderTxt);
            Button scanBtn = UiTheme.CreateButton(Loc.T("فحص بـ Defender", "Scan with Defender"), false, OnScanDefender);
            scanBtn.IsEnabled = it.Status == DownloadStatus.Completed && !string.IsNullOrEmpty(it.SavedFilePath) && File.Exists(it.SavedFilePath);
            scanBtn.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(scanBtn, 1);
            dg.Children.Add(scanBtn);
            sp.Children.Add(dg);

            card.Child = sp;
            root.Children.Add(card);

            StackPanel footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
            footer.Children.Add(UiTheme.CreateButton(Loc.T("إغلاق", "Close"), false, delegate { Close(); }));
            root.Children.Add(footer);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);
        }

        private void AddInfoRow(StackPanel sp, string k, string v)
        {
            TextBlock t = new TextBlock { FontSize = 12, Foreground = UiTheme.TextMuted, Margin = new Thickness(0, 0, 0, 3), TextWrapping = TextWrapping.Wrap };
            t.Text = k + " " + v;
            sp.Children.Add(t);
        }

        private void OnVerifyHash(object sender, RoutedEventArgs e)
        {
            string expected = _expectedHashBox.Text ?? "";
            _hashResultTxt.Text = Loc.T("جارٍ حساب البصمة...", "Calculating hash...");
            _hashResultTxt.Foreground = UiTheme.TextMuted;
            Task.Run(delegate
            {
                bool ok = _queue.VerifyItemSha256(_itemId, expected);
                DownloadItem updated = _queue.GetItemSnapshot(_itemId);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (updated == null) return;
                    string label = updated.ChecksumResult == ChecksumStatus.Matched ? Loc.T("  [مطابق ✓]", "  [Match ✓]")
                        : (updated.ChecksumResult == ChecksumStatus.Mismatch ? Loc.T("  [غير مطابق ✕]", "  [Mismatch ✕]") : "");
                    _hashResultTxt.Text = "SHA-256: " + (updated.ActualSha256 ?? "-") + label;
                    _hashResultTxt.Foreground = updated.ChecksumResult == ChecksumStatus.Matched ? UiTheme.Green
                        : (updated.ChecksumResult == ChecksumStatus.Mismatch ? UiTheme.Red : UiTheme.TextMain);
                    if (!ok && updated.ChecksumResult == ChecksumStatus.Mismatch)
                    {
                        UiTheme.ShowMessage(this, Loc.T("تحذير: بصمة الملف لا تطابق البصمة المتوقعة!", "Warning: File hash doesn't match the expected hash!"), Loc.T("عدم تطابق SHA-256", "SHA-256 mismatch"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }));
            });
        }

        private void OnScanDefender(object sender, RoutedEventArgs e)
        {
            _defenderTxt.Text = Loc.T("جارٍ الفحص بواسطة Windows Defender...", "Scanning with Windows Defender...");
            _defenderTxt.Foreground = UiTheme.TextMuted;
            Task.Run(delegate
            {
                DefenderScanOutcome scan = _queue.RunDefenderScanForItem(_itemId);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _defenderTxt.Text = scan.Message;
                    _defenderTxt.Foreground = scan.Status == DefenderScanStatus.Clean ? UiTheme.Green
                        : (scan.Status == DefenderScanStatus.ThreatDetected ? UiTheme.Red : UiTheme.Amber);
                }));
            });
        }
    }

    // ================= 5. Explicit 60s Power Action Countdown =================
    public class PowerCountdownWindow : Window
    {
        private readonly PostQueueAction _action;
        private readonly DispatcherTimer _timer;
        private int _secondsLeft = 60;
        private TextBlock _countTxt;

        public PowerCountdownWindow(Window owner, string queueName, PostQueueAction action)
        {
            _action = action;
            Owner = owner;
            Title = Loc.T("تأكيد إجراء ما بعد الانتهاء — Sharaf Downloader", "Confirm post-completion action — Sharaf Downloader");
            Width = 440;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            string actionName = action == PostQueueAction.Shutdown ? Loc.T("إيقاف تشغيل الجهاز", "Shut down the device") : Loc.T("وضع الجهاز في حالة النوم", "Put the device to sleep");
            StackPanel root = new StackPanel { Margin = new Thickness(22) };
            root.Children.Add(new TextBlock { Text = Loc.T("اكتملت قائمة: ", "Queue completed: ") + queueName, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = UiTheme.TextMain, Margin = new Thickness(0, 0, 0, 8) });
            _countTxt = new TextBlock { FontSize = 13.5, Foreground = UiTheme.Amber, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
            _countTxt.Text = string.Format(Loc.T("سيتم {0} خلال {1} ثانية.", "{0} will happen in {1} seconds."), actionName, _secondsLeft);
            root.Children.Add(_countTxt);

            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            Button cancelBtn = UiTheme.CreateButton(Loc.T("إلغاء الإجراء فورًا", "Cancel action now"), true, delegate
            {
                _timer.Stop();
                DialogResult = false;
                Close();
            });
            btns.Children.Add(cancelBtn);
            root.Children.Add(btns);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += delegate
            {
                _secondsLeft--;
                if (_secondsLeft <= 0)
                {
                    _timer.Stop();
                    ExecuteAction();
                    DialogResult = true;
                    Close();
                }
                else
                {
                    _countTxt.Text = string.Format(Loc.T("سيتم {0} خلال {1} ثانية.", "{0} will happen in {1} seconds."), actionName, _secondsLeft);
                }
            };
            Closing += delegate { _timer.Stop(); };
            Loaded += delegate { _timer.Start(); };
        }

        private void ExecuteAction()
        {
            try
            {
                if (_action == PostQueueAction.Shutdown)
                {
                    Process.Start("shutdown.exe", "/s /t 0");
                }
                else if (_action == PostQueueAction.Sleep)
                {
                    System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
                }
            }
            catch { }
        }
    }
}
