using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SharafDownloader
{
    // Telegram downloads through TDLib, the official Telegram client
    // library, using the user's own account. This is the robust path
    // for posts the public embed page withholds ("Media is too big")
    // and for private t.me/c links: Telegram Web's service worker
    // refuses extension-context fetches (302/403 in Brave), and
    // yt-dlp's telegram:embed extractor returns nothing for exactly
    // these posts. Only chats/channels the signed-in account can
    // already access are reachable; no DRM/paywall bypass.
    //
    // Credentials (api_id/api_hash from my.telegram.org, phone, code,
    // 2FA password) are entered only inside the app's login window,
    // never in chat. api_hash/phone/db-key are DPAPI-protected in
    // settings; the TDLib session database lives under LocalAppData.
    public static class TdLibEngine
    {
        public class Result
        {
            public bool Success;
            public bool NotConfigured;
            public bool NotAuthorized;
            public bool WasPaused;
            public bool WasCancelled;
            public string LocalPath;
            public string SuggestedName;
            public long Size;
            public string Error;
        }

        private static readonly object Gate = new object();
        private static int _apiId;
        private static string _apiHash = "";
        private static string _phone = "";
        private static string _dbKeyB64 = "";
        private static int _clientId;
        private static Thread _receiveThread;
        private static volatile string _authState = "";
        private static volatile string _authError = "";
        private static int _recvLogCount;
        private static readonly Dictionary<string, Pending> PendingByExtra =
            new Dictionary<string, Pending>();
        private static readonly Dictionary<int, FileState> Files =
            new Dictionary<int, FileState>();
        // One TDLib file download at a time. Audio + Video of the
        // same message share one file_id: running both together let
        // one worker delete/restart the cache under the other, and
        // the second sat at 100% with is_downloading_completed
        // never arriving until the stall timeout paused it.
        private static readonly SemaphoreSlim DownloadGate =
            new SemaphoreSlim(1, 1);

        private class Pending
        {
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public string Response;
        }
        private class FileState
        {
            public long Size;
            public long Downloaded;
            public bool Completed;
            public string Path;
        }
        private class TdException : Exception
        {
            public TdException(string message) : base(message) { }
        }

        // ---- native ----
        // Function pointers are resolved from the explicitly loaded
        // tdjson.dll module. P/Invoke by bare name does not search
        // tools\tdlib, so the receive thread died silently with
        // DllNotFoundException and login hung on "Downloading...".
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string procName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int TdCreateClientIdFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void TdSendFn(int clientId, byte[] request);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr TdReceiveFn(double timeout);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr TdExecuteFn(byte[] request);

        private static TdCreateClientIdFn td_create_client_id;
        private static TdSendFn td_send;
        private static TdReceiveFn td_receive;
        private static TdExecuteFn td_execute;

        private static T Resolve<T>(IntPtr module, string name) where T : class
        {
            IntPtr p = GetProcAddress(module, name);
            if (p == IntPtr.Zero)
                throw new TdException("tdjson.dll is missing " + name
                    + " (" + Marshal.GetLastWin32Error() + ")");
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        // Small diagnostic log (no secrets: auth state names and
        // error messages only) so a stuck login is diagnosable.
        private static readonly object LogGate = new object();
        private static void Log(string msg)
        {
            try
            {
                lock (LogGate)
                {
                    string path = Path.Combine(DataDir(), "tdlib.log");
                    File.AppendAllText(path,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                        + " " + msg + Environment.NewLine);
                }
            }
            catch { }
        }

        private static byte[] Utf8Z(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            byte[] z = new byte[b.Length + 1];
            Array.Copy(b, z, b.Length);
            return z;
        }
        private static string PtrToUtf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            byte[] b = new byte[len];
            Marshal.Copy(p, b, 0, len);
            return Encoding.UTF8.GetString(b);
        }

        public static void Configure(AppSettings s)
        {
            if (s == null) return;
            int apiId = s.TelegramApiId;
            string apiHash = SecretStore.Unprotect(s.ProtectedTelegramApiHash);
            string phone = SecretStore.Unprotect(s.ProtectedTelegramPhone);
            string dbKey = SecretStore.Unprotect(s.ProtectedTelegramDbKey);
            string dbKeyB64 = "";
            if (!string.IsNullOrEmpty(dbKey))
            {
                try
                {
                    byte[] raw = new byte[dbKey.Length / 2];
                    for (int i = 0; i < raw.Length; i++)
                        raw[i] = byte.Parse(dbKey.Substring(i * 2, 2),
                            NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    dbKeyB64 = Convert.ToBase64String(raw);
                }
                catch { dbKeyB64 = ""; }
            }
            lock (Gate)
            {
                bool changed = apiId != _apiId || apiHash != _apiHash;
                _apiId = apiId; _apiHash = apiHash; _phone = phone; _dbKeyB64 = dbKeyB64;
                if (changed && _clientId != 0)
                {
                    // New API credentials need a fresh client; the old
                    // session database is left untouched on disk.
                    try { SendRaw("{\"@type\":\"close\"}"); } catch { }
                    _clientId = 0;
                    _authState = "";
                }
            }
        }

        public static bool IsConfigured
        {
            get { lock (Gate) return _apiId > 0 && _apiHash.Length > 0; }
        }
        public static bool IsAuthorized
        {
            get { return _authState == "authorizationStateReady"; }
        }
        public static string AuthState { get { return _authState; } }

        private static string DataDir()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SharafDownloader");
            Directory.CreateDirectory(root);
            return root;
        }

        private static void EnsureClient()
        {
            lock (Gate)
            {
                if (_clientId != 0) return;
                string dll = ToolsManager.EnsureTdLib();
                Log("EnsureClient: loading " + dll);
                IntPtr h = LoadLibraryEx(dll, IntPtr.Zero, 0x00000008); // LOAD_WITH_ALTERED_SEARCH_PATH
                if (h == IntPtr.Zero)
                    throw new TdException("tdjson.dll load failed (" + Marshal.GetLastWin32Error() + ")");
                td_create_client_id = Resolve<TdCreateClientIdFn>(h, "td_create_client_id");
                td_send = Resolve<TdSendFn>(h, "td_send");
                td_receive = Resolve<TdReceiveFn>(h, "td_receive");
                td_execute = Resolve<TdExecuteFn>(h, "td_execute");
                try
                {
                    td_execute(Utf8Z("{\"@type\":\"setLogVerbosityLevel\",\"new_verbosity_level\":1}"));
                }
                catch (Exception ex) { Log("setLogVerbosityLevel failed: " + ex.Message); }
                _authState = "";
                _authError = "";
                _clientId = td_create_client_id();
                Log("EnsureClient: client id " + _clientId);
                if (_clientId == 0) throw new TdException("TDLib client creation failed.");
                _receiveThread = new Thread(ReceiveLoop);
                _receiveThread.IsBackground = true;
                _receiveThread.Name = "TDLib receive";
                _receiveThread.Start();
                // Kick the client: some tdjson builds only emit the
                // first authorization update after an initial request.
                try { td_send(_clientId, Utf8Z("{\"@type\":\"getAuthorizationState\"}")); }
                catch (Exception ex) { Log("getAuthorizationState failed: " + ex.Message); }
            }
        }

        private static void SendRaw(string json)
        {
            int id;
            lock (Gate) id = _clientId;
            if (id == 0) throw new TdException("TDLib client is not running.");
            td_send(id, Utf8Z(json));
        }

        private static void ReceiveLoop()
        {
            int errors = 0;
            while (true)
            {
                string json;
                try { json = PtrToUtf8(td_receive(1.0)); }
                catch (Exception ex)
                {
                    if (errors++ < 5) Log("td_receive failed: " + ex.Message);
                    Thread.Sleep(500); continue;
                }
                if (string.IsNullOrEmpty(json)) continue;
                try { HandleUpdate(json); }
                catch (Exception ex)
                {
                    if (errors++ < 5) Log("HandleUpdate failed: " + ex.Message);
                }
            }
        }

        private static void HandleUpdate(string json)
        {
            Dictionary<string, object> obj = Json.ParseObject(json);
            if (obj == null) return;
            string extra = Json.Str(obj, "@extra");
            if (!string.IsNullOrEmpty(extra))
            {
                Pending p = null;
                lock (PendingByExtra)
                {
                    if (PendingByExtra.TryGetValue(extra, out p))
                        PendingByExtra.Remove(extra);
                }
                if (p != null) { p.Response = json; p.Done.Set(); return; }
            }
            string type = Json.Str(obj, "@type");
            if (_recvLogCount++ < 30) Log("recv: " + type);
            if (type == "error")
            {
                _authError = Json.Str(obj, "message") ?? "";
                Log("TDLib error response: " + _authError);
            }
            else if (type == "updateAuthorizationState"
                || (type != null && type.StartsWith("authorizationState")))
            {
                Dictionary<string, object> st = Json.Obj(obj, "authorization_state");
                string stType = st != null ? Json.Str(st, "@type") : type;
                _authState = stType ?? "";
                Log("auth state: " + _authState);
                if (_authState == "authorizationStateWaitTdlibParameters")
                    SendParameters();
                else if (_authState == "authorizationStateClosed")
                {
                    lock (Gate) { _clientId = 0; }
                }
            }
            else if (type == "updateFile")
            {
                Dictionary<string, object> f = Json.Obj(obj, "file");
                if (f != null) StoreFile(f);
            }
        }

        private static void StoreFile(Dictionary<string, object> f)
        {
            int id = (int)Json.Long(f, "id");
            if (id == 0) return;
            Dictionary<string, object> local = Json.Obj(f, "local");
            FileState st = new FileState();
            st.Size = Json.Long(f, "size");
            if (st.Size <= 0) st.Size = Json.Long(f, "expected_size");
            if (local != null)
            {
                st.Downloaded = Json.Long(local, "downloaded_size");
                st.Completed = Json.Bool(local, "is_downloading_completed");
                st.Path = Json.Str(local, "path");
            }
            lock (Files) Files[id] = st;
        }

        private static void SendParameters()
        {
            int apiId; string apiHash, dbKey;
            lock (Gate) { apiId = _apiId; apiHash = _apiHash; dbKey = _dbKeyB64; }
            string root = DataDir();
            string dbDir = Path.Combine(root, "tdlib");
            string filesDir = Path.Combine(root, "tdlib-files");
            Directory.CreateDirectory(dbDir);
            Directory.CreateDirectory(filesDir);
            string json = "{\"@type\":\"setTdlibParameters\""
                + ",\"use_test_dc\":false"
                + ",\"database_directory\":\"" + Json.Escape(dbDir) + "\""
                + ",\"files_directory\":\"" + Json.Escape(filesDir) + "\""
                + ",\"database_encryption_key\":\"" + Json.Escape(dbKey) + "\""
                + ",\"use_file_database\":true"
                + ",\"use_chat_info_database\":true"
                + ",\"use_message_database\":true"
                + ",\"use_secret_chats\":false"
                + ",\"api_id\":" + apiId.ToString(CultureInfo.InvariantCulture)
                + ",\"api_hash\":\"" + Json.Escape(apiHash) + "\""
                + ",\"system_language_code\":\"" + (Loc.IsArabic ? "ar" : "en") + "\""
                + ",\"device_model\":\"Sharaf Downloader\""
                + ",\"system_version\":\"Windows\""
                + ",\"application_version\":\"1.0\"}";
            SendRaw(json);
        }

        private static Dictionary<string, object> Request(string jsonBody, int timeoutMs)
        {
            EnsureClient();
            string extra = Guid.NewGuid().ToString("N");
            string json = jsonBody.Substring(0, jsonBody.Length - 1)
                + ",\"@extra\":\"" + extra + "\"}";
            Pending p = new Pending();
            lock (PendingByExtra) PendingByExtra[extra] = p;
            try
            {
                SendRaw(json);
                if (!p.Done.Wait(timeoutMs))
                    throw new TdException("TDLib request timed out.");
            }
            finally
            {
                lock (PendingByExtra) PendingByExtra.Remove(extra);
            }
            Dictionary<string, object> resp = Json.ParseObject(p.Response);
            if (resp == null) throw new TdException("Empty TDLib response.");
            if (Json.Str(resp, "@type") == "error")
                throw new TdException(Json.Str(resp, "message") ?? "TDLib error");
            return resp;
        }

        private static bool WaitAuthReady(int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (_authState == "authorizationStateReady") return true;
                if (_authState == "authorizationStateWaitPhoneNumber"
                    || _authState == "authorizationStateWaitCode"
                    || _authState == "authorizationStateWaitPassword"
                    || _authState == "authorizationStateWaitRegistration"
                    || _authState == "authorizationStateClosed")
                    return false;
                Thread.Sleep(200);
            }
            return _authState == "authorizationStateReady";
        }

        // Interactive login. prompt(kind) is called for "code" and
        // "password" and must return what the user typed in the app
        // (null/empty cancels). Runs on the caller's thread; call it
        // from a background thread with UI-marshalled prompts.
        public static string Login(Func<string, string> prompt, Action<string> status)
        {
            if (!IsConfigured)
                return Loc.T("أدخل api_id وapi_hash أولًا (من my.telegram.org).",
                    "Enter api_id and api_hash first (from my.telegram.org).");
            try
            {
                if (status != null) status(Loc.T("جارٍ تنزيل أداة تيليجرام (TDLib) إن لزم...",
                    "Downloading the Telegram tool (TDLib) if needed..."));
                EnsureClient();
                DateTime deadline = DateTime.UtcNow.AddMinutes(10);
                string lastState = "";
                while (DateTime.UtcNow < deadline)
                {
                    string st = _authState;
                    if (st == "authorizationStateReady")
                        return null; // success
                    if (st != lastState)
                    {
                        lastState = st;
                        if (st == "authorizationStateWaitTdlibParameters")
                        {
                            if (status != null) status(Loc.T("جارٍ الاتصال بتيليجرام...",
                                "Connecting to Telegram..."));
                        }
                        else if (st == "authorizationStateWaitPhoneNumber")
                        {
                            string phone;
                            lock (Gate) phone = _phone;
                            if (string.IsNullOrWhiteSpace(phone))
                                return Loc.T("أدخل رقم الهاتف بصيغة دولية (+20...).",
                                    "Enter the phone number in international format (+20...).");
                            if (status != null) status(Loc.T("جارٍ إرسال رقم الهاتف إلى تيليجرام...",
                                "Sending the phone number to Telegram..."));
                            Request("{\"@type\":\"setAuthenticationPhoneNumber\",\"phone_number\":\""
                                + Json.Escape(phone.Trim()) + "\"}", 60000);
                        }
                        else if (st == "authorizationStateWaitCode")
                        {
                            if (status != null) status(Loc.T("أرسل تيليجرام رمزًا إلى حسابك. أدخله هنا.",
                                "Telegram sent a code to your account. Enter it here."));
                            string code = prompt != null ? prompt("code") : null;
                            if (string.IsNullOrWhiteSpace(code))
                                return Loc.T("أُلغي تسجيل الدخول.", "Login cancelled.");
                            Request("{\"@type\":\"checkAuthenticationCode\",\"code\":\""
                                + Json.Escape(code.Trim()) + "\"}", 60000);
                        }
                        else if (st == "authorizationStateWaitPassword")
                        {
                            if (status != null) status(Loc.T("حسابك محمي بكلمة مرور التحقق بخطوتين. أدخلها هنا.",
                                "Your account has a two-step verification password. Enter it here."));
                            string pw = prompt != null ? prompt("password") : null;
                            if (string.IsNullOrEmpty(pw))
                                return Loc.T("أُلغي تسجيل الدخول.", "Login cancelled.");
                            Request("{\"@type\":\"checkAuthenticationPassword\",\"password\":\""
                                + Json.Escape(pw) + "\"}", 60000);
                        }
                        else if (st == "authorizationStateWaitRegistration")
                        {
                            return Loc.T("هذا الرقم غير مسجل في تيليجرام. سجّل أولًا من تطبيق تيليجرام.",
                                "This number is not registered on Telegram. Register first in the Telegram app.");
                        }
                        else if (st == "authorizationStateClosed")
                        {
                            return Loc.T("أُغلقت جلسة تيليجرام. حاول مجددًا.",
                                "The Telegram session closed. Try again.");
                        }
                    }
                    Thread.Sleep(250);
                }
                return Loc.T("انتهت مهلة تسجيل الدخول.", "Login timed out.");
            }
            catch (TdException ex)
            {
                return FriendlyError(ex.Message);
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public static string Logout()
        {
            try
            {
                if (_clientId == 0) return null;
                Request("{\"@type\":\"logOut\"}", 30000);
                DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline && _authState != "authorizationStateClosed")
                    Thread.Sleep(200);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        private static string FriendlyError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return Loc.T("فشل طلب تيليجرام.", "Telegram request failed.");
            if (msg.IndexOf("PHONE_CODE_INVALID", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("رمز تسجيل الدخول غير صحيح. حاول مجددًا.", "The login code is wrong. Try again.");
            if (msg.IndexOf("PASSWORD_HASH_INVALID", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("كلمة مرور التحقق بخطوتين غير صحيحة.", "The two-step password is wrong.");
            if (msg.IndexOf("PHONE_NUMBER_INVALID", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("رقم الهاتف غير صحيح. اكتبه بصيغة دولية (+20...).",
                    "The phone number is invalid. Use international format (+20...).");
            if (msg.IndexOf("API_ID_INVALID", StringComparison.OrdinalIgnoreCase) >= 0
                || msg.IndexOf("api_id", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("api_id أو api_hash غير صحيح. راجعهما من my.telegram.org.",
                    "api_id or api_hash is wrong. Check them at my.telegram.org.");
            if (msg.IndexOf("FLOOD", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.T("تيليجرام يطلب الانتظار قليلًا (حد مؤقت). حاول بعد دقائق.",
                    "Telegram asks to wait a bit (temporary limit). Try in a few minutes.");
            return msg;
        }

        // Download one message's media file. url may be a t.me link
        // (public or /c/ private); otherwise chatId+messageId (server
        // ids from Telegram Web) or username+messageId identify it.
        public static Result DownloadMessage(string url, string chatId, string messageId,
            string username, DownloadItem item, CancellationToken pauseToken,
            CancellationToken cancelToken, Action onProgressChanged)
        {
            // Serialize (see DownloadGate): same-message Audio and
            // Video must not race on one TDLib file_id.
            while (!DownloadGate.Wait(400))
            {
                if (pauseToken.IsCancellationRequested)
                    return new Result { WasPaused = true };
                if (cancelToken.IsCancellationRequested)
                    return new Result { WasCancelled = true };
            }
            try
            {
                return DownloadMessageCore(url, chatId, messageId, username,
                    item, pauseToken, cancelToken, onProgressChanged);
            }
            finally { DownloadGate.Release(); }
        }

        private static Result DownloadMessageCore(string url, string chatId, string messageId,
            string username, DownloadItem item, CancellationToken pauseToken,
            CancellationToken cancelToken, Action onProgressChanged)
        {
            Result r = new Result();
            if (!IsConfigured) { r.NotConfigured = true; return r; }
            try
            {
                item.StatusMessage = Loc.T("جارٍ الاتصال بتيليجرام (TDLib)...",
                    "Connecting to Telegram (TDLib)...");
                if (onProgressChanged != null) onProgressChanged();
                EnsureClient();
                if (!WaitAuthReady(30000))
                {
                    r.NotAuthorized = true;
                    r.Error = Loc.T("سجّل دخولك إلى تيليجرام داخل البرنامج: الإعدادات ← المتصفح ← تسجيل دخول تيليجرام.",
                        "Sign in to Telegram inside the app: Settings > Browser > Telegram login.");
                    return r;
                }

                long tdChatId = 0, tdMessageId = 0;
                Dictionary<string, object> storyContent = null;
                // Overlay story identity: t.me/sharaf-story?peer=&name=
                // &index=&count=&duration= (story viewer has no message
                // id). Resolve among the owner's ACTIVE stories and
                // verify segment count + video duration, so a different
                // story is never downloaded silently.
                if (!string.IsNullOrEmpty(url)
                    && url.IndexOf("t.me/sharaf-story", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Func<string, string> q = delegate(string key)
                    {
                        System.Text.RegularExpressions.Match qm =
                            System.Text.RegularExpressions.Regex.Match(url,
                                "[?&]" + key + "=([^&]*)");
                        return qm.Success ? Uri.UnescapeDataString(qm.Groups[1].Value) : "";
                    };
                    string peerS = q("peer"), nameS = q("name");
                    int wantIndex, wantCount; double wantDuration;
                    int.TryParse(q("index"), out wantIndex);
                    int.TryParse(q("count"), out wantCount);
                    double.TryParse(q("duration"), NumberStyles.Any,
                        CultureInfo.InvariantCulture, out wantDuration);
                    List<long> candidateChats = new List<long>();
                    long peerId;
                    if (long.TryParse(peerS, out peerId) && peerId != 0)
                    {
                        candidateChats.Add(peerId);
                        // Web peer ids: user = positive, channel =
                        // -100xxxxxxxxxx; also try the TDLib form.
                        if (peerId > 100000000000L)
                            candidateChats.Add(-1000000000000L - (peerId % 1000000000000L));
                    }
                    if (!string.IsNullOrWhiteSpace(nameS))
                    {
                        // searchChats matches chat titles (contacts,
                        // groups, channels the account already has).
                        try
                        {
                            Dictionary<string, object> found = Request(
                                "{\"@type\":\"searchChats\",\"query\":\""
                                + Json.Escape(nameS) + "\",\"limit\":20}", 60000);
                            object idsObj; List<object> ids = null;
                            if (found != null && found.TryGetValue("chat_ids", out idsObj))
                                ids = idsObj as List<object>;
                            if (ids != null) foreach (object ido in ids)
                            {
                                long cid = Convert.ToInt64(ido, CultureInfo.InvariantCulture);
                                Dictionary<string, object> chat = null;
                                try
                                {
                                    chat = Request("{\"@type\":\"getChat\",\"chat_id\":"
                                        + cid.ToString(CultureInfo.InvariantCulture) + "}", 30000);
                                }
                                catch { }
                                string title = chat != null ? (Json.Str(chat, "title") ?? "") : "";
                                Log("story name search candidate chat=" + cid
                                    + " title=" + title);
                                string tt = title.Trim(), nn = nameS.Trim();
                                if ((string.Equals(tt, nn, StringComparison.OrdinalIgnoreCase)
                                    || nn.StartsWith(tt + " ", StringComparison.OrdinalIgnoreCase)
                                    || tt.StartsWith(nn + " ", StringComparison.OrdinalIgnoreCase))
                                    && !candidateChats.Contains(cid))
                                    candidateChats.Add(cid);
                            }
                        }
                        catch (Exception ex) { Log("searchChats failed: " + ex.Message); }
                    }
                    Dictionary<string, object> matched = null;
                    long matchedChat = 0, matchedStory = 0;
                    int matchCount = 0;
                    foreach (long cid in candidateChats)
                    {
                        List<Dictionary<string, object>> stories =
                            new List<Dictionary<string, object>>();
                        long activeChatId = 0;
                        try
                        {
                            Dictionary<string, object> active = Request(
                                "{\"@type\":\"getChatActiveStories\",\"chat_id\":"
                                + cid.ToString(CultureInfo.InvariantCulture) + "}", 60000);
                            if (active != null) activeChatId = Json.Long(active, "chat_id");
                            Log("story activeStories chat_id=" + activeChatId);
                            object storiesObj; List<object> raw = null;
                            if (active != null && active.TryGetValue("stories", out storiesObj))
                                raw = storiesObj as List<object>;
                            if (raw != null) foreach (object so in raw)
                            {
                                Dictionary<string, object> st2 = so as Dictionary<string, object>;
                                if (st2 != null) stories.Add(st2);
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("story active lookup failed chat=" + cid + ": " + ex.Message);
                            continue;
                        }
                        // Web peer id is a user id; getStory needs
                        // the loaded private chat id.
                        long storyChatId = cid;
                        try
                        {
                            Dictionary<string, object> pc = Request(
                                "{\"@type\":\"createPrivateChat\",\"user_id\":"
                                + cid.ToString(CultureInfo.InvariantCulture)
                                + ",\"force\":true}", 30000);
                            long pcId = pc != null ? Json.Long(pc, "id") : 0;
                            Log("story createPrivateChat user=" + cid + " chat=" + pcId);
                            if (pcId != 0) storyChatId = pcId;
                            if (activeChatId != 0) storyChatId = activeChatId;
                        }
                        catch (Exception ex)
                        { Log("createPrivateChat failed: " + ex.Message); }
                        try
                        {
                            Request("{\"@type\":\"loadChats\",\"chat_list\":{\"@type\":\"chatListMain\"},\"limit\":100}", 30000);
                            Dictionary<string, object> gc = Request(
                                "{\"@type\":\"getChat\",\"chat_id\":"
                                + storyChatId.ToString(CultureInfo.InvariantCulture) + "}", 30000);
                            Log("story getChat id=" + storyChatId + " title="
                                + (gc != null ? Json.Str(gc, "title") : null));
                        }
                        catch (Exception ex) { Log("story loadChats/getChat failed: " + ex.Message); }
                        try
                        {
                            Request("{\"@type\":\"loadActiveStories\",\"story_list\":{\"@type\":\"storyListMain\"}}", 30000);
                            try { Request("{\"@type\":\"loadActiveStories\",\"story_list\":{\"@type\":\"storyListArchive\"}}", 30000); } catch { }
                            Thread.Sleep(2000);
                            Log("story loadActiveStories ok");
                        }
                        catch (Exception ex) { Log("loadActiveStories failed: " + ex.Message); }
                        // getChatActiveStories returns storyInfo
                        // entries (story_id/date only, NO content);
                        // fetch each story by id to get its content.
                        foreach (Dictionary<string, object> st2 in stories)
                        {
                            long sid = Json.Long(st2, "story_id");
                            if (sid == 0) sid = Json.Long(st2, "id");
                            st2["_storyId"] = sid;
                            if (Json.Obj(st2, "content") == null && sid != 0)
                            {
                                try
                                {
                                    try
                                    {
                                        Request("{\"@type\":\"openStory\",\"story_poster_chat_id\":"
                                            + storyChatId.ToString(CultureInfo.InvariantCulture)
                                            + ",\"story_id\":" + sid.ToString(CultureInfo.InvariantCulture)
                                            + "}", 30000);
                                        Log("  openStory ok id=" + sid);
                                    }
                                    catch (Exception ex2)
                                    { Log("  openStory failed id=" + sid + ": " + ex2.Message); }
                                    Dictionary<string, object> full = Request(
                                        "{\"@type\":\"getStory\",\"story_poster_chat_id\":"
                                        + storyChatId.ToString(CultureInfo.InvariantCulture)
                                        + ",\"story_id\":" + sid.ToString(CultureInfo.InvariantCulture)
                                        + ",\"only_local\":false}", 60000);
                                    Dictionary<string, object> fc =
                                        full != null ? Json.Obj(full, "content") : null;
                                    if (fc != null) st2["content"] = fc;
                                }
                                catch (Exception ex)
                                { Log("  getStory failed id=" + sid + ": " + ex.Message); }
                            }
                        }
                        stories.Sort(delegate(Dictionary<string, object> a,
                            Dictionary<string, object> b)
                        { return Json.Long(a, "_storyId").CompareTo(Json.Long(b, "_storyId")); });
                        Log("story overlay chat=" + cid + " active=" + stories.Count
                            + " wantIndex=" + wantIndex + " wantCount=" + wantCount
                            + " wantDuration=" + wantDuration.ToString("0.00", CultureInfo.InvariantCulture));
                        foreach (Dictionary<string, object> st2 in stories)
                        {
                            Dictionary<string, object> c2 = Json.Obj(st2, "content");
                            string ct2 = c2 != null ? (Json.Str(c2, "@type") ?? "") : "";
                            Dictionary<string, object> v2 = c2 != null ? Json.Obj(c2, "video") : null;
                            Log("  story id=" + Json.Long(st2, "_storyId") + " type=" + ct2
                                + " dur=" + (v2 != null ? Json.Long(v2, "duration") : 0)
                                + " keys=" + string.Join(",", new List<string>(st2.Keys).ToArray())
                                + " date=" + Json.Long(st2, "date"));
                        }
                        if (wantCount > 0 && stories.Count != wantCount) continue;
                        int idx = wantIndex;
                        if (idx < 0 || idx >= stories.Count)
                        {
                            // No reliable segment index: only a single
                            // active story can be identified exactly.
                            if (stories.Count != 1) continue;
                            idx = 0;
                        }
                        Dictionary<string, object> cand = stories[idx];
                        Dictionary<string, object> cc = Json.Obj(cand, "content");
                        if (cc == null) continue;
                        string ctype2 = Json.Str(cc, "@type") ?? "";
                        bool wantVideo = item == null || item.MediaType != "image"
                            || ctype2 == "storyContentVideo";
                        if (wantDuration > 0 && ctype2 == "storyContentVideo")
                        {
                            Dictionary<string, object> vv = Json.Obj(cc, "video");
                            long dur = vv != null ? Json.Long(vv, "duration") : 0;
                            if (dur > 0 && Math.Abs(dur - wantDuration) > 2.0)
                            {
                                Log("  story duration mismatch dur=" + dur);
                                continue;
                            }
                        }
                        if (!wantVideo && ctype2 != "storyContentPhoto"
                            && ctype2 != "storyContentVideo") continue;
                        matchCount++;
                        matched = cc; matchedChat = storyChatId;
                        matchedStory = Json.Long(cand, "_storyId");
                    }
                    if (matchCount != 1 || matched == null)
                    {
                        r.Error = Loc.T(
                            "تعذر تحديد قصة تيليجرام المفتوحة بدقة، فلم يتم تنزيل قصة مختلفة. افتح القصة نفسها وحاول مجددًا بعلامة البرنامج.",
                            "The open Telegram story could not be identified exactly, so no different story was downloaded. Open the exact story and retry with the program mark.");
                        Log("story overlay unresolved matches=" + matchCount
                            + " name=" + nameS + " peer=" + peerS);
                        return r;
                    }
                    storyContent = matched;
                    tdChatId = matchedChat;
                    tdMessageId = matchedStory;
                    Log("story overlay resolved chat=" + matchedChat
                        + " story=" + matchedStory);
                }
                // Telegram story link: t.me/<username>/s/<story_id>
                // or t.me/c/<chat_id>/s/<story_id>
                System.Text.RegularExpressions.Match sm = System.Text.RegularExpressions.Regex.Match(
                    url ?? "", @"t\.me/(?:c/(\d+)|([A-Za-z0-9_]{4,}))/s/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (sm.Success)
                {
                    long wantStory; long.TryParse(sm.Groups[3].Value, out wantStory);
                    if (sm.Groups[1].Success)
                    {
                        long cid; long.TryParse(sm.Groups[1].Value, out cid);
                        tdChatId = -1000000000000L - cid;
                    }
                    else
                    {
                        Dictionary<string, object> schat = Request(
                            "{\"@type\":\"searchPublicChat\",\"username\":\""
                            + Json.Escape(sm.Groups[2].Value) + "\"}", 60000);
                        tdChatId = Json.Long(schat, "id");
                    }
                    if (tdChatId != 0)
                    {
                        // Direct lookup first (works for active and
                        // recently expired stories the account can see).
                        try
                        {
                            Dictionary<string, object> story = Request(
                                "{\"@type\":\"getStory\",\"story_poster_chat_id\":"
                                + tdChatId.ToString(CultureInfo.InvariantCulture)
                                + ",\"story_id\":" + wantStory.ToString(CultureInfo.InvariantCulture)
                                + ",\"only_local\":false}", 60000);
                            if (story != null) storyContent = Json.Obj(story, "content");
                        }
                        catch (Exception ex) { Log("getStory failed: " + ex.Message); }
                    }
                    if (tdChatId != 0 && storyContent == null)
                    {
                        try
                        {
                            Dictionary<string, object> active = Request(
                                "{\"@type\":\"getChatActiveStories\",\"chat_id\":"
                                + tdChatId.ToString(CultureInfo.InvariantCulture) + "}", 60000);
                            object storiesObj;
                            List<object> stories = null;
                            if (active != null && active.TryGetValue("stories", out storiesObj))
                                stories = storiesObj as List<object>;
                            if (stories != null)
                                foreach (object so in stories)
                                {
                                    Dictionary<string, object> story = so as Dictionary<string, object>;
                                    if (story != null && Json.Long(story, "id") == wantStory)
                                        storyContent = Json.Obj(story, "content");
                                }
                        }
                        catch (Exception ex) { Log("getChatActiveStories failed: " + ex.Message); }
                    }
                    Log("story lookup chat=" + tdChatId + " story=" + wantStory
                        + " found=" + (storyContent != null));
                    if (storyContent == null)
                    {
                        r.Error = Loc.T("تعذر العثور على قصة تيليجرام هذه؛ ربما انتهت أو لا يملك حسابك حق الوصول إليها.",
                            "This Telegram story was not found; it may have expired or your account cannot access it.");
                        return r;
                    }
                    tdMessageId = wantStory; // identity only; content already resolved
                }
                if (storyContent == null && !string.IsNullOrEmpty(url) && url.IndexOf("t.me/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Dictionary<string, object> info = Request(
                        "{\"@type\":\"getMessageLinkInfo\",\"url\":\"" + Json.Escape(url) + "\"}", 60000);
                    tdChatId = Json.Long(info, "chat_id");
                    tdMessageId = Json.Long(info, "message_id");
                }
                if ((tdChatId == 0 || tdMessageId == 0) && !string.IsNullOrEmpty(chatId)
                    && !string.IsNullOrEmpty(messageId))
                {
                    long cid, mid;
                    if (long.TryParse(chatId, out cid) && long.TryParse(messageId, out mid))
                    {
                        tdChatId = -1000000000000L - cid;
                        tdMessageId = mid << 20;
                    }
                }
                if ((tdChatId == 0 || tdMessageId == 0) && !string.IsNullOrEmpty(username)
                    && !string.IsNullOrEmpty(messageId))
                {
                    Dictionary<string, object> chat = Request(
                        "{\"@type\":\"searchPublicChat\",\"username\":\""
                        + Json.Escape(username.TrimStart('@')) + "\"}", 60000);
                    tdChatId = Json.Long(chat, "id");
                    long mid;
                    if (long.TryParse(messageId, out mid)) tdMessageId = mid << 20;
                }
                if (tdChatId == 0 || tdMessageId == 0)
                {
                    r.Error = Loc.T("تعذر تحديد رسالة تيليجرام من هذا الرابط.",
                        "Could not identify the Telegram message from this link.");
                    return r;
                }

                Dictionary<string, object> content = storyContent;
                if (content == null)
                {
                    Dictionary<string, object> msg = Request(
                        "{\"@type\":\"getMessage\",\"chat_id\":" + tdChatId.ToString(CultureInfo.InvariantCulture)
                        + ",\"message_id\":" + tdMessageId.ToString(CultureInfo.InvariantCulture) + "}", 60000);
                    content = Json.Obj(msg, "content");
                }
                if (content == null)
                {
                    r.Error = Loc.T("رسالة تيليجرام بلا محتوى قابل للتنزيل.",
                        "The Telegram message has no downloadable content.");
                    return r;
                }
                string caption = "";
                Dictionary<string, object> cap = Json.Obj(content, "caption");
                if (cap != null) caption = Json.Str(cap, "text") ?? "";

                Dictionary<string, object> file = null;
                string fileName = null;
                string ctype = Json.Str(content, "@type") ?? "";
                // Image request on a video message = its thumbnail
                // (the overlay menu's third choice), not the video.
                bool wantImage = item != null && item.MediaType == "image"
                    && ctype != "messagePhoto" && ctype != "storyContentPhoto";
                if (ctype == "messageVideo")
                {
                    // TDLib: messageVideo.video is a video object whose
                    // file lives under its own "video" field, not "file".
                    Dictionary<string, object> v = Json.Obj(content, "video");
                    if (v != null)
                    {
                        if (wantImage)
                        {
                            Dictionary<string, object> th = Json.Obj(v, "thumbnail");
                            if (th != null) file = Json.Obj(th, "file");
                            fileName = "Telegram thumbnail.jpg";
                        }
                        else
                        {
                            file = Json.Obj(v, "video") ?? Json.Obj(v, "file");
                            fileName = Json.Str(v, "file_name");
                        }
                    }
                }
                else if (ctype == "messageDocument")
                {
                    // TDLib: document.document is the file (not "file").
                    Dictionary<string, object> d = Json.Obj(content, "document");
                    if (d != null) { file = Json.Obj(d, "document") ?? Json.Obj(d, "file"); fileName = Json.Str(d, "file_name"); }
                }
                else if (ctype == "messageAudio")
                {
                    // TDLib: audio.audio is the file (not "file").
                    Dictionary<string, object> a = Json.Obj(content, "audio");
                    if (a != null)
                    {
                        file = Json.Obj(a, "audio") ?? Json.Obj(a, "file"); fileName = Json.Str(a, "file_name");
                        string title = Json.Str(a, "title");
                        string performer = Json.Str(a, "performer");
                        if (!string.IsNullOrEmpty(title))
                            caption = string.IsNullOrEmpty(performer) ? title : performer + " - " + title;
                    }
                }
                else if (ctype == "messagePhoto" || ctype == "storyContentPhoto")
                {
                    // Largest photo size = highest available quality.
                    Dictionary<string, object> ph = Json.Obj(content, "photo");
                    object sizesObj; List<object> sizes = null;
                    if (ph != null && ph.TryGetValue("sizes", out sizesObj)) sizes = sizesObj as List<object>;
                    long bestArea = -1;
                    if (sizes != null) foreach (object so in sizes)
                    {
                        Dictionary<string, object> sz = so as Dictionary<string, object>;
                        if (sz == null) continue;
                        long area = Json.Long(sz, "width") * Json.Long(sz, "height");
                        Dictionary<string, object> f = Json.Obj(sz, "photo") ?? Json.Obj(sz, "file");
                        if (f != null && area >= bestArea) { bestArea = area; file = f; }
                    }
                    if (string.IsNullOrEmpty(fileName))
                        fileName = ctype == "storyContentPhoto" ? "Telegram story.jpg" : "Telegram photo.jpg";
                }
                else if (ctype == "messageAnimation")
                {
                    // TDLib: animation.animation is the file (not "file").
                    Dictionary<string, object> a = Json.Obj(content, "animation");
                    if (a != null) { file = Json.Obj(a, "animation") ?? Json.Obj(a, "file"); fileName = Json.Str(a, "file_name"); }
                }
                else if (ctype == "messageVoiceNote")
                {
                    Dictionary<string, object> a = Json.Obj(content, "voice_note");
                    if (a != null) file = Json.Obj(a, "voice");
                }
                else if (ctype == "messageVideoNote")
                {
                    Dictionary<string, object> a = Json.Obj(content, "video_note");
                    if (a != null) file = Json.Obj(a, "video");
                }
                if (file == null && ctype == "storyContentVideo")
                {
                    Dictionary<string, object> v = Json.Obj(content, "video");
                    if (v != null)
                    {
                        if (wantImage)
                        {
                            Dictionary<string, object> th = Json.Obj(v, "thumbnail");
                            if (th != null) file = Json.Obj(th, "file");
                            fileName = "Telegram thumbnail.jpg";
                        }
                        else { file = Json.Obj(v, "video") ?? Json.Obj(v, "file"); fileName = Json.Str(v, "file_name"); }
                    }
                }
                if (file == null && wantImage)
                {
                    // Animation / video-note / document thumbnail.
                    string[] holders = { "animation", "video_note", "document", "video" };
                    foreach (string h in holders)
                    {
                        Dictionary<string, object> holder = Json.Obj(content, h);
                        Dictionary<string, object> th = holder != null ? Json.Obj(holder, "thumbnail") : null;
                        if (th != null) { file = Json.Obj(th, "file"); if (file != null) break; }
                    }
                    if (file != null) fileName = "Telegram thumbnail.jpg";
                }
                Log("message content type: " + ctype
                    + " chat=" + tdChatId + " msg=" + tdMessageId
                    + " contentKeys=" + string.Join(",", new List<string>(content.Keys).ToArray()));
                Dictionary<string, object> vdbg = Json.Obj(content, "video");
                if (vdbg != null)
                    Log("video keys=" + string.Join(",", new List<string>(vdbg.Keys).ToArray())
                        + " fileId=" + (Json.Obj(vdbg, "file") != null
                            ? Json.Long(Json.Obj(vdbg, "file"), "id").ToString() : "null"));
                if (file == null && wantImage)
                {
                    r.Error = Loc.T("لا توجد صورة مصغرة لهذا الفيديو في تيليجرام.",
                        "This Telegram video has no thumbnail image.");
                    return r;
                }
                if (file == null)
                {
                    // Generic fallback: any nested file object with an
                    // id (covers content types not listed above).
                    file = FindNestedFile(content);
                    if (file != null) Log("nested file fallback used");
                }
                if (file == null)
                {
                    r.Error = Loc.T("هذه الرسالة لا تحتوي على فيديو أو ملف قابل للتنزيل.",
                        "This message contains no downloadable video or file.");
                    return r;
                }
                int fileId = (int)Json.Long(file, "id");
                StoreFile(file);
                FileState st;
                lock (Files) Files.TryGetValue(fileId, out st);
                long total = st != null ? st.Size : 0;
                if (total > 0) item.TotalBytes = total;

                // Re-download must be fresh, never a silent cache hit:
                // drop TDLib's local copy and fetch the file again.
                if (st != null && st.Completed && !string.IsNullOrEmpty(st.Path)
                    && File.Exists(st.Path))
                {
                    try
                    {
                        Request("{\"@type\":\"deleteFile\",\"file_id\":"
                            + fileId.ToString(CultureInfo.InvariantCulture) + "}", 30000);
                    }
                    catch { }
                    lock (Files) Files.Remove(fileId);
                    st = null;
                }
                if (st == null || !st.Completed || string.IsNullOrEmpty(st.Path)
                    || !File.Exists(st.Path))
                {
                    item.StatusMessage = Loc.T("جارٍ التنزيل من تيليجرام بحسابك...",
                        "Downloading from Telegram with your account...");
                    item.Status = DownloadStatus.Downloading;
                    if (onProgressChanged != null) onProgressChanged();
                    Dictionary<string, object> started = Request(
                        "{\"@type\":\"downloadFile\",\"file_id\":" + fileId.ToString(CultureInfo.InvariantCulture)
                        + ",\"priority\":32,\"offset\":0,\"limit\":0,\"synchronous\":false}", 60000);
                    StoreFile(started);
                    DateTime lastProgress = DateTime.UtcNow;
                    DateTime lastPoll = DateTime.UtcNow;
                    DateTime fullSince = DateTime.MinValue;
                    long lastDownloaded = -1;
                    while (true)
                    {
                        if (pauseToken.IsCancellationRequested || cancelToken.IsCancellationRequested)
                        {
                            try
                            {
                                Request("{\"@type\":\"cancelDownloadFile\",\"file_id\":"
                                    + fileId.ToString(CultureInfo.InvariantCulture)
                                    + ",\"only_if_pending\":false}", 10000);
                            }
                            catch { }
                            r.WasPaused = pauseToken.IsCancellationRequested;
                            r.WasCancelled = cancelToken.IsCancellationRequested;
                            return r;
                        }
                        lock (Files) Files.TryGetValue(fileId, out st);
                        if (st != null)
                        {
                            if (st.Size > 0) { total = st.Size; item.TotalBytes = total; }
                            if (st.Downloaded != lastDownloaded)
                            {
                                lastDownloaded = st.Downloaded;
                                lastProgress = DateTime.UtcNow;
                                item.DownloadedBytes = st.Downloaded;
                                item.Status = DownloadStatus.Downloading;
                                if (onProgressChanged != null) onProgressChanged();
                            }
                            if (st.Completed && !string.IsNullOrEmpty(st.Path)
                                && File.Exists(st.Path))
                                break;
                            // Full bytes on disk but the completed flag
                            // never arrived (missed updateFile): refresh
                            // from TDLib, and accept a stable full-size
                            // file instead of stalling at 100% forever.
                            bool fullOnDisk = st.Size > 0
                                && st.Downloaded >= st.Size
                                && !string.IsNullOrEmpty(st.Path)
                                && File.Exists(st.Path)
                                && new FileInfo(st.Path).Length >= st.Size;
                            if (fullOnDisk)
                            {
                                if (fullSince == DateTime.MinValue)
                                    fullSince = DateTime.UtcNow;
                                else if ((DateTime.UtcNow - fullSince).TotalSeconds > 10)
                                {
                                    Log("accepting full-size file without completed flag fileId="
                                        + fileId + " size=" + st.Size);
                                    break;
                                }
                            }
                            else fullSince = DateTime.MinValue;
                        }
                        if ((DateTime.UtcNow - lastPoll).TotalSeconds > 5)
                        {
                            lastPoll = DateTime.UtcNow;
                            try
                            {
                                Dictionary<string, object> fresh = Request(
                                    "{\"@type\":\"getFile\",\"file_id\":"
                                    + fileId.ToString(CultureInfo.InvariantCulture) + "}", 15000);
                                StoreFile(fresh);
                            }
                            catch { }
                        }
                        if ((DateTime.UtcNow - lastProgress).TotalSeconds > 180
                            && fullSince == DateTime.MinValue)
                        {
                            r.Error = Loc.T("توقف تنزيل تيليجرام بلا تقدم. حاول مجددًا.",
                                "The Telegram download stalled with no progress. Try again.");
                            return r;
                        }
                        Thread.Sleep(400);
                    }
                }

                r.LocalPath = st.Path;
                r.Size = new FileInfo(st.Path).Length;
                string name = null;
                if (!string.IsNullOrWhiteSpace(caption))
                {
                    string first = caption.Split(new char[] { '\n', '\r' },
                        StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    if (first.Length > 80) first = first.Substring(0, 80).Trim();
                    if (first.Length >= 3) name = first;
                }
                if (string.IsNullOrEmpty(name) && !string.IsNullOrWhiteSpace(fileName))
                    name = Path.GetFileNameWithoutExtension(fileName);
                if (string.IsNullOrEmpty(name))
                    name = "Telegram " + (username ?? chatId ?? "video")
                        + (string.IsNullOrEmpty(messageId) ? "" : " " + messageId);
                string ext = Path.GetExtension(st.Path);
                if (string.IsNullOrEmpty(ext) && !string.IsNullOrEmpty(fileName))
                    ext = Path.GetExtension(fileName);
                if (string.IsNullOrEmpty(ext))
                    ext = (wantImage || ctype == "messagePhoto" || ctype == "storyContentPhoto") ? ".jpg"
                        : ctype == "messageAudio" ? ".mp3"
                        : ctype == "messageVoiceNote" ? ".ogg"
                        : ctype == "messageAnimation" ? ".mp4" : ".mp4";
                foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
                r.SuggestedName = name + ext.ToLowerInvariant();
                r.Success = true;
                return r;
            }
            catch (TdException ex)
            {
                r.Error = FriendlyError(ex.Message);
                return r;
            }
            catch (Exception ex)
            {
                r.Error = ex.Message;
                return r;
            }
        }

        private static Dictionary<string, object> FindNestedFile(object node)
        {
            Dictionary<string, object> obj = node as Dictionary<string, object>;
            if (obj != null)
            {
                // A TDLib file object itself (e.g. video.video).
                if (Json.Long(obj, "id") != 0
                    && (Json.Long(obj, "size") > 0 || Json.Long(obj, "expected_size") > 0)
                    && (obj.ContainsKey("local") || obj.ContainsKey("remote")))
                    return obj;
                object f;
                if (obj.TryGetValue("file", out f))
                {
                    Dictionary<string, object> fd = f as Dictionary<string, object>;
                    if (fd != null && Json.Long(fd, "id") != 0
                        && (Json.Long(fd, "size") > 0 || Json.Long(fd, "expected_size") > 0))
                        return fd;
                }
                foreach (KeyValuePair<string, object> kv in obj)
                {
                    if (kv.Key == "thumbnail" || kv.Key == "minithumbnail"
                        || kv.Key == "photo" || kv.Key == "sizes") continue;
                    Dictionary<string, object> found = FindNestedFile(kv.Value);
                    if (found != null) return found;
                }
                return null;
            }
            List<object> arr = node as List<object>;
            if (arr != null)
            {
                foreach (object o in arr)
                {
                    Dictionary<string, object> found = FindNestedFile(o);
                    if (found != null) return found;
                }
            }
            return null;
        }

        // ---- minimal JSON (objects/arrays/strings/numbers/bools) ----
        private static class Json
        {
            public static string Escape(string s)
            {
                if (s == null) return "";
                StringBuilder sb = new StringBuilder(s.Length + 8);
                foreach (char c in s)
                {
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        default:
                            if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                            else sb.Append(c);
                            break;
                    }
                }
                return sb.ToString();
            }

            public static Dictionary<string, object> ParseObject(string json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                int i = 0;
                object v = ParseValue(json, ref i);
                return v as Dictionary<string, object>;
            }
            private static void SkipWs(string s, ref int i)
            {
                while (i < s.Length && (s[i] == ' ' || s[i] == '\n' || s[i] == '\r' || s[i] == '\t')) i++;
            }
            private static object ParseValue(string s, ref int i)
            {
                SkipWs(s, ref i);
                if (i >= s.Length) return null;
                char c = s[i];
                if (c == '{')
                {
                    i++;
                    Dictionary<string, object> map = new Dictionary<string, object>();
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == '}') { i++; return map; }
                    while (i < s.Length)
                    {
                        SkipWs(s, ref i);
                        string key = ParseString(s, ref i);
                        SkipWs(s, ref i);
                        if (i < s.Length && s[i] == ':') i++;
                        object val = ParseValue(s, ref i);
                        if (key != null) map[key] = val;
                        SkipWs(s, ref i);
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        if (i < s.Length && s[i] == '}') { i++; break; }
                        break;
                    }
                    return map;
                }
                if (c == '[')
                {
                    i++;
                    List<object> list = new List<object>();
                    SkipWs(s, ref i);
                    if (i < s.Length && s[i] == ']') { i++; return list; }
                    while (i < s.Length)
                    {
                        list.Add(ParseValue(s, ref i));
                        SkipWs(s, ref i);
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        if (i < s.Length && s[i] == ']') { i++; break; }
                        break;
                    }
                    return list;
                }
                if (c == '"') return ParseString(s, ref i);
                if (c == 't') { i += 4; return true; }
                if (c == 'f') { i += 5; return false; }
                if (c == 'n') { i += 4; return null; }
                int start = i;
                while (i < s.Length && "-+0123456789.eE".IndexOf(s[i]) >= 0) i++;
                string num = s.Substring(start, i - start);
                long l;
                if (long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
                double d;
                if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
                return null;
            }
            private static string ParseString(string s, ref int i)
            {
                if (i >= s.Length || s[i] != '"') return null;
                i++;
                StringBuilder sb = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') break;
                    if (c == '\\' && i < s.Length)
                    {
                        char e = s[i++];
                        switch (e)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case '/': sb.Append('/'); break;
                            case '\\': sb.Append('\\'); break;
                            case '"': sb.Append('"'); break;
                            case 'u':
                                if (i + 4 <= s.Length)
                                {
                                    int code;
                                    if (int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber,
                                        CultureInfo.InvariantCulture, out code))
                                    {
                                        i += 4;
                                        // Surrogate pair
                                        if (code >= 0xD800 && code <= 0xDBFF
                                            && i + 6 <= s.Length && s[i] == '\\' && s[i + 1] == 'u')
                                        {
                                            int low;
                                            if (int.TryParse(s.Substring(i + 2, 4),
                                                NumberStyles.HexNumber, CultureInfo.InvariantCulture, out low)
                                                && low >= 0xDC00 && low <= 0xDFFF)
                                            {
                                                i += 6;
                                                sb.Append((char)code);
                                                sb.Append((char)low);
                                                break;
                                            }
                                        }
                                        sb.Append((char)code);
                                    }
                                }
                                break;
                            default: sb.Append(e); break;
                        }
                    }
                    else sb.Append(c);
                }
                return sb.ToString();
            }

            public static string Str(Dictionary<string, object> map, string key)
            {
                object v;
                if (map != null && map.TryGetValue(key, out v)) return v as string;
                return null;
            }
            public static long Long(Dictionary<string, object> map, string key)
            {
                object v;
                if (map == null || !map.TryGetValue(key, out v) || v == null) return 0;
                if (v is long) return (long)v;
                if (v is double) return (long)(double)v;
                if (v is string)
                {
                    long l;
                    if (long.TryParse((string)v, out l)) return l;
                }
                return 0;
            }
            public static bool Bool(Dictionary<string, object> map, string key)
            {
                object v;
                return map != null && map.TryGetValue(key, out v) && v is bool && (bool)v;
            }
            public static Dictionary<string, object> Obj(Dictionary<string, object> map, string key)
            {
                object v;
                if (map != null && map.TryGetValue(key, out v))
                    return v as Dictionary<string, object>;
                return null;
            }
        }
    }
}
