using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
[assembly: System.Reflection.AssemblyVersion("1.7.1.0")]

internal static class CwDataDir
{
    private static string _dir = null;
    private static bool _loaded = false;
    private static string _ephemeralProfile = null;
    private static string _lastOwnedProfile = null;

    public static string PointerPath()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cw_data_dir.txt");
    }

    public static bool HasAsked()
    {
        try { return File.Exists(PointerPath()); }
        catch { return false; }
    }

    public static string Get()
    {
        if (_loaded) return _dir;
        _loaded = true;
        _dir = null;
        try
        {
            string p = PointerPath();
            if (File.Exists(p))
            {
                string t = File.ReadAllText(p, Encoding.UTF8).Trim();
                if (t.Length > 0 && !string.Equals(t, "NONE", StringComparison.OrdinalIgnoreCase) && Directory.Exists(t))
                {
                    _dir = Path.GetFullPath(t);
                    return _dir;
                }
            }
        }
        catch { }
        return null;
    }

    public static string Set(string newDir)
    {
        string content;
        if (string.IsNullOrWhiteSpace(newDir))
        {
            _loaded = true; _dir = null;
            content = "NONE";
        }
        else
        {
            string full = Path.GetFullPath(newDir.Trim());
            if (!Directory.Exists(full)) Directory.CreateDirectory(full);
            _loaded = true; _dir = full;
            content = full;
        }
        try
        {
            string ptr = PointerPath();
            File.WriteAllText(ptr, content, new UTF8Encoding(false));
        }
        catch { }
        return _dir;
    }

    public static string SubDir(string sub)
    {
        string root = Get();
        if (string.IsNullOrEmpty(root)) return null;
        string p = Path.Combine(root, sub);
        if (!Directory.Exists(p)) Directory.CreateDirectory(p);
        return p;
    }

    public static string RuntimeRoot()
    {
        string d = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cw_runtime");
        if (!Directory.Exists(d)) Directory.CreateDirectory(d);
        return d;
    }

    public static string BrowserProfileDir()
    {
        string dataDir = Get();
        if (!string.IsNullOrEmpty(dataDir))
        {
            string p = Path.Combine(dataDir, "WebView2Profiles", "win_pid" + Process.GetCurrentProcess().Id + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
            if (!Directory.Exists(p)) Directory.CreateDirectory(p);
            _lastOwnedProfile = p;
            return p;
        }
        // User chose not to persist data: ephemeral temp profile, deleted when app exits
        _ephemeralProfile = Path.Combine(Path.GetTempPath(), "CW_Profile_Ephemeral_" + Guid.NewGuid().ToString("N"));
        _lastOwnedProfile = _ephemeralProfile;
        Directory.CreateDirectory(_ephemeralProfile);
        return _ephemeralProfile;
    }

    public static void CleanupEphemeral()
    {
        string target = _lastOwnedProfile ?? _ephemeralProfile;
        _ephemeralProfile = null; _lastOwnedProfile = null;
        if (string.IsNullOrEmpty(target) || !Directory.Exists(target)) return;
        string name = Path.GetFileName(target);
        if (!name.StartsWith("CW_Profile_Ephemeral_") && !name.StartsWith("win_pid")) return;
        for (int i = 0; i < 4; i++)
        {
            try { Directory.Delete(target, true); return; }
            catch { System.Threading.Thread.Sleep(150); }
        }
        try
        {
            System.Threading.Tasks.Task.Delay(2500).ContinueWith(delegate {
                try { if (Directory.Exists(target)) { string n = Path.GetFileName(target); if (n.StartsWith("CW_Profile_Ephemeral_") || n.StartsWith("win_pid")) Directory.Delete(target, true); } } catch { }
            });
        }
        catch { }
    }
}

internal static class Program
{
    private static string _nativeDir;

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    private static System.Threading.Mutex _singleInstanceMutex = null;

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [STAThread]
    private static void Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;

        // Single-instance protection: if 课件工作台 is already running, activate its window instead of spawning a conflicting second browser instance.
        // Multi-window support by default: every EXE launch opens its own window with isolated state and its own MCP port.
        bool createdNew = true;
        bool forceSingle = Environment.GetEnvironmentVariable("CW_SINGLE_INSTANCE") == "1";
        _singleInstanceMutex = new System.Threading.Mutex(false, "Local_CoursewareWorkbench_SingleInstance_Mutex", out createdNew);
        if (forceSingle && Environment.GetEnvironmentVariable("CW_ALLOW_MULTI_INSTANCE") != "1")
        {
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("课件工作台"))
                {
                    if (p.Id != Process.GetCurrentProcess().Id && p.MainWindowHandle != IntPtr.Zero)
                    {
                        ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                        SetForegroundWindow(p.MainWindowHandle);
                        // If user double-clicked with a file path argument, forward it? Simpler: existing window opens.
                        break;
                    }
                }
            }
            catch { }
            return;
        }

        // Extract native WebView2Loader.dll BEFORE any WebView2 type is JIT-loaded.
        string rootDir = CwDataDir.RuntimeRoot();
        string version = Assembly.GetExecutingAssembly().GetName().Version.ToString();
        _nativeDir = Path.Combine(rootDir, "bin", version);
        Directory.CreateDirectory(_nativeDir);

        string webDir;
        using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("EditWorkbench.web.app.html"))
        {
            string hashName = version;
            if (st != null)
            {
                byte[] hb = new byte[st.Length];
                int off = 0; while (off < hb.Length) { int n = st.Read(hb, off, hb.Length - off); if (n <= 0) break; off += n; }
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    string hex = BitConverter.ToString(sha.ComputeHash(hb)).Replace("-", "").Substring(0, 12).ToLowerInvariant();
                    hashName = version + "_" + hex;
                }
            }
            webDir = Path.Combine(rootDir, "web", hashName);
        }
        Directory.CreateDirectory(webDir);

        try
        {
            ExtractResource("EditWorkbench.native.WebView2Loader.dll",
                Path.Combine(_nativeDir, "WebView2Loader.dll"));
            ExtractResource("EditWorkbench.web.app.html",
                Path.Combine(webDir, "app.html"), true);
            ExtractResource("EditWorkbench.web.app.ico",
                Path.Combine(webDir, "app.ico"), true);

            // Deploy MCP stdio server beside EXE under mcp\ (no writes to C: AppData)
            string exeDirM = AppDomain.CurrentDomain.BaseDirectory;
            string mcpDirBesideExe = Path.Combine(exeDirM, "mcp");
            try
            {
                if (!Directory.Exists(mcpDirBesideExe)) Directory.CreateDirectory(mcpDirBesideExe);
                ExtractResource("EditWorkbench.mcp.courseware_workbench_mcp.js",
                    Path.Combine(mcpDirBesideExe, "courseware_workbench_mcp.js"), true);
            }
            catch { }

            SetDllDirectory(_nativeDir);
            IntPtr h = LoadLibrary(Path.Combine(_nativeDir, "WebView2Loader.dll"));
            if (h == IntPtr.Zero)
            {
                MessageBox.Show("无法加载 WebView2Loader.dll，程序无法启动。", "课件工作台",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("初始化程序资源失败：" + ex.Message, "课件工作台",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string openFile = (args != null && args.Length > 0) ? args[0] : null;
        Application.Run(new MainForm(webDir, openFile));
    }

    private static Assembly ResolveEmbeddedAssembly(object sender, ResolveEventArgs args)
    {
        string name = new AssemblyName(args.Name).Name;
        string resName = "EditWorkbench.lib." + name + ".dll";
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
        {
            if (s == null) return null;
            byte[] bytes = new byte[s.Length];
            int read = 0;
            while (read < bytes.Length)
            {
                int n = s.Read(bytes, read, bytes.Length - read);
                if (n <= 0) break;
                read += n;
            }
            return Assembly.Load(bytes);
        }
    }

    private static void ExtractResource(string resourceName, string targetPath, bool overwriteAlways = true)
    {
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
        {
            if (s == null) throw new FileNotFoundException("缺少内嵌资源: " + resourceName);

            // If target is already identical in size and readable, skip rewriting.
            try
            {
                if (File.Exists(targetPath))
                {
                    var fi = new FileInfo(targetPath);
                    if (fi.Length == s.Length)
                    {
                        using (var fsTest = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
                        s.Position = 0;
                        byte[] disk = File.ReadAllBytes(targetPath);
                        byte[] mem = new byte[s.Length];
                        s.Read(mem, 0, mem.Length);
                        bool same = true;
                        for (int i = 0; i < mem.Length; i += Math.Max(1, mem.Length / 256)) { if (disk[i] != mem[i]) { same = false; break; } }
                        if (same && disk[disk.Length - 1] == mem[mem.Length - 1]) return;
                    }
                }
            }
            catch { }

            string tmp = targetPath + ".tmp_" + Guid.NewGuid().ToString("N");
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                s.CopyTo(fs);
            }

            // Try replacing target; if target is locked by another running instance, move tmp to a unique sibling filename instead.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (File.Exists(targetPath))
                    {
                        File.Replace(tmp, targetPath, null, true);
                    }
                    else
                    {
                        File.Move(tmp, targetPath);
                    }
                    return;
                }
                catch (IOException)
                {
                    System.Threading.Thread.Sleep(150);
                }
            }

            // Fallback: target locked by another process -> use a unique sibling file name (caller only needs the folder or unique file).
            string fallback = targetPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(targetPath);
            // For WebView2Loader.dll native load, SetDllDirectory uses _nativeDir and LoadLibrary with full path; unique sibling for dll won't match name,
            // so for DLLs prefer CopyFile overwrite if possible, else leave existing DLL in place (it is identical loader).
            if (targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(tmp, targetPath, true); try { File.Delete(tmp); } catch { } return; } catch { }
                try { File.Delete(tmp); } catch { }
                return;
            }
            File.Move(tmp, fallback);
        }
    }
}

internal sealed class MainForm : Form
{
    [DllImport("user32.dll")]
    private static extern int GetDpiForSystem();

    private const string VirtualHost = "editor.local";
    private readonly string _webDir;
    private readonly string _initialFile;
    private string _windowId;
    private static int _nextWindowSeq = 0;
    private string _windowRegFile;
    private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
    private WebView2 _webView;
    private string _lastSaveDir;
    private string _lastOpenDir;
    private string _currentSavePath;
    private string _currentProjectPath;
    private bool _saveDialogOpen;
    private bool _webBridgeReady;
    private string _pendingOpenContent, _pendingOpenName, _pendingOpenPath;
    private bool _pendingOpenConfirm;
    private FileSystemWatcher _watcher;
    private FileSystemWatcher _watcherExtra;
    private readonly Dictionary<string, DateTime> _watchedLastWrite = new Dictionary<string, DateTime>();
    private string _watchDir = "";
    private System.Net.HttpListener _bridgeListener;
    private bool _bridgeRunning;
    public int BridgePort { get; private set; }
    public bool BridgeRunning { get { return _bridgeRunning; } }
    private int _mcpReqSeq = 0;
    private readonly Dictionary<string, System.Threading.Tasks.TaskCompletionSource<string>> _pendingMcpCalls = new Dictionary<string, System.Threading.Tasks.TaskCompletionSource<string>>();
    private bool _forceClose;
    private bool _f11;
    private bool _sessionEnding;
    private string _pendingDownloadKind = "";
    private int _pendingDownloadTick;
    private string _pendingDownloadName = "";

