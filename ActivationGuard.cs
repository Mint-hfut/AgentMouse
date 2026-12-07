using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace AgentPointer {
internal sealed class ActivationGuard : IDisposable {
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool ReadPointer(out Native.Point point);
    private static readonly object observerLock = new object();
    private static readonly List<IntPtr> observerModules = new List<IntPtr>();
    private static readonly object stageLock = new object();
    private static string stagedSourcePath, stagedTargetPath;

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct ProcessEntry {
        internal uint Size, Usage, Pid;
        internal UIntPtr Heap;
        internal uint Module, Threads, Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] internal string File;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { internal uint Size, Time; }

    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr LoadLibrary(string file);
    [DllImport("kernel32.dll", CharSet=CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int kind, IntPtr callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);

    private IntPtr window, module, hook;
    private MemoryMappedFile mapping;
    private MemoryMappedViewAccessor view;
    private bool armed;
    private int pointerSequence, syncSequence;
    private ulong nonce;

    internal static bool TryReadSystemPointer(out Native.Point point) {
        lock(observerLock) {
            if(observerModules.Count != 0) {
                var address = GetProcAddress(observerModules[observerModules.Count - 1], "ReadSystemPointer");
                if(address != IntPtr.Zero)
                    return ((ReadPointer)Marshal.GetDelegateForFunctionPointer(address, typeof(ReadPointer)))(out point);
            }
        }
        point = new Native.Point();
        return false;
    }

    private static string SourceLibraryPath {
        get {
            string manifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AgentMouse.Guard.current");
            if(!File.Exists(manifest)) return null;
            string name = File.ReadAllText(manifest).Trim();
            if(!System.Text.RegularExpressions.Regex.IsMatch(name, @"^AgentMouse\.Guard\.[a-f0-9]{32}\.dll$")) return null;
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "guards", name);
        }
    }

    /// <summary>Stages the content-addressed guard DLL under %LOCALAPPDATA%\AgentMouse\guards so target processes
    /// injected via SetWindowsHookEx never hold file locks inside plugin cache or install directories.</summary>
    private static string LibraryPath {
        get {
            string source = SourceLibraryPath;
            if(source == null || !File.Exists(source)) return source;
            lock(stageLock) {
                if(stagedSourcePath == source && stagedTargetPath != null && File.Exists(stagedTargetPath))
                    return stagedTargetPath;
                try {
                    string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if(string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
                    string stageDir = Path.Combine(baseDir, "AgentMouse", "guards");
                    Directory.CreateDirectory(stageDir);
                    string target = Path.Combine(stageDir, Path.GetFileName(source));
                    long sourceLen = new FileInfo(source).Length;
                    if(!File.Exists(target) || new FileInfo(target).Length != sourceLen) {
                        string temp = target + "." + Process.GetCurrentProcess().Id + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try {
                            File.Copy(source, temp, true);
                            if(File.Exists(target) && new FileInfo(target).Length != sourceLen)
                                try { File.Delete(target); } catch(Exception) { }
                            try {
                                File.Move(temp, target);
                            } catch(IOException) {
                                if(!File.Exists(target) || new FileInfo(target).Length != sourceLen) throw;
                            }
                        } finally {
                            try { if(File.Exists(temp)) File.Delete(temp); } catch(Exception) { }
                        }
                    }
                    stagedSourcePath = source;
                    stagedTargetPath = target;
                    return target;
                } catch(Exception) {
                    return source;
                }
            }
        }
    }
    internal static bool Available {
        get {
            var path = SourceLibraryPath;
            return path != null && File.Exists(path);
        }
    }

    private long Send(string name, IntPtr lparam=default(IntPtr), uint timeout=500) {
        UIntPtr result;
        uint message = RegisterWindowMessage("AgentMouse.Guard.v5." + name);
        if(Native.SendMessageTimeout(window, message, new UIntPtr(nonce), lparam, 2, timeout, out result) == IntPtr.Zero)
            throw new Fault("guard_timeout", "Activation guard did not respond; no automatic input retry.");
        return (long)result.ToUInt64();
    }

    internal ActivationGuard(IntPtr window, bool processScope=false, uint handshakeTimeout=500) {
        this.window = window;
        try {
            if(!Available)
                throw new Fault("guard_unavailable", "The activation guard DLL is missing. Reinstall the complete AgentMouse package.");
            uint pid;
            uint thread = Native.GetWindowThreadProcessId(window, out pid);
            if(pid == 0 || (!processScope && (!Native.IsWindowVisible(window) || Native.IsIconic(window))))
                throw new Fault("window_changed", "Target must be a visible existing window.");
            var input = new LastInput { Size=8 };
            if(!GetLastInputInfo(ref input))
                throw new Fault("guard_unavailable", "Cannot read user input state.");
            long started;
            using(var process = Process.GetProcessById((int)pid))
                started = process.StartTime.ToUniversalTime().ToFileTimeUtc();

            var token=new byte[8];using(var random=System.Security.Cryptography.RandomNumberGenerator.Create())random.GetBytes(token);nonce=BitConverter.ToUInt64(token,0);
            mapping = MemoryMappedFile.CreateNew("Local\\AgentMouse.Guard.v5." + pid + "." + thread + "." + nonce.ToString("x16"), 96);
            view = mapping.CreateViewAccessor();
            // CONTROL v5 offsets are shared with native/activation-guard.c.
            view.Write(0, 0x414d4731u);
            view.Write(4, 5u);
            view.Write(8, pid);
            view.Write(12, thread);
            view.Write(16, (ulong)window.ToInt64());
            view.Write(24, started);
            ExpiresAt = GetTickCount64() + 6500;
            view.Write(32, ExpiresAt);
            view.Write(40, input.Time);
            view.Write(44, 1);
            view.Write(48, processScope ? 1u : 0u);
            view.Write(72,nonce);
            view.Write(80,0);
            view.Write(84,0);
            view.Write(88,1);
            view.Write(92,0);
            Thread = thread; Window = window;

            module = LoadLibrary(LibraryPath);
            if(module == IntPtr.Zero)
                throw new Fault("guard_unavailable", "Could not load activation guard.");
            lock(observerLock) observerModules.Add(module);
            var callback = GetProcAddress(module, "GuardMessages");
            if(callback == IntPtr.Zero)
                throw new Fault("guard_unavailable", "Guard entry point is missing.");
            hook = SetWindowsHookEx(4, callback, module, thread);
            if(hook == IntPtr.Zero)
                throw new Fault("guard_unavailable", "Cannot attach the target UI thread.");
            armed = true;
            Send("Begin", IntPtr.Zero, handshakeTimeout);
            if(Send("Ready", IntPtr.Zero, handshakeTimeout) != 1)
                throw new Fault("guard_unavailable", "Target did not acknowledge activation protection (native code " + GetProp(window, "AgentMouse.Guard.Error.v5").ToInt64() + "); no input sent.");
        } catch {
            Dispose();
            throw;
        }
    }

    internal object Receipt() {
        long value = Send("Stats");
        long act = value & 255, foc = (value >> 8) & 255, pos = (value >> 16) & 255;
        return new {
            protectedForeground=true,
            activationBlocks=act,
            focusBlocks=foc,
            positionBlocks=pos,
            virtualPointerQueries=Send("PointerStats"),
            meaning=(act + foc + pos) > 0
                ? "Non-zero block counts are GOOD: the guard intercepted target attempts to steal foreground/z-order, keeping the user undisturbed. Input was NOT blocked."
                : "Target did not attempt to steal foreground/z-order during this action."
        };
    }

    internal void UpdatePointer(Native.Point point, uint buttons) {
        if(view == null) return;
        view.Write(52, ++pointerSequence);
        view.Write(56, point.X);
        view.Write(60, point.Y);
        view.Write(64, buttons);
        view.Write(68, 1);
        view.Write(52, ++pointerSequence);
    }

    internal uint Thread { get; private set; }
    internal IntPtr Window { get; private set; }
    internal ulong ExpiresAt { get; private set; }

    /// <summary>Extends the bounded protection window; called before and during every gesture.</summary>
    internal void Renew(int milliseconds = 6500) {
        if(view == null) return;
        ExpiresAt = GetTickCount64() + (ulong)Math.Min(6800, Math.Max(500, milliseconds));
        view.Write(32, ExpiresAt);
    }

    /// <summary>Virtual Shift/Ctrl/Alt/Win state seen only by the protected thread (1/2/4/8).</summary>
    internal void SetModifiers(int mask) { if(view != null) view.Write(80, mask & 15); }
    internal void SetKeys(bool enabled) { if(view != null) view.Write(84, enabled ? 1 : 0); }
    internal void DisablePointer() { if(view != null) view.Write(68, 0); }
    internal void SetProtecting(bool protecting) {
        if(view == null) return;
        if(protecting) {
            var input = new LastInput { Size=8 };
            if(GetLastInputInfo(ref input)) view.Write(40, input.Time);
            Renew();
        } else {
            view.Write(68, 0);
            view.Write(80, 0);
            view.Write(84, 0);
        }
        view.Write(88, protecting ? 1 : 0);
    }

    internal void SetVirtualFocus(IntPtr focusWindow) {
        if(!armed) return;
        try { Send("SetVirtualFocus", focusWindow, 200); } catch(Fault) { }
    }

    /// <summary>Asks the protected window (from inside its own process, which holds foreground permission if it stole focus)
    /// to drop to HWND_BOTTOM and yield OS foreground cleanly back to the user's original window.</summary>
    internal bool YieldForeground(IntPtr restoreWindow) {
        if(!armed) return false;
        try { return Send("YieldForeground", restoreWindow, 250) == 1; } catch(Fault) { return false; }
    }

    /// <summary>Nudges Chromium/Electron/WeChatAppEx NativeWindowOcclusionTrackerWin to recalculate occlusion
    /// while virtual EnumWindows hides foreign covering windows, waking paused background web rendering.</summary>
    internal bool WakeOcclusion() {
        if(!armed) return false;
        try { return Send("WakeOcclusion", IntPtr.Zero, 250) == 1; } catch(Fault) { return false; }
    }

    /// <summary>Posts a FIFO sync marker into the target thread's queue and waits until every earlier PostMessage has been processed.</summary>
    internal bool WaitQueueDrain(int maxMilliseconds = 1500) {
        if(!armed || !Native.IsWindow(window)) return false;
        int seq = ++syncSequence;
        uint msg = RegisterWindowMessage("AgentMouse.Guard.v5.Sync");
        if(!Native.PostMessage(window, msg, new UIntPtr(nonce), new IntPtr(seq))) return false;
        var clock = Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds < maxMilliseconds) {
            if(!Native.IsWindow(window)) return false;
            try { if(Send("SyncSeq", IntPtr.Zero, 150) >= seq) return true; } catch(Fault) { }
            System.Threading.Thread.Sleep(4);
        }
        return false;
    }

    /// <summary>True while the target thread still acknowledges this exact protection transaction.</summary>
    internal bool Alive {
        get {
            if(!armed || view == null || GetTickCount64() + 400 >= ExpiresAt || !Native.IsWindow(window)) return false;
            try { return Send("Ready") == 1; } catch(Fault) { return false; }
        }
    }

    internal static Dictionary<uint,uint> ReadProcessParents() {
        var result = new Dictionary<uint,uint>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if(snapshot == new IntPtr(-1)) return null;
        try {
            var entry = new ProcessEntry { Size=(uint)Marshal.SizeOf(typeof(ProcessEntry)) };
            if(!Process32First(snapshot, ref entry)) return null;
            do { result[entry.Pid] = entry.Parent; } while(Process32Next(snapshot, ref entry));
            return result;
        } finally {
            CloseHandle(snapshot);
        }
    }

    internal static List<ActivationGuard> ProtectRelatedWindows(IntPtr mainWindow, HashSet<uint> alreadyGuardedThreads=null) {
        uint pid;
        uint mainThread = Native.GetWindowThreadProcessId(mainWindow, out pid);
        string windowClass = Native.Class(mainWindow);
        if(windowClass == "Shell_TrayWnd" || windowClass == "Progman" || windowClass == "WorkerW")
            return new List<ActivationGuard>();
        var parents = ReadProcessParents();
        if(parents == null)
            throw new Fault("guard_unavailable", "Cannot verify application process ancestry.");
        // Walk UP to the root process of the same app family (e.g. WeChatAppEx -> Weixin, Code -> Code, QQ -> QQ)
        // so sibling/parent processes that may open sub-windows are also pre-protected!
        uint rootPid = pid;
        string rootName = null;
        try { using(var p = Process.GetProcessById((int)pid)) rootName = p.ProcessName; } catch(Exception) { }
        for(int hop = 0; hop < 4; hop++) {
            uint ppid;
            if(!parents.TryGetValue(rootPid, out ppid) || ppid == 0 || ppid == rootPid) break;
            string pname = null;
            try { using(var p = Process.GetProcessById((int)ppid)) pname = p.ProcessName; } catch(Exception) { }
            if(string.IsNullOrEmpty(pname)) break;
            bool sameFamily = (!string.IsNullOrEmpty(rootName) && pname.Equals(rootName, StringComparison.OrdinalIgnoreCase))
                || (DesktopInventory.Quarantined(rootName ?? "") && DesktopInventory.Quarantined(pname));
            if(!sameFamily) break;
            rootPid = ppid; rootName = pname;
        }
        var family = new HashSet<uint> { rootPid, pid };
        bool changed;
        do {
            changed = false;
            foreach(var entry in parents)
                if(entry.Key != entry.Value && family.Contains(entry.Value) && family.Add(entry.Key)) changed = true;
        } while(changed);

        var windows = new Dictionary<uint,IntPtr>();
        Native.EnumWindows(delegate(IntPtr candidate, IntPtr unused) {
            uint owner;
            uint thread = Native.GetWindowThreadProcessId(candidate, out owner);
            if(thread == mainThread || !family.Contains(owner) || windows.ContainsKey(thread)) return true;
            if(alreadyGuardedThreads != null && alreadyGuardedThreads.Contains(thread)) return true;
            Native.Rect bounds;
            // For child processes (e.g. pre-warmed WeChatAppEx with a 0x0 hidden host window), protect their UI thread too
            // so newly shown child browser windows never flash for even 1 frame above the user's foreground window!
            bool hasSurface = owner != pid || Native.IsWindowVisible(candidate) || (Native.GetWindowRect(candidate, out bounds) && bounds.Width >= 20 && bounds.Height >= 20);
            if(hasSurface) windows.Add(thread, candidate);
            return true;
        }, IntPtr.Zero);
        var result = new List<ActivationGuard>();
        int limit = 0;
        foreach(var candidate in windows.Values) {
            if(++limit > 32) break;
            // Use a short 120ms handshake for companion threads so unresponsive helper threads never stall the action.
            try { var guard = new ActivationGuard(candidate, true, 120); guard.Renew(); result.Add(guard); }
            catch(Fault) { CompanionFailures++; }
        }
        return result;
    }
    internal static int CompanionFailures;

    public void Dispose() {
        if(view != null) { view.Write(88, 0); view.Write(44, 0); }
        if(armed) {
            try { Send("End"); } catch(Fault) { }
            armed = false;
        }
        if(hook != IntPtr.Zero) {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
        if(module != IntPtr.Zero) {
            lock(observerLock) {
                observerModules.Remove(module);
                FreeLibrary(module);
                module = IntPtr.Zero;
            }
        }
        if(view != null) { view.Dispose(); view = null; }
        if(mapping != null) { mapping.Dispose(); mapping = null; }
    }
}
}
