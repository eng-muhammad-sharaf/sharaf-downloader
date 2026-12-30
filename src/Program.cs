using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows;

namespace SharafDownloader
{
    public static class Program
    {
        // Single instance: one named mutex decides ownership for the whole
        // user session (both the project copy and the installed copy share
        // it), and a named pipe lets a second launch ask the running
        // instance to show itself (or add a URL) before exiting.
        private const string SingleInstanceMutexName = @"Local\SharafDownloader.SingleInstance.v1";
        private const string SingleInstancePipeName = "SharafDownloader.SingleInstancePipe.v1";
        private static Mutex _singleInstanceMutex;
        private static volatile bool _showRequestedBeforeWindow;
        private static volatile string _pendingForwardedUrl;
        private static Action<string> _secondInstanceHandler;

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                // Explicit identity (v2): forces Windows to re-read the
                // taskbar/tray icon from the exe instead of serving the
                // stale cached icon (old gold frame + cream corners).
                try { SetCurrentProcessExplicitAppUserModelID("SharafDownloader.App.v2"); } catch { }
                DownloadEngine.ConfigureServicePoint();

                string customStatePath = null;
                string addUrl = null;
                bool startupPrompt = false;
                bool startupAuto = false;
                bool startupPromptApproved = false;
                int startupPromptTimeoutSeconds = 60;
                if (args != null)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (string.Equals(args[i], "--state", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        {
                            customStatePath = args[i + 1];
                            i++;
                        }
                        else if (string.Equals(args[i], "--add-url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        {
                            addUrl = args[i + 1];
                            i++;
                        }
                        else if (string.Equals(args[i], "--startup-prompt", StringComparison.OrdinalIgnoreCase))
                        {
                            startupPrompt = true;
                        }
                        else if (string.Equals(args[i], "--startup-auto", StringComparison.OrdinalIgnoreCase))
                        {
                            // Windows-start auto-open: start directly, no
                            // side notification question, hidden in the tray.
                            startupAuto = true;
                        }
                        else if (string.Equals(args[i], "--startup-prompt-approve", StringComparison.OrdinalIgnoreCase))
                        {
                            // Test hook: simulate approving the startup
                            // side notification without showing it.
                            startupPrompt = true;
                            startupPromptApproved = true;
                        }
                        else if (args[i] != null && args[i].StartsWith("--startup-prompt-timeout=", StringComparison.OrdinalIgnoreCase))
                        {
                            int seconds;
                            if (int.TryParse(args[i].Substring("--startup-prompt-timeout=".Length), out seconds) && seconds > 0)
                                startupPromptTimeoutSeconds = seconds;
                        }
                        else if (args[i] != null &&
                                 (args[i].StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                  args[i].StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                        {
                            addUrl = args[i];
                        }
                    }
                }

                // Normal launches are single-instance. A custom --state path
                // is test isolation and intentionally bypasses the guard.
                bool singleInstance = string.IsNullOrWhiteSpace(customStatePath);
                if (singleInstance && !TryAcquireSingleInstance())
                {
                    // Another instance is already running (visible, minimized
                    // or hidden in the tray): forward the request to it and
                    // exit immediately. Never create a second tray icon,
                    // bridge, queue or state writer.
                    if (startupPrompt || startupAuto)
                    {
                        // Already running: no duplicate, no redundant prompt.
                        SendToRunningInstance("STARTUP");
                    }
                    else if (!string.IsNullOrWhiteSpace(addUrl))
                    {
                        SendToRunningInstance("ADD\t" + addUrl);
                    }
                    else
                    {
                        SendToRunningInstance("SHOW");
                    }
                    return;
                }
                if (singleInstance) StartSingleInstancePipeServer();

                StateStorage storage = string.IsNullOrWhiteSpace(customStatePath)
                    ? new StateStorage()
                    : new StateStorage(customStatePath);

                DownloadEngine engine = new DownloadEngine();
                using (QueueManager queue = new QueueManager(storage, engine))
                {
                    AppSettings settings = queue.GetSettings();
                    Loc.SetLanguage(settings.Language);
                    UiTheme.ApplyTheme(settings.DarkMode);

                    Application app = new Application();
                    app.DispatcherUnhandledException += delegate(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                    {
                        UiTheme.ShowMessage(null,
                            Loc.T("حدث خطأ غير متوقع:\n", "An unexpected error occurred:\n") + e.Exception.Message,
                            Loc.T("Sharaf Downloader — خطأ", "Sharaf Downloader — Error"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        e.Handled = true;
                    };

                    if (startupPrompt && !startupAuto && !startupPromptApproved)
                    {
                        // Side Windows notification (notification center), never a
                        // center-screen dialog: click = start in the tray,
                        // ignore = do not start.
                        if (!AskStartupViaSideNotification(startupPromptTimeoutSeconds)
                            && !_showRequestedBeforeWindow
                            && string.IsNullOrWhiteSpace(_pendingForwardedUrl))
                        {
                            ReleaseSingleInstance();
                            return;
                        }
                    }

                    // Both Windows-start paths (auto-open, or approving the
                    // side notification) start hidden in the tray: the app
                    // runs fully (tray icon, bridge, queue) but the main
                    // window does not appear on screen. Only a manual
                    // launch shows the window. An explicit manual launch
                    // that arrived while the notification was pending
                    // still shows it.
                    bool startHiddenInTray = (startupAuto || startupPrompt)
                        && !_showRequestedBeforeWindow
                        && string.IsNullOrWhiteSpace(_pendingForwardedUrl)
                        && string.IsNullOrWhiteSpace(addUrl);

                    MainWindow window = new MainWindow(queue);
                    // The window may never be shown (tray start), so the
                    // app must not rely on last-window-close to exit:
                    // tray Quit closes the window, which shuts the app.
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    window.Closed += delegate { app.Shutdown(); };

                    // Second launches now reach the real window.
                    _secondInstanceHandler = delegate(string message)
                    {
                        window.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            window.RestoreFromTray();
                            string url = ParseForwardedUrl(message);
                            if (!string.IsNullOrWhiteSpace(url))
                                AddUrlToQueue(queue, queue.GetSettings(), url);
                        }));
                    };
                    if (_showRequestedBeforeWindow || !string.IsNullOrWhiteSpace(_pendingForwardedUrl))
                    {
                        string pendingUrl = _pendingForwardedUrl;
                        _pendingForwardedUrl = null;
                        _showRequestedBeforeWindow = false;
                        window.Dispatcher.BeginInvoke(new Action(delegate
                        {
                            window.RestoreFromTray();
                            if (!string.IsNullOrWhiteSpace(pendingUrl))
                                AddUrlToQueue(queue, queue.GetSettings(), pendingUrl);
                        }));
                    }

                    // Localhost bridge for the Brave/Chrome/Edge extension.
                    // Bound to 127.0.0.1 only, token-authenticated (see LocalBridgeServer).
                    LocalBridgeServer bridge = null;
                    try
                    {
                        bridge = new LocalBridgeServer(queue);
                        bridge.DownloadQueuedFromBrowser += delegate(DownloadItem item)
                        {
                            window.Dispatcher.BeginInvoke(new Action(delegate
                            {
                                window.OnBrowserDownloadQueued(item);
                            }));
                        };
                        window.AttachBridge(bridge);
                        if (settings.BrowserBridgeEnabled)
                            bridge.Start(settings.BrowserBridgePort);
                    }
                    catch
                    {
                        // Bridge failure must never stop the downloader itself.
                    }

                    if (!string.IsNullOrWhiteSpace(addUrl))
                        AddUrlToQueue(queue, settings, addUrl);

                    try
                    {
                        if (startHiddenInTray)
                            app.Run(); // Tray only: never show the window.
                        else
                            app.Run(window);
                    }
                    finally
                    {
                        if (bridge != null)
                        {
                            try { bridge.Dispose(); } catch { }
                        }
                        ReleaseSingleInstance();
                    }
                }
            }
            catch (Exception ex)
            {
                UiTheme.ShowMessage(null,
                    Loc.T("تعذر تشغيل البرنامج:\n", "Could not start the program:\n") + ex.Message,
                    Loc.T("Sharaf Downloader — خطأ عند التشغيل", "Sharaf Downloader — Startup Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }


        private static string ParseForwardedUrl(string message)
        {
            if (message != null && message.StartsWith("ADD\t", StringComparison.Ordinal))
                return message.Substring(4).Trim();
            return null;
        }

        private static void AddUrlToQueue(QueueManager queue, AppSettings settings, string url)
        {
            Uri uri;
            if (!Formatters.IsValidHttpUrl(url, out uri)) return;
            string fileName = Formatters.ExtractFileNameFromHeadersOrUrl(null, uri.AbsoluteUri);
            string dir = Formatters.ResolveSaveDirectory(
                settings.DefaultSaveDirectory, fileName, settings.UseCategorySubfolders);
            queue.AddDownload(uri.AbsoluteUri, dir, fileName,
                settings.DefaultConnections, true, null, "main",
                DownloadPriority.Normal, null, null);
        }

        private static bool TryAcquireSingleInstance()
        {
            try
            {
                _singleInstanceMutex = new Mutex(false, SingleInstanceMutexName);
                try
                {
                    return _singleInstanceMutex.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    // Previous owner died without releasing: ownership is
                    // ours now, so this launch becomes the instance.
                    return true;
                }
            }
            catch
            {
                // If the guard itself fails, do not block the app from
                // opening at all.
                _singleInstanceMutex = null;
                return true;
            }
        }

        private static void ReleaseSingleInstance()
        {
            Mutex mutex = _singleInstanceMutex;
            _singleInstanceMutex = null;
            if (mutex == null) return;
            try { mutex.ReleaseMutex(); } catch { }
            try { mutex.Dispose(); } catch { }
        }

        private static void SendToRunningInstance(string message)
        {
            // The server recreates its pipe between messages, so retry
            // briefly to cover that gap (and a just-starting instance).
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using (NamedPipeClientStream client = new NamedPipeClientStream(
                        ".", SingleInstancePipeName, PipeDirection.Out))
                    {
                        client.Connect(500);
                        byte[] bytes = Encoding.UTF8.GetBytes(message + "\n");
                        client.Write(bytes, 0, bytes.Length);
                        client.Flush();
                        return;
                    }
                }
                catch
                {
                    Thread.Sleep(200);
                }
            }
            // Mutex ownership already proved another instance exists; even
            // if the message could not be delivered, exiting is correct —
            // a duplicate tray icon / state writer is the worse outcome.
        }

        private static void StartSingleInstancePipeServer()
        {
            Thread thread = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(
                            SingleInstancePipeName, PipeDirection.In, 1,
                            PipeTransmissionMode.Byte, PipeOptions.None))
                        {
                            server.WaitForConnection();
                            using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                            {
                                string message = ReadBoundedLine(reader, 65536);
                                if (!string.IsNullOrWhiteSpace(message))
                                    OnSecondInstanceMessage(message.Trim());
                            }
                        }
                    }
                    catch
                    {
                        Thread.Sleep(200);
                    }
                }
            });
            thread.IsBackground = true;
            thread.Name = "SharafDownloader.SingleInstancePipe";
            thread.Start();
        }

        // Read one pipe line with a hard length cap: a local process
        // must not be able to grow this buffer without bound by
        // never sending a newline. Overlong lines are discarded.
        private static string ReadBoundedLine(StreamReader reader, int maxChars)
        {
            StringBuilder sb = new StringBuilder();
            int c;
            while ((c = reader.Read()) >= 0)
            {
                if (c == '\n') break;
                if (c == '\r') continue;
                sb.Append((char)c);
                if (sb.Length > maxChars) return null;
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        private static void OnSecondInstanceMessage(string message)
        {
            if (string.Equals(message, "STARTUP", StringComparison.Ordinal))
                return; // Already running: nothing to prompt or show.

            Action<string> handler = _secondInstanceHandler;
            if (handler != null)
            {
                handler(message);
                return;
            }

            // Window not created yet (e.g. startup notification pending):
            // an explicit launch means "open", so remember it.
            string url = ParseForwardedUrl(message);
            if (!string.IsNullOrWhiteSpace(url)) _pendingForwardedUrl = url;
            _showRequestedBeforeWindow = true;
        }

        // Shows the Windows-start question as a side notification from the
        // tray / notification center. Clicking the notification (or the tray
        // icon) opens the program; ignoring it until the timeout means the
        // program does not open and this process exits cleanly.
        private static bool AskStartupViaSideNotification(int timeoutSeconds)
        {
            bool open = false;
            using (System.Windows.Forms.NotifyIcon icon = new System.Windows.Forms.NotifyIcon())
            {
                icon.Icon = UiTheme.LoadTrayIcon();
                icon.Text = "Sharaf Downloader";
                icon.Visible = true;
                icon.BalloonTipTitle = "Sharaf Downloader";
                icon.BalloonTipText = Loc.WinT(
                    "هل تريد تشغيل البرنامج الآن في منطقة الإشعارات بجانب الساعة؟ انقر الإشعار لتشغيله هناك، أو تجاهله للإلغاء.",
                    "Do you want Sharaf Downloader to start now in the tray beside the clock? Click this notification to start it there, or ignore it to cancel.");
                icon.BalloonTipIcon = System.Windows.Forms.ToolTipIcon.Info;
                icon.BalloonTipClicked += delegate { open = true; };
                icon.MouseClick += delegate(object sender, System.Windows.Forms.MouseEventArgs e)
                {
                    if (e.Button == System.Windows.Forms.MouseButtons.Left) open = true;
                };

                icon.ShowBalloonTip(timeoutSeconds * 1000);

                DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
                while (!open && !_showRequestedBeforeWindow && DateTime.UtcNow < deadline)
                {
                    System.Windows.Forms.Application.DoEvents();
                    Thread.Sleep(50);
                }

                icon.Visible = false;
            }
            return open;
        }
    }
}