    public MainForm(string webDir, string initialFile)
    {
        lock (typeof(MainForm)) { _nextWindowSeq++; _windowId = "w" + _nextWindowSeq + "-" + Guid.NewGuid().ToString("N").Substring(0, 4); }
        try { Program.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        _webDir = webDir;
        _initialFile = initialFile;
        _json.MaxJsonLength = 1024 * 1024 * 1024;

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        _lastSaveDir = desktop;
        _lastOpenDir = desktop;

        Text = "课件工作台";
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        // Size in physical pixels so the WebView2 CSS viewport is wide enough for the 3-column desktop layout
        // even on high-DPI screens (e.g. 175% scaling). Aim for >=1200 CSS px when the display allows it.
        int dpi = GetDpiForSystem();
        if (dpi < 96) dpi = 96;
        {
            int desiredPhysW = (int)(1240.0 * dpi / 96.0);
            int desiredPhysH = (int)(780.0 * dpi / 96.0);
            Width = Math.Min(wa.Width, Math.Max(1100, desiredPhysW));
            Height = Math.Min(wa.Height, Math.Max(700, desiredPhysH));
        }
        MinimumSize = new Size(Math.Min(wa.Width, 960), Math.Min(wa.Height, 640));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(237, 241, 239);

        try
        {
            string icoPath = Path.Combine(_webDir, "app.ico");
            if (File.Exists(icoPath)) Icon = new Icon(icoPath);
        }
        catch { }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(237, 241, 239)
        };
        Controls.Add(_webView);
        Microsoft.Win32.SystemEvents.SessionEnding += delegate { _sessionEnding = true; };
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            // First-launch data storage prompt is shown in the web UI (unified app dialog style) after core loads.
            // Until user chooses a folder, browser profile runs in an ephemeral temp folder (auto-cleaned on exit) -> zero C: cache.

            string primaryProfile = CwDataDir.BrowserProfileDir();
            string dataRootForSess = CwDataDir.Get();
            string sessBase = !string.IsNullOrEmpty(dataRootForSess) ? Path.Combine(dataRootForSess, "SessionProfiles") : Path.Combine(Path.GetTempPath(), "CW_SessTemp");

            CoreWebView2Environment env = null;
            Exception lastErr = null;
            string[] candidates = new string[] {
                primaryProfile,
                Path.Combine(sessBase, "S_" + Guid.NewGuid().ToString("N")),
                Path.Combine(Path.GetTempPath(), "CW_Profile_Ephemeral_" + Guid.NewGuid().ToString("N")),
            };
            foreach (string cand in candidates)
            {
                try
                {
                    Directory.CreateDirectory(cand);
                    env = await CoreWebView2Environment.CreateAsync(null, cand, null);
                    if (env != null) break;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                }
            }
            if (env == null) throw lastErr ?? new Exception("WebView2 初始化失败");
            bool needRetryEnv = false;
            Exception firstEnsureErr = null;
            try
            {
                await _webView.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                needRetryEnv = true;
                firstEnsureErr = ex;
            }
            if (needRetryEnv)
            {
                // Retry once with a fresh session folder if default user-data folder is locked (0x8007139F).
                string retryDir = Path.Combine(Path.GetTempPath(), "CW_Profile_Ephemeral_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(retryDir);
                CoreWebView2Environment env2 = await CoreWebView2Environment.CreateAsync(null, retryDir, null);
                await _webView.EnsureCoreWebView2Async(env2);
            }

            CoreWebView2 core = _webView.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = true;
            core.SetVirtualHostNameToFolderMapping(
                VirtualHost, _webDir, CoreWebView2HostResourceAccessKind.Allow);

            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsReputationCheckingRequired = false;
            // Disable whole-shell browser/pinch zoom: users zoom the CANVAS via Ctrl+wheel, never blow up the workbench UI
            // (blowing up the shell pushed 保存/右栏 off-screen and left white strips).
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;

            // Suppress Chromium's native gray BeforeUnload script dialogs: exit confirmation uses our own unified UI dialog.
            core.ScriptDialogOpening += delegate(object s, CoreWebView2ScriptDialogOpeningEventArgs ev)
            {
                try
                {
                    if (ev.Kind == CoreWebView2ScriptDialogKind.Beforeunload || _forceClose)
                    {
                        ev.Accept(); // Handle programmatically -> browser native gray dialog is never shown
                    }
                }
                catch { }
            };

            core.DocumentTitleChanged += delegate
            {
                string t = _webView.CoreWebView2.DocumentTitle;
                if (string.IsNullOrWhiteSpace(t)) t = "课件工作台";
                Text = FormatWindowTitle(t);
            };

            core.WebMessageReceived += OnWebMessageReceived;

            core.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs ev)
            {
                ev.Handled = true;
                try
                {
                    Uri uri = new Uri(ev.Uri);
                    if (uri.Scheme == "http" || uri.Scheme == "https")
                        Process.Start(ev.Uri);
                }
                catch { }
            };

            core.DownloadStarting += OnDownloadStarting;

            core.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs ev)
            {
                _webBridgeReady = false;
                try
                {
                    Uri u = new Uri(ev.Uri);
                    if (u.Host != VirtualHost) ev.Cancel = true;
                }
                catch { ev.Cancel = true; }
            };

            bool firstNav = true;
            core.NavigationCompleted += delegate(object s, CoreWebView2NavigationCompletedEventArgs ev)
            {
                if (ev.IsSuccess && firstNav)
                {
                    firstNav = false;
                    if (!string.IsNullOrEmpty(_initialFile) && File.Exists(_initialFile))
                    {
                        try
                        {
                            string path = Path.GetFullPath(_initialFile);
                            string content = DecodeHtmlBytes(File.ReadAllBytes(path));
                            _lastOpenDir = Path.GetDirectoryName(path);
                            _lastSaveDir = _lastOpenDir;
                            _currentSavePath = path;
                            RecordRecentFile(path);
                            OpenContentInWeb(content, Path.GetFileName(path), false, path);
                            var tmrInit = new Timer(); tmrInit.Interval = 1800; tmrInit.Tick += delegate { tmrInit.Stop(); tmrInit.Dispose(); try { SyncWindowTitleFromDomAsync(); } catch { } }; tmrInit.Start();
                        }
                        catch (Exception ex)
                        {
                            ShowInAppToast("打开文件失败：" + ex.Message);
                        }
                    }
                }
            };
            core.NavigationCompleted += delegate(object s, CoreWebView2NavigationCompletedEventArgs ev)
            {
                if (ev.IsSuccess) FlushPendingOpenToWeb();
                try { if (!_bridgeRunning) StartLocalBridge(17863); } catch { }
                try { SyncWindowTitleFromDomAsync(); } catch { }
            };

