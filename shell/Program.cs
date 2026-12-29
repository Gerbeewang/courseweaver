using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
[assembly: System.Reflection.AssemblyVersion("1.8.6.0")]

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

// Cross-process global window-number allocator (guarantees unique 窗口 1 / 窗口 2 / 窗口 3 across separate EXE processes).
internal static class WindowNumAllocator
{
    private static readonly Dictionary<int, FileStream> _heldLocks = new Dictionary<int, FileStream>();
    private static readonly object _sync = new object();

    public static int Acquire()
    {
        string lockDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "winnum_locks");
        try { Directory.CreateDirectory(lockDir); } catch { }
        lock (_sync)
        {
            for (int n = 1; n <= 999; n++)
            {
                if (_heldLocks.ContainsKey(n)) continue;
                string lockFile = Path.Combine(lockDir, "winnum_" + n + ".lock");
                try
                {
                    var fs = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    _heldLocks[n] = fs;
                    return n;
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
            }
            return (int)(Process.GetCurrentProcess().Id % 900 + 100);
        }
    }

    public static void ReleaseOne(int n)
    {
        lock (_sync)
        {
            FileStream fs;
            if (_heldLocks.TryGetValue(n, out fs))
            {
                _heldLocks.Remove(n);
                try { fs.Close(); fs.Dispose(); } catch { }
            }
        }
    }

    public static void ReleaseAll()
    {
        lock (_sync)
        {
            foreach (var kv in _heldLocks) { try { kv.Value.Close(); kv.Value.Dispose(); } catch { } }
            _heldLocks.Clear();
        }
    }
}

// Registry of live MainForm instances inside THIS process (for sibling reparent & close coordination).
internal static class LiveForms
{
    private static readonly List<MainForm> _list = new List<MainForm>();
    public static void Add(MainForm f) { lock (_list) { if (!_list.Contains(f)) _list.Add(f); } }
    public static void Remove(MainForm f) { lock (_list) { _list.Remove(f); } }
    public static List<MainForm> Snapshot()
    {
        lock (_list)
        {
            var alive = new List<MainForm>();
            foreach (var f in _list)
            {
                try { if (f != null && !f.IsDisposed) alive.Add(f); } catch { }
            }
            return alive;
        }
    }

