using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SharafDownloader
{
    // Secure in-app Telegram login (TDLib). api_id/api_hash come from
    // my.telegram.org (the user's own app registration); phone, login
    // code and 2FA password are typed only here, never in chat.
    // Secrets are DPAPI-protected in settings; the session database
    // stays under LocalAppData on this PC.
    public class TelegramLoginWindow : Window
    {
        private readonly QueueManager _queue;
        private TextBox _apiIdBox;
        private PasswordBox _apiHashBox;
        private TextBox _phoneBox;
        private TextBlock _status;
        private Button _loginBtn;
        private Button _logoutBtn;

        public TelegramLoginWindow(Window owner, QueueManager queue)
        {
            _queue = queue;
            AppSettings s = queue.GetSettings();
            Owner = owner;
            Title = Loc.T("تسجيل دخول تيليجرام — Sharaf Downloader",
                "Telegram login — Sharaf Downloader");
            Width = 560;
            Height = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;
            ImageSource icon = UiTheme.LoadAppIconSource();
            if (icon != null) Icon = icon;
            BuildUi(s);
            RefreshStatus();
        }

        private TextBlock Label(string text)
        {
            return new TextBlock
            {
                Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.TextMain, Margin = new Thickness(0, 10, 0, 4),
                TextWrapping = TextWrapping.Wrap
            };
        }

        private void BuildUi(AppSettings s)
        {
            UiTheme.InstallFluentStyles();
            StackPanel root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = Loc.T("تسجيل دخول تيليجرام داخل البرنامج",
                    "Sign in to Telegram inside the app"),
                FontSize = 17, FontWeight = FontWeights.Bold,
                Foreground = UiTheme.TextMain, Margin = new Thickness(0, 0, 0, 6)
            });
            root.Children.Add(new TextBlock
            {
                Text = Loc.T(
                    "بهذا تسجّل دخولك بحسابك أنت، فينزّل البرنامج فيديوهات تيليجرام الكبيرة (التي يرفضها رابط المعاينة) وروابط القنوات الخاصة التي لديك حق الوصول إليها، بجودتها الأصلية. لا تُرسل أي بيانات إلى أي مكان آخر.",
                    "This signs in with your own account so the app can download large Telegram videos (the ones the preview link refuses) and private channel links you already have access to, at original quality. Nothing is sent anywhere else."),
                FontSize = 12, Foreground = UiTheme.TextMain,
                TextWrapping = TextWrapping.Wrap
            });

            root.Children.Add(Label(Loc.T(
                "1) افتح my.telegram.org وسجّل دخولك برقمك، ثم API development tools، وأنشئ تطبيقًا لتحصل على api_id وapi_hash:",
                "1) Open my.telegram.org, sign in with your number, then API development tools, and create an app to get api_id and api_hash:")));
            Button openBtn = UiTheme.CreateButton("my.telegram.org", false, delegate
            {
                try { Process.Start("https://my.telegram.org"); } catch { }
            });
            openBtn.HorizontalAlignment = HorizontalAlignment.Left;
            root.Children.Add(openBtn);

            root.Children.Add(Label("api_id:"));
            _apiIdBox = UiTheme.CreateTextBox(true);
            _apiIdBox.Text = s.TelegramApiId > 0 ? s.TelegramApiId.ToString() : "";
            root.Children.Add(_apiIdBox);

            root.Children.Add(Label("api_hash:"));
            _apiHashBox = UiTheme.CreatePasswordBox();
            _apiHashBox.Password = SecretStore.Unprotect(s.ProtectedTelegramApiHash);
            root.Children.Add(_apiHashBox);

            root.Children.Add(Label(Loc.T(
                "2) رقم هاتف تيليجرام بصيغة دولية (مثال +2010...):",
                "2) Telegram phone number in international format (e.g. +2010...):")));
            _phoneBox = UiTheme.CreateTextBox(true);
            _phoneBox.Text = SecretStore.Unprotect(s.ProtectedTelegramPhone);
            root.Children.Add(_phoneBox);

            StackPanel row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 16, 0, 0)
            };
            _loginBtn = UiTheme.CreateButton(
                Loc.T("تسجيل الدخول", "Sign in"), true, OnLogin);
            _loginBtn.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(_loginBtn);
            _logoutBtn = UiTheme.CreateButton(
                Loc.T("تسجيل الخروج", "Sign out"), false, OnLogout);
            _logoutBtn.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(_logoutBtn);
            row.Children.Add(UiTheme.CreateButton(
                Loc.T("إغلاق", "Close"), false, delegate { Close(); }));
            root.Children.Add(row);

            Border note = new Border
            {
                Background = UiTheme.PrimarySoft, CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 14, 0, 0)
            };
            _status = new TextBlock
            {
                FontSize = 12, Foreground = UiTheme.Primary,
                TextWrapping = TextWrapping.Wrap
            };
            note.Child = _status;
            root.Children.Add(note);

            Content = UiTheme.WrapWithFluentTitleBar(this, root);
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) Close();
            };
        }

        private void SetStatus(string text)
        {
            Dispatcher.BeginInvoke(new Action(delegate { _status.Text = text; }));
        }

        private void RefreshStatus()
        {
            AppSettings s = _queue.GetSettings();
            TdLibEngine.Configure(s);
            if (TdLibEngine.IsAuthorized)
                _status.Text = Loc.T("الحالة: مسجل الدخول إلى تيليجرام. الصق رابط t.me في البرنامج أو استخدم زر الشعار فوق الفيديو في Telegram Web.",
                    "Status: signed in to Telegram. Paste a t.me link in the app or use the logo button above the video in Telegram Web.");
            else if (TdLibEngine.IsConfigured)
                _status.Text = Loc.T("الحالة: البيانات محفوظة، لكن الجلسة غير مسجلة. اضغط «تسجيل الدخول» وأدخل الرمز الذي يصلك.",
                    "Status: details saved, but the session is not signed in. Press Sign in and enter the code you receive.");
            else
                _status.Text = Loc.T("الحالة: غير مسجل. أكمل الخطوتين أعلاه ثم اضغط «تسجيل الدخول».",
                    "Status: not signed in. Complete the two steps above, then press Sign in.");
        }

        private void OnLogin(object sender, RoutedEventArgs e)
        {
            int apiId;
            if (!int.TryParse((_apiIdBox.Text ?? "").Trim(), out apiId) || apiId <= 0)
            {
                SetStatus(Loc.T("api_id يجب أن يكون رقمًا من my.telegram.org.",
                    "api_id must be the number from my.telegram.org."));
                return;
            }
            string apiHash = (_apiHashBox.Password ?? "").Trim();
            string phone = (_phoneBox.Text ?? "").Trim();
            if (apiHash.Length < 16)
            {
                SetStatus(Loc.T("api_hash ناقص. انسخه كاملًا من my.telegram.org.",
                    "api_hash looks incomplete. Copy it fully from my.telegram.org."));
                return;
            }
            if (!phone.StartsWith("+") || phone.Length < 9)
            {
                SetStatus(Loc.T("اكتب رقم الهاتف بصيغة دولية تبدأ بـ + (مثال +2010...).",
                    "Write the phone in international format starting with + (e.g. +2010...)."));
                return;
            }
            AppSettings s = _queue.GetSettings();
            s.TelegramApiId = apiId;
            s.ProtectedTelegramApiHash = SecretStore.Protect(apiHash);
            s.ProtectedTelegramPhone = SecretStore.Protect(phone);
            if (string.IsNullOrEmpty(s.ProtectedTelegramDbKey))
                s.ProtectedTelegramDbKey = SecretStore.Protect(
                    SecretStore.GenerateRandomTokenHex(32));
            _queue.UpdateSettings(s);
            TdLibEngine.Configure(s);

            _loginBtn.IsEnabled = false;
            _logoutBtn.IsEnabled = false;
            SetStatus(Loc.T("جارٍ الاتصال بتيليجرام...", "Connecting to Telegram..."));
            Thread th = new Thread(new ThreadStart(delegate
            {
                string error = TdLibEngine.Login(Prompt, SetStatus);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _loginBtn.IsEnabled = true;
                    _logoutBtn.IsEnabled = true;
                    if (error == null)
                    {
                        _status.Text = Loc.T("تم تسجيل الدخول إلى تيليجرام بنجاح. الآن الصق رابط t.me في البرنامج واختر Video أو Audio.",
                            "Signed in to Telegram successfully. Now paste a t.me link in the app and choose Video or Audio.");
                        UiTheme.ShowMessage(this,
                            Loc.T("تم تسجيل الدخول إلى تيليجرام بنجاح.",
                                "Signed in to Telegram successfully."),
                            "Sharaf Downloader", MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    else
                    {
                        _status.Text = error;
                    }
                }));
            }));
            th.IsBackground = true;
            th.Start();
        }

        private void OnLogout(object sender, RoutedEventArgs e)
        {
            _loginBtn.IsEnabled = false;
            _logoutBtn.IsEnabled = false;
            SetStatus(Loc.T("جارٍ تسجيل الخروج...", "Signing out..."));
            Thread th = new Thread(new ThreadStart(delegate
            {
                string error = TdLibEngine.Logout();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _loginBtn.IsEnabled = true;
                    _logoutBtn.IsEnabled = true;
                    _status.Text = error ?? Loc.T("تم تسجيل الخروج من تيليجرام.",
                        "Signed out of Telegram.");
                }));
            }));
            th.IsBackground = true;
            th.Start();
        }

        // Called from the login thread; marshals a modal prompt.
        private string Prompt(string kind)
        {
            string result = null;
            Dispatcher.Invoke(new Action(delegate
            {
                TelegramPromptWindow dlg = new TelegramPromptWindow(this, kind);
                if (dlg.ShowDialog() == true) result = dlg.Value;
            }));
            return result;
        }
    }

    public class TelegramPromptWindow : Window
    {
        private TextBox _textBox;
        private PasswordBox _passwordBox;
        public string Value { get; private set; }

        public TelegramPromptWindow(Window owner, string kind)
        {
            bool isPassword = kind == "password";
            Owner = owner;
            Title = Loc.T("تيليجرام — Sharaf Downloader", "Telegram — Sharaf Downloader");
            Width = 420;
            Height = 240;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            FlowDirection = Loc.Direction;
            Background = UiTheme.BgApp;
            FontFamily = UiTheme.MainFont;

            StackPanel root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = isPassword
                    ? Loc.T("أدخل كلمة مرور التحقق بخطوتين لحساب تيليجرام:",
                        "Enter your Telegram two-step verification password:")
                    : Loc.T("أدخل رمز تسجيل الدخول الذي وصلك من تيليجرام:",
                        "Enter the login code Telegram sent you:"),
                FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.TextMain, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            if (isPassword)
            {
                _passwordBox = UiTheme.CreatePasswordBox();
                root.Children.Add(_passwordBox);
            }
            else
            {
                _textBox = UiTheme.CreateTextBox(true);
                root.Children.Add(_textBox);
            }
            StackPanel row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 16, 0, 0)
            };
            Button ok = UiTheme.CreateButton(Loc.T("تأكيد", "Confirm"), true, delegate
            {
                Value = isPassword ? _passwordBox.Password : (_textBox.Text ?? "").Trim();
                DialogResult = true;
                Close();
            });
            ok.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(ok);
            row.Children.Add(UiTheme.CreateButton(
                Loc.T("إلغاء", "Cancel"), false, delegate
                {
                    DialogResult = false;
                    Close();
                }));
            root.Children.Add(row);
            Content = UiTheme.WrapWithFluentTitleBar(this, root);
            Loaded += delegate
            {
                if (isPassword) _passwordBox.Focus();
                else _textBox.Focus();
            };
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    Value = isPassword ? _passwordBox.Password : (_textBox.Text ?? "").Trim();
                    DialogResult = true;
                    Close();
                }
                else if (e.Key == Key.Escape)
                {
                    DialogResult = false;
                    Close();
                }
            };
        }
    }
}