            core.Navigate("https://" + VirtualHost + "/app.html?v=" + Assembly.GetExecutingAssembly().GetName().Version.ToString());
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "启动内置浏览器内核失败。请确认系统已安装 Microsoft Edge WebView2 运行时。\n\n" + ex.Message,
                "课件工作台", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _forceClose = true;
            Close();
        }
    }

    private async void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string raw = e.WebMessageAsJson;
        // If JS used postMessage(object), WebMessageAsJson is JSON; if postMessage(string), it is a quoted string.
        string jsonText = raw;
        try
        {
            object parsed = _json.DeserializeObject(raw);
            string s = parsed as string;
            if (s != null) jsonText = s;
        }
        catch { }

        Dictionary<string, object> msg;
        try { msg = _json.Deserialize<Dictionary<string, object>>(jsonText); }
        catch { return; }
        if (msg == null || !msg.ContainsKey("type")) return;
        string type = Convert.ToString(msg["type"]);

        try
        {
            if (type == "autosaveWriteReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string key = msg.ContainsKey("key") ? Convert.ToString(msg["key"]) : "";
                string payloadJson = msg.ContainsKey("json") ? Convert.ToString(msg["json"]) : "{}";
                string savedPath = WriteAutosaveFile(key, payloadJson);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "{\"ok\":true,\"path\":\"" + EscapeJsonString(savedPath) + "\"}");
            }
            else if (type == "autosaveFindReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string key = msg.ContainsKey("key") ? Convert.ToString(msg["key"]) : "";
                string contentJson = ReadAutosaveFile(key);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "{\"ok\":true,\"json\":" + (string.IsNullOrEmpty(contentJson) ? "null" : EscapeJsonString(contentJson) == "" ? "\"\"" : JsonRawString(contentJson)) + "}");
            }
            else if (type == "autosaveClearReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string key = msg.ContainsKey("key") ? Convert.ToString(msg["key"]) : "";
                ClearAutosaveFile(key);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "{\"ok\":true}");
            }
            else if (type == "captureEvidenceShotReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string outPath = msg.ContainsKey("outPath") ? Convert.ToString(msg["outPath"]) : "";
                string boxesJson = msg.ContainsKey("boxes") ? (msg["boxes"] is string ? (string)msg["boxes"] : _json.Serialize(msg["boxes"])) : "[]";
                double cropX = msg.ContainsKey("cropX") ? Convert.ToDouble(msg["cropX"]) : 0;
                double cropY = msg.ContainsKey("cropY") ? Convert.ToDouble(msg["cropY"]) : 0;
                double cropW = msg.ContainsKey("cropW") ? Convert.ToDouble(msg["cropW"]) : 800;
                double cropH = msg.ContainsKey("cropH") ? Convert.ToDouble(msg["cropH"]) : 600;
                string capJson = await CaptureEvidenceShotAsync(outPath, boxesJson, cropX, cropY, cropW, cropH);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, capJson);
            }
            else if (type == "writeBinaryFileReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                string b64 = msg.ContainsKey("b64") ? Convert.ToString(msg["b64"]) : "";
                bool ok = false; string err = "";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, Convert.FromBase64String(b64));
                    ok = true;
                }
                catch (Exception ex) { err = ex.Message; }
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "{\"ok\":" + (ok ? "true" : "false") + ",\"error\":\"" + EscapeJsonString(err) + "\"}");
            }
            else if (type == "saveCleanHtmlReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string suggested = msg.ContainsKey("name") ? Convert.ToString(msg["name"]) : "成品.html";
                string content = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                string resJson = NativeSaveCleanHtml(suggested, content);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, resJson);
            }
            else if (type == "openFolderPathReq")
            {
                string p = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                try { if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) Process.Start("explorer.exe", "\"" + p + "\""); } catch { }
            }
            else if (type == "webReady")
            {
                _webBridgeReady = true;
                FlushPendingOpenToWeb();
            }
            else if (type == "saveReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string suggested = msg.ContainsKey("name") ? Convert.ToString(msg["name"]) : "网页.html";
                string kind = msg.ContainsKey("kind") ? Convert.ToString(msg["kind"]) : "save";
                string content = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                string knownPath = msg.ContainsKey("knownPath") ? Convert.ToString(msg["knownPath"]) : "";

                // WebMessageReceived fires on the WinForms UI thread -> show modal dialog directly (no Invoke, no deadlock).
                string resJson = NativeSaveHtml(suggested, kind, content, knownPath);
                SendReply(reqId, resJson);
            }
            else if (type == "pickReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string resJson = NativePickHtml();
                SendReply(reqId, resJson);
            }
            else if (type == "mcpCaptureRectReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                double cx = msg.ContainsKey("cropX") ? Convert.ToDouble(msg["cropX"]) : 0;
                double cy = msg.ContainsKey("cropY") ? Convert.ToDouble(msg["cropY"]) : 0;
                double cw = msg.ContainsKey("cropW") ? Convert.ToDouble(msg["cropW"]) : 0;
                double ch = msg.ContainsKey("cropH") ? Convert.ToDouble(msg["cropH"]) : 0;
                bool fullWin = msg.ContainsKey("fullWindow") && Convert.ToBoolean(msg["fullWindow"]);
                try
                {
                    string b64 = await CaptureScreenshotBase64Async(cx, cy, cw, ch, fullWin);
                    var okDict = new Dictionary<string, object>();
                    okDict["ok"] = true; okDict["base64"] = b64;
                    SendReply(reqId, _json.Serialize(okDict));
                }
                catch (Exception ex)
                {
                    var errDict = new Dictionary<string, object>();
                    errDict["ok"] = false; errDict["error"] = ex.Message;
                    SendReply(reqId, _json.Serialize(errDict));
                }
            }
            else if (type == "getDataDirStatusReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string d = CwDataDir.Get() ?? "";
                var infoD = new Dictionary<string, object>();
                infoD["ok"] = true; infoD["dir"] = d; infoD["enabled"] = d.Length > 0; infoD["asked"] = CwDataDir.HasAsked();
                SendReply(reqId, _json.Serialize(infoD));
            }
            else if (type == "getAvailableDrivesReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                var drives = new List<string>();
                foreach (DriveInfo di in DriveInfo.GetDrives())
                {
                    try { if (di.IsReady && di.DriveType == DriveType.Fixed) drives.Add(di.Name); } catch { }
                }
                SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", true }, { "drives", drives } }));
            }
            else if (type == "pickDataDirReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string directDir = msg.ContainsKey("directPath") ? Convert.ToString(msg["directPath"]) : "";
                string picked = !string.IsNullOrEmpty(directDir) ? directDir : ShowFolderDialogForData("选择用于存放软件数据（自动备份、缓存等）的目录，推荐非 C 盘");
                if (string.IsNullOrEmpty(picked)) SendReply(reqId, "{\"ok\":false,\"cancelled\":true}");
                else
                {
                    try
                    {
                        string saved = CwDataDir.Set(picked);
                        SendReply(reqId, "{\"ok\":true,\"dir\":\"" + EscapeJsonString(saved) + "\"}");
                    }
                    catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
                }
            }
            else if (type == "disableDataDirReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                try { CwDataDir.Set(null); SendReply(reqId, "{\"ok\":true}"); }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "getAppSettingsInfo")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                try { SendReply(reqId, BuildAppSettingsInfoJson()); }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "applyMcpToClientReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string cid = msg.ContainsKey("clientId") ? Convert.ToString(msg["clientId"]) : "";
                try { SendReply(reqId, ApplyMcpToClient(cid)); }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "revealInExplorerReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string target = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                try
                {
                    if (File.Exists(target)) Process.Start("explorer.exe", "/select,\"" + target + "\"");
                    else if (Directory.Exists(target)) Process.Start("explorer.exe", "\"" + target + "\"");
                    else
                    {
                        string dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                    }
                    SendReply(reqId, "{\"ok\":true}");
                }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "openNewWindowReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string openPath = msg.ContainsKey("filePath") ? Convert.ToString(msg["filePath"]) : "";
                try
                {
                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = exePath;
                    psi.UseShellExecute = false;
                    psi.Arguments = (!string.IsNullOrEmpty(openPath) && File.Exists(openPath)) ? ("\"" + openPath + "\"") : "";
                    Process.Start(psi);
                    SendReply(reqId, "{\"ok\":true}");
                }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "activateWindowReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                try
                {
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    Program.ShowWindow(this.Handle, 9);
                    Program.SetForegroundWindow(this.Handle);
                    Activate();
                    SendReply(reqId, "{\"ok\":true}");
                }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "getWindowIdentityReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string sn = "1";
                try { int di = _windowId.IndexOf('-'); if (_windowId.StartsWith("w") && di > 1) sn = _windowId.Substring(1, di - 1); } catch { }
                SendReply(reqId, "{\"ok\":true,\"windowId\":\"" + EscapeJsonString(_windowId) + "\",\"windowNum\":\"" + EscapeJsonString(sn) + "\",\"port\":" + BridgePort + ",\"pid\":" + Process.GetCurrentProcess().Id + "}");
            }
            else if (type == "getMcpInfo")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string mcpDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp");
                string serverPath = Path.Combine(mcpDir, "courseware_workbench_mcp.js");
                var info = new Dictionary<string, object>();
                info["ok"] = true;
                info["serverPath"] = serverPath;
                info["serverExists"] = File.Exists(serverPath);
                info["bridgePort"] = BridgePort;
                info["bridgeRunning"] = BridgeRunning;
                var cfg = new Dictionary<string, object>();
                var servers = new Dictionary<string, object>();
                var entry = new Dictionary<string, object>();
                entry["command"] = "node";
                var argList = new List<string>();
                argList.Add(serverPath.Replace("\\", "/"));
                entry["args"] = argList;
                servers["courseware-workbench"] = entry;
                cfg["mcpServers"] = servers;
                info["configJson"] = _json.Serialize(cfg);
                // Return pretty formatted config JSON via simple formatter or raw (valid JSON either way)
                SendReply(reqId, _json.Serialize(info));
            }
            else if (type == "writeBase64FileReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string target = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                string b64 = msg.ContainsKey("data") ? Convert.ToString(msg["data"]) : "";
                try
                {
                    if (string.IsNullOrWhiteSpace(target)) throw new Exception("缺少保存路径");
                    string full = Path.GetFullPath(target);
                    string dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(full, Convert.FromBase64String(b64));
                    SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", true }, { "path", full } }));
                }
                catch (Exception ex)
                {
                    SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }));
                }
            }
            else if (type == "writeToPathReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string target = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                string content = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : "";
                try
                {
                    if (string.IsNullOrWhiteSpace(target)) throw new Exception("缺少保存路径");
                    string full = Path.GetFullPath(target);
                    string dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    using (var sw = new StreamWriter(full, false, new UTF8Encoding(false))) { sw.Write(content ?? ""); }
                    SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", true }, { "path", full } }));
                }
                catch (Exception ex)
                {
                    SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }));
                }
            }
            else if (type == "toggleFullscreen")
            {
                ToggleFullscreen();
            }
            else if (type == "exitDecisionReq")
            {
                string action = msg.ContainsKey("action") ? Convert.ToString(msg["action"]) : "";

                HandleExitDecision(action);
            }
            else if (type == "watchStart")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string dir = msg.ContainsKey("dir") ? Convert.ToString(msg["dir"]) : "";
                string extraDir = msg.ContainsKey("extraDir") ? Convert.ToString(msg["extraDir"]) : "";
                if (extraDir == "__DOWNLOADS__")
                {
                    string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                    try
                    {
                        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                        {
                            if (key != null)
                            {
                                object val = key.GetValue("{374DE290-123F-4565-9164-39C4925E467B}");
                                if (val != null) dl = Environment.ExpandEnvironmentVariables(val.ToString());
                            }
                        }
                    }
                    catch { }
                    extraDir = dl;
                    if (string.IsNullOrEmpty(dir)) dir = dl;
                }
                string ignorePath = msg.ContainsKey("ignorePath") ? Convert.ToString(msg["ignorePath"]) : "";
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    try { Directory.CreateDirectory(dir); } catch { }
                StartWatchingDir(dir, ignorePath, extraDir);
                string okJson = "{\"ok\":true,\"dir\":\"" + EscapeJsonString(dir) + "\"}";
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, okJson);
            }
            else if (type == "watchStop")
            {
                StopWatchingDir();
            }
            else if (type == "readFileReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                string resJson = ReadHtmlFileSafe(path);
                SendReply(reqId, resJson);
            }
            else if (type == "showInFolder")
            {
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
                }
            }
            else if (type == "mcpBridgeStart")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                int port = msg.ContainsKey("port") ? Convert.ToInt32(msg["port"]) : 17863;
                bool ok = StartLocalBridge(port);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "{\"ok\":" + (ok ? "true" : "false") + ",\"port\":" + BridgePort + "}");
            }
            else if (type == "mcpBridgeStop")
            {
                StopLocalBridge();
            }
            else if (type == "mcpBridgeResult")
            {
                string callId = msg.ContainsKey("callId") ? Convert.ToString(msg["callId"]) : "";
                string resultJson = msg.ContainsKey("result") ? Convert.ToString(msg["result"]) : "null";
                lock (_pendingMcpCalls)
                {
                    System.Threading.Tasks.TaskCompletionSource<string> tcs;
                    if (_pendingMcpCalls.TryGetValue(callId, out tcs))
                    {
                        _pendingMcpCalls.Remove(callId);
                        tcs.TrySetResult(resultJson);
                    }
                }
            }
            else if (type == "recentTouchReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                RecordRecentFile(path);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, GetRecentFilesJson());
            }
            else if (type == "recentListReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string json = GetRecentFilesJson();
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, json);
            }
            else if (type == "recentOpenReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                string json = OpenRecentFileJson(path);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, json);
            }
            else if (type == "recentRemoveReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                RemoveRecentPath(path);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, GetRecentFilesJson());
            }
            else if (type == "recentClearReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                try { if (RecentStorePath() != null) File.WriteAllText(RecentStorePath(), "[]"); } catch { }
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "[]");
            }
            else if (type == "openInFolderDialog")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string resJson = NativePickHtmlInDir(msg.ContainsKey("dir") ? Convert.ToString(msg["dir"]) : "");
                SendReply(reqId, resJson);
            }
            else if (type == "resolveAssetsReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string baseDir = msg.ContainsKey("baseDir") ? Convert.ToString(msg["baseDir"]) : "";
                string rawList = "[]";
                if (msg.ContainsKey("urls") && msg["urls"] != null)
                {
                    object u = msg["urls"];
                    rawList = u is string ? (string)u : _json.Serialize(u);
                }
                System.Threading.Tasks.Task.Run(delegate
                {
                    string resJson = ResolveAssetsJson(rawList, baseDir);
                    BeginInvoke(new Action(delegate { if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, resJson); }));
                });
            }
        }
        catch (Exception ex)
        {
            string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
            if (!string.IsNullOrEmpty(reqId))
            {
                SendReply(reqId, "{\"ok\":false,\"cancelled\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}");
            }
            else
            {
                ShowInAppToast("操作失败：" + ex.Message);
            }
        }
    }

    private static string EscapeJsonString(string s)
    {
        if (s == null) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
    }

    private void SendReply(string reqId, string payloadJson)
    {
        try
        {
            CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
            if (core != null)
            {
                string envelope = "{\"__cwReply\":\"" + EscapeJsonString(reqId) + "\",\"payload\":" + (string.IsNullOrEmpty(payloadJson) ? "\"\"" : payloadJson) + "}";
                core.PostWebMessageAsString(envelope);
            }
        }
        catch { }
    }

    private void OnDownloadStarting(object sender, CoreWebView2DownloadStartingEventArgs ev)
    {
        CoreWebView2Deferral deferral = ev.GetDeferral();
        try
        {
            string kind = "other";
            string suggested = "";

            // Match with a recent expectDownload hint from the editor page.
            if (!string.IsNullOrEmpty(_pendingDownloadKind) &&
                unchecked(Environment.TickCount - _pendingDownloadTick) < 15000)
            {
                kind = _pendingDownloadKind;
                suggested = _pendingDownloadName;
                _pendingDownloadKind = "";
                _pendingDownloadName = "";
                _pendingDownloadTick = 0;
            }

            // Derive suggested filename from ResultFilePath or Content-Disposition.
            if (string.IsNullOrEmpty(suggested))
                suggested = SuggestFileNameFromDownload(ev.DownloadOperation, ev.ResultFilePath);
            if (string.IsNullOrEmpty(suggested))
                suggested = kind == "project" ? "未命名_课件.html" : "网页_已编辑.html";

            string ext = Path.GetExtension(suggested);
            if (string.IsNullOrEmpty(ext)) ext = ".html";
            ext = ext.ToLowerInvariant();

            string title = "另存为";
            string filter = "所有文件 (*.*)|*.*";
            string defaultExt = ext.TrimStart('.');
            if (kind == "project")
            {
                title = "保存工作台副本（可再次打开继续编辑）";
                filter = "HTML 网页 (*.html)|*.html|所有文件 (*.*)|*.*";
                defaultExt = "html";
            }
            else if (kind == "html" || ext == ".html" || ext == ".htm")
            {
                if (kind == "html") title = "导出 HTML 网页";
                filter = "HTML 网页 (*.html)|*.html|所有文件 (*.*)|*.*";
                defaultExt = "html";
            }
            else if (ext == ".svg")
            {
                title = "保存 SVG 文件";
                filter = "SVG 矢量图 (*.svg)|*.svg|所有文件 (*.*)|*.*";
            }

            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = title;
                dlg.Filter = filter;
                dlg.DefaultExt = defaultExt;
                dlg.AddExtension = true;
                dlg.FileName = suggested;
                dlg.InitialDirectory = Directory.Exists(_lastSaveDir)
                    ? _lastSaveDir
                    : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                dlg.OverwritePrompt = true;

                DialogResult res = dlg.ShowDialog(this);
                if (res != DialogResult.OK)
                {
                    ev.Cancel = true;
                    ev.Handled = true;
                    deferral.Complete();
                    if (kind != "other")
                        PostToWeb("saveResult", "", false, kind, "");
                    return;
                }

                string targetPath = dlg.FileName;
                _lastSaveDir = Path.GetDirectoryName(targetPath) ?? _lastSaveDir;
                ev.ResultFilePath = targetPath;
                ev.Handled = true;

                string opKind = kind;
                string savedFileName = Path.GetFileName(targetPath);
                CoreWebView2DownloadOperation op = ev.DownloadOperation;
                EventHandler<object> stateHandler = null;
                stateHandler = delegate
                {
                    try
                    {
                        if (op.State == CoreWebView2DownloadState.Completed || op.State == CoreWebView2DownloadState.Interrupted)
                        {
                            op.StateChanged -= stateHandler;
                            bool ok = op.State == CoreWebView2DownloadState.Completed;
                            if (ok && opKind != "other")
                            {
                                BeginInvoke(new Action(delegate
                                {
                                    PostToWeb("saveResult", "", true, opKind, savedFileName);
                                }));
                            }
                        }
                    }
                    catch { }
                };
                op.StateChanged += stateHandler;

                // Release the deferral so WebView2 starts streaming the file to disk.
                deferral.Complete();
                if (_webView != null) _webView.Focus();
            }
        }
        catch (Exception ex)
        {
            try { ev.Cancel = true; ev.Handled = true; } catch { }
            try { deferral.Complete(); } catch { }
            ShowInAppToast("保存下载文件失败：" + ex.Message);
        }
    }

    private static string SuggestFileNameFromDownload(CoreWebView2DownloadOperation op, string resultPath)
    {
        try
        {
            string cd = op.ContentDisposition;
            if (!string.IsNullOrEmpty(cd))
            {
                Match m = Regex.Match(cd, @"filename\*=UTF-8''([^;]+)", RegexOptions.IgnoreCase);
                if (m.Success)
                    return Path.GetFileName(Uri.UnescapeDataString(m.Groups[1].Value.Trim().Trim('"')));
                Match m2 = Regex.Match(cd, @"filename\s*=\s*[""']?([^""';]+)", RegexOptions.IgnoreCase);
                if (m2.Success)
                    return Path.GetFileName(m2.Groups[1].Value.Trim());
            }
            if (!string.IsNullOrEmpty(resultPath))
            {
                string fn = Path.GetFileName(resultPath);
                if (!string.IsNullOrEmpty(fn)) return fn;
            }
        }
        catch { }
        return "";
    }

    public System.Threading.Tasks.Task<T> InvokeOnUiAsync<T>(Func<T> func)
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<T>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (IsDisposed || !IsHandleCreated)
            {
                tcs.SetResult(default(T));
                return tcs.Task;
            }
            BeginInvoke(new Action(delegate
            {
                try
                {
                    tcs.SetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            }));
        }
        catch (Exception ex)
        {
            tcs.SetException(ex);
        }
        return tcs.Task;
    }


    private string JsonRawString(string rawJson)
    {
        try { JavaScriptSerializer s = new JavaScriptSerializer(); s.DeserializeObject(rawJson); return rawJson; }
        catch { return "\"" + EscapeJsonString(rawJson) + "\""; }
    }

    private string AutosaveDir()
    {
        return CwDataDir.SubDir("autosaves");
    }

    private string AutosavePathForKey(string key)
    {
        string d = AutosaveDir();
        if (string.IsNullOrEmpty(d)) return null;
        string safe = Regex.Replace(key ?? "default", @"[^a-zA-Z0-9_\-]", "_");
        if (safe.Length > 80) safe = safe.Substring(0, 80);
        return Path.Combine(d, safe + ".json");
    }

    private string WriteAutosaveFile(string key, string payloadJson)
    {
        try
        {
            string dir = AutosaveDir();
            if (string.IsNullOrEmpty(dir)) return ""; // user disabled local storage -> skip silently
            string p = AutosavePathForKey(key);
            if (string.IsNullOrEmpty(p)) return "";
            string tmp = p + ".tmp";
            File.WriteAllText(tmp, payloadJson, new UTF8Encoding(false));
            if (File.Exists(p)) File.Delete(p);
            File.Move(tmp, p);
            return p;
        }
        catch { return ""; }
    }

    private string ReadAutosaveFile(string key)
    {
        try
        {
            string p = AutosavePathForKey(key);
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return null;
            return File.ReadAllText(p, Encoding.UTF8);
        }
        catch { return null; }
    }

    private void ClearAutosaveFile(string key)
    {
        try
        {
            string p = AutosavePathForKey(key);
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) File.Delete(p);
        }
        catch { }
    }

    private async System.Threading.Tasks.Task<string> CaptureEvidenceShotAsync(string outPath, string boxesJson, double cropX, double cropY, double cropW, double cropH)
    {
        var res = new Dictionary<string, object>();
        try
        {
            CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
            if (core == null) { res["ok"] = false; res["error"] = "浏览器内核未就绪"; return _json.Serialize(res); }
            using (var ms = new MemoryStream())
            {
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                ms.Position = 0;
                using (var fullImg = Image.FromStream(ms))
                using (var bmp = new Bitmap(fullImg))
                {
                    // CapturePreview pixels correspond to logical CSS pixels scaled by rasterization scale (bounds).
                    double vpW = Math.Max(1.0, _webView.Bounds.Width), vpH = Math.Max(1.0, _webView.Bounds.Height);
                    try
                    {
                        string iwStr = await core.ExecuteScriptAsync("window.innerWidth");
                        string ihStr = await core.ExecuteScriptAsync("window.innerHeight");
                        double pw, ph;
                        if (double.TryParse(iwStr, out pw) && pw > 10) vpW = pw;
                        if (double.TryParse(ihStr, out ph) && ph > 10) vpH = ph;
                    }
                    catch { }
                    double scaleX = bmp.Width / vpW;
                    double scaleY = bmp.Height / vpH;
                    int cx = (int)Math.Max(0, Math.Round(cropX * scaleX));
                    int cy = (int)Math.Max(0, Math.Round(cropY * scaleY));
                    int cw = (int)Math.Min(bmp.Width - cx, Math.Max(10, Math.Round(cropW * scaleX)));
                    int ch = (int)Math.Min(bmp.Height - cy, Math.Max(10, Math.Round(cropH * scaleY)));
                    if (cw < 10 || ch < 10) { cw = bmp.Width; ch = bmp.Height; cx = 0; cy = 0; }

                    using (var cropped = new Bitmap(cw, ch))
                    using (var g = Graphics.FromImage(cropped))
                    {
                        g.DrawImage(bmp, new Rectangle(0, 0, cw, ch), new Rectangle(cx, cy, cw, ch), GraphicsUnit.Pixel);
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        var list = _json.Deserialize<List<Dictionary<string, object>>>(boxesJson);
                        if (list != null)
                        {
                            int idx = 1;
                            foreach (var b in list)
                            {
                                float x = (float)(Convert.ToDouble(b.ContainsKey("x") ? b["x"] : 0) * scaleX - cx);
                                float y = (float)(Convert.ToDouble(b.ContainsKey("y") ? b["y"] : 0) * scaleY - cy);
                                float w = (float)(Convert.ToDouble(b.ContainsKey("w") ? b["w"] : 0) * scaleX);
                                float h = (float)(Convert.ToDouble(b.ContainsKey("h") ? b["h"] : 0) * scaleY);
                                using (var fillBrush = new SolidBrush(Color.FromArgb(42, 239, 68, 68)))
                                using (var pen = new Pen(Color.FromArgb(220, 37, 37), Math.Max(2f, 3f * (float)scaleX)))
                                using (var badgeBrush = new SolidBrush(Color.FromArgb(220, 38, 38)))
                                using (var badgePen = new Pen(Color.White, 2f))
                                using (var font = new Font("Microsoft YaHei", Math.Max(11f, (float)(15 * scaleX)), FontStyle.Bold))
                                using (var textBrush = new SolidBrush(Color.White))
                                {
                                    float pad = 4f * (float)scaleX;
                                    g.FillRectangle(fillBrush, x - pad, y - pad, w + pad * 2, h + pad * 2);
                                    g.DrawRectangle(pen, x - pad, y - pad, w + pad * 2, h + pad * 2);
                                    // Badge circle at top-left of the box
                                    float r = Math.Max(14f, 18f * (float)scaleX);
                                    float bx = Math.Max(2, x - pad - r * 0.4f), by = Math.Max(2, y - pad - r * 0.5f);
                                    g.FillEllipse(badgeBrush, bx - r, by - r, r * 2, r * 2);
                                    g.DrawEllipse(badgePen, bx - r, by - r, r * 2, r * 2);
                                    string num = idx.ToString();
                                    var sz = g.MeasureString(num, font);
                                    g.DrawString(num, font, textBrush, bx - sz.Width / 2f, by - sz.Height / 2f);
                                }
                                idx++;
                            }
                        }
                        string dir = Path.GetDirectoryName(outPath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        cropped.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }
            res["ok"] = true; res["path"] = outPath;
        }
        catch (Exception ex)
        {
            res["ok"] = false; res["error"] = ex.Message;
        }
        return _json.Serialize(res);
    }

    public string NativeSaveCleanHtml(string suggestedName, string content)
    {
        try
        {
            if (string.IsNullOrEmpty(suggestedName)) suggestedName = "纯净成品.html";
            string cleanName = Path.GetFileName(suggestedName);
            if (!cleanName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !cleanName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                cleanName += ".html";
            string dir = null;
            if (!string.IsNullOrEmpty(_currentSavePath)) dir = Path.GetDirectoryName(_currentSavePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = _lastSaveDir;
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "导出纯净成品（不含任何批注数据）";
                dlg.Filter = "HTML 网页 (*.html)|*.html|所有文件 (*.*)|*.*";
                dlg.DefaultExt = "html";
                dlg.FileName = cleanName;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return "{\"ok\":false,\"cancelled\":true}";
                File.WriteAllText(dlg.FileName, content, new UTF8Encoding(false));
                RecordRecentFile(dlg.FileName);
                var r = new Dictionary<string, object>();
                r["ok"] = true; r["path"] = dlg.FileName; r["name"] = Path.GetFileName(dlg.FileName);
                return _json.Serialize(r);
            }
        }
        catch (Exception ex)
        {
            return "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}";
        }
    }

    private readonly Dictionary<string, string> _assetCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static readonly object _assetLock = new object();

    private string AssetCacheDir()
    {
        return CwDataDir.SubDir("asset_cache");
    }

    private string MimeFromExtOrBytes(string path, byte[] bytes)
    {
        string ext = "";
        try { ext = Path.GetExtension(path).ToLowerInvariant(); } catch { }
        if (ext == ".png") return "image/png";
        if (ext == ".jpg" || ext == ".jpeg") return "image/jpeg";
        if (ext == ".gif") return "image/gif";
        if (ext == ".webp") return "image/webp";
        if (ext == ".svg") return "image/svg+xml";
        if (ext == ".bmp") return "image/bmp";
        if (ext == ".ico") return "image/x-icon";
        if (ext == ".avif") return "image/avif";
        if (ext == ".mp4") return "video/mp4";
        if (ext == ".webm") return "video/webm";
        if (ext == ".woff2") return "font/woff2";
        if (ext == ".woff") return "font/woff";
        if (ext == ".ttf") return "font/ttf";
        // Sniff magic
        if (bytes != null && bytes.Length >= 8)
        {
            if (bytes[0] == 0x89 && bytes[1] == 0x50) return "image/png";
            if (bytes[0] == 0xFF && bytes[1] == 0xD8) return "image/jpeg";
            if (bytes[0] == 0x47 && bytes[1] == 0x49) return "image/gif";
            if (bytes[0] == 0x52 && bytes[1] == 0x49) return "image/webp";
            if (bytes[0] == 0x3C) return "image/svg+xml";
        }
        return "image/png";
    }

    private byte[] ReadLocalOrUrlBytes(string rawUrl, string baseDir, bool isCss, out string resolvedKey)
    {
        resolvedKey = null;
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        string u = rawUrl.Trim().Trim('"', '\'');
        if (u.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;

        // Strip quotes / CSS whitespace
        try { u = Uri.UnescapeDataString(u); } catch { }

        if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            // Remote asset: download into cache folder (max 12s, offline-safe returns null on failure)
            try
            {
                string dir = AssetCacheDir();
                string hash = "";
                using (var sha = System.Security.Cryptography.SHA1.Create())
                {
                    hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(u))).Replace("-", "").Substring(0, 20).ToLowerInvariant();
                }
                string ext = "";
                try
                {
                    string pathPart = new Uri(u).AbsolutePath;
                    ext = Path.GetExtension(pathPart);
                    if (ext.Length > 6 || ext.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ext = "";
                }
                catch { }
                if (isCss) ext = ".css";
                string cacheFile = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, hash + ext);
                resolvedKey = cacheFile;

                if (cacheFile != null) lock (_assetLock)
                {
                    if (File.Exists(cacheFile) && (DateTime.Now - File.GetLastWriteTime(cacheFile)).TotalDays < 7)
                    {
                        return File.ReadAllBytes(cacheFile);
                    }
                }
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(new Uri(u));
                req.UserAgent = "Mozilla/5.0 CoursewareWorkbench";
                req.Timeout = 6000;
                req.ReadWriteTimeout = 6000;
                req.AllowAutoRedirect = true;
                using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
                using (var rs = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    if (rs == null) return null;
                    rs.CopyTo(ms);
                    byte[] data = ms.ToArray();
                    if (data == null || data.Length == 0 || data.Length > 60 * 1024 * 1024) return null;
                    try { if (cacheFile != null) File.WriteAllBytes(cacheFile, data); } catch { }
                    return data;
                }
            }
            catch { return null; }
        }

        // Local path: file:// or relative or absolute
        string localPath = u;
        if (localPath.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try { localPath = new Uri(localPath).LocalPath; } catch { }
        }
        string full = null;
        try
        {
            if (Path.IsPathRooted(localPath)) full = Path.GetFullPath(localPath);
            else if (!string.IsNullOrEmpty(baseDir)) full = Path.GetFullPath(Path.Combine(baseDir, localPath));
        }
        catch { }
        resolvedKey = full;
        if (string.IsNullOrEmpty(full) || !File.Exists(full)) return null;

        FileInfo fi = new FileInfo(full);
        // Skip absurdly large local files (e.g. accidental folder refs > 80MB)
        if (fi.Length > 80 * 1024 * 1024) return null;

        string ck = full + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks.ToString();
        resolvedKey = ck;
        lock (_assetLock)
        {
            if (_assetCache.ContainsKey(ck)) return null; // signal caller to use cached data URI
        }
        return File.ReadAllBytes(full);
    }

    private string ResolveAssetsJson(string urlsJson, string baseDir)
    {
        var resultMap = new Dictionary<string, object>();
        var outObj = new Dictionary<string, object>();
        try
        {
            var urls = _json.Deserialize<List<string>>(urlsJson);
            if (urls == null) { outObj["ok"] = true; outObj["map"] = resultMap; return _json.Serialize(outObj); }

            foreach (string raw in urls)
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                string u = raw.Trim().Trim('"', '\'');
                bool isCss = u.EndsWith(".css", StringComparison.OrdinalIgnoreCase) || u.Contains(".css?");
                string trimmedU = u;

                // Check cache for non-network local path keyed by resolvedKey
                string cacheLookup = null;
                string lower = u.ToLowerInvariant();
                if (!(lower.StartsWith("http://") || lower.StartsWith("https://")))
                {
                    string p = u;
                    if (p.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                    {
                        try { p = new Uri(p).LocalPath; } catch { }
                    }
                    try
                    {
                        if (Path.IsPathRooted(p)) cacheLookup = Path.GetFullPath(p);
                        else if (!string.IsNullOrEmpty(baseDir)) cacheLookup = Path.GetFullPath(Path.Combine(baseDir, p));
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(cacheLookup) && File.Exists(cacheLookup))
                    {
                        var fi0 = new FileInfo(cacheLookup);
                        string ck0 = cacheLookup + "|" + fi0.Length + "|" + fi0.LastWriteTimeUtc.Ticks.ToString();
                        lock (_assetLock)
                        {
                            if (_assetCache.ContainsKey(ck0))
                            {
                                resultMap[raw] = _assetCache[ck0];
                                continue;
                            }
                        }
                    }
                    else
                    {
                        // File does not exist locally
                        resultMap[raw] = null;
                        continue;
                    }
                }

                string resolvedKey = null;
                byte[] bytes = ReadLocalOrUrlBytes(trimmedU, baseDir, isCss, out resolvedKey);
                if (bytes == null || bytes.Length == 0)
                {
                    resultMap[raw] = null;
                    continue;
                }

                string val = null;
                if (isCss)
                {
                    string cssText = DecodeHtmlBytes(bytes);
                    // Rewrite relative url(...) inside CSS using CSS's own directory
                    string cssBaseDir = baseDir;
                    string remoteBase = null;
                    if (!string.IsNullOrEmpty(cacheLookup)) cssBaseDir = Path.GetDirectoryName(cacheLookup);
                    else if (trimmedU.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmedU.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        try { remoteBase = new Uri(trimmedU).GetLeftPart(UriPartial.Authority) + ""; } catch { }
                    }

                    // Resolve embedded url(...) in CSS up to 80 urls
                    cssText = Regex.Replace(cssText, @"url\(\s*(['""]?)([^)'""]+)\1\s*\)", m =>
                    {
                        string inner = m.Groups[2].Value.Trim();
                        if (inner.StartsWith("data:") || inner.StartsWith("#") || inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        {
                            return m.Value;
                        }
                        try
                        {
                            string innerDir = cssBaseDir;
                            string resolvedLocal = null;
                            if (inner.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                            {
                                resolvedLocal = new Uri(inner).LocalPath;
                            }
                            else if (Path.IsPathRooted(inner)) resolvedLocal = inner;
                            else if (!string.IsNullOrEmpty(cssBaseDir)) resolvedLocal = Path.GetFullPath(Path.Combine(cssBaseDir, Uri.UnescapeDataString(inner)));
                            if (string.IsNullOrEmpty(resolvedLocal) || !File.Exists(resolvedLocal)) return m.Value;
                            byte[] b = File.ReadAllBytes(resolvedLocal);
                            if (b.Length > 20 * 1024 * 1024) return m.Value;
                            string mime = MimeFromExtOrBytes(resolvedLocal, b);
                            return "url(\"data:" + mime + ";base64," + Convert.ToBase64String(b) + "\")";
                        }
                        catch { return m.Value; }
                    }, RegexOptions.IgnoreCase);
                    val = cssText;
                }
                else
                {
                    string mime = MimeFromExtOrBytes(cacheLookup ?? trimmedU, bytes);
                    if (mime == "text/css" || mime == "image/png")
                    {
                        if (trimmedU.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) mime = "text/css";
                    }
                    val = "data:" + mime + ";base64," + Convert.ToBase64String(bytes);
                }

                if (!string.IsNullOrEmpty(resolvedKey) && resolvedKey.Contains("|"))
                {
                    lock (_assetLock)
                    {
                        if (_assetCache.Count > 600) _assetCache.Clear();
                        _assetCache[resolvedKey] = val;
                    }
                }
                resultMap[raw] = val;
            }
            outObj["ok"] = true;
            outObj["map"] = resultMap;
        }
        catch (Exception ex)
        {
            outObj["ok"] = false; outObj["error"] = ex.Message;
            outObj["map"] = resultMap;
        }
        return _json.Serialize(outObj);
    }

    private string RecentStorePath()
    {
        string r = CwDataDir.Get();
        return string.IsNullOrEmpty(r) ? null : Path.Combine(r, "recent_files.json");
    }

    private List<Dictionary<string, object>> ReadRecentList()
    {
        var list = new List<Dictionary<string, object>>();
        try
        {
            string p = RecentStorePath();
            if (!string.IsNullOrEmpty(p) && File.Exists(p))
            {
                string raw = File.ReadAllText(p, Encoding.UTF8);
                var arr = _json.Deserialize<List<Dictionary<string, object>>>(raw);
                if (arr != null) list = arr;
            }
        }
        catch { }
        return list;
    }

    public void RecordRecentFile(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            string full = Path.GetFullPath(path);
            var list = ReadRecentList();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                string existing = list[i].ContainsKey("path") ? Convert.ToString(list[i]["path"]) : "";
                if (string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
            }
            var item = new Dictionary<string, object>();
            item["path"] = full;
            item["name"] = Path.GetFileName(full);
            item["lastOpened"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            list.Insert(0, item);
            if (list.Count > 20) list.RemoveRange(20, list.Count - 20);

            string p = RecentStorePath();
            if (string.IsNullOrEmpty(p)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, _json.Serialize(list), new UTF8Encoding(false));
        }
        catch { }
    }

    private string GetRecentFilesJson()
    {
        var list = ReadRecentList();
        foreach (var item in list)
        {
            string p = item.ContainsKey("path") ? Convert.ToString(item["path"]) : "";
            item["exists"] = (!string.IsNullOrEmpty(p) && File.Exists(p));
        }
        return _json.Serialize(list);
    }

    private void RemoveRecentPath(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path)) return;
            var list = ReadRecentList();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                string ex = Convert.ToString(list[i]["path"]);
                if (string.Equals(ex, path, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
            }
            string p = RecentStorePath();
            if (string.IsNullOrEmpty(p)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, _json.Serialize(list), new UTF8Encoding(false));
        }
        catch { }
    }

    private string OpenRecentFileJson(string path)
    {
        var res = new Dictionary<string, object>();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            res["ok"] = false; res["error"] = "文件不存在或已被移动";
            res["name"] = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path);
            return _json.Serialize(res);
        }
        string content = "";
        for (int i = 0; i < 5 && string.IsNullOrEmpty(content); i++)
        {
            try { content = DecodeHtmlBytes(File.ReadAllBytes(path)); } catch { }
            if (string.IsNullOrEmpty(content)) System.Threading.Thread.Sleep(120);
        }
        RecordRecentFile(path);
        _currentSavePath = Path.GetFullPath(path);
        res["ok"] = true;
        res["name"] = Path.GetFileName(path);
        res["path"] = _currentSavePath;
        res["content"] = content;
        return _json.Serialize(res);
    }

    private FileSystemWatcher CreateWatcherForDir(string dir)
    {
        var w = new FileSystemWatcher(dir);
        w.Filter = "*.htm*";
        w.IncludeSubdirectories = false;
        w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
        w.Created += OnWatchedFileChanged;
        w.Changed += OnWatchedFileChanged;
        w.Renamed += OnWatchedFileRenamed;
        w.EnableRaisingEvents = true;
        return w;
    }

    // ---------- Local MCP Bridge (127.0.0.1 only) ----------
    public bool StartLocalBridge(int preferredPort)
    {
        if (_bridgeRunning) return true;
        int[] ports = new int[25]; ports[0] = preferredPort; for (int pi = 1; pi < 25; pi++) ports[pi] = 17863 + (pi - 1);
        foreach (int p in ports)
        {
            try
            {
                var l = new System.Net.HttpListener();
                l.Prefixes.Add("http://127.0.0.1:" + p + "/");
                l.Start();
                _bridgeListener = l;
                _bridgeRunning = true;
                BridgePort = p;
                // Persist port file so MCP server can discover it easily
                try
                {
                    WriteWindowRegFile();
                    string legacyPortFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "bridge_port.txt");
                    if (!File.Exists(legacyPortFile)) File.WriteAllText(legacyPortFile, p.ToString(), new UTF8Encoding(false));
                }
                catch { }
                System.Threading.Tasks.Task.Run(new System.Action(AcceptLoop));
                return true;
            }
            catch { continue; }
        }
        _bridgeRunning = false;
        return false;
    }

    private string FormatWindowTitle(string docTitle)
    {
        string shortNum = "1";
        try { int di = _windowId.IndexOf('-'); if (_windowId.StartsWith("w") && di > 1) shortNum = _windowId.Substring(1, di - 1); } catch { }
        string t = string.IsNullOrWhiteSpace(docTitle) ? "" : docTitle.Trim();
        if (t.Contains(" - 课件工作台")) t = t.Substring(0, t.IndexOf(" - 课件工作台")).Trim();
        if (t == "课件工作台" || t.Contains("[窗口 ")) t = "";
        string tag = "[窗口 " + shortNum + "]";
        string result = t.Length == 0 ? ("课件工作台 " + tag) : (t + " - 课件工作台 " + tag);
        try { WriteWindowRegFileWithTitle(result); } catch { }
        return result;
    }

    // Query DOM #filename to give the WinForms title bar a meaningful name for taskbar/Alt+Tab recognition
    private async void SyncWindowTitleFromDomAsync()
    {
        try
        {
            if (_webView == null || _webView.CoreWebView2 == null) return;
            string raw = await _webView.CoreWebView2.ExecuteScriptAsync("(function(){var fn=document.getElementById('filename');if(fn&&fn.textContent.trim())return fn.textContent.trim();return document.title||''})()");
            string val = _json.Deserialize<string>(raw) ?? "";
            string formatted = FormatWindowTitle(val);
            string captured = formatted;
            this.BeginInvoke(new Action(delegate { try { Text = captured; WriteWindowRegFileWithTitle(captured); } catch { } }));
        }
        catch { }
    }

    private string _lastFormattedTitle = "";
    private void WriteWindowRegFile()
    {
        try
        {
            string title = Text ?? "课件工作台";
            WriteWindowRegFileWithTitle(title);
        }
        catch { }
    }

    private void WriteWindowRegFileWithTitle(string title)
    {
        if (!_bridgeRunning || BridgePort <= 0) return;
        _lastFormattedTitle = title;
        string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
        if (!Directory.Exists(portsDir)) Directory.CreateDirectory(portsDir);
        _windowRegFile = Path.Combine(portsDir, _windowId + ".json");
        var d = new Dictionary<string, object>();
        d["windowId"] = _windowId;
        d["pid"] = Process.GetCurrentProcess().Id;
        d["port"] = BridgePort;
        d["title"] = title;
        d["shortTag"] = "窗口 " + shortWinNum();
        d["updatedAt"] = DateTime.Now.ToString("HH:mm:ss");
        string tmp = _windowRegFile + ".tmp";
        File.WriteAllText(tmp, _json.Serialize(d), new UTF8Encoding(false));
        if (File.Exists(_windowRegFile)) File.Delete(_windowRegFile);
        File.Move(tmp, _windowRegFile);
    }

    private string shortWinNum()
    {
        try { int di = _windowId.IndexOf('-'); if (_windowId.StartsWith("w") && di > 1) return _windowId.Substring(1, di - 1); } catch { }
        return "1";
    }

    private string ListAllLiveWindowRegistryJson()
    {
        WriteWindowRegFile();
        var list = new List<Dictionary<string, object>>();
        try
        {
            string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
            if (Directory.Exists(portsDir))
            {
                foreach (string f in Directory.GetFiles(portsDir, "*.json"))
                {
                    try
                    {
                        var d = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8));
                        if (d == null || !d.ContainsKey("pid")) continue;
                        int pid = Convert.ToInt32(d["pid"]);
                        try
                        {
                            var pr = Process.GetProcessById(pid);
                            if (pr.HasExited) throw new Exception("dead");
                            if (!d.ContainsKey("windowId")) d["windowId"] = Path.GetFileNameWithoutExtension(f);
                            list.Add(d);
                        }
                        catch { try { File.Delete(f); } catch { } }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return _json.Serialize(list);
    }

    public void StopLocalBridge()
    {
        _bridgeRunning = false;
        try { if (!string.IsNullOrEmpty(_windowRegFile) && File.Exists(_windowRegFile)) File.Delete(_windowRegFile); } catch { }
        _windowRegFile = null;
        try { if (_bridgeListener != null) { _bridgeListener.Stop(); _bridgeListener.Close(); } } catch { }
        _bridgeListener = null;
    }

    private async void AcceptLoop()
    {
        while (_bridgeRunning && _bridgeListener != null)
        {
            System.Net.HttpListenerContext ctx;
            try { ctx = await _bridgeListener.GetContextAsync(); }
            catch { break; }
            System.Threading.Tasks.Task.Run(delegate { return HandleBridgeRequestAsync(ctx); });
        }
    }

    private async System.Threading.Tasks.Task HandleBridgeRequestAsync(System.Net.HttpListenerContext ctx)
    {
        string path = ctx.Request.Url.AbsolutePath.Trim('/');
        string body = "{}";
        try
        {
            using (var sr = new System.IO.StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding))
                body = sr.ReadToEnd();
        }
        catch { }

        string responseJson = "{\"ok\":false,\"error\":\"unknown endpoint\"}";
        try
        {
            if (path == "health" || path == "ping")
            {
                responseJson = "{\"ok\":true,\"app\":\"课件工作台\",\"bridge\":true,\"port\":" + BridgePort + ",\"windowId\":\"" + EscapeJsonString(_windowId) + "\",\"pid\":" + Process.GetCurrentProcess().Id + ",\"title\":\"" + EscapeJsonString(string.IsNullOrEmpty(_lastFormattedTitle) ? Text : _lastFormattedTitle) + "\"}";
            }
            else if (path == "exec")
            {
                var req = _json.Deserialize<Dictionary<string, object>>(body);
                string tool = req.ContainsKey("tool") ? Convert.ToString(req["tool"]) : "";
                string argsJson = req.ContainsKey("args") ? _json.Serialize(req["args"]) : "{}";
                string expectedWinId = req.ContainsKey("expectedWindowId") ? Convert.ToString(req["expectedWindowId"]) : "";
                if (!string.IsNullOrEmpty(expectedWinId) && !string.Equals(expectedWinId, _windowId, StringComparison.Ordinal))
                {
                    string mismatchJson = "{\"ok\":false,\"windowMismatch\":true,\"actualWindowId\":\"" + EscapeJsonString(_windowId) + "\",\"expectedWindowId\":\"" + EscapeJsonString(expectedWinId) + "\",\"error\":\"请求指定的目标窗口与当前窗口不一致，已拒绝执行以防误改。\"}";
                    try { byte[] mb = Encoding.UTF8.GetBytes(mismatchJson); ctx.Response.StatusCode = 200; ctx.Response.ContentType = "application/json; charset=utf-8"; ctx.Response.OutputStream.Write(mb, 0, mb.Length); ctx.Response.Close(); } catch { }
                    return;
                }
                if (string.IsNullOrEmpty(argsJson)) argsJson = "{}";

                // Dispatch to WebView2 JS on UI thread and await result
                string callId = "mc" + (++_mcpReqSeq) + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                var tcs = new System.Threading.Tasks.TaskCompletionSource<string>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingMcpCalls) { _pendingMcpCalls[callId] = tcs; }

                BeginInvoke(new Action(delegate
                {
                    try
                    {
                        CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
                        if (core == null)
                        {
                            lock (_pendingMcpCalls) { _pendingMcpCalls.Remove(callId); }
                            tcs.TrySetResult("{\"ok\":false,\"error\":\"工作台窗口未就绪\"}");
                            return;
                        }
                        string cmd = "{\"action\":\"mcpExec\",\"callId\":\"" + callId + "\",\"tool\":\"" + EscapeJsonString(tool) + "\",\"args\":" + argsJson + "}";
                        core.PostWebMessageAsString(cmd);
                    }
                    catch (Exception ex)
                    {
                        lock (_pendingMcpCalls) { _pendingMcpCalls.Remove(callId); }
                        tcs.TrySetResult("{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}");
                    }
                }));

                var completed = await System.Threading.Tasks.Task.WhenAny(tcs.Task, System.Threading.Tasks.Task.Delay(120000));
                if (completed == tcs.Task)
                {
                    responseJson = await tcs.Task;
                    try { WriteWindowRegFile(); } catch { }
                }
                else
                {
                    lock (_pendingMcpCalls) { _pendingMcpCalls.Remove(callId); }
                    responseJson = "{\"ok\":false,\"error\":\"工作台响应超时（可能正在弹窗或卡在外部对话框）\"}";
                }
            }
        }
        catch (Exception ex)
        {
            responseJson = "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}";
        }

        try
        {
            byte[] buf = Encoding.UTF8.GetBytes(responseJson);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers.Add("Access-Control-Allow-Origin", "*");
            ctx.Response.ContentLength64 = buf.Length;
            await ctx.Response.OutputStream.WriteAsync(buf, 0, buf.Length);
            ctx.Response.Close();
        }
        catch { }
    }

    public string NativeSaveHtml(string suggestedName, string kind, string content, string knownPath)
    {
        try
        {
            if (string.IsNullOrEmpty(suggestedName)) suggestedName = "未命名.html";
            string cleanName = Path.GetFileName(suggestedName);
            bool isMd = kind == "markdown" || cleanName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || cleanName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
            string ext = Path.GetExtension(cleanName).ToLowerInvariant();
            if (isMd)
            {
                if (ext != ".md" && ext != ".txt") cleanName += ".md";
            }
            else if (ext != ".html" && ext != ".htm")
            {
                cleanName += ".html";
            }

            string targetPath = null;
            bool isProject = kind == "project";

            if (kind == "save" && !string.IsNullOrEmpty(knownPath) && Directory.Exists(Path.GetDirectoryName(knownPath)))
            {
                targetPath = knownPath;
            }

            if (targetPath == null)
            {
                if (_saveDialogOpen)
                {
                    return "{\"ok\":false,\"cancelled\":true}";
                }
                _saveDialogOpen = true;
                try
                {
                using (var dlg = new SaveFileDialog())
                {
                    dlg.Title = isProject ? "保存可继续编辑的工作台文件"
                        : (kind == "saveas" ? "另存为课件"
                        : (kind == "aiTask" ? "导出给 AI 修改（保存后软件自动监听同目录，等 AI 修改稿返回）" : (kind == "export" ? "导出 HTML 网页" : "保存课件")));
                    dlg.Filter = isMd ? "Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*" : "HTML 网页 (*.html)|*.html|所有文件 (*.*)|*.*";
                    dlg.DefaultExt = isMd ? "md" : "html";
                    dlg.AddExtension = true;
                    string defName = cleanName;
                    if (isProject && !string.IsNullOrEmpty(_currentProjectPath))
                    {
                        defName = Path.GetFileName(_currentProjectPath);
                    }
                    dlg.FileName = defName;

                    string initDir = null;
                    if (!string.IsNullOrEmpty(knownPath)) initDir = Path.GetDirectoryName(knownPath);
                    if (string.IsNullOrEmpty(initDir) && isProject && !string.IsNullOrEmpty(_currentProjectPath))
                        initDir = Path.GetDirectoryName(_currentProjectPath);
                    if (string.IsNullOrEmpty(initDir)) initDir = _lastSaveDir;
                    if (kind == "aiTask")
                    {
                        if (!string.IsNullOrEmpty(knownPath)) initDir = Path.GetDirectoryName(knownPath);
                        else initDir = CwDataDir.Get();
                    }
                    if (string.IsNullOrEmpty(initDir) || !Directory.Exists(initDir))
                        initDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                    dlg.InitialDirectory = initDir;
                    dlg.OverwritePrompt = true;

                    if (dlg.ShowDialog(this) != DialogResult.OK)
                    {
                        return "{\"ok\":false,\"cancelled\":true}";
                    }
                    targetPath = dlg.FileName;
                    string extT = Path.GetExtension(targetPath).ToLowerInvariant();
                    if (isMd)
                    {
                        if (extT != ".md" && extT != ".txt") targetPath += ".md";
                    }
                    else if (extT != ".html" && extT != ".htm")
                    {
                        targetPath += ".html";
                    }
                }
                }
                finally { _saveDialogOpen = false; }
            }

            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            byte[] utf8WithBom = new UTF8Encoding(true).GetBytes(content ?? "");
            // Atomic write via temp file + File.Replace so crash never leaves a half-written file.
            string tmp = targetPath + ".tmp_cw_" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tmp, utf8WithBom);
            try
            {
                if (File.Exists(targetPath))
                {
                    File.Replace(tmp, targetPath, null, true);
                }
                else
                {
                    File.Move(tmp, targetPath);
                }
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }

            if (!string.IsNullOrEmpty(dir)) { _lastSaveDir = dir; _lastOpenDir = dir; }
            if (isProject) _currentProjectPath = targetPath;
            else RecordRecentFile(targetPath);

            var result = new Dictionary<string, object>();
            result["ok"] = true;
            result["cancelled"] = false;
            result["path"] = targetPath;
            result["name"] = Path.GetFileName(targetPath);
            result["size"] = utf8WithBom.Length;
            return _json.Serialize(result);
        }
        catch (Exception ex)
        {
            var err = new Dictionary<string, object>();
            err["ok"] = false;
            err["cancelled"] = false;
            err["error"] = ex.Message;
            return _json.Serialize(err);
        }
    }

    public string NativePickHtml()
    {
        using (var dlg = new OpenFileDialog())
        {
            dlg.Title = "打开 HTML 网页或工作台";
            dlg.Filter = "HTML 文件 (*.html;*.htm)|*.html;*.htm|所有文件 (*.*)|*.*";
            dlg.Multiselect = false;
            string initDir = !string.IsNullOrEmpty(_currentSavePath) ? Path.GetDirectoryName(_currentSavePath) : _lastOpenDir;
            if (string.IsNullOrEmpty(initDir) || !Directory.Exists(initDir)) initDir = _lastSaveDir;
            dlg.InitialDirectory = !string.IsNullOrEmpty(initDir) && Directory.Exists(initDir) ? initDir : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (dlg.ShowDialog(this) != DialogResult.OK) return "";
            string path = dlg.FileName;
            string content = DecodeHtmlBytes(File.ReadAllBytes(path));
            RecordRecentFile(path);
            _lastOpenDir = Path.GetDirectoryName(path) ?? _lastOpenDir;
            _lastSaveDir = _lastOpenDir;

            var payload = new Dictionary<string, object>();
            payload["name"] = Path.GetFileName(path);
            payload["path"] = path;
            payload["content"] = content;
            return _json.Serialize(payload);
        }
    }


    private void StartWatchingDir(string dir, string ignorePath, string extraDir = "")
    {
        StopWatchingDir();
        _watchDir = dir;
        _watchedLastWrite.Clear();

        // Baseline: record current write times of all existing .html files so we only notify for NEW or MODIFIED files from now on.
        string ignoreFull = string.IsNullOrEmpty(ignorePath) ? "" : Path.GetFullPath(ignorePath);
        foreach (string f in Directory.GetFiles(dir, "*.htm*"))
        {
            try
            {
                string full = Path.GetFullPath(f);
                DateTime wt = File.GetLastWriteTime(full);
                _watchedLastWrite[full] = wt;
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            _watcher = CreateWatcherForDir(dir);
        if (!string.IsNullOrEmpty(extraDir) && Directory.Exists(extraDir) && !string.Equals(Path.GetFullPath(extraDir), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
        {
            // Also record baseline for extraDir files (Downloads folder often has old HTML files — ignore pre-existing files!)
            foreach (string f in Directory.GetFiles(extraDir, "*.htm*"))
            {
                try { _watchedLastWrite[Path.GetFullPath(f)] = File.GetLastWriteTime(f); } catch { }
            }
            _watcherExtra = CreateWatcherForDir(extraDir);
        }
    }

    private void OnWatchedFileRenamed(object sender, RenamedEventArgs e)
    {
        ProcessWatchedFile(e.FullPath);
    }

    private void OnWatchedFileChanged(object sender, FileSystemEventArgs e)
    {
        ProcessWatchedFile(e.FullPath);
    }

    private void ProcessWatchedFile(string fullPath)
    {
        try
        {
            string name = Path.GetFileName(fullPath);
            // Ignore temporary files / partial writes / our own exports prefixed with _AI任务_
            if (name.StartsWith("_AI任务_", StringComparison.OrdinalIgnoreCase)) return;
            if (name.StartsWith("~$", StringComparison.OrdinalIgnoreCase)) return;
            if (name.IndexOf(".tmp", StringComparison.OrdinalIgnoreCase) >= 0) return;

            string full = Path.GetFullPath(fullPath);
            DateTime wt = File.GetLastWriteTime(full);

            lock (_watchedLastWrite)
            {
                if (_watchedLastWrite.ContainsKey(full) && (wt - _watchedLastWrite[full]).TotalSeconds < 2)
                    return;
                _watchedLastWrite[full] = wt;
            }

            // Debounce by 1200ms then read with retry until file is unlocked & stable
            System.Threading.Timer t = null;
            t = new System.Threading.Timer(delegate
            {
                try { t.Dispose(); } catch { }
                BeginInvoke(new Action(delegate
                {
                    string content = ReadFileWithRetry(full, 15);
                    if (string.IsNullOrEmpty(content)) return;
                    var payload = new Dictionary<string, object>();
                    payload["action"] = "aiFileReturned";
                    payload["path"] = full;
                    payload["name"] = Path.GetFileName(full);
                    payload["content"] = content;
                    string json = _json.Serialize(payload);
                    CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
                    if (core != null) core.PostWebMessageAsString(json);
                }));
            }, null, 1200, System.Threading.Timeout.Infinite);
        }
        catch { }
    }

    private static string ReadFileWithRetry(string path, int retries)
    {
        for (int i = 0; i < retries; i++)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    using (var ms = new MemoryStream())
                    {
                        fs.CopyTo(ms);
                        byte[] bytes = ms.ToArray();
                        string s = DecodeHtmlBytes(bytes);
                        // Require non-empty meaningful HTML content
                        if (s.Trim().Length > 30) return s;
                    }
                }
            }
            catch { }
            System.Threading.Thread.Sleep(200);
        }
        return "";
    }

    private string ReadHtmlFileSafe(string path)
    {
        var res = new Dictionary<string, object>();
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                res["ok"] = false; res["error"] = "文件不存在";
            }
            else
            {
                string content = ReadFileWithRetry(path, 8);
                res["ok"] = !string.IsNullOrEmpty(content);
                res["content"] = content;
                res["name"] = Path.GetFileName(path);
                res["path"] = path;
            }
        }
        catch (Exception ex)
        {
            res["ok"] = false; res["error"] = ex.Message;
        }
        return _json.Serialize(res);
    }

    public string NativePickHtmlInDir(string dir)
    {
        using (var dlg = new OpenFileDialog())
        {
            dlg.Title = "选择 AI 修改后返回的 HTML 文件";
            dlg.Filter = "HTML 文件 (*.html;*.htm)|*.html;*.htm|所有文件 (*.*)|*.*";
            dlg.Multiselect = false;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            else if (Directory.Exists(_watchDir)) dlg.InitialDirectory = _watchDir;
            if (dlg.ShowDialog(this) != DialogResult.OK) return "";
            string path = dlg.FileName;
            string content = ReadFileWithRetry(path, 5);
            var payload = new Dictionary<string, object>();
            payload["ok"] = true;
            payload["name"] = Path.GetFileName(path);
            payload["path"] = path;
            payload["content"] = content;
            return _json.Serialize(payload);
        }
    }

    private void StopWatchingDir()
    {
        try
        {
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
                _watcher = null;
            }
        }
        catch { }
    }

    private void HandleSave(string suggested, string kind, string dataUrl)
    {
        string cleanName = Path.GetFileName(suggested);
        if (string.IsNullOrEmpty(cleanName)) cleanName = "export.html";
        if (!cleanName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
            !cleanName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
        {
            cleanName += ".html";
        }

        using (var dlg = new SaveFileDialog())
        {
            dlg.Title = kind == "project" ? "保存工作台副本（可再次打开继续编辑）" : "导出 HTML 网页";
            dlg.Filter = "HTML 网页 (*.html)|*.html|所有文件 (*.*)|*.*";
            dlg.DefaultExt = "html";
            dlg.AddExtension = true;
            dlg.FileName = cleanName;
            dlg.InitialDirectory = Directory.Exists(_lastSaveDir)
                ? _lastSaveDir
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            dlg.OverwritePrompt = true;

            DialogResult res = dlg.ShowDialog(this);
            // Bring focus back to the web view for continued editing.
            if (_webView != null) _webView.Focus();

            if (res != DialogResult.OK)
            {
                PostToWeb("saveResult", "", false, kind, "");
                return;
            }

            int comma = dataUrl.IndexOf(',');
            if (comma < 0) throw new Exception("文件内容格式无效");
            byte[] bytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
            File.WriteAllBytes(dlg.FileName, bytes);

            _lastSaveDir = Path.GetDirectoryName(dlg.FileName);
            PostToWeb("saveResult", "", true, kind, Path.GetFileName(dlg.FileName));
        }
    }

    private void OpenContentInWeb(string content, string fileName, bool confirmOverwrite, string fullPath)
    {
        if (!string.IsNullOrEmpty(fullPath)) { RecordRecentFile(fullPath); _currentSavePath = fullPath; }
        if (!_webBridgeReady)
        {
            _pendingOpenContent = content;
            _pendingOpenName = fileName;
            _pendingOpenConfirm = confirmOverwrite;
            _pendingOpenPath = fullPath;
            return;
        }
        PostToWeb("openHtml", fileName, confirmOverwrite, "", fullPath ?? "", content);
    }

    private void FlushPendingOpenToWeb()
    {
        if (_webBridgeReady && _pendingOpenContent != null)
        {
            string c = _pendingOpenContent, n = _pendingOpenName, p = _pendingOpenPath;
            bool f = _pendingOpenConfirm;
            _pendingOpenContent = null; _pendingOpenName = null; _pendingOpenPath = null;
            PostToWeb("openHtml", n, f, "", p ?? "", c);
        }
    }

    private void PostToWeb(string action, string name, bool flag, string kind, string extra, string content)
    {
        var payload = new Dictionary<string, object>();
        payload["action"] = action;
        payload["name"] = name;
        payload["flag"] = flag;
        payload["kind"] = kind;
        payload["extra"] = extra;
        if (content != null) payload["content"] = content;

        CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
        if (core != null) core.PostWebMessageAsString(_json.Serialize(payload));
    }

    private void PostToWeb(string action, string name, bool flag, string kind, string extra)
    {
        PostToWeb(action, name, flag, kind, extra, null);
    }

    private void ToggleFullscreen()
    {
        if (!_f11)
        {
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            _f11 = true;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.Sizable;
            _f11 = false;
        }
    }

    private static string DecodeHtmlBytes(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return "";
        Encoding enc = Encoding.UTF8;
        int skip = 0;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            skip = 3;
            enc = Encoding.UTF8;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            skip = 2;
            enc = Encoding.Unicode;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            skip = 2;
            enc = Encoding.BigEndianUnicode;
        }
        else
        {
            int headLen = Math.Min(bytes.Length, 4096);
            string head = Encoding.ASCII.GetString(bytes, 0, headLen);
            Match m = Regex.Match(head, @"<meta\s[^>]*?charset\s*=\s*[""']?([\w.\-]+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                try { enc = Encoding.GetEncoding(m.Groups[1].Value.Trim()); }
                catch { enc = Encoding.UTF8; }
            }
            else
            {
                try
                {
                    new UTF8Encoding(false, true).GetString(bytes);
                    enc = Encoding.UTF8;
                }
                catch
                {
                    try { enc = Encoding.GetEncoding(0); }
                    catch { enc = Encoding.UTF8; }
                }
            }
        }

        return enc.GetString(bytes, skip, bytes.Length - skip);
    }

    private bool _exitApproved;

    private string ShowFolderDialogForData(string title)
    {
        using (var dlg = new FolderBrowserDialog())
        {
            dlg.Description = title;
            dlg.ShowNewFolderButton = true;
            if (Directory.Exists("D:\\")) dlg.SelectedPath = "D:\\";
            else if (Directory.Exists("E:\\")) dlg.SelectedPath = "E:\\";
            if (dlg.ShowDialog(this) == DialogResult.OK) return dlg.SelectedPath;
        }
        return null;
    }

    private string GetStableMcpScriptPath()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "courseware_workbench_mcp.js");
    }

    private static string GetWorkBuddyConfigDir()
    {
        string wb = Environment.GetEnvironmentVariable("WORKBUDDY_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(wb)) return wb.Trim();
        string cb = Environment.GetEnvironmentVariable("CODEBUDDY_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(cb)) return cb.Trim();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".workbuddy");
    }

    private static string ResolveNodeCommand()
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string rawDir in pathEnv.Split(';'))
        {
            string d = rawDir.Trim().Trim('"');
            if (d.Length == 0) continue;
            try
            {
                string exe = Path.Combine(d, "node.exe");
                if (File.Exists(exe)) return exe.Replace("\\", "/");
            }
            catch { }
        }
        string[] commonPaths = new string[]
        {
            @"C:\Program Files\nodejs\node.exe",
            @"C:\Program Files (x86)\nodejs\node.exe"
        };
        foreach (string p in commonPaths)
        {
            try { if (File.Exists(p)) return p.Replace("\\", "/"); } catch { }
        }
        return "node";
    }

    private static string Sha256HexLower(string s)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(s));
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    // WorkBuddy v5.x trust model: computeTrustConfigHash(transport) = sha256("command|sortedArgs|sortedEnvKeys[|cwd]")
    // and approval key in mcp-approvals.json = "<hash>::<serverName>" with a numeric timestamp value.
    private static string WorkBuddyTrustHash(Dictionary<string, object> entry)
    {
        string command = entry != null && entry.ContainsKey("command") && entry["command"] != null ? Convert.ToString(entry["command"]) : "";
        var sortedArgs = new List<string>();
        if (entry != null && entry.ContainsKey("args") && entry["args"] != null)
        {
            var arr = entry["args"] as System.Collections.IEnumerable;
            if (arr != null) foreach (object a in arr) sortedArgs.Add(Convert.ToString(a));
        }
        sortedArgs.Sort(StringComparer.Ordinal);
        var envKeys = new List<string>();
        if (entry != null && entry.ContainsKey("env"))
        {
            var env = entry["env"] as Dictionary<string, object>;
            if (env != null) envKeys.AddRange(env.Keys);
        }
        envKeys.Sort(StringComparer.Ordinal);
        string cwd = entry != null && entry.ContainsKey("cwd") && entry["cwd"] != null ? Convert.ToString(entry["cwd"]) : "";
        string material = command + "|" + string.Join(",", sortedArgs.ToArray()) + "|" + string.Join(",", envKeys.ToArray());
        if (!string.IsNullOrWhiteSpace(cwd)) material += "|" + cwd;
        return Sha256HexLower(material);
    }

    private static Dictionary<string, object> TryParseJsonDict(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new Dictionary<string, object>();
        try
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 64 * 1024 * 1024;
            return ser.DeserializeObject(text) as Dictionary<string, object>;
        }
        catch { return null; }
    }

    private static Dictionary<string, object> GetServersDict(Dictionary<string, object> root, string kind)
    {
        if (root == null) return null;
        if (kind == "zcodeJson")
        {
            var mcp = root.ContainsKey("mcp") ? (root["mcp"] as Dictionary<string, object>) : null;
            return mcp != null && mcp.ContainsKey("servers") ? (mcp["servers"] as Dictionary<string, object>) : null;
        }
        return root.ContainsKey("mcpServers") ? (root["mcpServers"] as Dictionary<string, object>) : null;
    }

    private List<Dictionary<string, object>> DetectMcpClients()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var list = new List<Dictionary<string, object>>();

        Action<string, string, string, string, string> add = delegate(string id, string name, string kind, string configPath, string hint)
        {
            list.Add(new Dictionary<string, object>
            {
                { "id", id }, { "name", name }, { "kind", kind }, { "configPath", configPath }, { "hint", hint }
            });
        };

        // WorkBuddy (Tencent) - verified from WorkBuddy 5.13.2 app.asar (UserMcpProvider -> ~/.workbuddy/mcp.json)
        string wbDir = GetWorkBuddyConfigDir();
        string wbMcp = Path.Combine(wbDir, "mcp.json");
        if (Directory.Exists(wbDir) || Directory.Exists(Path.Combine(local, "WorkBuddy")) || File.Exists(wbMcp))
        {
            add("workbuddy", "WorkBuddy", "workbuddyJson", wbMcp,
                "已写入 ~/.workbuddy/mcp.json 并同步完成信任授权（mcp-approvals.json）。若 WorkBuddy 正在运行，请完全退出后重新打开它，新会话即可使用 courseware-workbench 工具。");
        }

        // ZCode: verified from ZCode app source (zcode.cjs): ~/.zcode/cli/config.json -> mcp.servers
        string zcodeCli = Path.Combine(home, ".zcode", "cli", "config.json");
        if (Directory.Exists(Path.Combine(home, ".zcode")) || File.Exists(zcodeCli))
        {
            add("zcode", "ZCode", "zcodeJson", zcodeCli,
                "写入 ~/.zcode/cli/config.json 的 mcp.servers 后，在 ZCode 新开一个会话即可使用");
        }

        string cursorDir = Path.Combine(home, ".cursor");
        if (Directory.Exists(cursorDir) || Directory.Exists(Path.Combine(roaming, "Cursor")))
        {
            add("cursor", "Cursor", "json", Path.Combine(cursorDir, "mcp.json"),
                "写入 ~/.cursor/mcp.json 后重启 Cursor 生效");
        }

        string claudeCodeFile = Path.Combine(home, ".claude.json");
        if (Directory.Exists(Path.Combine(home, ".claude")) || File.Exists(claudeCodeFile))
        {
            add("claudeCode", "Claude Code", "json", claudeCodeFile,
                "写入 ~/.claude.json 的 mcpServers 后，新开 Claude Code 会话生效");
        }

        string claudeDir = Path.Combine(roaming, "Claude");
        if (Directory.Exists(claudeDir) || File.Exists(Path.Combine(claudeDir, "claude_desktop_config.json")))
        {
            add("claude", "Claude Desktop", "json", Path.Combine(claudeDir, "claude_desktop_config.json"),
                "写入后完全退出（含托盘）并重启 Claude Desktop 生效");
        }

        string codexDir = Path.Combine(home, ".codex");
        if (Directory.Exists(codexDir) || File.Exists(Path.Combine(codexDir, "config.toml")))
        {
            add("codex", "Codex", "toml", Path.Combine(codexDir, "config.toml"),
                "向 config.toml 合并 [mcp_servers.courseware-workbench] 段，重启 Codex 生效");
        }

        string cbDir = Path.Combine(home, ".codebuddy");
        if (Directory.Exists(Path.Combine(roaming, "CodeBuddy")) || File.Exists(Path.Combine(cbDir, "mcp.json")))
        {
            add("codebuddy", "CodeBuddy", "json", Path.Combine(cbDir, "mcp.json"),
                "写入 ~/.codebuddy/mcp.json 后重启 CodeBuddy 会话生效");
        }

        string geminiDir = Path.Combine(home, ".gemini");
        if (Directory.Exists(geminiDir))
        {
            add("gemini", "Gemini / Antigravity", "json", Path.Combine(geminiDir, "config", "mcp_config.json"),
                "写入 ~/.gemini/config/mcp_config.json 后重启 Gemini / Antigravity 生效");
        }

        foreach (var item in list)
        {
            string p = Convert.ToString(item["configPath"]);
            string kind = Convert.ToString(item["kind"]);
            item["exists"] = File.Exists(p);
            item["configured"] = false;
            item["configuredEnabled"] = true;
            item["needsTrust"] = false;
            item["note"] = "";
            if (!File.Exists(p)) continue;
            try
            {
                string txtContent = File.ReadAllText(p, Encoding.UTF8);
                if (kind == "toml")
                {
                    bool okToml = txtContent.Contains("[mcp_servers.courseware-workbench]") && txtContent.Contains("courseware_workbench_mcp.js");
                    item["configured"] = okToml;
                    continue;
                }
                var root = TryParseJsonDict(txtContent);
                var servers = GetServersDict(root, kind);
                var entry = servers != null && servers.ContainsKey("courseware-workbench") ? (servers["courseware-workbench"] as Dictionary<string, object>) : null;
                if (entry == null) continue;
                bool hasScript = txtContent.Contains("courseware-workbench") && txtContent.Contains("courseware_workbench_mcp.js");
                item["configured"] = hasScript;
                bool disabled = entry.ContainsKey("disabled") && entry["disabled"] is bool && (bool)entry["disabled"];
                item["configuredEnabled"] = !disabled;
                if (kind == "workbuddyJson" && hasScript)
                {
                    string hash = WorkBuddyTrustHash(entry);
                    string key = hash + "::courseware-workbench";
                    bool approved = false;
                    string approvalsFile = Path.Combine(Path.GetDirectoryName(p), "mcp-approvals.json");
                    if (File.Exists(approvalsFile))
                    {
                        var ap = TryParseJsonDict(File.ReadAllText(approvalsFile, Encoding.UTF8));
                        approved = ap != null && ap.ContainsKey(key) && ap[key] != null && !(ap[key] is string);
                    }
                    if (!approved)
                    {
                        item["needsTrust"] = true;
                        item["note"] = "已写入配置，但还缺 WorkBuddy 的信任授权（会显示待确认/不启动），点右侧按钮一键补齐。";
                    }
                }
            }
            catch { }
        }
        return list;
    }

    private string BuildAppSettingsInfoJson()
    {
        string mcpScript = GetStableMcpScriptPath();
        string nodeCmd = ResolveNodeCommand().Replace("\\", "/");
        string pretty = "{\n  \"mcpServers\": {\n    \"courseware-workbench\": {\n      \"command\": \"" + EscapeJsonString(nodeCmd) + "\",\n      \"args\": [\n        \"" + EscapeJsonString(mcpScript.Replace("\\", "/")) + "\"\n      ]\n    }\n  }\n}";
        var res = new Dictionary<string, object>();
        res["ok"] = true;
        res["serverPath"] = mcpScript;
        res["serverExists"] = File.Exists(mcpScript);
        res["nodeCommand"] = nodeCmd;
        res["configJson"] = pretty;
        res["clients"] = DetectMcpClients();
        res["bridgeRunning"] = BridgeRunning;
        res["bridgePort"] = BridgePort;
        return _json.Serialize(res);
    }

    private static void EnsureMcpServersEntry(Dictionary<string, object> root, string kind, string mcpScript, string nodeCmd)
    {
        var entry = new Dictionary<string, object>();
        entry["command"] = nodeCmd;
        var args = new List<string>(); args.Add(mcpScript.Replace("\\", "/"));
        entry["args"] = args;

        if (kind == "zcodeJson")
        {
            Dictionary<string, object> mcpObj = root.ContainsKey("mcp") ? (root["mcp"] as Dictionary<string, object>) : null;
            if (mcpObj == null) { mcpObj = new Dictionary<string, object>(); root["mcp"] = mcpObj; }
            Dictionary<string, object> serversObj = mcpObj.ContainsKey("servers") ? (mcpObj["servers"] as Dictionary<string, object>) : null;
            if (serversObj == null) { serversObj = new Dictionary<string, object>(); mcpObj["servers"] = serversObj; }
            serversObj["courseware-workbench"] = entry;
        }
        else
        {
            Dictionary<string, object> servers = root.ContainsKey("mcpServers") ? (root["mcpServers"] as Dictionary<string, object>) : null;
            if (servers == null) { servers = new Dictionary<string, object>(); root["mcpServers"] = servers; }
            servers["courseware-workbench"] = entry;
        }
    }

    private string ApplyMcpToClient(string clientId)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string mcpScript = GetStableMcpScriptPath().Replace("\\", "/");
        string nodeCmd = ResolveNodeCommand();
        string cfgFile = null, kind = "json", displayName = clientId, hint = "";

        switch (clientId)
        {
            case "workbuddy":
                cfgFile = Path.Combine(GetWorkBuddyConfigDir(), "mcp.json"); kind = "workbuddyJson"; displayName = "WorkBuddy";
                hint = "已自动完成信任授权。若 WorkBuddy 当前正在运行，请完全退出（含托盘）后重新打开 WorkBuddy，新对话即可使用「courseware-workbench」工具（在连接器/MCP 面板可见）。";
                break;
            case "zcode":
                cfgFile = Path.Combine(home, ".zcode", "cli", "config.json"); kind = "zcodeJson"; displayName = "ZCode";
                hint = "在 ZCode 里新开一个会话（或重启 ZCode）即可使用 courseware-workbench MCP"; break;
            case "cursor":
                cfgFile = Path.Combine(home, ".cursor", "mcp.json"); displayName = "Cursor";
                hint = "重启 Cursor 后生效"; break;
            case "claudeCode":
                cfgFile = Path.Combine(home, ".claude.json"); displayName = "Claude Code";
                hint = "新开一个 Claude Code 会话后生效"; break;
            case "claude":
                cfgFile = Path.Combine(roaming, "Claude", "claude_desktop_config.json"); displayName = "Claude Desktop";
                hint = "完全退出 Claude Desktop（含托盘）后重新打开生效"; break;
            case "codex":
                cfgFile = Path.Combine(home, ".codex", "config.toml"); kind = "toml"; displayName = "Codex";
                hint = "重启 Codex 会话后生效"; break;
            case "codebuddy":
                cfgFile = Path.Combine(home, ".codebuddy", "mcp.json"); displayName = "CodeBuddy";
                hint = "重启 CodeBuddy 会话后生效"; break;
            case "gemini":
                cfgFile = Path.Combine(home, ".gemini", "config", "mcp_config.json"); displayName = "Gemini / Antigravity";
                hint = "重启 Gemini / Antigravity 后生效"; break;
            default:
                return "{\"ok\":false,\"error\":\"不支持的客户端\"}";
        }

        string dir = Path.GetDirectoryName(cfgFile);
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        string origContent = File.Exists(cfgFile) ? File.ReadAllText(cfgFile, Encoding.UTF8) : "";

        Dictionary<string, object> root = null;
        if (kind != "toml")
        {
            if (!string.IsNullOrWhiteSpace(origContent))
            {
                root = TryParseJsonDict(origContent);
                if (root == null)
                {
                    return _json.Serialize(new Dictionary<string, object> { { "ok", false }, { "error", "原配置文件不是合法 JSON（如 " + cfgFile + "），为保护原内容未做修改" } });
                }
            }
            else root = new Dictionary<string, object>();
        }

        string backupPath = "";
        if (origContent.Length > 0)
        {
            backupPath = cfgFile + ".cw_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".bak";
            File.WriteAllText(backupPath, origContent, new UTF8Encoding(false));
        }

        if (kind == "json" || kind == "zcodeJson" || kind == "workbuddyJson")
        {
            EnsureMcpServersEntry(root, kind, mcpScript, nodeCmd);
            string outJson = SerializePrettyJson(root, 0) + "\n";
            using (var sw = new StreamWriter(cfgFile, false, new UTF8Encoding(false))) sw.Write(outJson);

            if (kind == "workbuddyJson")
            {
                // Write trust approval so WorkBuddy does not block the server with trust-pending.
                var servers = GetServersDict(root, kind);
                var writtenEntry = servers["courseware-workbench"] as Dictionary<string, object>;
                string trustHash = WorkBuddyTrustHash(writtenEntry) + "::courseware-workbench";
                long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;

                string approvalsPath = Path.Combine(dir, "mcp-approvals.json");
                var apRoot = new Dictionary<string, object>();
                if (File.Exists(approvalsPath))
                {
                    string apTxt = File.ReadAllText(approvalsPath, Encoding.UTF8);
                    var parsedAp = TryParseJsonDict(apTxt);
                    if (parsedAp != null) apRoot = parsedAp;
                    else
                    {
                        File.WriteAllText(approvalsPath + ".cw_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".bak", apTxt, new UTF8Encoding(false));
                    }
                }
                apRoot[trustHash] = nowMs;
                using (var sw = new StreamWriter(approvalsPath, false, new UTF8Encoding(false))) sw.Write(SerializePrettyJson(apRoot, 0) + "\n");
            }
        }
        else
        {
            string text = origContent.Replace("\r\n", "\n");
            string[] lines = text.Split('\n');
            var kept = new List<string>();
            bool skip = false;
            foreach (string rawLine in lines)
            {
                string t = rawLine.Trim();
                if (t.StartsWith("[mcp_servers.courseware-workbench]")) { skip = true; continue; }
                if (skip)
                {
                    if (t.StartsWith("[") && t.EndsWith("]") && !t.StartsWith("[mcp_servers.courseware-workbench.")) skip = false;
                    else continue;
                }
                if (!skip) kept.Add(rawLine);
            }
            while (kept.Count > 0 && string.IsNullOrWhiteSpace(kept[kept.Count - 1])) kept.RemoveAt(kept.Count - 1);
            kept.Add("");
            kept.Add("[mcp_servers.courseware-workbench]");
            kept.Add("command = \"" + nodeCmd.Replace("\\", "/") + "\"");
            kept.Add("args = [\"" + mcpScript + "\"]");
            kept.Add("");
            string outToml = string.Join("\n", kept.ToArray());
            using (var sw = new StreamWriter(cfgFile, false, new UTF8Encoding(false))) sw.Write(outToml);
        }

        return _json.Serialize(new Dictionary<string, object>
        {
            { "ok", true }, { "name", displayName }, { "path", cfgFile },
            { "backupPath", backupPath }, { "hint", hint }
        });
    }

    private static string SerializePrettyJson(object obj, int indent)
    {
        string pad = new string(' ', indent), pad2 = new string(' ', indent + 2);
        if (obj is Dictionary<string, object>)
        {
            var d = (Dictionary<string, object>)obj;
            if (d.Count == 0) return "{}";
            var parts = new List<string>();
            foreach (var kv in d) parts.Add(pad2 + "\"" + EscapeJsonStatic(kv.Key) + "\": " + SerializePrettyJson(kv.Value, indent + 2));
            return "{\n" + string.Join(",\n", parts.ToArray()) + "\n" + pad + "}";
        }
        if (obj is System.Collections.IEnumerable && !(obj is string))
        {
            var parts = new List<string>();
            foreach (var v in (System.Collections.IEnumerable)obj) parts.Add(pad2 + SerializePrettyJson(v, indent + 2));
            if (parts.Count == 0) return "[]";
            return "[\n" + string.Join(",\n", parts.ToArray()) + "\n" + pad + "]";
        }
        if (obj == null) return "null";
        if (obj is bool) return ((bool)obj) ? "true" : "false";
        if (obj is int || obj is long || obj is double || obj is decimal || obj is float) return Convert.ToString(obj, System.Globalization.CultureInfo.InvariantCulture);
        return "\"" + EscapeJsonStatic(Convert.ToString(obj)) + "\"";
    }

    private static string EscapeJsonStatic(string s)
    {
        if (s == null) return "";
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    }

    private async System.Threading.Tasks.Task<string> CaptureScreenshotBase64Async(double cropX, double cropY, double cropW, double cropH, bool fullWindow)
    {
        CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
        if (core == null) throw new Exception("浏览器内核未就绪");
        using (var ms = new MemoryStream())
        {
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            ms.Position = 0;
            using (var fullImg = Image.FromStream(ms))
            using (var bmp = new Bitmap(fullImg))
            {
                if (fullWindow) { return Convert.ToBase64String(ms.ToArray()); }
                double vpW = Math.Max(1.0, _webView.Bounds.Width), vpH = Math.Max(1.0, _webView.Bounds.Height);
                try
                {
                    string iwStr = await core.ExecuteScriptAsync("window.innerWidth");
                    string ihStr = await core.ExecuteScriptAsync("window.innerHeight");
                    double pw, ph;
                    if (double.TryParse(iwStr, out pw) && pw > 10) vpW = pw;
                    if (double.TryParse(ihStr, out ph) && ph > 10) vpH = ph;
                }
                catch { }
                double scaleX = bmp.Width / vpW, scaleY = bmp.Height / vpH;
                int x = Math.Max(0, Math.Min(bmp.Width - 1, (int)Math.Round(cropX * scaleX)));
                int y = Math.Max(0, Math.Min(bmp.Height - 1, (int)Math.Round(cropY * scaleY)));
                int w = Math.Max(10, Math.Min(bmp.Width - x, (int)Math.Round(cropW * scaleX)));
                int h = Math.Max(10, Math.Min(bmp.Height - y, (int)Math.Round(cropH * scaleY)));
                using (var crop = new Bitmap(w, h))
                using (var g = Graphics.FromImage(crop))
                {
                    g.DrawImage(bmp, new Rectangle(0, 0, w, h), new Rectangle(x, y, w, h), GraphicsUnit.Pixel);
                    using (var outMs = new MemoryStream())
                    {
                        crop.Save(outMs, System.Drawing.Imaging.ImageFormat.Png);
                        return Convert.ToBase64String(outMs.ToArray());
                    }
                }
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {

        bool userTriggered = e.CloseReason == CloseReason.UserClosing
                          || e.CloseReason == CloseReason.TaskManagerClosing
                          || e.CloseReason == CloseReason.MdiFormClosing;
        if (_sessionEnding || e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.ApplicationExitCall)
            userTriggered = false;

        if (!_exitApproved && !_forceClose && userTriggered && _webView != null && _webView.CoreWebView2 != null)
        {
            // Cancel synchronously; web page shows our unified exit confirmation UI (never Windows MessageBox).
            e.Cancel = true;
            base.OnFormClosing(e);
            RequestWebExitPrompt();
            return;
        }

        // Exit is truly approved: stop background watchers/bridge only now (never on cancelled close).
        try { StopWatchingDir(); } catch { }
        try { StopLocalBridge(); } catch { }
        base.OnFormClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        try { CwDataDir.CleanupEphemeral(); } catch { }
    }

    private void ShowInAppToast(string message)
    {
        try
        {
            CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
            if (core == null) return;
            string js = "(function(){try{var n=document.getElementById('notice');if(n){n.textContent=" + _json.Serialize(message) + ";n.hidden=false;setTimeout(function(){n.hidden=true},5000);}else{alert(" + _json.Serialize(message) + ");}}catch(e){}})()";
            core.ExecuteScriptAsync(js);
        }
        catch { }
    }

    private void RequestWebExitPrompt()
    {
        CoreWebView2 core = _webView != null ? _webView.CoreWebView2 : null;
        if (core == null)
        {
            _exitApproved = true;
            _forceClose = true;
            Close();
            return;
        }

        // JS itself guarantees single-instance via #cwExitOverlay; never block re-entry on C# side after user pressed Esc.
        System.Threading.Tasks.Task<string> execTask = core.ExecuteScriptAsync("(function(){if(window.__showUnifiedExitDialog){window.__showUnifiedExitDialog();return 'ok'}return 'no-api'})()");
        System.Threading.Tasks.Task timeoutTask = System.Threading.Tasks.Task.Delay(3500);
        System.Threading.Tasks.Task.WhenAny(execTask, timeoutTask).ContinueWith(t =>
        {
            if (IsDisposed || _exitApproved || _forceClose) return;
            bool apiRespondedOk = false;
            try
            {
                apiRespondedOk = (t.Result == execTask && execTask.Result != null && execTask.Result.IndexOf("ok") >= 0);
            }
            catch { apiRespondedOk = false; }

            if (!apiRespondedOk)
            {
                // Either web dialog API not loaded yet or JS busy. If another dialog[open] exists on web side, our request was likely queued — check once more shortly.
                this.BeginInvoke(new Action(delegate
                {
                    if (IsDisposed || _exitApproved || _forceClose) return;
                    try
                    {
                        core.ExecuteScriptAsync("(function(){return !!document.querySelector('dialog[open]')})()").ContinueWith(t2 =>
                        {
                            bool anyDlg = true;
                            try { anyDlg = (t2.Result != null && t2.Result.IndexOf("true") >= 0); } catch { anyDlg = true; }
                            if (!anyDlg && !IsDisposed && !_exitApproved && !_forceClose)
                            {
                                this.BeginInvoke(new Action(delegate
                                {
                                    if (!IsDisposed && !_exitApproved && !_forceClose) ShowNativeStyledExitFallback();
                                }));
                            }
                        });
                    }
                    catch { }
                }));
            }
        });
    }

    private void HandleExitDecision(string action)
    {
        if (IsDisposed) return;
        if (action == "cancel")
        {
            _exitApproved = false;
            if (_webView != null) _webView.Focus();
            return;
        }
        if (action == "discard" || action == "force")
        {
            _exitApproved = true;
            _forceClose = true;
            Close();
        }
    }

    // Fallback styled custom WinForms window ONLY for hung-webview case: still white/rounded-feel matching palette (no blue warning icon, clear labels)
    private void ShowNativeStyledExitFallback()
    {
        using (var f = new Form())
        {
            f.Text = "退出课件工作台";
            f.StartPosition = FormStartPosition.CenterParent;
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.MaximizeBox = false;
            f.MinimizeBox = false;
            f.BackColor = Color.White;
            f.ForeColor = Color.FromArgb(22, 50, 44);
            f.Font = new Font("Microsoft YaHei UI", 10F);
            f.ClientSize = new Size(420, 178);

            var lbl = new Label();
            lbl.Text = "窗口暂未响应。\n如确认退出，未保存的修改可能丢失；你也可以先取消返回继续等待。";
            lbl.Location = new Point(24, 22);
            lbl.Size = new Size(372, 60);
            f.Controls.Add(lbl);

            var bCancel = new Button();
            bCancel.Text = "取消";
            bCancel.Size = new Size(86, 36);
            bCancel.Location = new Point(312, 122);
            bCancel.DialogResult = DialogResult.Cancel;
            f.Controls.Add(bCancel);

            var bForce = new Button();
            bForce.Text = "仍然退出";
            bForce.Size = new Size(108, 36);
            bForce.Location = new Point(194, 122);
            bForce.BackColor = Color.FromArgb(196, 62, 50);
            bForce.ForeColor = Color.White;
            bForce.FlatStyle = FlatStyle.Flat;
            bForce.FlatAppearance.BorderSize = 0;
            f.Controls.Add(bForce);

            f.CancelButton = bCancel;
            bForce.Click += delegate { f.DialogResult = DialogResult.Yes; f.Close(); };
            if (f.ShowDialog(this) == DialogResult.Yes)
            {
                _exitApproved = true;
                _forceClose = true;
                Close();
            }
            else
            {
                if (_webView != null) _webView.Focus();
            }
        }
    }

}