    // Choose a target window (prefer non-minimized, has tabs, ideally the one with most recent activity) for command-line open -> new tab
    public static MainForm FindPreferredHostForNewTab()
    {
        var all = Snapshot();
        MainForm best = null;
        foreach (var f in all)
        {
            try
            {
                if (!f.Visible || f.WindowState == FormWindowState.Minimized) continue;
                if (f.TabCount >= 1) return f;
                if (best == null) best = f;
            }
            catch { }
        }
        return best;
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
    internal static string PendingAdoptJsonPath = null;

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    private const uint WM_COPYDATA = 0x004A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    internal static IntPtr FindAnyLiveWorkbenchWindow(IntPtr excludeHwnd)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
        {
            if (hWnd == excludeHwnd || !IsWindowVisible(hWnd)) return true;
            var sb = new StringBuilder(256);
            GetClassName(hWnd, sb, sb.Capacity);
            string cls = sb.ToString();
            if (!cls.StartsWith("WindowsForms10")) return true;
            uint pid = 0; GetWindowThreadProcessId(hWnd, out pid);
            try
            {
                var p = Process.GetProcessById((int)pid);
                string pn = p.ProcessName ?? "";
                if (pn.Contains("课件工作台") || pn.StartsWith("courseweaver", StringComparison.OrdinalIgnoreCase) || pn.StartsWith("CoursewareWorkbench") || pn.Equals("Courseware", StringComparison.OrdinalIgnoreCase))
                {
                    // Exclude test-isolated workbench windows explicitly marked via SetProp("CW_TEST_ISOLATED")
                    if (Environment.GetEnvironmentVariable("CW_ALLOW_MULTI_INSTANCE") != "1")
                    {
                        // Only check marker; normal user windows are never excluded by screen coordinates (multi-monitor negative X supported!).
                    }
                    if (GetPropRaw(hWnd, "CW_TEST_ISOLATED") != IntPtr.Zero) return true;
                    found = hWnd; return false;
                }
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetPropW(IntPtr hWnd, string lpString);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(IntPtr hWnd, string lpString, IntPtr hData);
    private static IntPtr GetPropRaw(IntPtr hWnd, string name) { return GetPropW(hWnd, name); }

    internal static bool SendIpcCommandToHost(IntPtr targetHwnd, string jsonCommand)
    {
        if (targetHwnd == IntPtr.Zero) return false;
        byte[] bytes = Encoding.UTF8.GetBytes(jsonCommand + "\0");
        IntPtr mem = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, mem, bytes.Length);
            var cds = new COPYDATASTRUCT { dwData = new IntPtr(0x43575442), cbData = bytes.Length, lpData = mem };
            int sz = Marshal.SizeOf(typeof(COPYDATASTRUCT));
            IntPtr cdsPtr = Marshal.AllocHGlobal(sz);
            try
            {
                Marshal.StructureToPtr(cds, cdsPtr, false);
                IntPtr res;
                return SendCopyDataRaw(targetHwnd, cdsPtr);
            }
            finally { Marshal.FreeHGlobal(cdsPtr); }
        }
        finally { Marshal.FreeHGlobal(mem); }
        return true;
    }



    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutRaw(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    private static string EscapeJsonStringForMain(string s) { if (s == null) return ""; return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

    private static bool SendCopyDataRaw(IntPtr targetHwnd, IntPtr cdsPtr)
    {
        IntPtr res;
        IntPtr r = SendMessageTimeoutRaw(targetHwnd, WM_COPYDATA, IntPtr.Zero, cdsPtr, SMTO_ABORTIFHUNG, 2500, out res);
        return r != IntPtr.Zero && res.ToInt64() == 1;
    }

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [STAThread]
    private static void Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;

        // Parse startup flags: --new-window forces a separate OS window; --tab=<hwnd> merges into that specific window handle.
        bool forceNewWindow = Environment.GetEnvironmentVariable("CW_SINGLE_INSTANCE") == "1";
        string forceHostHwnd = "";
        string explicitNewPid = "";
        var cleanArgs = new List<string>();
        foreach (string a in args ?? new string[0])
        {
            if (string.IsNullOrEmpty(a)) continue;
            if (string.Equals(a, "--new-window", StringComparison.OrdinalIgnoreCase)) forceNewWindow = true;
            else if (a.StartsWith("--host-hwnd=", StringComparison.OrdinalIgnoreCase)) forceHostHwnd = a.Substring(12).Trim();
            else if (a.StartsWith("--adopt-json=", StringComparison.OrdinalIgnoreCase)) Program.PendingAdoptJsonPath = a.Substring(14).Trim('"');
            else cleanArgs.Add(a);
        }
        bool allowTestMulti = Environment.GetEnvironmentVariable("CW_ALLOW_MULTI_INSTANCE") == "1";
        // User's browser model: double-clicking EXE or opening an HTML merges as a tab into an existing window
        // (unless they explicitly ask for a new window via 拆出为独立窗口 / --new-window, or tests isolate via CW_ALLOW_MULTI_INSTANCE).
        if (!forceNewWindow && !allowTestMulti)
        {
            try
            {
                IntPtr targetHwnd = IntPtr.Zero;
                if (!string.IsNullOrEmpty(forceHostHwnd)) targetHwnd = new IntPtr(long.Parse(forceHostHwnd));
                if (targetHwnd == IntPtr.Zero) targetHwnd = FindAnyLiveWorkbenchWindow(IntPtr.Zero);

                if (targetHwnd != IntPtr.Zero)
                {
                    string openTarget = (cleanArgs.Count > 0) ? Path.GetFullPath(cleanArgs[0]) : "";
                    string cmdJson = "{\"type\":\"openInHost\",\"hwnd\":" + targetHwnd.ToInt64() + ",\"path\":\"" + EscapeJsonStringForMain(openTarget) + "\"}";
                    bool delivered = SendIpcCommandToHost(targetHwnd, cmdJson);
                    if (delivered) return; // Host window handles it as a new tab; this launcher process exits cleanly.
                }
            }
            catch { }
        }

        bool _unusedNewMutexDummy;
        _singleInstanceMutex = new System.Threading.Mutex(false, "Local_CoursewareWorkbench_SingleInstance_Mutex_" + Guid.NewGuid().ToString("N"), out _unusedNewMutexDummy);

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
        Application.AddMessageFilter(new WorkbenchShortcutMessageFilter());

        string openFile = (cleanArgs != null && cleanArgs.Count > 0) ? cleanArgs[0] : null;
        string initialAdopt = Program.PendingAdoptJsonPath;
        Program.PendingAdoptJsonPath = null;
        var mainForm = new MainForm(webDir, openFile);
        if (!string.IsNullOrEmpty(initialAdopt))
        {
            mainForm.QueueAdoptJsonFile(initialAdopt);
        }
        try { Application.Run(mainForm); }
        finally { try { CwDataDir.CleanupEphemeral(); } catch { } }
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


// WinForms message-pump level shortcut interceptor: catches Ctrl+T / Ctrl+W / Ctrl+Tab / Ctrl+1..9
// regardless of whether focus is in the native tab strip or inside a child WebView2 renderer.
internal sealed class WorkbenchShortcutMessageFilter : IMessageFilter
{
    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);

    public bool PreFilterMessage(ref Message m)
    {
        const int WM_KEYDOWN = 0x0100;
        const int WM_SYSKEYDOWN = 0x0104;
        if (m.Msg != WM_KEYDOWN && m.Msg != WM_SYSKEYDOWN) return false;
        if ((GetKeyState(0x11) & 0x8000) == 0) return false; // Ctrl not held

        IntPtr hwnd = m.HWnd;
        MainForm targetForm = null;
        foreach (var f in LiveForms.Snapshot())
        {
            try
            {
                if (f.IsDisposed) continue;
                IntPtr fh = f.Handle;
                IntPtr cur = hwnd;
                while (cur != IntPtr.Zero)
                {
                    if (cur == fh) { targetForm = f; break; }
                    cur = GetParent(cur);
                }
                if (targetForm != null) break;
            }
            catch { }
        }
        if (targetForm == null) return false;

        int vk = (int)m.WParam.ToInt64();
        bool shift = (GetKeyState(0x10) & 0x8000) != 0;
        if (vk == 'T' && !shift) { targetForm.BeginInvoke(new Action(delegate { targetForm.OpenBlankTabPublic(); })); return true; }
        if (vk == 'N' && !shift) { targetForm.BeginInvoke(new Action(delegate { targetForm.OpenNewIndependentWindowPublic(); })); return true; }
        if (vk == 'W' && !shift) { targetForm.BeginInvoke(new Action(delegate { targetForm.CloseActiveTabPublic(); })); return true; }
        if (vk == 0x09) { targetForm.BeginInvoke(new Action(delegate { targetForm.CycleTabsPublic(shift ? -1 : 1); })); return true; }
        if (vk >= 0x31 && vk <= 0x39) { int idx = vk - 0x31; targetForm.BeginInvoke(new Action(delegate { targetForm.ActivateTabIndexPublic(idx); })); return true; }
        return false;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hWnd);
}

internal sealed class MainForm : Form
{
    // Per-tab state: each tab owns its own WebView2 instance (full isolation of undo history, notes, scroll & zoom).
    internal sealed class TabItem
    {
        public string TabId;
        public MainForm HostForm;
        public WebView2 WebView;
        public System.Net.HttpListener BridgeListener;
        public bool BridgeListenerRunning = false;
        public int BridgeListenerPort = 0;
        public string Title = "新标签页";
        public string CustomTitle = null; // User-defined tab display label (rename); survives navigation & window moves
        public string InitialFile;
        public string PendingContent, PendingName, PendingPath;
        public bool PendingConfirm = false;
        public bool BridgeReady = false;
        public bool NavDone = false;
        public string RegFilePath = "";
        public bool IsClosing = false;
        public int SuspendGeneration = 0;
        public bool DiscardApproved = false;
        public bool TabExitPromptActive = false;
        public bool WindowExitPromptActive = false;
        public Panel TabButtonPanel;
    }

    private readonly List<TabItem> _tabs = new List<TabItem>();
    private TabItem _activeTab = null;
    private int _tabSerial = 0;
    private int _winNum = 1;
    private string _winNumId = "w1-0000";
    private static readonly object _idLock = new object();

    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point pt);

    private Panel _tabStrip;
    private int _stripHeight = 38;
    private const string VirtualHost = "editor.local";
    private static CoreWebView2Environment _sharedEnv = null;
    private static bool _envCreating = false;

    [DllImport("user32.dll")] private static extern int GetDpiForSystem();

    private readonly string _webDir;
    private readonly string _initialFile;
    private readonly string _windowId; // window-level unique handle id (not reused across windows)
    private string _windowRegFile;
    private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
    private WebView2 _webView; // always points to the ACTIVE tab's WebView2 (for legacy helpers)
    private string _lastSaveDir;
    private string _lastOpenDir;
    private string _currentSavePath;
    private string _currentProjectPath;
    private bool _saveDialogOpen;
    private bool _webBridgeReady; // active tab bridge-ready mirror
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
    private static readonly Dictionary<string, System.Threading.Tasks.TaskCompletionSource<string>> _pendingMcpCalls = new Dictionary<string, System.Threading.Tasks.TaskCompletionSource<string>>();
    private static readonly object _mcpCallsLock = new object();
    private bool _forceClose;
    private bool _f11;
    private bool _sessionEnding;
    private string _pendingDownloadKind = "";
    private int _pendingDownloadTick;
    private string _pendingDownloadName = "";
    private TabItem _watchTab = null;
    private TabItem _downloadTab = null;
    private string _adoptJsonPathQueued = null;
    private bool _suppressInitialBlankTab = false;
    internal bool _isTestIsolated = false;
    private bool _winNumLockHeld = false;

    public int WinNum { get { return _winNum; } }
    public int TabCount { get { return _tabs.Count; } }
    public string CurrentWinId { get { return _winNumId; } }

    public MainForm(string webDir, string initialFile)
    {
        _winNum = WindowNumAllocator.Acquire();
        _winNumLockHeld = true;
        _winNumId = "w" + _winNum + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
        _windowId = _winNumId;
        _stripHeight = (int)Math.Round(38.0 * GetDpiForSystem() / 96.0);
        try { Program.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }

        _webDir = webDir;
        _initialFile = initialFile;
        _json.MaxJsonLength = 1024 * 1024 * 1024;

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        _lastSaveDir = desktop;
        _lastOpenDir = desktop;

        Text = "课件工作台 [窗口 " + _winNum + "]";
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        int dpi = GetDpiForSystem();
        if (dpi < 96) dpi = 96;
        {
            int desiredPhysW = (int)(1240.0 * dpi / 96.0);
            int desiredPhysH = (int)(780.0 * dpi / 96.0);
            Width = Math.Min(wa.Width, Math.Max(1100, desiredPhysW));
            Height = Math.Min(wa.Height, Math.Max(700, desiredPhysH));
        }
        MinimumSize = new Size(Math.Min(wa.Width, 860), Math.Min(wa.Height, 560));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(255, 255, 255);

        try
        {
            string icoPath = Path.Combine(_webDir, "app.ico");
            if (File.Exists(icoPath)) Icon = new Icon(icoPath);
        }
        catch { }

        // Native browser-like tab strip docked at top of window
        _tabStrip = new DoubleBufferedPanel();
        _tabStrip.Dock = DockStyle.Top;
        _tabStrip.Height = _stripHeight;
        _tabStrip.BackColor = Color.FromArgb(230, 237, 233);
        _tabStrip.AllowDrop = true;
        _tabStrip.DragEnter += TabStrip_DragEnter;
        _tabStrip.DragOver += TabStrip_DragOver;
        _tabStrip.DragLeave += delegate { _oleDropTargetTabStrip = false; try { RedrawTabStrip(); } catch { } };
        _tabStrip.DragDrop += TabStrip_DragDrop;
        _tabStrip.MouseDown += TabStrip_MouseDown;
        _tabStrip.MouseUp += TabStrip_MouseUp;
        _tabStrip.MouseMove += TabStrip_MouseMove;
        _tabStrip.MouseDoubleClick += TabStrip_MouseDoubleClick;
        _tabStrip.MouseLeave += TabStrip_MouseLeave;
        _tabStrip.Paint += delegate(object s, PaintEventArgs pe) { DrawTabStripGraphics(pe.Graphics); };
        Controls.Add(_tabStrip);
        this.AllowDrop = true;
        this.DragEnter += Form_DragEnterTab;
        this.DragOver += Form_DragEnterTab;
        this.DragDrop += Form_DragDropTab;

        Microsoft.Win32.SystemEvents.SessionEnding += delegate { _sessionEnding = true; };
        LiveForms.Add(this);
        _isTestIsolated = Environment.GetEnvironmentVariable("CW_ALLOW_MULTI_INSTANCE") == "1";
        KeyPreview = true;
        KeyDown += delegate(object s, KeyEventArgs e) { HandleFormShortcut(e); };
    }

    private sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel() { this.DoubleBuffered = true; this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(IntPtr hWnd, string lpString, IntPtr hData);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { if (_isTestIsolated) SetPropW(Handle, "CW_TEST_ISOLATED", new IntPtr(1)); } catch { }
    }

    protected override void OnClosed(EventArgs e)
    {
        LiveForms.Remove(this);
        foreach (var t in _tabs.ToArray())
        {
            try { DeleteTabRegFile(t); } catch { }
            try { if (t.WebView != null) t.WebView.Dispose(); } catch { }
        }
        if (_winNumLockHeld) { try { WindowNumAllocator.ReleaseOne(_winNum); } catch { } _winNumLockHeld = false; }
        // Also delete legacy window registries belonging to this winNum so next window can reuse number immediately
        try
        {
            string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
            if (Directory.Exists(portsDir))
                foreach (string fp in Directory.GetFiles(portsDir, "*.json"))
                {
                    try
                    {
                        string t = File.ReadAllText(fp, Encoding.UTF8);
                        if (t.Contains("\"winNum\":" + _winNum + ",") || t.Contains("\"winNum\":" + _winNum + "}")) File.Delete(fp);
                    }
                    catch { }
                }
        }
        catch { }
        base.OnClosed(e);
    }

    private async System.Threading.Tasks.Task<CoreWebView2Environment> EnsureSharedEnvAsync()
    {
        if (_sharedEnv != null) return _sharedEnv;
        bool amLeader = false;
        lock (typeof(MainForm))
        {
            if (_sharedEnv != null) return _sharedEnv;
            if (!_envCreating) { _envCreating = true; amLeader = true; }
        }
        if (!amLeader)
        {
            for (int w = 0; w < 200 && _sharedEnv == null; w++)
            {
                await System.Threading.Tasks.Task.Delay(100);
                if (_sharedEnv != null) return _sharedEnv;
            }
        }
        try
        {
            if (_sharedEnv != null) return _sharedEnv;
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
                    if (env != null) { _sharedEnv = env; break; }
                }
                catch (Exception ex) { lastErr = ex; }
            }
            if (env == null) throw lastErr ?? new Exception("WebView2 初始化失败");
            return env;
        }
        finally { if (amLeader) lock (typeof(MainForm)) { _envCreating = false; System.Threading.Monitor.PulseAll(typeof(MainForm)); } }
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            CoreWebView2Environment env = await EnsureSharedEnvAsync();
            if (env == null) throw new Exception("WebView2 environment null");

            // Each tab gets its own MCP bridge listener & port for strict per-tab AI targeting.
            try { InstallGlobalTabWatcher(); } catch { }

            // Create initial tab (opens InitialFile if provided, or blank/home page)
            if (!_suppressInitialBlankTab || !string.IsNullOrEmpty(_initialFile))
                await CreateAndShowNewTabAsync(_initialFile, null);

            // If launched to adopt another process's tab (or explicit initial adopt json), adopt it after startup.
            if (!string.IsNullOrEmpty(_adoptJsonPathQueued))
            {
                string p = _adoptJsonPathQueued;
                _adoptJsonPathQueued = null;
                var tmr = new Timer(); tmr.Interval = 800;
                tmr.Tick += async delegate { tmr.Stop(); tmr.Dispose(); await AdoptFromJsonFileAsync(p); };
                tmr.Start();
            }
            LayoutTabStripChildren();
            RedrawTabStrip();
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

    private Timer _stripRefreshTimer;
    private void InstallGlobalTabWatcher()
    {
        if (_stripRefreshTimer != null) return;
        _stripRefreshTimer = new Timer();
        _stripRefreshTimer.Tick += delegate
        {
            try
            {
                foreach (var t in _tabs)
                {
                    if (ReferenceEquals(t, _activeTab)) continue;
                    if (t.WebView == null || t.WebView.CoreWebView2 == null) continue;
                    // Background tab titles are already synced via DocumentTitleChanged; only poll DOM filename if title still generic
                    if (string.IsNullOrEmpty(t.Title) || t.Title == "新标签页") UpdateTabTitleAndRegAsync(t);
                }
            }
            catch { }
        };
        _stripRefreshTimer.Interval = 3000;;
        _stripRefreshTimer.Start();
    }

    // ---------------- Tab Lifecycle ----------------

    public async System.Threading.Tasks.Task<TabItem> CreateAndShowNewTabAsync(string filePath, string htmlContent)
    {
        var tab = new TabItem();
        tab.HostForm = this;
        tab.TabId = "t" + (++_tabSerial) + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
        tab.Title = string.IsNullOrEmpty(filePath) ? "新标签页" : Path.GetFileName(filePath);
        tab.InitialFile = string.IsNullOrEmpty(filePath) ? null : Path.GetFullPath(filePath);

        if (!string.IsNullOrEmpty(htmlContent))
        {
            tab.PendingContent = htmlContent;
            tab.PendingName = tab.Title;
            tab.PendingPath = tab.InitialFile ?? "";
            tab.PendingConfirm = false;
        }

        tab.WebView = new WebView2
        {
            DefaultBackgroundColor = Color.FromArgb(237, 241, 239),
            Dock = DockStyle.None,
            Bounds = new Rectangle(0, _tabStrip.Height, ClientSize.Width, Math.Max(100, ClientSize.Height - _tabStrip.Height))
        };
        Controls.Add(tab.WebView);
        _tabs.Add(tab);

        tab.WebView.BringToFront();
        await tab.WebView.EnsureCoreWebView2Async(await EnsureSharedEnvAsync());

        // Also push WebView2 above tab strip (BringToFront called after core ready too)
        LayoutTabStripChildren();
        ConfigureTabCore(tab);
        SwitchToTab(tab);

        tab.WebView.CoreWebView2.Navigate("https://" + VirtualHost + "/app.html?v=" + Assembly.GetExecutingAssembly().GetName().Version.ToString());

        if (!string.IsNullOrEmpty(tab.InitialFile) && File.Exists(tab.InitialFile))
        {
            try
            {
                string path = Path.GetFullPath(tab.InitialFile);
                string content = DecodeHtmlBytes(File.ReadAllBytes(path));
                tab.PendingContent = content;
                tab.PendingName = Path.GetFileName(path);
                tab.PendingPath = path;
                tab.PendingConfirm = false;
                tab.Title = Path.GetFileName(path);
                _lastOpenDir = Path.GetDirectoryName(path);
                _lastSaveDir = _lastOpenDir;
                _currentSavePath = path;
                RecordRecentFile(path);
                if (tab.BridgeReady && tab.NavDone) FlushPendingOpenForTab(tab);
            }
            catch (Exception ex) { ShowInAppToast("打开文件失败：" + ex.Message); }
        }

        try { StartBridgeForTab(tab, 17863); } catch { }
        WriteAllTabRegFiles();
        RedrawTabStrip();
        UpdateWindowTitleForActiveTab();
        return tab;
    }

    private void ConfigureTabCore(TabItem tab)
    {
        CoreWebView2 core = tab.WebView.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = true;
        core.SetVirtualHostNameToFolderMapping(VirtualHost, _webDir, CoreWebView2HostResourceAccessKind.Allow);
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsReputationCheckingRequired = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;

        core.ScriptDialogOpening += delegate(object s, CoreWebView2ScriptDialogOpeningEventArgs ev)
        {
            try
            {
                if (ev.Kind == CoreWebView2ScriptDialogKind.Beforeunload || _forceClose || _sessionEnding) ev.Accept();
            }
            catch { }
        };

        core.DocumentTitleChanged += delegate
        {
            try
            {
                if (tab.WebView == null || tab.WebView.CoreWebView2 == null) return;
                string t = tab.WebView.CoreWebView2.DocumentTitle;
                UpdateTabTitleFromDocumentTitle(tab, t);
            }
            catch { }
        };

        // Route messages from THIS specific tab (never confused with sibling tabs)
        core.WebMessageReceived += delegate(object s, CoreWebView2WebMessageReceivedEventArgs e)
        {
            tab.HostForm.OnWebMessageReceivedForTab(tab, e);
        };

        core.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs ev)
        {
            ev.Handled = true;
            try
            {
                Uri uri = new Uri(ev.Uri);
                if (uri.Scheme == "http" || uri.Scheme == "https") Process.Start(ev.Uri);
            }
            catch { }
        };

        core.DownloadStarting += delegate(object s, CoreWebView2DownloadStartingEventArgs ev)
        {
            _downloadTab = tab;
            OnDownloadStarting(s, ev);
        };

        core.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs ev)
        {
            tab.BridgeReady = false;
            if (ReferenceEquals(tab, _activeTab)) _webBridgeReady = false;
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
            if (ev.IsSuccess)
            {
                if (firstNav)
                {
                    firstNav = false;
                    tab.NavDone = true;
                }
                FlushPendingOpenForTab(tab);
                try { if (!tab.BridgeListenerRunning) StartBridgeForTab(tab, 17863); } catch { }
                BeginInvoke(new Action(delegate { UpdateTabTitleAndRegAsync(tab); }));
            }
        };
    }

    private void FlushPendingOpenForTab(TabItem tab)
    {
        if (tab.BridgeReady && tab.PendingContent != null)
        {
            string c = tab.PendingContent, n = tab.PendingName, p = tab.PendingPath;
            bool f = tab.PendingConfirm;
            tab.PendingContent = null; tab.PendingName = null; tab.PendingPath = null;
            PostToTabCore(tab, "openHtml", n, f, "", p ?? "", c);
        }
    }

    private void PostToTabCore(TabItem tab, string action, string name, bool flag, string kind, string extra, string content)
    {
        try
        {
            if (tab == null || tab.WebView == null || tab.WebView.CoreWebView2 == null) return;
            var payload = new Dictionary<string, object>();
            payload["action"] = action;
            payload["name"] = name;
            payload["flag"] = flag;
            payload["kind"] = kind;
            payload["extra"] = extra;
            if (content != null) payload["content"] = content;
            tab.WebView.CoreWebView2.PostWebMessageAsString(_json.Serialize(payload));
        }
        catch { }
    }

    private void UpdateTabTitleFromDocumentTitle(TabItem tab, string docTitle)
    {
        // Guard: during navigation there is an intermediate empty title BEFORE document's real title loads.
        // Never overwrite a known meaningful tab title with a transient blank/default workbench shell title.
        string clean = CleanDocTitleForTab(docTitle, tab);
        bool cleanIsGeneric = string.IsNullOrWhiteSpace(clean) || clean == "新标签页";
        if (cleanIsGeneric && !string.IsNullOrWhiteSpace(tab.Title) && tab.Title != "新标签页")
        {
            // Only keep existing filename if we are still on/about to load a file (PendingContent != null or InitialFile != null)
            if (tab.PendingContent != null || !string.IsNullOrEmpty(tab.InitialFile)) return;
        }
        tab.Title = cleanIsGeneric ? "新标签页" : clean;
        MainForm hf = tab.HostForm != null ? tab.HostForm : this;
        if (ReferenceEquals(tab, hf._activeTab)) hf.UpdateWindowTitleForActiveTab();
        hf.WriteTabRegFile(tab);
        hf.RedrawTabStrip();
    }

    private async void UpdateTabTitleAndRegAsync(TabItem tab)
    {
        try
        {
            if (tab.WebView == null || tab.WebView.CoreWebView2 == null) return;
            string raw = await tab.WebView.CoreWebView2.ExecuteScriptAsync("(function(){try{var fn=document.getElementById('filename');var bodyCls=document.body.className||'';if(fn&&fn.textContent.trim()&&bodyCls.indexOf('home')<0)return fn.textContent.trim();return ''}catch(e){return ''}})()");
            string val = _json.Deserialize<string>(raw) ?? "";
            MainForm hf = tab.HostForm != null ? tab.HostForm : this;
            string newT = string.IsNullOrWhiteSpace(val) ? "新标签页" : val.Trim();
            if (!string.IsNullOrWhiteSpace(newT))
            {
                tab.Title = newT;
                if (ReferenceEquals(tab, hf._activeTab)) hf.UpdateWindowTitleForActiveTab();
                hf.WriteTabRegFile(tab);
                hf.RedrawTabStrip();
            }
        }
        catch { }
    }

    private static string CleanDocTitleForTab(string docTitle, TabItem tab)
    {
        string t = string.IsNullOrWhiteSpace(docTitle) ? "" : docTitle.Trim();
        int wIdx = t.IndexOf(" · 课件工作台");
        if (wIdx >= 0) t = t.Substring(0, wIdx).Trim();
        if (t == "HTML 工作台" || t == "课件工作台") return "新标签页";
        if (t.EndsWith(" - 课件工作台")) t = t.Substring(0, t.Length - " - 课件工作台".Length).Trim();
        return t;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    private static readonly IntPtr HWND_TOP = new IntPtr(0);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOZORDER = 0x0004;

    public void SwitchToTab(TabItem tab)
    {
        if (tab == null || !_tabs.Contains(tab)) return;
        if (ReferenceEquals(_activeTab, tab)) { _tabStrip.Invalidate(); return; }

        TabItem prev = _activeTab;
        _activeTab = tab;
        _webView = tab.WebView;
        _webBridgeReady = tab.BridgeReady;

        Rectangle targetBounds = new Rectangle(0, _tabStrip.Height, ClientSize.Width, Math.Max(60, ClientSize.Height - _tabStrip.Height));

        // Resume target tab's renderer if suspended, immediately (before bringing to front)
        try
        {
            if (tab.WebView != null && tab.WebView.CoreWebView2 != null && tab.WebView.CoreWebView2.IsSuspended)
            {
                tab.WebView.CoreWebView2.Resume();
            }
        }
        catch { }

        // Ensure target tab is visible & sized, then raise HWND in Z-order (keeps compositor surfaces alive -> zero white flash!)
        foreach (var t in _tabs)
        {
            if (t.WebView == null || t.WebView.IsDisposed) continue;
            bool active = ReferenceEquals(t, tab);
            if (active)
            {
                t.WebView.Bounds = targetBounds;
                if (!t.WebView.Visible) t.WebView.Visible = true;
                SetWindowPos(t.WebView.Handle, HWND_TOP, targetBounds.X, targetBounds.Y, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                t.WebView.BringToFront();
            }
            else if (prev == null || !ReferenceEquals(t, prev))
            {
                // Other already-background tabs: keep them below target, ensure they are scheduled for suspend
                ScheduleBackgroundSuspend(t);
            }
        }

        // Schedule previously active tab for background suspend (delayed ~1.2s, so rapid Ctrl+Tab cycling never pays suspend/resume cost)
        if (prev != null && !ReferenceEquals(prev, tab)) ScheduleBackgroundSuspend(prev);

        _tabStrip.BringToFront();
        string newTitle = BuildWindowTitleText(GetTabDisplayTitle(tab));
        if (Text != newTitle) Text = newTitle;
        RedrawTabStrip();

        // Defer non-visual work (Focus & JS notification) off the critical paint path.
        // Guard against stealing focus from inline rename TextBox (double-click opens rename after first click's SwitchToTab!).
        BeginInvoke(new Action(delegate
        {
            try
            {
                if (_activeRenameBox != null) return;
                if (_tabStrip != null && !_tabStrip.IsDisposed && !_stripMouseDown && ReferenceEquals(tab, _activeTab) && tab.WebView != null && !tab.WebView.IsDisposed)
                    tab.WebView.Focus();
            }
            catch { }
        }));
        WriteAllTabRegFilesThrottled();
    }


    private static string GetTabDisplayTitle(TabItem t)
    {
        if (t == null) return "新标签页";
        if (!string.IsNullOrWhiteSpace(t.CustomTitle)) return t.CustomTitle.Trim();
        return string.IsNullOrWhiteSpace(t.Title) ? "新标签页" : t.Title;
    }

    private string BuildWindowTitleText(string tabTitle)
    {
        if (string.IsNullOrEmpty(tabTitle) || tabTitle == "新标签页" || tabTitle == "HTML 工作台") return "课件工作台 [窗口 " + _winNum + "]";
        return tabTitle + " - 课件工作台 [窗口 " + _winNum + "]";
    }

    private void ScheduleBackgroundSuspend(TabItem t)
    {
        if (t == null || t.IsClosing || t.WebView == null || t.WebView.CoreWebView2 == null) return;
        // Cancel previous timer token for this tab
        t.SuspendGeneration++;
        int gen = t.SuspendGeneration;
        System.Threading.Tasks.Task.Delay(1200).ContinueWith(_ =>
        {
            try
            {
                if (t.IsClosing || t.SuspendGeneration != gen) return;
                MainForm host = t.HostForm != null ? t.HostForm : this;
                if (ReferenceEquals(host._activeTab, t)) return;
                if (host.IsDisposed || !host.IsHandleCreated) return;
                host.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (t.IsClosing || t.SuspendGeneration != gen || ReferenceEquals(host._activeTab, t)) return;
                        if (t.WebView != null && t.WebView.CoreWebView2 != null && !t.WebView.CoreWebView2.IsSuspended)
                            t.WebView.CoreWebView2.TrySuspendAsync();
                    }
                    catch { }
                }));
            }
            catch { }
        });
    }

    private bool _regFlushPending = false;
    private void WriteAllTabRegFilesThrottled()
    {
        _regFlushPending = true;
        System.Threading.Tasks.Task.Delay(400).ContinueWith(_ =>
        {
            if (!_regFlushPending) return;
            _regFlushPending = false;
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(WriteAllTabRegFiles)); } catch { }
        });
    }


    private void ActivateTabByIndex(int zeroBasedIdx)
    {
        if (zeroBasedIdx >= 0 && zeroBasedIdx < _tabs.Count) SwitchToTab(_tabs[zeroBasedIdx]);
    }

    private void CycleTabs(int dir)
    {
        if (_tabs.Count < 2) return;
        int idx = _tabs.IndexOf(_activeTab);
        if (idx < 0) idx = 0;
        idx = (idx + dir + _tabs.Count) % _tabs.Count;
        SwitchToTab(_tabs[idx]);
    }

    public System.Threading.Tasks.Task OpenBlankTabPublic() { return CreateAndShowNewTabAsync(null, null); }
    public void OpenNewIndependentWindowPublic()
    {
        try
        {
            var nf = new MainForm(_webDir, null) { _isTestIsolated = _isTestIsolated };
            Rectangle srcRect = RectangleToScreen(new Rectangle(0, 0, Width, Height));
            nf.StartPosition = FormStartPosition.Manual;
            Rectangle wa = Screen.FromRectangle(srcRect).WorkingArea;
            int nx = srcRect.Left + 56, ny = srcRect.Top + 44;
            if (nx + nf.Width > wa.Right) nx = Math.Max(wa.Left, wa.Right - nf.Width - 24);
            if (ny + nf.Height > wa.Bottom) ny = Math.Max(wa.Top, wa.Bottom - nf.Height - 24);
            nf.Location = new Point(Math.Max(wa.Left + 12, nx), Math.Max(wa.Top + 12, ny));
            nf.Show(); nf.Activate();
        }
        catch { }
    }
    public void CloseActiveTabPublic() { RequestCloseTabAsync(_activeTab); }
    public void CycleTabsPublic(int dir) { CycleTabs(dir); }
    public void ActivateTabIndexPublic(int idx) { ActivateTabByIndex(idx); }

    private void HandleFormShortcut(KeyEventArgs e)
    {
        try
        {
            if (e.Control && e.KeyCode == Keys.T && !e.Shift) { e.SuppressKeyPress = true; CreateAndShowNewTabAsync(null, null); }
            else if (e.Control && e.KeyCode == Keys.W) { e.SuppressKeyPress = true; RequestCloseTabAsync(_activeTab); }
            else if (e.Control && e.KeyCode == Keys.Tab) { e.SuppressKeyPress = true; CycleTabs(e.Shift ? -1 : 1); }
            else if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D9) { e.SuppressKeyPress = true; ActivateTabByIndex((int)(e.KeyCode - Keys.D1)); }
        }
        catch { }
    }

    private void UpdateWindowTitleForActiveTab()
    {
        string t = _activeTab != null ? GetTabDisplayTitle(_activeTab) : "课件工作台";
        string newT = (t == "新标签页" || t == "HTML 工作台") ? ("课件工作台 [窗口 " + _winNum + "]") : (t + " - 课件工作台 [窗口 " + _winNum + "]");
        if (Text != newT) Text = newT;
    }


    private void LayoutTabStripChildren()
    {
        if (_activeTab != null && _activeTab.WebView != null && !_activeTab.WebView.IsDisposed)
        {
            Rectangle rc = new Rectangle(0, _tabStrip.Height, ClientSize.Width, Math.Max(60, ClientSize.Height - _tabStrip.Height));
            if (_activeTab.WebView.Bounds != rc)
            {
                if (_activeTab.WebView.Dock != DockStyle.None) _activeTab.WebView.Dock = DockStyle.None;
                _activeTab.WebView.Bounds = rc;
            }
        }
    }


    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        try { LayoutTabStripChildren(); } catch { }
    }

    // ---------------- Native Tab Strip Drawing & Mouse Interaction ----------------
    private Rectangle _plusBtnRect;
    private readonly List<KeyValuePair<Rectangle, TabItem>> _tabRects = new List<KeyValuePair<Rectangle, TabItem>>();
    private readonly Dictionary<TabItem, Rectangle> _closeRects = new Dictionary<TabItem, Rectangle>();
    private Point _dragStartPoint = Point.Empty;
    private bool _stripMouseDown = false;
    private TabItem _mouseDownTab = null;
    private bool _tearingOut = false;
    private bool _oleDraggingTab = false;
    private bool _oleDropTargetTabStrip = false;
    private int _dragInsertIndicatorIdx = -1;
    public TabItem _pendingOleDropTargetPreview = null;

    private void RedrawTabStrip()
    {
        if (_tabStrip == null || _tabStrip.IsDisposed) return;
        try { _tabStrip.Invalidate(); } catch { }
    }

    private TabItem _hoverCloseTab = null;
    private bool _hoverPlus = false;
    private TabItem _hoverTab = null;

    private void DrawTabStripGraphics(Graphics g)
    {
        // Chrome-like strip: soft cool grey backdrop, active tab white card flush with bottom edge so it fuses with white header
        g.Clear(Color.FromArgb(230, 237, 233));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        _tabRects.Clear();
        _closeRects.Clear();

        int margin = 8;
        int tabMaxW = 224;
        int tabMinW = 100;
        int availW = Math.Max(120, _tabStrip.Width - 64);
        int perW = _tabs.Count > 0 ? Math.Min(tabMaxW, Math.Max(tabMinW, (availW - margin) / _tabs.Count)) : tabMaxW;
        int x = margin;
        int y = 6;
        int h = _tabStrip.Height - y; // touches bottom of strip -> merges into white toolbar

        Font fTitle = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
        Font fTitleActive = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
        Font fClose = new Font("Segoe UI", 9.5F, FontStyle.Regular);
        Font fPlus = new Font("Segoe UI", 12F, FontStyle.Bold);

        // Draw active tab AFTER inactive tabs so its rounded top overlaps neighbors cleanly like Chrome
        var ordered = new List<TabItem>();
        foreach (var t in _tabs) if (!ReferenceEquals(t, _activeTab)) ordered.Add(t);
        if (_activeTab != null && _tabs.Contains(_activeTab)) ordered.Add(_activeTab);

        foreach (var t in ordered)
        {
            int idx = _tabs.IndexOf(t);
            int tx = margin + idx * perW;
            if (tx + perW > _tabStrip.Width - 78) continue;
            bool active = ReferenceEquals(t, _activeTab);
            bool hover = ReferenceEquals(t, _hoverTab);
            Rectangle rc = new Rectangle(tx, active ? y - 2 : y, perW - 2, active ? h + 2 : h - 2);
            _tabRects.Add(new KeyValuePair<Rectangle, TabItem>(new Rectangle(tx, y - 2, perW - 2, h + 2), t));

            Color fill = active ? Color.White : (hover ? Color.FromArgb(241, 246, 243) : Color.FromArgb(217, 228, 222));
            using (var brush = new SolidBrush(fill))
            using (var path = RoundedTabTop(rc, active ? 9 : 8))
            {
                g.FillPath(brush, path);
                if (!active)
                {
                    using (var pen = new Pen(Color.FromArgb(205, 220, 213), 1)) g.DrawPath(pen, path);
                }
            }

            // Small document icon
            Rectangle icoRc = new Rectangle(rc.Left + 12, rc.Top + (Math.Min(h, rc.Height) - 13) / 2 + (active ? 1 : 0), 10, 13);
            using (var ib = new SolidBrush(active ? Color.FromArgb(9, 104, 89) : Color.FromArgb(115, 145, 132)))
            {
                using (var ip = RoundedRect(icoRc, 2)) g.FillPath(ib, ip);
            }

            string txtTitle = GetTabDisplayTitle(t);
            Rectangle textRc = new Rectangle(icoRc.Right + 7, rc.Top + 2, Math.Max(16, rc.Width - 64), h - 2);
            TextRenderer.DrawText(g, txtTitle, active ? fTitleActive : fTitle, textRc, active ? Color.FromArgb(12, 48, 40) : Color.FromArgb(62, 88, 78),
                TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            Rectangle closeRc = new Rectangle(rc.Right - 34, rc.Top + (h - 20) / 2 + (active ? 1 : 0), 20, 20);
            _closeRects[t] = closeRc;
            if (active || ReferenceEquals(t, _hoverCloseTab))
            {
                Color pillBg = ReferenceEquals(t, _hoverCloseTab) ? Color.FromArgb(255, 226, 222) : Color.FromArgb(232, 240, 236);
                using (var pb = new SolidBrush(pillBg))
                using (var pp = RoundedRect(closeRc, 10)) g.FillPath(pb, pp);
            }
            Color xCol = ReferenceEquals(t, _hoverCloseTab) ? Color.FromArgb(196, 56, 43) : (active ? Color.FromArgb(80, 110, 99) : Color.FromArgb(105, 130, 120));
            using (var cb = new SolidBrush(xCol))
            {
                SizeF csz = g.MeasureString("×", fClose);
                g.DrawString("×", fClose, cb, closeRc.Left + (closeRc.Width - csz.Width) / 2 - 0.5f, closeRc.Top + (closeRc.Height - csz.Height) / 2 - 1);
            }
        }

        // "+" button: placed well away from the last tab's close button (safety gap so '×' never gets hit by mistake).
        // Visual gap between '×' right edge and '+' left edge = 14px (inset) + 18px (offset) = 32px dead zone, plus a divider line in between.
        int lastRight = margin;
        foreach (var kv in _tabRects)
        {
            if (kv.Key.Right > lastRight) lastRight = kv.Key.Right;
        }
        // Subtle vertical separator line between last tab and '+' button
        if (_tabRects.Count > 0)
        {
            int sepX = lastRight + 8;
            using (var sepLinePen = new Pen(Color.FromArgb(198, 215, 206), 1))
                g.DrawLine(sepLinePen, sepX, y + 5, sepX, _tabStrip.Height - 6);
        }
        int ph = Math.Min(28, h - 2);
        _plusBtnRect = new Rectangle(Math.Min(lastRight + 18, _tabStrip.Width - 36), y + (h - ph) / 2, 28, ph);
        Rectangle pr = _plusBtnRect;
        if (_hoverPlus)
        {
            using (var path = RoundedRect(pr, 7))
            using (var brush = new SolidBrush(Color.FromArgb(205, 222, 213))) g.FillPath(brush, path);
        }
        using (var cb = new SolidBrush(Color.FromArgb(25, 92, 78)))
        {
            StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("+", fPlus, cb, (RectangleF)pr, sf);
        }

        fTitle.Dispose(); fTitleActive.Dispose(); fClose.Dispose(); fPlus.Dispose();
        // Bottom border line ONLY across inactive regions (active tab bottom stays clean white connected to header)
        if (_dragInsertIndicatorIdx >= 0)
        {
            int ix = margin + Math.Min(_tabs.Count, _dragInsertIndicatorIdx) * perW - 1;
            using (var indPen = new Pen(Color.FromArgb(9, 104, 89), 3)) g.DrawLine(indPen, ix, 4, ix, _tabStrip.Height - 2);
        }
        using (var sepPen = new Pen(Color.FromArgb(222, 232, 227))) g.DrawLine(sepPen, 0, _tabStrip.Height - 1, _tabStrip.Width, _tabStrip.Height - 1);
        if (_activeTab != null && _tabs.Contains(_activeTab))
        {
            int ai = _tabs.IndexOf(_activeTab);
            int ax = margin + ai * perW;
            Rectangle arc = new Rectangle(ax, y - 2, Math.Min(perW - 2, _tabStrip.Width - ax), h + 2);
            using (var wb = new SolidBrush(Color.White)) g.FillRectangle(wb, ax, _tabStrip.Height - 4, arc.Width, 4);
        }
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedTabTop(Rectangle r, int radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        int d = Math.Min(radius * 2, r.Width);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
        path.CloseFigure();
        return path;
    }




    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        int d = radius * 2;
        if (d > r.Width) d = r.Width;
        if (d > r.Height) d = r.Height;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static string ReadUtf8Z(IntPtr ptr)
    {
        int len = 0;
        while (Marshal.ReadByte(ptr, len) != 0) len++;
        byte[] buf = new byte[len];
        Marshal.Copy(ptr, buf, 0, len);
        return Encoding.UTF8.GetString(buf);
    }

    private void Form_DragEnterTab(object sender, DragEventArgs e)
    {
        try
        {
            var incoming = e.Data.GetData(typeof(TabItem).FullName) as TabItem;
            if (incoming != null && !ReferenceEquals(incoming.HostForm, this))
            {
                e.Effect = DragDropEffects.Move;
            }
            else if (incoming != null)
            {
                e.Effect = DragDropEffects.Move;
            }
        }
        catch { }
    }

    private async void Form_DragDropTab(object sender, DragEventArgs e)
    {
        try
        {
            var incoming = e.Data.GetData(typeof(TabItem).FullName) as TabItem;
            if (incoming != null && !ReferenceEquals(incoming.HostForm, this))
            {
                await ImportSingleTabFromAnotherFormAsync(incoming, _tabs.Count);
            }
        }
        catch { }
    }

    private TabItem HitTestTab(Point p)
    {
        foreach (var kv in _tabRects) if (kv.Key.Contains(p)) return kv.Value;
        return null;
    }

    private int _closeBtnPressedFor = -1;
    private bool _plusBtnPressed = false;

    private void TabStrip_MouseDown(object sender, MouseEventArgs e)
    {
        try
        {
            _stripMouseDown = true;
            _dragStartPoint = e.Location;
            _tearingOut = false;
            _mouseDownTab = null;
            _closeBtnPressedFor = -1;
            _plusBtnPressed = false;

            if (e.Button == MouseButtons.Right)
            {
                var hit = HitTestTab(e.Location);
                if (hit != null) { SwitchToTab(hit); ShowTabContextMenu(hit); }
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            if (_plusBtnRect.Contains(e.Location)) { _plusBtnPressed = true; return; }
            foreach (var kv in _closeRects)
            {
                if (kv.Value.Contains(e.Location)) { _closeBtnPressedFor = _tabs.IndexOf(kv.Key); return; }
            }
            _mouseDownTab = HitTestTab(e.Location);
            if (_mouseDownTab != null && !ReferenceEquals(_activeTab, _mouseDownTab))
            {
                SwitchToTab(_mouseDownTab);
            }
        }
        catch { }
    }

    private void TabStrip_MouseMove(object sender, MouseEventArgs e)
    {
        try
        {
            if (_stripMouseDown && _mouseDownTab != null && (e.Button & MouseButtons.Left) != 0 && !_oleDraggingTab)
            {
                int dx = Math.Abs(e.X - _dragStartPoint.X);
                int dy = Math.Abs(e.Y - _dragStartPoint.Y);
                if (dx >= SystemInformation.DragSize.Width || dy >= SystemInformation.DragSize.Height)
                {
                    // Start OLE drag! Supports reordering inside this strip, dropping on ANY other workbench tab strip,
                    // dropping onto any part of another workbench window, OR dropping on desktop to tear into a new window.
                    StartOleTabDrag(_mouseDownTab);
                    return;
                }
            }

            // Hover feedback for close button & tab
            TabItem hoverC = null;
            foreach (var kv in _closeRects) { if (kv.Value.Contains(e.Location)) { hoverC = kv.Key; break; } }
            TabItem hoverT = HitTestTab(e.Location);
            bool hoverP = _plusBtnRect.Contains(e.Location);
            if (!ReferenceEquals(hoverC, _hoverCloseTab) || !ReferenceEquals(hoverT, _hoverTab) || hoverP != _hoverPlus)
            {
                _hoverCloseTab = hoverC; _hoverTab = hoverT; _hoverPlus = hoverP;
                _tabStrip.Cursor = (hoverC != null || hoverT != null || _plusBtnRect.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
                RedrawTabStrip();
            }
        }
        catch { }
    }

    private void StartOleTabDrag(TabItem tab)
    {
        if (tab == null) return;
        _oleDraggingTab = true;
        _stripMouseDown = false;
        try
        {
            // Make TabItem shareable via DataObject (reference within same AppDomain)
            DataObject data = new DataObject();
            data.SetData(typeof(TabItem).FullName, tab);
            DragDropEffects effect = DoDragDrop(data, DragDropEffects.Move);
            // If effect == None and mouse ended over desktop (outside ALL workbench windows), Chrome tears off into a new window!
            if (!_isFormClosingProgrammatically && !_tearingOut && !tab.IsClosing && _tabs.Contains(tab))
            {
                Point mousePt = Cursor.Position;
                if (!IsPointOverAnyWorkbenchWindow(mousePt) && effect != DragDropEffects.Move)
                {
                    DetachTabToNewWindowAsync(tab, mousePt.X, mousePt.Y);
                }
            }
        }
        catch { }
        finally
        {
            _oleDraggingTab = false;
            _dragInsertIndicatorIdx = -1;
            _mouseDownTab = null;
            try { RedrawTabStrip(); } catch { }
        }
    }

    private bool _isFormClosingProgrammatically = false;

    private static bool IsPointOverAnyWorkbenchWindow(Point screenPt)
    {
        try
        {
            IntPtr h = WindowFromPointNative(screenPt);
            // Walk up ancestor chain to see if any parent is a live MainForm HWND
            while (h != IntPtr.Zero)
            {
                foreach (var f in LiveForms.Snapshot())
                {
                    try { if (f.Handle == h) return true; } catch { }
                }
                h = GetAncestor(h, 2 /* GA_ROOT */);
            }
        }
        catch { }
        return false;
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPointNative(Point pt);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    private void TabStrip_DragEnter(object sender, DragEventArgs e)
    {
        try
        {
            TabItem incoming = e.Data.GetData(typeof(TabItem).FullName) as TabItem;
            _oleDropTargetTabStrip = incoming != null;
            UpdateDragIndicator(e);
        }
        catch { }
    }

    private void TabStrip_DragOver(object sender, DragEventArgs e)
    {
        UpdateDragIndicator(e);
    }

    private void UpdateDragIndicator(DragEventArgs e)
    {
        TabItem incoming = e.Data.GetData(typeof(TabItem).FullName) as TabItem;
        if (incoming == null) { e.Effect = DragDropEffects.None; return; }
        e.Effect = DragDropEffects.Move;
        Point localPt = _tabStrip.PointToClient(new Point(e.X, e.Y));
        _oleDropTargetTabStrip = true;

        // Compute insertion index among current tabs
        int insertIdx = _tabs.Count;
        foreach (var kv in _tabRects)
        {
            if (localPt.X < kv.Key.Left + kv.Key.Width / 2)
            {
                insertIdx = _tabs.IndexOf(kv.Value);
                break;
            }
        }
        // Ignore drop placeholder position for self (source form will close its original tab)
        if (ReferenceEquals(incoming.HostForm, this) && _tabs.Contains(incoming))
        {
            int selfIdx = _tabs.IndexOf(incoming);
            if (insertIdx == selfIdx || insertIdx == selfIdx + 1) insertIdx = selfIdx; // no-op indicator
        }
        if (_dragInsertIndicatorIdx != insertIdx)
        {
            _dragInsertIndicatorIdx = insertIdx;
            RedrawTabStrip();
        }
    }

    private async void TabStrip_DragDrop(object sender, DragEventArgs e)
    {
        try
        {
            TabItem incoming = e.Data.GetData(typeof(TabItem).FullName) as TabItem;
            int insertIdx = _dragInsertIndicatorIdx;
            _oleDropTargetTabStrip = false;
            _dragInsertIndicatorIdx = -1;
            RedrawTabStrip();
            if (incoming == null || incoming.IsClosing) return;

            if (ReferenceEquals(incoming.HostForm, this))
            {
                // Reorder inside same window!
                if (!_tabs.Contains(incoming)) return;
                int oldIdx = _tabs.IndexOf(incoming);
                int targetIdx = insertIdx >= 0 ? insertIdx : (_tabs.IndexOf(HitTestTab(_tabStrip.PointToClient(new Point(e.X, e.Y)))) );
                if (targetIdx < 0) targetIdx = _tabs.Count - 1;
                _tabs.RemoveAt(oldIdx);
                if (targetIdx > _tabs.Count) targetIdx = _tabs.Count;
                _tabs.Insert(targetIdx, incoming);
                SwitchToTab(incoming);
                WriteAllTabRegFiles();
                RedrawTabStrip();
            }
            else
            {
                // Cross-window drop: move THAT specific tab into THIS window's tab strip at insertIdx!
                await ImportSingleTabFromAnotherFormAsync(incoming, insertIdx >= 0 ? insertIdx : _tabs.Count);
            }
        }
        catch { }
        finally
        {
            _oleDropTargetTabStrip = false;
            _dragInsertIndicatorIdx = -1;
            try { RedrawTabStrip(); } catch { }
        }
    }

    private void TabStrip_MouseUp(object sender, MouseEventArgs e)
    {
        try
        {
            if (e.Button == MouseButtons.Left && !_tearingOut && !_oleDraggingTab)
            {
                if (_plusBtnPressed && _plusBtnRect.Contains(e.Location))
                {
                    var _ = CreateAndShowNewTabAsync(null, null);
                }
                else if (_closeBtnPressedFor >= 0 && _closeBtnPressedFor < _tabs.Count)
                {
                    var ct = _tabs[_closeBtnPressedFor];
                    if (_closeRects.ContainsKey(ct) && _closeRects[ct].Contains(e.Location)) RequestCloseTabAsync(ct);
                }
            }
        }
        catch { }
        _stripMouseDown = false;
        _mouseDownTab = null;
        _closeBtnPressedFor = -1;
        _plusBtnPressed = false;
        _tearingOut = false;
    }

    private void TabStrip_MouseLeave(object sender, EventArgs e)
    {
        _hoverCloseTab = null; _hoverTab = null; _hoverPlus = false;
        try { RedrawTabStrip(); } catch { }
    }



    private void TabStrip_MouseDoubleClick(object sender, MouseEventArgs e)
    {
        try
        {
            if (e.Button != MouseButtons.Left || _plusBtnRect.Contains(e.Location)) return;
            TabItem hit = HitTestTab(e.Location);
            if (hit != null) BeginInlineRenameTab(hit);
            else CreateAndShowNewTabAsync(null, null);
        }
        catch { }
    }

    private void ShowTabContextMenu(TabItem tab)
    {
        var menu = new ContextMenuStrip();
        menu.Font = new Font("Microsoft YaHei UI", 9F);

        menu.Items.Add("重命名标签 (双击标签也可改)", null, delegate { SwitchToTab(tab); BeginInlineRenameTab(tab); });
        if (!string.IsNullOrWhiteSpace(tab.CustomTitle))
        {
            menu.Items.Add("恢复默认名称", null, delegate { SetTabCustomTitle(tab, ""); });
        }
        menu.Items.Add("拆出为独立窗口", null, delegate { DetachTabToNewWindowAsync(tab, 160, 120); });

        // Submenu: 移动到其他窗口 -> lists live other MainForms (in-process) & other processes
        var moveSub = new ToolStripMenuItem("移动到其他窗口");
        var liveTargets = GetOtherWindowsListForMenu();

        liveTargets = GetOtherWindowsListForMenu();
        if (liveTargets.Count == 0)
        {
            var emptyItem = moveSub.DropDownItems.Add("（暂无其他打开的窗口）");
            emptyItem.Enabled = false;
        }
        else
        {
            foreach (var wt in liveTargets)
            {
                int wn = Convert.ToInt32(wt["winNum"]);
                string lbl = "窗口 " + wn + "：" + Convert.ToString(wt["title"]);
                if (lbl.Length > 46) lbl = lbl.Substring(0, 44) + "…";
                var capturedWt = wt;
                moveSub.DropDownItems.Add(lbl, null, async delegate
                {
                    await MoveSingleTabToAnotherWindowAsync(tab, capturedWt);
                });
            }
        }
        menu.Items.Add(moveSub);

        menu.Items.Add("复制此标签为新标签", null, async delegate
        {
            string html = await ExportTabHtmlWithNotesAsync(tab);
            if (!string.IsNullOrEmpty(html)) await CreateAndShowNewTabAsync(null, html);
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("关闭此标签 (Ctrl+W)", null, delegate { RequestCloseTabAsync(tab); });
        menu.Items.Add("关闭其他标签", null, async delegate
        {
            var others = _tabs.Where(x => !ReferenceEquals(x, tab)).ToArray();
            foreach (var o in others) await CloseTabImmediateAsync(o);
        });
        menu.Show(_tabStrip, new Point(30, _tabStrip.Height - 2));
    }


    private TextBox _activeRenameBox = null;
    private TabItem _renameTabRef = null;
    private bool _renameCommitting = false;

    public void BeginInlineRenameTab(TabItem tab)
    {
        if (tab == null || !_tabs.Contains(tab) || tab.IsClosing || _tabStrip == null) return;
        CommitInlineRenameIfActive();

        Rectangle tabR = new Rectangle(0, 0, 200, 30);
        foreach (var kv in _tabRects) { if (ReferenceEquals(kv.Value, tab)) { tabR = kv.Key; break; } }

        var tb = new TextBox();
        tb.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
        tb.Text = GetTabDisplayTitle(tab);
        tb.MaxLength = 80;
        tb.BorderStyle = BorderStyle.FixedSingle;
        tb.BackColor = Color.White;
        tb.ForeColor = Color.FromArgb(12, 48, 40);

        int boxH = Math.Min(tabR.Height - 6, 28);
        int boxY = tabR.Top + Math.Max(2, (tabR.Height - boxH) / 2);
        int boxX = tabR.Left + 8;
        int boxW = Math.Max(90, Math.Min(tabR.Width - 40, 220));
        tb.Bounds = new Rectangle(boxX, boxY, boxW, boxH);

        _activeRenameBox = tb;
        _renameTabRef = tab;
        _renameCommitting = false;

        tb.KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true; e.Handled = true;
                CommitInlineRenameIfActive();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true; e.Handled = true;
                CancelInlineRenameIfActive();
            }
        };
        tb.KeyPress += delegate(object s, KeyPressEventArgs e)
        {
            if (e.KeyChar == (char)13) { e.Handled = true; CommitInlineRenameIfActive(); }
            else if (e.KeyChar == (char)27) { e.Handled = true; CancelInlineRenameIfActive(); }
        };
        tb.Leave += delegate
        {
            CommitInlineRenameIfActive();
        };

        _tabStrip.Controls.Add(tb);
        tb.BringToFront();
        tb.Focus();
        tb.SelectAll();
    }

    private void CommitInlineRenameIfActive()
    {
        if (_activeRenameBox == null || _renameCommitting) return;
        _renameCommitting = true;
        string val = _activeRenameBox.Text;
        TabItem tab = _renameTabRef;
        try { _tabStrip.Controls.Remove(_activeRenameBox); } catch { }
        try { _activeRenameBox.Dispose(); } catch { }
        _activeRenameBox = null;
        _renameTabRef = null;
        _renameCommitting = false;
        if (tab != null && !tab.IsClosing) SetTabCustomTitle(tab, val);
    }

    private void CancelInlineRenameIfActive()
    {
        if (_activeRenameBox == null) return;
        try { _tabStrip.Controls.Remove(_activeRenameBox); } catch { }
        try { _activeRenameBox.Dispose(); } catch { }
        _activeRenameBox = null;
        _renameTabRef = null;
        _renameCommitting = false;
        RedrawTabStrip();
    }

    public void SetTabCustomTitle(TabItem tab, string newName)
    {
        if (tab == null || tab.IsClosing) return;
        string clean = (newName ?? "").Trim();
        if (clean.Length == 0) tab.CustomTitle = null;
        else tab.CustomTitle = clean;

        MainForm hf = tab.HostForm != null ? tab.HostForm : this;
        hf.UpdateWindowTitleForActiveTab();
        hf.WriteTabRegFile(tab);
        hf.RedrawTabStrip();

        // Also update in-tab JS variable so frontend & AI know custom label, and notify tab label changes
        try
        {
            if (tab.WebView != null && tab.WebView.CoreWebView2 != null)
            {
                string js = "window.__cwTabCustomTitle = " + _json.Serialize(tab.CustomTitle ?? "") + ";";
                tab.WebView.CoreWebView2.ExecuteScriptAsync(js);
            }
        }
        catch { }
    }

    private List<Dictionary<string, object>> GetOtherWindowsListForMenu()
    {
        var res = new List<Dictionary<string, object>>();
        var seenWinNums = new HashSet<int>();
        foreach (var f in LiveForms.Snapshot())
        {
            if (ReferenceEquals(f, this)) continue;
            if (seenWinNums.Contains(f.WinNum)) continue;
            seenWinNums.Add(f.WinNum);
            res.Add(new Dictionary<string, object> { { "winNum", f.WinNum }, { "title", f._activeTab != null ? f._activeTab.Title : f.Text }, { "sameProcess", true }, { "formRef", f } });
        }
        // Other processes from registry
        try
        {
            string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
            if (Directory.Exists(portsDir))
            {
                foreach (string fp in Directory.GetFiles(portsDir, "*.json"))
                {
                    try
                    {
                        var d = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                        if (d == null || !d.ContainsKey("winNum") || !d.ContainsKey("pid")) continue;
                        int wn = Convert.ToInt32(d["winNum"]);
                        if (wn == _winNum || seenWinNums.Contains(wn)) continue;
                        int pid = Convert.ToInt32(d["pid"]);
                        bool alive = false;
                        try { var pr = System.Diagnostics.Process.GetProcessById(pid); alive = !pr.HasExited; } catch { }
                        if (!alive) continue;
                        seenWinNums.Add(wn);
                        res.Add(new Dictionary<string, object> { { "winNum", wn }, { "title", Convert.ToString(d["fileName"] ?? "窗口") }, { "sameProcess", false }, { "port", Convert.ToInt32(d["port"]) }, { "tabId", Convert.ToString(d["tabId"]) } });
                    }
                    catch { }
                }
            }
        }
        catch { }
        res.Sort((a, b) => Convert.ToInt32(a["winNum"]).CompareTo(Convert.ToInt32(b["winNum"])));
        return res;
    }

    // Move ONE specific tab into the other window represented by wt (in-process reparent OR cross-process seamless transfer)
    private async System.Threading.Tasks.Task<bool> MoveSingleTabToAnotherWindowAsync(TabItem tab, Dictionary<string, object> wt)
    {
        // Resolve source form via tab.HostForm so ANY window can trigger moving a tab belonging to a sibling window!
        MainForm srcForm = (tab != null && tab.HostForm != null) ? tab.HostForm : this;
        if (tab == null || !srcForm._tabs.Contains(tab) || tab.IsClosing) return false;
        try
        {
            // Case A: same process (LiveForms reference) -> TRUE zero-reload reparent, preserving undo history & all notes!
            if (wt.ContainsKey("formRef") && wt["formRef"] is MainForm)
            {
                MainForm targetF = (MainForm)wt["formRef"];
                if (ReferenceEquals(targetF, srcForm)) return true; // already there
                bool ok = await targetF.ImportLiveWebViewTabAsync(srcForm, tab);
                if (ok) { targetF.Activate(); return true; }
                return false;
            }

            // Case B: cross-process -> write adopt JSON for THIS tab only, send WM_COPYDATA to target window's HWND to import seamlessly,
            // and close source tab ONLY after target acknowledged/started importing (safe, never loses data).
            string jsonFile = await WriteAdoptJsonForTabAsync(tab);
            // Find target process HWND: match top-level windows owned by that pid
            string hwndStr = FindMainWindowHwndForTabInRegistry(wt);
            if (!string.IsNullOrEmpty(hwndStr))
            {
                string cmd = "{\"type\":\"adoptInHost\",\"hwnd\":" + hwndStr + ",\"jsonPath\":\"" + EscapeJsonStringStatic(jsonFile) + "\"}";
                if (Program.SendIpcCommandToHost(new IntPtr(long.Parse(hwndStr)), cmd))
                {
                    await srcForm.CloseTabImmediateAsync(tab);
                    return true;
                }
            }
            return false;
        }
        catch { return false; }
    }

    private string FindMainWindowHwndForTabInRegistry(Dictionary<string, object> wt)
    {
        try
        {
            string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
            int targetWn = Convert.ToInt32(wt["winNum"]);
            foreach (string fp in Directory.GetFiles(portsDir, "*.json"))
            {
                try
                {
                    var d = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                    if (d != null && Convert.ToInt32(d["winNum"]) == targetWn)
                    {
                        int pid = Convert.ToInt32(d["pid"]);
                        var pr = System.Diagnostics.Process.GetProcessById(pid);
                        if (pr != null && !pr.HasExited && pr.MainWindowHandle != IntPtr.Zero) return pr.MainWindowHandle.ToInt64().ToString();
                    }
                }
                catch { }
            }
        }
        catch { }
        return "";
    }

    // Import ONE tab (from another MainForm in same process OR from drag-drop) into THIS window at specific insert index.
    public async System.Threading.Tasks.Task ImportSingleTabFromAnotherFormAsync(TabItem tab, int insertIdx)
    {
        MainForm srcForm = tab.HostForm != null ? tab.HostForm : null;
        if (srcForm == null || ReferenceEquals(srcForm, this)) return;
        bool ok = await ImportLiveWebViewTabAtIndexAsync(srcForm, tab, insertIdx);
        if (ok) Activate();
    }

    public async System.Threading.Tasks.Task<bool> ImportLiveWebViewTabAtIndexAsync(MainForm sourceForm, TabItem tab, int insertIdx)
    {
        if (tab == null || !sourceForm._tabs.Contains(tab) || tab.IsClosing) return false;

        // Resume if suspended & ensure bridge keeps running with same port (AI bindings stay valid)
        try { if (tab.WebView.CoreWebView2.IsSuspended) tab.WebView.CoreWebView2.Resume(); } catch { }

        sourceForm._tabs.Remove(tab);
        tab.WebView.Visible = false;
        sourceForm.Controls.Remove(tab.WebView);
        sourceForm.WriteAllTabRegFiles();
        sourceForm.RedrawTabStrip();

        tab.HostForm = this;
        if (insertIdx < 0 || insertIdx > _tabs.Count) insertIdx = _tabs.Count;
        _tabs.Insert(insertIdx, tab);
        Controls.Add(tab.WebView);
        SwitchToTab(tab);
        NotifyTabHostIdentity(tab);
        WriteAllTabRegFiles();
        RedrawTabStrip();
        UpdateWindowTitleForActiveTab();

        if (sourceForm._tabs.Count == 0)
        {
            sourceForm._exitApproved = true;
            sourceForm._forceClose = true;
            sourceForm.Close();
        }
        else
        {
            if (sourceForm._activeTab == null || !sourceForm._tabs.Contains(sourceForm._activeTab))
            {
                sourceForm._activeTab = null; // force SwitchToTab to refresh Z-order
                sourceForm.SwitchToTab(sourceForm._tabs[Math.Min(sourceForm._tabs.Count - 1, 0)]);
                sourceForm.SwitchToTab(sourceForm._tabs[0]);
            }
            sourceForm.UpdateWindowTitleForActiveTab();
            sourceForm.WriteAllTabRegFiles();
        }
        await System.Threading.Tasks.Task.Delay(1);
        return true;
    }



    // Drag tab button out or drop from another window -> handled via WM_MOUSEMOVE drag-to-desktop detection in WndProc too
    protected override void WndProc(ref Message m)
    {
        const int WM_COPYDATA = 0x004A;
        if (m.Msg == WM_COPYDATA)
        {
            try
            {
                IntPtr lParam = m.LParam;
                // Read dwData, cbData, lpData from COPYDATASTRUCT manually (3 pointer-sized fields on x64)
                int ptrSz = IntPtr.Size;
                int cbData = Marshal.ReadInt32(lParam, ptrSz);
                IntPtr lpData = Marshal.ReadIntPtr(lParam, ptrSz * 2);
                if (lpData != IntPtr.Zero && cbData > 0)
                {
                    string json = ReadUtf8Z(lpData);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        m.Result = new IntPtr(1);
                        HandleIpcCommand(json);
                        return;
                    }
                }
            }
            catch { }
        }
        base.WndProc(ref m);
    }

    // ---------------- Cross-Window / Cross-Process Tab Migration (Detach & Merge) ----------------

    public async System.Threading.Tasks.Task DetachTabToNewWindowAsync(TabItem tab, int screenX, int screenY)
    {
        if (tab == null || !_tabs.Contains(tab) || tab.IsClosing) return;

        // In-process true reparent (keeps live undo stack, notes, scroll & DOM — zero reload).
        // IMPORTANT UX: do NOT Show() the new form before importing — create it hidden (Opacity=0), reparent tab,
        // position it near cursor / source window, THEN show it in one clean frame (no blank white flash!).
        MainForm newForm = null;
        try
        {
            Point cursorScr = new Point(screenX, screenY);
            // If called from non-mouse context (screenX<=0), use source window position + small offset
            Rectangle srcBounds = RectangleToScreen(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
            Rectangle wa = Screen.FromRectangle(srcBounds).WorkingArea;

            newForm = new MainForm(_webDir, null);
            newForm._suppressInitialBlankTab = true;
            newForm._isTestIsolated = _isTestIsolated;
            newForm.StartPosition = FormStartPosition.Manual;

            int targetW = Math.Min(wa.Width, Math.Max(960, srcBounds.Width));
            int targetH = Math.Min(wa.Height, Math.Max(620, srcBounds.Height));
            newForm.Size = new Size(targetW, targetH);

            int nx, ny;
            if (screenX > -10000 && screenY > -10000 && IsPointOnAnyScreen(cursorScr))
            {
                // Place new window so mouse sits right over its tab strip (like Chrome tear-off!)
                nx = cursorScr.X - Math.Min(140, targetW / 4);
                ny = Math.Max(wa.Top, cursorScr.Y - _tabStrip.Height / 2 - 28);
            }
            else
            {
                nx = srcBounds.Left + 48;
                ny = srcBounds.Top + 36;
            }
            if (nx < wa.Left) nx = wa.Left + 12;
            if (nx + targetW > wa.Right) nx = Math.Max(wa.Left, wa.Right - targetW - 12);
            if (ny + targetH > wa.Bottom) ny = Math.Max(wa.Top, wa.Bottom - targetH - 12);
            newForm.Location = new Point(nx, ny);

            // Force native handle creation WITHOUT painting a visible blank frame
            newForm.Opacity = 0;
            newForm.Show();
            IntPtr handle = newForm.Handle;

            bool ok = await newForm.ImportLiveWebViewTabAsync(this, tab);
            if (ok)
            {
                newForm.Location = new Point(nx, ny);
                newForm.Size = new Size(targetW, targetH);
                newForm.Opacity = 1;
                newForm.Activate();
                try { Program.ShowWindow(newForm.Handle, 9); Program.SetForegroundWindow(newForm.Handle); } catch { }
                return;
            }
            else
            {
                try { newForm._forceClose = true; newForm.Close(); } catch { }
            }
        }
        catch
        {
            try { if (newForm != null && !newForm.IsDisposed) { newForm._forceClose = true; newForm.Close(); } } catch { }
        }

        // Fallback: cross-process adopt via JSON file (with current page & rule & path preserved)
        string adoptFile = await WriteAdoptJsonForTabAsync(tab);
        try
        {
            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            var psi = new ProcessStartInfo();
            psi.FileName = exePath;
            psi.UseShellExecute = false;
            psi.Arguments = "--new-window --adopt-json=\"" + adoptFile + "\"";
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            ShowInAppToast("拆出窗口失败：" + ex.Message);
            return;
        }
        await CloseTabImmediateAsync(tab);
    }

    private static bool IsPointOnAnyScreen(Point pt)
    {
        try
        {
            foreach (Screen sc in Screen.AllScreens) { if (sc.Bounds.Contains(pt)) return true; }
        }
        catch { }
        return false;
    }





    private System.Threading.Tasks.Task<Dictionary<string, object>> CallTabBridgeAsync(TabItem tab, string tool, Dictionary<string, object> args, int timeoutMs = 60000)
    {
        return System.Threading.Tasks.Task.Factory.StartNew(delegate
        {
            try
            {
                int port = tab.BridgeListenerPort;
                if (port <= 0) return new Dictionary<string, object> { { "ok", false }, { "error", "标签桥接端口未启动" } };
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("http://127.0.0.1:" + port + "/exec");
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                string payload = _json.Serialize(new Dictionary<string, object> { { "tool", tool }, { "args", args ?? new Dictionary<string, object>() }, { "expectedWindowId", tab.TabId } });
                byte[] bytes = Encoding.UTF8.GetBytes(payload);
                req.ContentLength = bytes.Length;
                using (var st = req.GetRequestStream()) st.Write(bytes, 0, bytes.Length);
                using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return _json.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
        });
    }

    private async System.Threading.Tasks.Task<string> WriteAdoptJsonForTabAsync(TabItem tab)
    {
        Dictionary<string, object> r = await CallTabBridgeAsync(tab, "__cwTransferExport", new Dictionary<string, object>(), 90000);
        string html = (r != null && r.ContainsKey("html")) ? Convert.ToString(r["html"]) : "";
        string savePath = (r != null && r.ContainsKey("filePath")) ? Convert.ToString(r["filePath"]) : "";
        string ruleVal = (r != null && r.ContainsKey("rule")) ? Convert.ToString(r["rule"]) : "auto";
        string sizeVal = (r != null && r.ContainsKey("size")) ? Convert.ToString(r["size"]) : "auto";
        int hereIdx = 0; bool compactVal = false;
        try { if (r != null && r.ContainsKey("here")) hereIdx = Convert.ToInt32(r["here"]); } catch { }
        try { if (r != null && r.ContainsKey("compact")) compactVal = Convert.ToBoolean(r["compact"]); } catch { }
        string fnTitle = (r != null && r.ContainsKey("filename")) ? Convert.ToString(r["filename"]) : (tab != null ? tab.Title : "untitled.html");

        string dir = Path.Combine(Path.GetTempPath(), "CW_TabTransfer");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "adopt_" + Guid.NewGuid().ToString("N") + ".json");
        var d = new Dictionary<string, object>();
        d["html"] = html ?? "";
        d["title"] = !string.IsNullOrEmpty(fnTitle) ? fnTitle : (tab != null ? tab.Title : "");
        d["filePath"] = savePath;
        d["tabId"] = tab != null ? tab.TabId : "";
        d["rule"] = ruleVal;
        d["here"] = hereIdx;
        d["size"] = sizeVal;
        d["compact"] = compactVal;
        File.WriteAllText(file, _json.Serialize(d), new UTF8Encoding(false));
        return file;
    }




    private async System.Threading.Tasks.Task<string> ExportTabHtmlWithNotesAsync(TabItem tab)
    {
        try
        {
            if (tab == null || tab.WebView == null || tab.WebView.CoreWebView2 == null) return "";
            string script = "(async function(){try{if(typeof finishText==='function')finishText(true);var h=(typeof toHTML==='function')?toHTML(model):'';if(window.__annoSyncOutput){try{h=window.__annoSyncOutput(h)}catch(e){}}return h||''}catch(e){return ''}})()";
            string raw = await tab.WebView.CoreWebView2.ExecuteScriptAsync(script);
            // Note: model body contains workbench non-visual JSON script stripped on load; __annoSyncOutput embeds pageNotes + __markup.
            return _json.Deserialize<string>(raw) ?? "";
        }
        catch { return ""; }
    }

    public void QueueAdoptJsonFile(string jsonFile)
    {
        _adoptJsonPathQueued = jsonFile;
    }

    public async System.Threading.Tasks.Task AdoptFromJsonFileAsync(string jsonFile)
    {
        try
        {
            if (!File.Exists(jsonFile)) return;
            string txt = File.ReadAllText(jsonFile, Encoding.UTF8);
            var d = _json.Deserialize<Dictionary<string, object>>(txt);
            string html = d != null && d.ContainsKey("html") ? Convert.ToString(d["html"]) : "";
            string filePath = d != null && d.ContainsKey("filePath") ? Convert.ToString(d["filePath"]) : "";
            string title = d != null && d.ContainsKey("title") ? Convert.ToString(d["title"]) : "untitled.html";
            string ruleVal = d != null && d.ContainsKey("rule") ? Convert.ToString(d["rule"]) : "auto";
            string sizeVal = d != null && d.ContainsKey("size") ? Convert.ToString(d["size"]) : "auto";
            int hereIdx = 0; bool compactVal = false;
            try { if (d.ContainsKey("here")) hereIdx = Convert.ToInt32(d["here"]); } catch { }
            try { if (d.ContainsKey("compact")) compactVal = Convert.ToBoolean(d["compact"]); } catch { }
            try { File.Delete(jsonFile); } catch { }
            if (string.IsNullOrWhiteSpace(html)) return;
            string keepTabId = d != null && d.ContainsKey("tabId") ? Convert.ToString(d["tabId"]) : "";
            await AdoptHtmlSeamlessAsync(html, title, filePath, ruleVal, hereIdx, sizeVal, compactVal, keepTabId);
        }
        catch (Exception ex) { }
    }

    // Seamless cross-process transfer: create hidden-tab, load HTML + restore view position in background, then switch once ready.
    public async System.Threading.Tasks.Task<TabItem> AdoptHtmlSeamlessAsync(string html, string title, string filePath, string ruleVal, int hereIdx, string sizeVal, bool compactVal, string keepTabId = null)
    {
        // Remember previous active tab so newly created tab doesn't flash mid-load
        TabItem prevActive = _activeTab;
        var suppressSwitchGuard = new Action<TabItem>(t => { });
        // Create new tab WebView2 without switching foreground away from current tab
        var tab = new TabItem();
        tab.HostForm = this;
        tab.TabId = string.IsNullOrEmpty(keepTabId) ? ("t" + (++_tabSerial) + "_" + Guid.NewGuid().ToString("N").Substring(0, 6)) : keepTabId;
        tab.Title = string.IsNullOrEmpty(title) ? "新标签页" : title;
        tab.InitialFile = string.IsNullOrEmpty(filePath) ? null : filePath;
        tab.WebView = new WebView2
        {
            DefaultBackgroundColor = Color.FromArgb(237, 241, 239),
            Dock = DockStyle.None,
            Visible = false,
            Bounds = new Rectangle(0, _tabStrip.Height, ClientSize.Width, Math.Max(100, ClientSize.Height - _tabStrip.Height))
        };
        Controls.Add(tab.WebView);
        _tabs.Add(tab);

        CoreWebView2Environment sharedEnv = await EnsureSharedEnvAsync();
        await tab.WebView.EnsureCoreWebView2Async(sharedEnv);
        ConfigureTabCore(tab);

        try { StartBridgeForTab(tab, 17863); } catch { }

        tab.WebView.CoreWebView2.Navigate("https://" + VirtualHost + "/app.html?v=" + Assembly.GetExecutingAssembly().GetName().Version.ToString());

        // Keep original active tab in front during load
        if (prevActive != null && _tabs.Contains(prevActive))
        {
            _activeTab = prevActive;
            prevActive.WebView.BringToFront();
        }
        for (int i = 0; i < 100 && !tab.BridgeReady; i++) await System.Threading.Tasks.Task.Delay(150);
        if (!tab.IsClosing && tab.WebView != null && tab.WebView.CoreWebView2 != null)
        {
            // Load HTML & restore view settings using restoreSnapshot (preserves rule, page index, size, compact, knownSavePath)
            var impArgs = new Dictionary<string, object>
            {
                { "html", html }, { "rule", ruleVal ?? "auto" }, { "here", hereIdx },
                { "size", sizeVal ?? "auto" }, { "compact", compactVal },
                { "filename", title ?? "untitled.html" }, { "filePath", filePath ?? "" }
            };
            var impR = await CallTabBridgeAsync(tab, "__cwTransferImport", impArgs, 120000);
            if (impR == null || !(impR.ContainsKey("ok") && impR["ok"] is bool && (bool)impR["ok"]))
            {
                string err = impR != null && impR.ContainsKey("error") ? Convert.ToString(impR["error"]) : "导入未返回成功";
            }
        }

        if (!tab.IsClosing)
        {
            tab.Title = string.IsNullOrWhiteSpace(title) ? "新标签页" : title;
            SwitchToTab(tab);
            NotifyTabHostIdentity(tab);
            WriteAllTabRegFiles();
            RedrawTabStrip();
            UpdateWindowTitleForActiveTab();

            // Close an untouched initial blank home tab (so adopting into a freshly spawned window doesn't leave '新标签页' clutter)
            foreach (var t in _tabs.ToArray())
            {
                if (!ReferenceEquals(t, tab) && string.IsNullOrEmpty(t.InitialFile) && t.Title == "新标签页")
                {
                    bool clean = await IsTabCleanAsync(t);
                    if (clean) await CloseTabImmediateAsync(t);
                }
            }
        }
        return tab;
    }



    private void HandleIpcCommand(string json)
    {
        try
        {
            var msg = _json.Deserialize<Dictionary<string, object>>(json);
            if (msg == null || !msg.ContainsKey("type")) return;
            string t = Convert.ToString(msg["type"]);
            if (t == "openInHost")
            {
                long hwnd = msg.ContainsKey("hwnd") ? Convert.ToInt64(msg["hwnd"]) : 0;
                // Only handle if target hwnd belongs to this form
                if (hwnd != 0 && hwnd != Handle.ToInt64()) return;
                string path = msg.ContainsKey("path") ? Convert.ToString(msg["path"]) : "";
                BeginInvoke(new Action(async delegate
                {
                    try
                    {
                        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                        Program.ShowWindow(Handle, 9);
                        Program.SetForegroundWindow(Handle);
                        Activate();
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                            await CreateAndShowNewTabAsync(path, null);
                        else
                            await CreateAndShowNewTabAsync(null, null);
                    }
                    catch { }
                }));
            }
            else if (t == "adoptInHost")
            {
                long hwnd = msg.ContainsKey("hwnd") ? Convert.ToInt64(msg["hwnd"]) : 0;
                if (hwnd != 0 && hwnd != Handle.ToInt64()) return;
                string jsonPath = msg.ContainsKey("jsonPath") ? Convert.ToString(msg["jsonPath"]) : "";
                BeginInvoke(new Action(async delegate
                {
                    try
                    {
                        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                        Program.ShowWindow(Handle, 9);
                        Program.SetForegroundWindow(Handle);
                        await AdoptFromJsonFileAsync(jsonPath);
                    }
                    catch { }
                }));
            }
        }
        catch { }
    }

    // Find ANY live MainForm across ALL processes (via IPC to its HWND) to merge into as a new tab
    private static bool TrySendTabToAnyLiveWindow(string htmlContent, string title, string filePath)
    {
        // Export HTML to adopt file and ask preferred window via WM_COPYDATA to adopt it
        string dir = Path.Combine(Path.GetTempPath(), "CW_TabTransfer");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "adopt_" + Guid.NewGuid().ToString("N") + ".json");
        var d = new Dictionary<string, object>();
        d["html"] = htmlContent ?? ""; d["title"] = title ?? ""; d["filePath"] = filePath ?? "";
        File.WriteAllText(file, _jsonStaticSerialize(d), new UTF8Encoding(false));

        IntPtr target = Program.FindAnyLiveWorkbenchWindow(IntPtr.Zero);
        if (target != IntPtr.Zero)
        {
            string cmd = "{\"type\":\"adoptInHost\",\"hwnd\":" + target.ToInt64() + ",\"jsonPath\":\"" + EscapeJsonStringStatic(file) + "\"}";
            return Program.SendIpcCommandToHost(target, cmd);
        }
        return false;
    }

    private static string _jsonStaticSerialize(Dictionary<string, object> d) { return new JavaScriptSerializer().Serialize(d); }
    private static string EscapeJsonStringStatic(string s) { if (s == null) return ""; return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n"); }

    // ---------------- Closing Tabs & Windows ----------------

    private async void RequestCloseTabAsync(TabItem tab)
    {
        if (tab == null || tab.IsClosing || !_tabs.Contains(tab)) return;
        bool dirty = await IsTabDirtyAsync(tab);
        if (dirty)
        {
            tab.TabExitPromptActive = true;
            SwitchToTab(tab);
            try
            {
                string js = "(function(){try{window.__cwExitPromptScope='tab';if(window.__showUnifiedExitDialog){window.__showUnifiedExitDialog();return 'ok'}}catch(e){}return 'no'})()";
                string res = await tab.WebView.CoreWebView2.ExecuteScriptAsync(js);
                if (res != null && res.Contains("ok")) return;
            }
            catch { }
            tab.TabExitPromptActive = false;
        }
        await CloseTabImmediateAsync(tab);
    }

    private void HandleTabExitDecision(TabItem tab, string action)
    {
        if (tab == null) return;
        tab.TabExitPromptActive = false;
        if (action == "cancel")
        {
            try { if (tab.WebView != null) tab.WebView.Focus(); } catch { }
            return;
        }
        // 'discard' (either 不保存退出 OR after 保存并退出 succeeded) -> close this tab immediately
        tab.DiscardApproved = true;
        CloseTabImmediateAsync(tab);
    }

    private bool _windowExitChecking = false;
    private async void BeginWindowExitCheckAsync()
    {
        if (_windowExitChecking) return;
        if (_exitApproved || _forceClose || IsDisposed) return;
        _windowExitChecking = true;
        try
        {
            foreach (var t in _tabs.ToArray())
            {
                if (t.IsClosing || t.DiscardApproved) continue;
                bool dirty = await IsTabDirtyAsync(t);
                if (!dirty) { t.DiscardApproved = true; continue; }
                // Dirty tab found -> show unified prompt inside THIS tab, bring it to front so user sees it
                SwitchToTab(t);
                t.WindowExitPromptActive = true;
                string js = "(function(){try{window.__cwExitPromptScope='window';if(window.__showUnifiedExitDialog){window.__showUnifiedExitDialog();return 'ok'}}catch(e){}return 'no'})()";
                string r = "no";
                try { r = await t.WebView.CoreWebView2.ExecuteScriptAsync(js); } catch { }
                _windowExitChecking = false;
                if (r == null || !r.Contains("ok"))
                {
                    // Fallback: mark clean? No - never silently discard. Try native fallback then.
                    ShowNativeStyledExitFallbackForTabs(t);
                }
                return;
            }
            // All tabs clean or explicitly discarded -> close window immediately
            _windowExitChecking = false;
            _exitApproved = true;
            _forceClose = true;
            Close();
        }
        catch
        {
            _windowExitChecking = false;
        }
    }

    private void HandleExitDecisionForWindowOrTab(TabItem tab, string action)
    {
        if (tab == null) return;
        tab.WindowExitPromptActive = false;
        if (action == "cancel")
        {
            try { if (tab.WebView != null) tab.WebView.Focus(); } catch { }
            return;
        }
        tab.DiscardApproved = true;
        BeginWindowExitCheckAsync();
    }

    private void ShowNativeStyledExitFallbackForTabs(TabItem tab)
    {
        var r = MessageBox.Show(this, "有标签页存在未保存修改，软件窗口未响应。是否放弃所有未保存修改并退出？", "退出课件工作台", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r == DialogResult.Yes) { _exitApproved = true; _forceClose = true; Close(); }
    }

    private async System.Threading.Tasks.Task<bool> IsTabDirtyAsync(TabItem tab)
    {
        try
        {
            if (tab.WebView == null || tab.WebView.CoreWebView2 == null) return false;
            string r = await tab.WebView.CoreWebView2.ExecuteScriptAsync("(function(){try{if(typeof window.__desktopIsDirty==='function')return !!window.__desktopIsDirty();if(typeof isDirty==='function')return !!isDirty()}catch(e){}return false})()");
            return r != null && r.Trim().ToLowerInvariant() == "true";
        }
        catch { return false; }
    }

    private async System.Threading.Tasks.Task<bool> IsTabCleanAsync(TabItem tab)
    {
        return !(await IsTabDirtyAsync(tab));
    }

    public async System.Threading.Tasks.Task CloseTabImmediateAsync(TabItem tab)
    {
        if (tab == null || !_tabs.Contains(tab)) return;
        tab.IsClosing = true;
        StopBridgeForTab(tab);
        _tabs.Remove(tab);
        try
        {
            Controls.Remove(tab.WebView);
            if (tab.WebView != null) { tab.WebView.Dispose(); }
        }
        catch { }

        if (_tabs.Count == 0)
        {
            // Last tab closed -> close this window (browser behavior)
            _exitApproved = true;
            _forceClose = true;
            try { Close(); } catch { }
            return;
        }

        if (ReferenceEquals(_activeTab, tab) || _activeTab == null || !_tabs.Contains(_activeTab))
        {
            SwitchToTab(_tabs[_tabs.Count - 1]);
        }
        WriteAllTabRegFiles();
        RedrawTabStrip();
        UpdateWindowTitleForActiveTab();
        await System.Threading.Tasks.Task.Delay(1);
    }

    private void NotifyTabHostIdentity(TabItem tab)
    {
        try
        {
            if (tab == null || tab.WebView == null || tab.WebView.CoreWebView2 == null) return;
            string js = "window.__cwTabId=" + _json.Serialize(tab.TabId) + ";window.__cwWindowNum=" + _winNum + ";try{if(window.__multiWindowApi&&window.__multiWindowApi.refreshBadge)window.__multiWindowApi.refreshBadge()}catch(e){}";
            tab.WebView.CoreWebView2.ExecuteScriptAsync(js);
        }
        catch { }
    }

    private void OnWebMessageReceivedForTab(TabItem tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (tab == null || tab.IsClosing) return;
        string raw = e.WebMessageAsJson;
        MainForm host = tab.HostForm != null ? tab.HostForm : this;
        host.OnWebMessageReceivedCore(tab, raw);
    }

    private async void OnWebMessageReceivedCore(TabItem tab, string raw)
    {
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
        if (msg.ContainsKey("reqId"))
        {
            string rId = Convert.ToString(msg["reqId"]);
            if (!string.IsNullOrEmpty(rId)) lock (_replyTargets) _replyTargets[rId] = tab;
        }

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
                string capJson = await CaptureEvidenceShotAsyncForTab(tab, outPath, boxesJson, cropX, cropY, cropW, cropH);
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
                string suggested = msg.ContainsKey("name") ? Convert.ToString(msg["name"]) : "output.html";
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
                tab.BridgeReady = true;
                if (ReferenceEquals(tab, _activeTab)) _webBridgeReady = true;
                FlushPendingOpenForTab(tab);
                NotifyTabHostIdentity(tab);
                WriteAllTabRegFiles();
            }
            else if (type == "saveReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string suggested = msg.ContainsKey("name") ? Convert.ToString(msg["name"]) : "untitled.html";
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
            else if (type == "mcpCaptureWindowReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                try
                {
                    MainForm hfCap = (tab != null && tab.HostForm != null) ? tab.HostForm : this;
                    // Make sure target tab is visible in its window for window screenshot
                    if (tab != null && !ReferenceEquals(hfCap._activeTab, tab)) hfCap.SwitchToTab(tab);
                    string b64Win = await CaptureNativeWindowBase64Async(hfCap.Handle);
                    SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", true }, { "base64", b64Win } }));
                }
                catch (Exception ex) { SendReply(reqId, _json.Serialize(new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } })); }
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
                    string b64 = await CaptureScreenshotBase64AsyncForTab(tab, cx, cy, cw, ch, fullWin);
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
                    string htmlNew = msg.ContainsKey("html") ? Convert.ToString(msg["html"]) : "";
                    string titleNew = msg.ContainsKey("title") ? Convert.ToString(msg["title"]) : "";
                    // Create independent window IN THE SAME PROCESS (like Chrome Ctrl+N):
                    // -> instant window creation (shares Chromium env), zero-reload tab moves between windows, full OLE drag support!
                    var nf = new MainForm(_webDir, (!string.IsNullOrEmpty(openPath) && File.Exists(openPath)) ? Path.GetFullPath(openPath) : null);
                    nf._isTestIsolated = _isTestIsolated;
                    // Cascade slightly offset from current window so user sees both panels
                    Rectangle srcRect = RectangleToScreen(new Rectangle(0, 0, Width, Height));
                    Rectangle wa = Screen.FromRectangle(srcRect).WorkingArea;
                    int nx = srcRect.Left + 56, ny = srcRect.Top + 44;
                    if (nx + nf.Width > wa.Right) nx = Math.Max(wa.Left, wa.Right - nf.Width - 24);
                    if (ny + nf.Height > wa.Bottom) ny = Math.Max(wa.Top, wa.Bottom - nf.Height - 24);
                    if (nx < wa.Left) nx = wa.Left + 16;
                    if (ny < wa.Top) ny = wa.Top + 16;
                    nf.StartPosition = FormStartPosition.Manual;
                    nf.Location = new Point(nx, ny);
                    if (!string.IsNullOrWhiteSpace(htmlNew))
                        nf._suppressInitialBlankTab = true;
                    nf.Show();
                    if (!string.IsNullOrWhiteSpace(htmlNew))
                    {
                        string nm = string.IsNullOrEmpty(titleNew) ? "untitled.html" : titleNew;
                        nf.BeginInvoke(new Action(delegate
                        {
                            var _t = nf.AdoptHtmlSeamlessAsync(htmlNew, nm, "", "auto", 0, "auto", false);
                        }));
                    }
                    nf.Activate();
                    SendReply(reqId, "{\"ok\":true,\"sameProcess\":true}");
                }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "createTabReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string openPath = msg.ContainsKey("filePath") ? Convert.ToString(msg["filePath"]) : "";
                var nt = await CreateAndShowNewTabAsync(openPath, null);
                SendReply(reqId, "{\"ok\":true,\"tabId\":\"" + EscapeJsonString(nt.TabId) + "\"}");
            }
            else if (type == "openInNewTabReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string openPath = msg.ContainsKey("filePath") ? Convert.ToString(msg["filePath"]) : "";
                string htmlC = msg.ContainsKey("content") ? Convert.ToString(msg["content"]) : null;
                TabItem nt;
                if (htmlC != null) nt = await CreateAndShowNewTabAsync(openPath, htmlC);
                else nt = await CreateAndShowNewTabAsync(openPath, null);
                SendReply(reqId, "{\"ok\":true,\"tabId\":\"" + EscapeJsonString(nt.TabId) + "\"}");
            }
            else if (type == "detachTabReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string tid = msg.ContainsKey("tabId") ? Convert.ToString(msg["tabId"]) : "";
                TabItem targetT = FindTabById(tid) ?? tab;
                SendReply(reqId, "{\"ok\":true}");
                DetachTabToNewWindowAsync(targetT, 160, 120);
            }
            else if (type == "mergeFromWindowReq")
            {
                // Merge all tabs from another window (same process reparent OR cross-process adopt json)
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                int targetWinNum = msg.ContainsKey("winNum") ? Convert.ToInt32(msg["winNum"]) : 0;
                int merged = await MergeWindowIntoThisWindowAsync(targetWinNum);
                SendReply(reqId, "{\"ok\":true,\"merged\":" + merged + "}");
            }
            else if (type == "forceCloseSelfTabReq")
            {
                CloseTabImmediateAsync(tab);
            }
            else if (type == "closeTabReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string tid = msg.ContainsKey("tabId") ? Convert.ToString(msg["tabId"]) : "";
                TabItem targetT = FindTabById(tid) ?? tab;
                SendReply(reqId, "{\"ok\":true}");
                RequestCloseTabAsync(targetT);
            }
            else if (type == "switchTabReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string tid = msg.ContainsKey("tabId") ? Convert.ToString(msg["tabId"]) : "";
                int idxNum = msg.ContainsKey("index") ? Convert.ToInt32(msg["index"]) : -1;
                if (!string.IsNullOrEmpty(tid)) { var tSw = FindTabById(tid); if (tSw != null) SwitchToTab(tSw); }
                else if (idxNum >= 0) ActivateTabByIndex(idxNum);
                else if (msg.ContainsKey("relative")) CycleTabs(Convert.ToInt32(msg["relative"]));
                SendReply(reqId, "{\"ok\":true}");
            }
            else if (type == "renameTabReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string tid = msg.ContainsKey("tabId") ? Convert.ToString(msg["tabId"]) : "";
                string newName = msg.ContainsKey("newName") ? Convert.ToString(msg["newName"]) : "";
                TabItem rt = !string.IsNullOrEmpty(tid) ? FindTabById(tid) : tab;
                if (rt != null) SetTabCustomTitle(rt, newName);
                SendReply(reqId, "{\"ok\":true,\"customTitle\":\"" + EscapeJsonString(rt != null ? (rt.CustomTitle ?? "") : "") + "\"}");
            }
            else if (type == "moveTabToWindowReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string tid = msg.ContainsKey("tabId") ? Convert.ToString(msg["tabId"]) : "";
                int toWn = msg.ContainsKey("targetWinNum") ? Convert.ToInt32(msg["targetWinNum"]) : 0;
                TabItem tabMove = !string.IsNullOrEmpty(tid) ? FindTabById(tid) : null;
                if (tabMove == null && string.IsNullOrEmpty(tid)) tabMove = tab;

                bool okM = false;
                if (tabMove != null)
                {
                    MainForm targetFormDirect = null;
                    foreach (var f in LiveForms.Snapshot()) { if (f.WinNum == toWn) { targetFormDirect = f; break; } }
                    if (targetFormDirect != null)
                    {
                        MainForm srcF = tabMove.HostForm != null ? tabMove.HostForm : this;
                        if (ReferenceEquals(srcF, targetFormDirect)) okM = true;
                        else okM = await targetFormDirect.ImportLiveWebViewTabAsync(srcF, tabMove);
                    }
                    else
                    {
                        // Target is another process's window: cross-process transfer preserving tabId
                        Dictionary<string, object> wtObj = new Dictionary<string, object> { { "winNum", toWn }, { "sameProcess", false } };
                        MainForm srcHost = tabMove.HostForm != null ? tabMove.HostForm : this;
                        string jsonFile = await srcHost.WriteAdoptJsonForTabAsync(tabMove);
                        string hwndStr = srcHost.FindMainWindowHwndForTabInRegistry(wtObj);
                        if (!string.IsNullOrEmpty(hwndStr))
                        {
                            string cmd = "{\"type\":\"adoptInHost\",\"hwnd\":" + hwndStr + ",\"jsonPath\":\"" + EscapeJsonStringStatic(jsonFile) + "\"}";
                            if (Program.SendIpcCommandToHost(new IntPtr(long.Parse(hwndStr)), cmd))
                            {
                                // Close source tab after target has started loading (target uses keepTabId and pid-guard protects its new reg file)
                                await srcHost.CloseTabImmediateAsync(tabMove);
                                okM = true;
                            }
                        }
                    }
                }
                SendReply(reqId, "{\"ok\":" + (okM ? "true" : "false") + "}");
            }
            else if (type == "mergeWindowIntoMeReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                int fromWinNum = msg.ContainsKey("fromWinNum") ? Convert.ToInt32(msg["fromWinNum"]) : 0;
                long fromHwnd = msg.ContainsKey("fromHwnd") ? Convert.ToInt64(msg["fromHwnd"]) : 0;
                int cnt = await MergeWindowIntoThisWindowAsync(fromWinNum, fromHwnd);
                SendReply(reqId, "{\"ok\":true,\"merged\":" + cnt + "}");
            }
            else if (type == "mergeIntoHostWindowReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                int targetWinNum = msg.ContainsKey("targetWinNum") ? Convert.ToInt32(msg["targetWinNum"]) : 0;
                long targetHwnd = msg.ContainsKey("targetHwnd") ? Convert.ToInt64(msg["targetHwnd"]) : 0;
                MainForm targetF = LiveForms.Snapshot().FirstOrDefault(x => (targetWinNum > 0 && x.WinNum == targetWinNum) || (targetHwnd != 0 && x.Handle.ToInt64() == targetHwnd));
                if (targetF != null && !ReferenceEquals(targetF, this))
                {
                    int mergedIn = await targetF.MergeWindowIntoThisWindowAsync(_winNum);
                    SendReply(reqId, "{\"ok\":true,\"merged\":" + mergedIn + "}");
                }
                else
                {
                    SendReply(reqId, "{\"ok\":false,\"error\":\"未找到目标窗口（可能不在同一进程或已关闭），请使用窗口间的合并选择对话框\"}");
                }
            }
            else if (type == "listLiveWindowsReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                SendReply(reqId, ListLiveWindowsForFrontendJson());
            }
            else if (type == "activateWindowReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                try
                {
                    TabItem targetTab = msg.ContainsKey("tabId") ? FindTabById(Convert.ToString(msg["tabId"])) : tab;
                    MainForm hostF = (targetTab != null && targetTab.HostForm != null) ? targetTab.HostForm : this;
                    if (targetTab != null && !ReferenceEquals(hostF._activeTab, targetTab)) hostF.SwitchToTab(targetTab);
                    if (hostF.WindowState == FormWindowState.Minimized) hostF.WindowState = FormWindowState.Normal;
                    Program.ShowWindow(hostF.Handle, 9);
                    Program.SetForegroundWindow(hostF.Handle);
                    hostF.Activate();
                    SendReply(reqId, "{\"ok\":true}");
                }
                catch (Exception ex) { SendReply(reqId, "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}"); }
            }
            else if (type == "getWindowIdentityReq")
            {
                string reqId = msg.ContainsKey("reqId") ? Convert.ToString(msg["reqId"]) : "";
                string sn = Convert.ToString(_winNum);
                int bport = tab.BridgeListenerPort > 0 ? tab.BridgeListenerPort : BridgePort;
                var idObj = new Dictionary<string, object>();
                idObj["ok"] = true; idObj["windowId"] = tab.TabId; idObj["tabId"] = tab.TabId; idObj["hostWinId"] = _winNumId;
                idObj["winNum"] = _winNum; idObj["windowNum"] = sn; idObj["shortTag"] = "窗口 " + _winNum;
                idObj["port"] = bport; idObj["pid"] = Process.GetCurrentProcess().Id;
                SendReply(reqId, _json.Serialize(idObj));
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
                string scope = msg.ContainsKey("scope") ? Convert.ToString(msg["scope"]) : "";
                bool isTabPrompt = (scope == "tab") || tab.TabExitPromptActive;
                if (isTabPrompt) HandleTabExitDecision(tab, action);
                else HandleExitDecisionForWindowOrTab(tab, action);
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
                _watchTab = tab;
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
                bool ok = StartBridgeForTab(tab, port);
                if (!string.IsNullOrEmpty(reqId)) SendReply(reqId, "{\"ok\":" + (ok ? "true" : "false") + ",\"port\":" + tab.BridgeListenerPort + "}");
            }
            else if (type == "mcpBridgeStop")
            {
                StopBridgeForTab(tab);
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

    private readonly Dictionary<string, TabItem> _replyTargets = new Dictionary<string, TabItem>();
    private readonly Dictionary<TabItem, bool> _closingTabsInProgress = new Dictionary<TabItem, bool>();

    private void SendReply(string reqId, string payloadJson)
    {
        try
        {
            TabItem target = null;
            lock (_replyTargets)
            {
                if (!string.IsNullOrEmpty(reqId) && _replyTargets.TryGetValue(reqId, out target))
                {
                    _replyTargets.Remove(reqId);
                }
            }
            CoreWebView2 core = target != null && target.WebView != null ? target.WebView.CoreWebView2
                : (_activeTab != null && _activeTab.WebView != null ? _activeTab.WebView.CoreWebView2 : null);
            if (core != null)
            {
                string envelope = "{\"__cwReply\":\"" + EscapeJsonString(reqId) + "\",\"payload\":" + (string.IsNullOrEmpty(payloadJson) ? "\"\"" : payloadJson) + "}";
                core.PostWebMessageAsString(envelope);
            }
        }
        catch { }
    }

    private TabItem FindTabById(string tid)
    {
        if (string.IsNullOrEmpty(tid)) return null;
        foreach (var t in _tabs) { if (string.Equals(t.TabId, tid, StringComparison.Ordinal) && !t.IsClosing) return t; }
        // Also search across all MainForms in this process (tabs can be addressed from any window)
        foreach (var f in LiveForms.Snapshot())
        {
            if (ReferenceEquals(f, this)) continue;
            foreach (var t in f._tabs) { if (string.Equals(t.TabId, tid, StringComparison.Ordinal) && !t.IsClosing) return t; }
        }
        return null;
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
                suggested = kind == "project" ? "untitled_courseware.html" : "edited.html";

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

    private async System.Threading.Tasks.Task<string> CaptureEvidenceShotAsyncForTab(TabItem captureTab, string outPath, string boxesJson, double cropX, double cropY, double cropW, double cropH)
    {
        var res = new Dictionary<string, object>();
        try
        {
            CoreWebView2 core = captureTab != null && captureTab.WebView != null ? captureTab.WebView.CoreWebView2 : null;
            if (core == null) { res["ok"] = false; res["error"] = "浏览器内核未就绪"; return _json.Serialize(res); }
            using (var ms = new MemoryStream())
            {
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                ms.Position = 0;
                using (var fullImg = Image.FromStream(ms))
                using (var bmp = new Bitmap(fullImg))
                {
                    // CapturePreview pixels correspond to logical CSS pixels scaled by rasterization scale (bounds).
                    double vpW = Math.Max(1.0, captureTab.WebView.Bounds.Width), vpH = Math.Max(1.0, _webView.Bounds.Height);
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
            if (string.IsNullOrEmpty(suggestedName)) suggestedName = "clean_export.html";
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

    // ---------- Per-Tab Local MCP Bridge (127.0.0.1 only, strict per-tab identity & routing) ----------

    public bool StartBridgeForTab(TabItem tab, int preferredPort)
    {
        if (tab == null || tab.IsClosing) return false;
        if (tab.BridgeListenerRunning) return true;
        int basePort = 17863;
        int[] ports = new int[80];
        for (int i = 0; i < 80; i++) ports[i] = basePort + ((preferredPort - basePort + i) % 80);

        foreach (int p in ports)
        {
            try
            {
                var l = new System.Net.HttpListener();
                l.Prefixes.Add("http://127.0.0.1:" + p + "/");
                l.Start();
                tab.BridgeListener = l;
                tab.BridgeListenerRunning = true;
                tab.BridgeListenerPort = p;
                if (!_bridgeRunning) { _bridgeRunning = true; BridgePort = p; }

                // Legacy bridge_port.txt only first live tab
                try
                {
                    string legacyPortFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "bridge_port.txt");
                    if (!File.Exists(legacyPortFile)) File.WriteAllText(legacyPortFile, p.ToString(), new UTF8Encoding(false));
                }
                catch { }

                WriteTabRegFile(tab);
                System.Threading.Tasks.Task.Run(new System.Action(delegate { TabAcceptLoop(tab); }));
                return true;
            }
            catch { continue; }
        }
        return false;
    }

    public void StopBridgeForTab(TabItem tab)
    {
        if (tab == null) return;
        tab.BridgeListenerRunning = false;
        DeleteTabRegFile(tab);
        try { if (tab.BridgeListener != null) { tab.BridgeListener.Stop(); tab.BridgeListener.Close(); } } catch { }
        tab.BridgeListener = null;
        tab.BridgeListenerPort = 0;
    }

    public void DeleteTabRegFile(TabItem tab)
    {
        try
        {
            string rf = TabRegFilePathFor(tab);
            if (!string.IsNullOrEmpty(rf) && File.Exists(rf))
            {
                // Only delete if this registry entry still belongs to THIS process (avoid deleting a newly adopted process's file after cross-process handoff)
                string txt = File.ReadAllText(rf, Encoding.UTF8);
                int myPid = Process.GetCurrentProcess().Id;
                if (txt.Contains("\"pid\":" + myPid + ",") || txt.Contains("\"pid\":" + myPid + "}"))
                    File.Delete(rf);
            }
        }
        catch { }
        tab.RegFilePath = "";
    }

    private string TabRegFilePathFor(TabItem tab)
    {
        string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
        return Path.Combine(portsDir, tab.TabId + ".json");
    }

    private void WriteTabRegFile(TabItem tab)
    {
        if (tab == null || !tab.BridgeListenerRunning || tab.BridgeListenerPort <= 0 || tab.IsClosing) return;
        try
        {
            string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
            if (!Directory.Exists(portsDir)) Directory.CreateDirectory(portsDir);
            string file = TabRegFilePathFor(tab);
            tab.RegFilePath = file;
            string t = GetTabDisplayTitle(tab);
            string tabDisp = (string.IsNullOrEmpty(t) || t == "新标签页") ? "新标签页" : t;
            MainForm hf = tab.HostForm != null ? tab.HostForm : this;
            string title = (string.IsNullOrEmpty(t) || t == "新标签页") ? ("课件工作台 [窗口 " + hf._winNum + "]") : (t + " - 课件工作台 [窗口 " + hf._winNum + "]");
            var d = new Dictionary<string, object>();
            d["windowId"] = tab.TabId;       // Per-TAB unique identity (MCP binds to a specific tab!)
            d["tabId"] = tab.TabId;
            d["hostWinId"] = _winNumId;
            d["winNum"] = hf._winNum;
            d["windowNum"] = hf._winNum.ToString();
            d["tabIndex"] = hf._tabs.IndexOf(tab) + 1;
            d["tabCount"] = hf._tabs.Count;
            d["isActiveTab"] = ReferenceEquals(tab, hf._activeTab);
            d["shortTag"] = "窗口 " + hf._winNum;
            d["tabLabel"] = "窗口 " + hf._winNum + "·标签 " + (hf._tabs.IndexOf(tab) + 1);
            d["pid"] = Process.GetCurrentProcess().Id;
            d["port"] = tab.BridgeListenerPort;
            d["title"] = title;
            d["fileName"] = tabDisp;
            d["customTitle"] = tab.CustomTitle ?? "";
            d["updatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string tmp = file + ".tmp_" + Guid.NewGuid().ToString("N").Substring(0, 4);
            File.WriteAllText(tmp, _json.Serialize(d), new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }
        catch { }
    }

    private void WriteAllTabRegFiles()
    {
        foreach (var t in _tabs.ToArray()) { try { WriteTabRegFile(t); } catch { } }
    }

    private void WriteWindowRegFile()
    {
        WriteAllTabRegFiles();
    }

    public bool StartLocalBridge(int preferredPort)
    {
        if (_activeTab != null) return StartBridgeForTab(_activeTab, preferredPort);
        return _bridgeRunning;
    }

    public void StopLocalBridge()
    {
        foreach (var t in _tabs.ToArray()) StopBridgeForTab(t);
        _bridgeRunning = false;
    }

    private void TabAcceptLoop(TabItem tab)
    {
        while (tab.BridgeListenerRunning && tab.BridgeListener != null)
        {
            System.Net.HttpListenerContext ctx;
            try { ctx = tab.BridgeListener.GetContext(); }
            catch { break; }
            MainForm hf = tab.HostForm != null ? tab.HostForm : this;
            System.Threading.Tasks.Task.Run(delegate { return hf.HandleBridgeRequestForTabAsync(tab, ctx); });
        }
    }



    private System.Net.HttpListenerContext awaitGetContextSync(System.Net.HttpListener l)
    {
        return l.GetContext();
    }

    private async System.Threading.Tasks.Task HandleBridgeRequestForTabAsync(TabItem tab, System.Net.HttpListenerContext ctx)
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
                var h = new Dictionary<string, object>();
                h["ok"] = true; h["app"] = "课件工作台"; h["bridge"] = true;
                h["port"] = tab.BridgeListenerPort;
                h["windowId"] = tab.TabId;   // Tab identity as windowId for MCP binding
                h["tabId"] = tab.TabId;
                h["winNum"] = _winNum;
                h["hostWinId"] = _winNumId;
                MainForm hostForHealth = tab.HostForm != null ? tab.HostForm : this; h["isActiveTab"] = ReferenceEquals(tab, hostForHealth._activeTab);
                h["pid"] = Process.GetCurrentProcess().Id;
                h["title"] = GetTabDisplayTitle(tab);
                responseJson = _json.Serialize(h);
            }
            else if (path == "exec")
            {
                var req = _json.Deserialize<Dictionary<string, object>>(body);
                string tool = req.ContainsKey("tool") ? Convert.ToString(req["tool"]) : "";
                string argsJson = req.ContainsKey("args") ? _json.Serialize(req["args"]) : "{}";
                string expectedWinId = req.ContainsKey("expectedWindowId") ? Convert.ToString(req["expectedWindowId"]) : "";

                // STRICT: target must be THIS tab (never another tab of the same window, never a closed tab)
                MainForm hostF = tab.HostForm != null ? tab.HostForm : this;
                if (tab.IsClosing || !hostF._tabs.Contains(tab))
                {
                    responseJson = "{\"ok\":false,\"targetWindowClosed\":true,\"error\":\"目标标签页已被关闭，已拒绝执行以保护其他标签页。\"}";
                    WriteHttpResponse(ctx, responseJson);
                    return;
                }
                if (!string.IsNullOrEmpty(expectedWinId) && !string.Equals(expectedWinId, tab.TabId, StringComparison.Ordinal))
                {
                    responseJson = "{\"ok\":false,\"windowMismatch\":true,\"actualWindowId\":\"" + EscapeJsonString(tab.TabId) + "\",\"expectedWindowId\":\"" + EscapeJsonString(expectedWinId) + "\",\"error\":\"请求指定的目标标签与当前标签不一致，已拒绝执行以防误改。\"}";
                    WriteHttpResponse(ctx, responseJson);
                    return;
                }
                if (string.Equals(tool, "__exportForMerge", StringComparison.Ordinal))
                {
                    string htmlOut = await hostF.ExportTabHtmlWithNotesAsync(tab);
                    string fpOut = "";
                    try
                    {
                        string r = await tab.WebView.CoreWebView2.ExecuteScriptAsync("String(typeof knownSavePath!=='undefined'?knownSavePath:'')");
                        fpOut = hostF._json.Deserialize<string>(r) ?? "";
                    }
                    catch { }
                    var eo = new Dictionary<string, object> { { "ok", true }, { "html", htmlOut }, { "filePath", fpOut }, { "title", tab.Title } };
                    WriteHttpResponse(ctx, hostF._json.Serialize(eo));
                    return;
                }
                if (string.Equals(tool, "__closeAfterMerge", StringComparison.Ordinal))
                {
                    MainForm hf2 = tab.HostForm != null ? tab.HostForm : this;
                    WriteHttpResponse(ctx, "{\"ok\":true}");
                    hf2.BeginInvoke(new Action(delegate { var __ = hf2.CloseTabImmediateAsync(tab); }));
                    return;
                }

                if (string.IsNullOrEmpty(argsJson)) argsJson = "{}";

                string callId = "mc" + Guid.NewGuid().ToString("N").Substring(0, 12);
                var tcs = new System.Threading.Tasks.TaskCompletionSource<string>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_mcpCallsLock) { _pendingMcpCalls[callId] = tcs; }

                // If tool activates window or explicitly brings tab to front, switch to that tab first
                if (string.Equals(tool, "activate_window", StringComparison.OrdinalIgnoreCase) || string.Equals(tool, "activate_target_window", StringComparison.OrdinalIgnoreCase))
                {
                    hostF.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            hostF.SwitchToTab(tab);
                            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                            Program.ShowWindow(Handle, 9);
                            Program.SetForegroundWindow(Handle);
                            Activate();
                        }
                        catch { }
                    }));
                }

                hostF.BeginInvoke(new Action(delegate
                {
                    try
                    {
                        CoreWebView2 core = (tab != null && !tab.IsClosing && tab.WebView != null) ? tab.WebView.CoreWebView2 : null;
                        if (core == null)
                        {
                            lock (_mcpCallsLock) { _pendingMcpCalls.Remove(callId); }
                            tcs.TrySetResult("{\"ok\":false,\"targetWindowClosed\":true,\"error\":\"目标标签页已关闭，未执行任何操作\"}");
                            return;
                        }
                        string cmd = "{\"action\":\"mcpExec\",\"callId\":\"" + callId + "\",\"tool\":\"" + EscapeJsonString(tool) + "\",\"args\":" + argsJson + "}";
                        core.PostWebMessageAsString(cmd);
                    }
                    catch (Exception ex)
                    {
                        lock (_mcpCallsLock) { _pendingMcpCalls.Remove(callId); }
                        tcs.TrySetResult("{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}");
                    }
                }));

                var completed = await System.Threading.Tasks.Task.WhenAny(tcs.Task, System.Threading.Tasks.Task.Delay(120000));
                if (completed == tcs.Task)
                {
                    responseJson = await tcs.Task;
                    try { WriteTabRegFile(tab); } catch { }
                }
                else
                {
                    lock (_mcpCallsLock) { _pendingMcpCalls.Remove(callId); }
                    responseJson = "{\"ok\":false,\"error\":\"目标标签页响应超时（可能正在弹窗或被阻塞）\"}";
                }
            }
        }
        catch (Exception ex)
        {
            responseJson = "{\"ok\":false,\"error\":\"" + EscapeJsonString(ex.Message) + "\"}";
        }

        WriteHttpResponse(ctx, responseJson);
    }

    private static async void WriteHttpResponse(System.Net.HttpListenerContext ctx, string responseJson)
    {
        try
        {
            byte[] buf = Encoding.UTF8.GetBytes(responseJson ?? "{}");
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers.Add("Access-Control-Allow-Origin", "*");
            ctx.Response.ContentLength64 = buf.Length;
            await ctx.Response.OutputStream.WriteAsync(buf, 0, buf.Length);
            ctx.Response.Close();
        }
        catch { }
    }

    private string ListLiveWindowsForFrontendJson()
    {
        WriteAllTabRegFiles();
        var items = new List<Dictionary<string, object>>();
        // Sibling MainForms in THIS process can be merged instantly via reparent (zero state loss)
        var sameProcForms = LiveForms.Snapshot();
        foreach (var f in sameProcForms)
        {
            if (ReferenceEquals(f, this)) continue;
            try { items.Add(new Dictionary<string, object> { { "winNum", f.WinNum }, { "pid", Process.GetCurrentProcess().Id }, { "title", f.Text }, { "sameProcess", true } }); } catch { }
        }
        // Other processes' windows via registry
        try
        {
            string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
            var byWinNum = new Dictionary<int, string>();
            foreach (string fp in Directory.GetFiles(portsDir, "*.json"))
            {
                try
                {
                    var d = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                    if (d == null || !d.ContainsKey("winNum")) continue;
                    int wn = Convert.ToInt32(d["winNum"]);
                    if (wn == _winNum) continue;
                    int pid = d.ContainsKey("pid") ? Convert.ToInt32(d["pid"]) : 0;
                    bool alive = false;
                    try { var pr = Process.GetProcessById(pid); alive = !pr.HasExited; } catch { }
                    if (!alive) continue;
                    if (!byWinNum.ContainsKey(wn)) byWinNum[wn] = Convert.ToString(d.ContainsKey("title") ? d["title"] : ("窗口 " + wn));
                }
                catch { }
            }
            foreach (var kv in byWinNum)
            {
                items.Add(new Dictionary<string, object> { { "winNum", kv.Key }, { "title", kv.Value }, { "sameProcess", false } });
            }
        }
        catch { }
        return _json.Serialize(new Dictionary<string, object> { { "ok", true }, { "windows", items }, { "selfWinNum", _winNum } });
    }

    // Merge another window's tabs into THIS window as tabs.
    private async System.Threading.Tasks.Task<int> MergeWindowIntoThisWindowAsync(int targetWinNum, long fromHwnd = 0)
    {
        int merged = 0;
        // 1) Same-process windows -> TRUE WebView2 control reparent (keeps live DOM, notes, undo stack!)
        var forms = LiveForms.Snapshot();
        foreach (var f in forms)
        {
            if (ReferenceEquals(f, this)) continue;
            if (fromHwnd != 0 && f.Handle.ToInt64() != fromHwnd && f.WinNum != targetWinNum) continue;
            if (fromHwnd == 0 && f.WinNum != targetWinNum) continue;
            var srcTabs = f.GetTabSnapshot();
            foreach (var st in srcTabs)
            {
                var moved = await f.AdoptExistingTabIntoThisAsync(st, this);
                if (moved) merged++;
            }
            if (merged > 0) return merged;
        }

        // 2) Cross-process window -> read its tabs via registry (ports) and pull HTML + notes from each tab via bridge /exec
        // To keep implementation safe & simple, ask the target process's active window to hand its tabs via temporary adopt JSON files.
        string portsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mcp", "ports");
        var regFiles = new List<string>();
        foreach (string fp in Directory.GetFiles(portsDir, "*.json"))
        {
            try
            {
                var d = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                if (d != null && Convert.ToInt32(d.ContainsKey("winNum") ? d["winNum"] : 0) == targetWinNum && Convert.ToInt32(d.ContainsKey("port") ? d["port"] : 0) > 0)
                    regFiles.Add(fp);
            }
            catch { }
        }
        foreach (string fp in regFiles)
        {
            try
            {
                var d = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(fp, Encoding.UTF8));
                int port = Convert.ToInt32(d["port"]);
                string wid = Convert.ToString(d["windowId"]);
                string title = Convert.ToString(d["fileName"]);
                var reqBody = _json.Serialize(new Dictionary<string, object>
                {
                    { "tool", "__exportForMerge" },
                    { "args", new Dictionary<string, object>() },
                    { "expectedWindowId", wid }
                });
                string respJson = await HttpPostLocalSync(port, "/exec", reqBody, 15000);
                var resp = _json.Deserialize<Dictionary<string, object>>(respJson);
                string html = (resp != null && resp.ContainsKey("html")) ? Convert.ToString(resp["html"]) : "";
                string fpath = (resp != null && resp.ContainsKey("filePath")) ? Convert.ToString(resp["filePath"]) : "";
                if (!string.IsNullOrWhiteSpace(html))
                {
                    var nt = await CreateAndShowNewTabAsync(null, html);
                    if (nt != null && nt.WebView != null)
                    {
                        nt.Title = title;
                        for (int w = 0; w < 30 && !nt.BridgeReady; w++) await System.Threading.Tasks.Task.Delay(200);
                        string setJs = "try{knownSavePath=" + _json.Serialize(fpath ?? "") + ";filename=" + _json.Serialize(title ?? "untitled.html") + ";$('filename').textContent=filename;update()}catch(e){}";
                        await nt.WebView.CoreWebView2.ExecuteScriptAsync(setJs);
                    }
                    // Ask source tab to close itself silently now that it moved (dispatch postMessage to its tab by bridge)
                    await HttpPostLocalSync(port, "/exec", _json.Serialize(new Dictionary<string, object>
                    {
                        { "tool", "__closeAfterMerge" },
                        { "args", new Dictionary<string, object>() },
                        { "expectedWindowId", wid }
                    }), 8000);
                    merged++;
                }
            }
            catch { }
        }
        return merged;
    }

    private List<TabItem> GetTabSnapshot() { return new List<TabItem>(_tabs); }

    // TRUE in-process reparent: move a live WebView2 control + its TabItem from source form to this form, zero reload!
    public async System.Threading.Tasks.Task<bool> AdoptExistingTabIntoThisAsync(TabItem tab, MainForm targetForm)
    {
        return await targetForm.ImportLiveWebViewTabAsync(this, tab);
    }

    public async System.Threading.Tasks.Task<bool> ImportLiveWebViewTabAsync(MainForm sourceForm, TabItem tab)
    {
        return await ImportLiveWebViewTabAtIndexAsync(sourceForm, tab, _tabs.Count);
    }





    private static System.Threading.Tasks.Task<string> HttpPostLocalSync(int port, string path, string jsonBody, int timeoutMs)
    {
        return System.Threading.Tasks.Task.Factory.StartNew(delegate
        {
            try
            {
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("http://127.0.0.1:" + port + path);
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
                req.ContentLength = bytes.Length;
                using (var st = req.GetRequestStream()) st.Write(bytes, 0, bytes.Length);
                using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
                using (var sr = new System.IO.StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (Exception ex) { return "{\"ok\":false,\"error\":\"" + EscapeJsonStringStatic(ex.Message) + "\"}"; }
        });
    }

    public string NativeSaveHtml(string suggestedName, string kind, string content, string knownPath)
    {
        try
        {
            if (string.IsNullOrEmpty(suggestedName)) suggestedName = "untitled.html";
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
            // Ignore temporary files / partial writes / our own AI task exports
            if (name.StartsWith("_AI任务_", StringComparison.OrdinalIgnoreCase) || name.IndexOf("_ai_task_r", StringComparison.OrdinalIgnoreCase) >= 0) return;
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
                    TabItem watchTargetTab = _watchTab != null ? _watchTab : _activeTab;
                    if (watchTargetTab != null && !watchTargetTab.IsClosing && watchTargetTab.WebView != null && watchTargetTab.WebView.CoreWebView2 != null) watchTargetTab.WebView.CoreWebView2.PostWebMessageAsString(json);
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
        if (_activeTab == null) return;
        _activeTab.PendingContent = content;
        _activeTab.PendingName = fileName;
        _activeTab.PendingConfirm = confirmOverwrite;
        _activeTab.PendingPath = fullPath;
        FlushPendingOpenForTab(_activeTab);
    }

    private void FlushPendingOpenToWeb()
    {
        if (_activeTab != null) FlushPendingOpenForTab(_activeTab);
    }

    private void PostToWeb(string action, string name, bool flag, string kind, string extra, string content)
    {
        if (_activeTab != null) PostToTabCore(_activeTab, action, name, flag, kind, extra, content);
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
        int bp = (_activeTab != null && _activeTab.BridgeListenerPort > 0) ? _activeTab.BridgeListenerPort : BridgePort;
        res["bridgeRunning"] = bp > 0;
        res["bridgePort"] = bp;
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

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rcWin);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private System.Threading.Tasks.Task<string> CaptureNativeWindowBase64Async(IntPtr hwnd)
    {
        return System.Threading.Tasks.Task.Factory.StartNew(delegate
        {
            // PrintWindow works best with WM_RENDERFULLCONTENT (=2) on Win10+
            RECT r;
            if (!GetWindowRect(hwnd, out r)) throw new Exception("无法获取窗口位置");
            int w = Math.Max(100, r.Right - r.Left), h = Math.Max(100, r.Bottom - r.Top);
            using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(hwnd, hdc, 2); }
                finally { g.ReleaseHdc(hdc); }
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
        });
    }

    private async System.Threading.Tasks.Task<string> CaptureScreenshotBase64AsyncForTab(TabItem captureTab, double cropX, double cropY, double cropW, double cropH, bool fullWindow)
    {
        CoreWebView2 core = captureTab != null && captureTab.WebView != null ? captureTab.WebView.CoreWebView2 : null;
        if (core == null) throw new Exception("浏览器内核未就绪");
        using (var ms = new MemoryStream())
        {
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            ms.Position = 0;
            using (var fullImg = Image.FromStream(ms))
            using (var bmp = new Bitmap(fullImg))
            {
                if (fullWindow) { return Convert.ToBase64String(ms.ToArray()); }
                double vpW = Math.Max(1.0, captureTab.WebView.Bounds.Width), vpH = Math.Max(1.0, _webView.Bounds.Height);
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

        if (!_exitApproved && !_forceClose && userTriggered)
        {
            // Cancel synchronously; iterate ALL tabs of this window and prompt dirty tabs one by one.
            e.Cancel = true;
            base.OnFormClosing(e);
            BeginWindowExitCheckAsync();
            return;
        }

        // Exit is truly approved: stop background watchers/bridges and clean tab registries now.
        try { StopWatchingDir(); } catch { }
        try { StopLocalBridge(); } catch { }
        base.OnFormClosing(e);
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
