using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SharafDownloader
{
    // Browser auto-detection with the user's approval (2026-12-28).
    //
    // The program watches for Chrome / Brave / Edge / Firefox being
    // installed (registry App Paths + known install folders) or opened
    // (running process, which also catches portable copies). The first
    // time a browser is seen, the program asks once: add the Sharaf
    // Downloader extension to it? Browsers block silent extension
    // installs, and this code never tries to bypass that: on approval it
    // only opens the browser's own extensions page plus the extension
    // folder and shows the Load-unpacked / temporary-add-on steps. The
    // final enable click is always the user's, inside the browser.
    //
    // Per-browser outcome is remembered in AppSettings
    // (BrowserExtensionStates: "brave=known;chrome=approved;..."):
    //   known    - already present when this feature first ran on an
    //              existing install; never prompted (no nagging).
    //   approved - user said yes; guided install was opened.
    //   declined - user said no; never prompted again.
    // A browser with no recorded state is new and prompts once.
    public class DetectedBrowser
    {
        public string Id;        // chrome | brave | edge | firefox
        public string Name;      // display name
        public string ExePath;   // full path to the browser exe
        public bool IsFirefox;
    }

    public enum BrowserPromptResult
    {
        Approved,
        Declined,
        Deferred   // dialog closed without choosing; ask again next run
    }

    public static class BrowserDetection
    {
        private class BrowserDef
        {
            public string Id;
            public string Name;
            public string ExeName;
            public bool IsFirefox;
            public string[] RelativePaths; // under PF / PF(x86) / LocalAppData
        }

        private static readonly BrowserDef[] Defs = new BrowserDef[]
        {
            new BrowserDef
            {
                Id = "chrome", Name = "Google Chrome", ExeName = "chrome.exe",
                RelativePaths = new string[] { @"Google\Chrome\Application\chrome.exe" }
            },
            new BrowserDef
            {
                Id = "brave", Name = "Brave", ExeName = "brave.exe",
                RelativePaths = new string[] { @"BraveSoftware\Brave-Browser\Application\brave.exe" }
            },
            new BrowserDef
            {
                Id = "edge", Name = "Microsoft Edge", ExeName = "msedge.exe",
                RelativePaths = new string[] { @"Microsoft\Edge\Application\msedge.exe" }
            },
            new BrowserDef
            {
                Id = "firefox", Name = "Mozilla Firefox", ExeName = "firefox.exe", IsFirefox = true,
                RelativePaths = new string[] { @"Mozilla Firefox\firefox.exe" }
            }
        };

        // All browsers currently installed or running on this PC.
        public static List<DetectedBrowser> DetectInstalled()
        {
            List<DetectedBrowser> found = new List<DetectedBrowser>();
            for (int i = 0; i < Defs.Length; i++)
            {
                string exe = FindExe(Defs[i]);
                if (exe == null) continue;
                found.Add(new DetectedBrowser
                {
                    Id = Defs[i].Id,
                    Name = Defs[i].Name,
                    ExePath = exe,
                    IsFirefox = Defs[i].IsFirefox
                });
            }
            return found;
        }

        private static string FindExe(BrowserDef def)
        {
            // 1) Registry App Paths (where Windows itself resolves the exe).
            string[] roots = new string[]
            {
                @"Software\Microsoft\Windows\CurrentVersion\App Paths\",
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\"
            };
            RegistryKey[] hives = new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine };
            for (int h = 0; h < hives.Length; h++)
            {
                for (int r = 0; r < roots.Length; r++)
                {
                    try
                    {
                        using (RegistryKey k = hives[h].OpenSubKey(roots[r] + def.ExeName))
                        {
                            string path = k != null ? k.GetValue(null) as string : null;
                            if (IsValidExe(path, def.ExeName)) return path.Trim().Trim('"');
                        }
                    }
                    catch { }
                }
            }

            // 2) Known install folders.
            string[] bases = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };
            for (int b = 0; b < bases.Length; b++)
            {
                if (string.IsNullOrEmpty(bases[b])) continue;
                for (int p = 0; p < def.RelativePaths.Length; p++)
                {
                    string candidate = Path.Combine(bases[b], def.RelativePaths[p]);
                    if (IsValidExe(candidate, def.ExeName)) return candidate;
                }
            }

            // 3) A running copy (covers portable browsers that were
            //    opened without being installed).
            try
            {
                string procName = Path.GetFileNameWithoutExtension(def.ExeName);
                Process[] procs = Process.GetProcessesByName(procName);
                for (int i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        string path = procs[i].MainModule.FileName;
                        if (IsValidExe(path, def.ExeName)) return path;
                    }
                    catch { }
                    finally { try { procs[i].Dispose(); } catch { } }
                }
            }
            catch { }

            return null;
        }

        private static bool IsValidExe(string path, string exeName)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string clean = path.Trim().Trim('"');
            if (!string.Equals(Path.GetFileName(clean), exeName, StringComparison.OrdinalIgnoreCase))
                return false;
            try { return File.Exists(clean); }
            catch { return false; }
        }

        // ===== Remembered per-browser state =====

        public static Dictionary<string, string> ParseStates(string raw)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return map;
            string[] parts = raw.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string[] kv = parts[i].Split('=');
                if (kv.Length != 2) continue;
                string id = kv[0].Trim().ToLowerInvariant();
                string state = kv[1].Trim().ToLowerInvariant();
                if (id.Length == 0 || state.Length == 0) continue;
                map[id] = state;
            }
            return map;
        }

        public static string FormatStates(Dictionary<string, string> map)
        {
            List<string> parts = new List<string>();
            // Stable order (Defs order first) so the saved value is readable.
            for (int i = 0; i < Defs.Length; i++)
            {
                string state;
                if (map.TryGetValue(Defs[i].Id, out state))
                    parts.Add(Defs[i].Id + "=" + state);
            }
            foreach (KeyValuePair<string, string> kv in map)
            {
                bool known = false;
                for (int i = 0; i < Defs.Length; i++)
                    if (Defs[i].Id == kv.Key) known = true;
                if (!known) parts.Add(kv.Key + "=" + kv.Value);
            }
            return string.Join(";", parts.ToArray());
        }

        // ===== Extension location / pages =====

        public static string ExtensionFolder(DetectedBrowser browser)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(root, browser.IsFirefox ? "browser-extension-firefox" : "browser-extension");
        }

        public static string ExtensionsPageUrl(DetectedBrowser browser)
        {
            if (browser.Id == "chrome") return "chrome://extensions/";
            if (browser.Id == "brave") return "brave://extensions/";
            if (browser.Id == "edge") return "edge://extensions/";
            return "about:debugging#/runtime/this-firefox";
        }

        // A signed .xpi next to the Firefox extension would install
        // permanently; without one, Firefox only allows a temporary
        // add-on (removed when Firefox closes). Never fabricate either.
        public static string SignedFirefoxXpi(DetectedBrowser browser)
        {
            try
            {
                string folder = ExtensionFolder(browser);
                if (!Directory.Exists(folder)) return null;
                string[] xpis = Directory.GetFiles(folder, "*.xpi");
                return xpis.Length > 0 ? xpis[0] : null;
            }
            catch { return null; }
        }

        // ===== The one-time approval prompt =====

        public static BrowserPromptResult ShowAddPrompt(Window owner, DetectedBrowser browser)
        {
            BrowserPromptResult result = BrowserPromptResult.Deferred;

            Window dlg = new Window
            {
                Title = Loc.T("متصفح جديد", "New browser"),
                Width = 460,
                SizeToContent = SizeToContent.Height,
                MinHeight = 170,
                MaxHeight = 560,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = (owner != null && owner.IsVisible)
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                Background = UiTheme.BgApp,
                Foreground = UiTheme.TextMain,
                FontFamily = UiTheme.MainFont,
                FlowDirection = Loc.Direction
            };
            if (owner != null && owner.IsVisible) dlg.Owner = owner;
            UiTheme.InstallFluentStyles();

            Grid root = new Grid { Margin = new Thickness(20, 18, 20, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            StackPanel texts = new StackPanel();
            texts.Children.Add(new TextBlock
            {
                Text = Loc.T("تم اكتشاف متصفح جديد: " + browser.Name,
                             "New browser detected: " + browser.Name),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.TextMain,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            texts.Children.Add(new TextBlock
            {
                Text = Loc.T(
                    "هل تريد إضافة إضافة Sharaf Downloader إلى " + browser.Name + "؟\n" +
                    "لن يثبّت البرنامج شيئًا من نفسه: عند الموافقة سيفتح صفحة إضافات المتصفح ومجلد الإضافة، وخطوة التفعيل الأخيرة تكون بيدك داخل المتصفح.",
                    "Add the Sharaf Downloader extension to " + browser.Name + "?\n" +
                    "Nothing is installed silently: if you approve, the browser's extensions page and the extension folder open, and the final enable step is yours inside the browser."),
                FontSize = 13,
                LineHeight = 20,
                Foreground = UiTheme.TextMain,
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetRow(texts, 0);
            root.Children.Add(texts);

            StackPanel btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            Button addBtn = UiTheme.CreateButton(
                Loc.T("إضافة إلى " + browser.Name, "Add to " + browser.Name), true,
                delegate { result = BrowserPromptResult.Approved; dlg.DialogResult = true; });
            addBtn.MinWidth = 92;
            addBtn.Margin = new Thickness(8, 0, 0, 0);
            addBtn.IsDefault = true;
            btnRow.Children.Add(addBtn);

            Button noBtn = UiTheme.CreateButton(
                Loc.T("لا، لا تسألني مجددًا", "No, don't ask again"), false,
                delegate { result = BrowserPromptResult.Declined; dlg.DialogResult = false; });
            noBtn.MinWidth = 92;
            noBtn.Margin = new Thickness(8, 0, 0, 0);
            btnRow.Children.Add(noBtn);

            Grid.SetRow(btnRow, 1);
            root.Children.Add(btnRow);

            Border frame = new Border
            {
                Background = UiTheme.BgSurface,
                BorderBrush = UiTheme.Primary,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = root
            };
            dlg.Content = UiTheme.WrapWithFluentTitleBar(dlg, frame);
            dlg.ShowDialog();
            return result;
        }

        // ===== Guided install after approval =====
        // Opens the browser's own extensions page and the extension
        // folder, then shows the exact steps. Returns nothing; failures
        // are reported inside the guide text instead of throwing.
        public static void OpenGuidedInstall(Window owner, DetectedBrowser browser)
        {
            string folder = ExtensionFolder(browser);
            string xpi = browser.IsFirefox ? SignedFirefoxXpi(browser) : null;
            bool browserOpened = false;
            bool folderOpened = false;

            try
            {
                // Firefox with a signed .xpi: handing the file to Firefox
                // shows its own install prompt (permanent). Otherwise
                // open the extensions/debug page for the manual steps.
                string arg = xpi != null ? "\"" + xpi + "\"" : ExtensionsPageUrl(browser);
                Process.Start(new ProcessStartInfo
                {
                    FileName = browser.ExePath,
                    Arguments = arg,
                    UseShellExecute = true
                });
                browserOpened = true;
            }
            catch { }

            try
            {
                if (Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = "\"" + folder + "\"",
                        UseShellExecute = true
                    });
                    folderOpened = true;
                }
            }
            catch { }

            string steps;
            if (browser.IsFirefox && xpi != null)
            {
                steps = Loc.T(
                    "1) في Firefox وافق على تثبيت الإضافة من النافذة التي ظهرت.\n" +
                    "2) افتح أيقونة إضافة Sharaf Downloader في Firefox، والصق مفتاح الربط من: الإعدادات ← المتصفح في هذا البرنامج، ثم احفظ حتى تظهر «متصل بالبرنامج».",
                    "1) In Firefox, approve installing the extension in the prompt that appeared.\n" +
                    "2) Open the Sharaf Downloader extension icon in Firefox, paste the link key from Settings > Browser in this program, and Save until it shows Connected.");
            }
            else if (browser.IsFirefox)
            {
                steps = Loc.T(
                    "1) في صفحة about:debugging اختر «This Firefox» ثم «Load Temporary Add-on».\n" +
                    "2) اختر ملف manifest.json داخل مجلد الإضافة المفتوح أمامك:\n" + folder + "\n" +
                    "3) افتح أيقونة إضافة Sharaf Downloader في Firefox، والصق مفتاح الربط من: الإعدادات ← المتصفح في هذا البرنامج، ثم احفظ حتى تظهر «متصل بالبرنامج».\n" +
                    "ملحوظة: الإضافة المؤقتة في Firefox تُزال عند إغلاق Firefox؛ التثبيت الدائم يحتاج ملف xpi موقّعًا من Mozilla.",
                    "1) On the about:debugging page choose \"This Firefox\", then \"Load Temporary Add-on\".\n" +
                    "2) Pick manifest.json inside the extension folder opened for you:\n" + folder + "\n" +
                    "3) Open the Sharaf Downloader extension icon in Firefox, paste the link key from Settings > Browser in this program, and Save until it shows Connected.\n" +
                    "Note: a temporary Firefox add-on is removed when Firefox closes; a permanent install needs a Mozilla-signed .xpi.");
            }
            else
            {
                steps = Loc.T(
                    "1) في صفحة إضافات " + browser.Name + " فعّل «Developer mode» (وضع المطوّر).\n" +
                    "2) اضغط «Load unpacked» واختر مجلد الإضافة المفتوح أمامك:\n" + folder + "\n" +
                    "3) افتح أيقونة إضافة Sharaf Downloader في المتصفح، والصق مفتاح الربط من: الإعدادات ← المتصفح في هذا البرنامج، ثم احفظ حتى تظهر «متصل بالبرنامج».",
                    "1) On the " + browser.Name + " extensions page, turn on Developer mode.\n" +
                    "2) Click \"Load unpacked\" and select the extension folder opened for you:\n" + folder + "\n" +
                    "3) Open the Sharaf Downloader extension icon in the browser, paste the link key from Settings > Browser in this program, and Save until it shows Connected.");
            }

            if (!browserOpened || !folderOpened)
            {
                steps += Loc.T(
                    "\n\nتعذّر فتح " + (!browserOpened ? "المتصفح" : "مجلد الإضافة") + " تلقائيًا؛ افتحه يدويًا: صفحة الإضافات " + ExtensionsPageUrl(browser) + " والمجلد:\n" + folder,
                    "\n\nCould not open the " + (!browserOpened ? "browser" : "extension folder") + " automatically; open it manually: extensions page " + ExtensionsPageUrl(browser) + " and folder:\n" + folder);
            }

            UiTheme.ShowMessage(owner, steps,
                Loc.T("إضافة Sharaf Downloader إلى " + browser.Name,
                      "Add Sharaf Downloader to " + browser.Name),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
