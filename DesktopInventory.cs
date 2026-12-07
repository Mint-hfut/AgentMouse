using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Automation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AgentPointer {
internal static class DesktopInventory {
    [StructLayout(LayoutKind.Sequential)] private struct TrayIdentifier {internal uint Size;internal IntPtr Window;internal uint Id;internal Guid Guid;}
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref TrayIdentifier icon,out Native.Rect rect);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window,string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    internal static object RestoreFromTray(IntPtr main,uint pid){
        uint owner;
        uint thread=Native.GetWindowThreadProcessId(main,out owner);
        if(owner!=pid)throw new Fault("window_changed","Application owner changed before restore.");
        var candidates=new List<IntPtr>();
        Native.EnumWindows(delegate(IntPtr window,IntPtr unused){
            uint process;
            if(Native.GetWindowThreadProcessId(window,out process)==thread&&process==pid)candidates.Add(window);
            return true;
        },IntPtr.Zero);
        if(candidates.Count>64)throw new Fault("application_restore_required","Application has too many potential tray endpoints for a bounded restore.");
        IntPtr foreground=Native.GetForegroundWindow();
        uint lastInputBefore=Native.LastInputTick();
        var keyboardBefore=ReadForegroundInput();
        bool fgLocked=Native.LockSetForegroundWindow(1);
        try{
        using(var guard=new ActivationGuard(main,true)){
            foreach(var window in candidates){
                if(GetProp(window,"AgentMouse.TrayCallback.v2")==IntPtr.Zero)
                    Native.Send(window,RegisterWindowMessage("TaskbarCreated"),UIntPtr.Zero,IntPtr.Zero);
            }
            IntPtr tray=IntPtr.Zero;
            long callback=0,version=0;
            uint identifier=0;
            Native.Rect iconBounds=new Native.Rect();
            foreach(var window in candidates){
                long message=GetProp(window,"AgentMouse.TrayCallback.v2").ToInt64();
                long id=GetProp(window,"AgentMouse.TrayIdentifier.v2").ToInt64()-1;
                long protocol=GetProp(window,"AgentMouse.TrayVersion.v2").ToInt64()-1;
                if(message<0x400||message>0xffff||id<0||id>uint.MaxValue||protocol<0||protocol>4||GetProp(window,"AgentMouse.TrayAmbiguous.v2")!=IntPtr.Zero)continue;
                var icon=new TrayIdentifier{Size=(uint)Marshal.SizeOf(typeof(TrayIdentifier)),Window=window,Id=(uint)id};
                Native.Rect bounds;
                if(Shell_NotifyIconGetRect(ref icon,out bounds)<0)continue;
                if(tray!=IntPtr.Zero)throw new Fault("application_restore_required","Multiple verified tray icons belong to this application; an unambiguous restore entry is required.");
                tray=window;callback=message;identifier=(uint)id;version=protocol;iconBounds=bounds;
            }
            if(tray==IntPtr.Zero)throw new Fault("application_restore_required","This application has no verified tray activation entry on the target UI thread.");
            if(version==4&&identifier>65535)throw new Fault("application_restore_required","The tray identifier exceeds the supported version-4 event range.");
            UIntPtr parameter=version==4?new UIntPtr(unchecked((uint)(((iconBounds.Top+iconBounds.Bottom)/2<<16)|((iconBounds.Left+iconBounds.Right)/2&65535)))):new UIntPtr(identifier);
            IntPtr activation=version==4?new IntPtr(unchecked((int)((identifier<<16)|0x400))):new IntPtr(0x202);
            Native.Post(tray,(uint)callback,parameter,activation);
            var wait=Stopwatch.StartNew();
            while((!Native.IsWindowVisible(main)||Native.IsIconic(main))&&wait.ElapsedMilliseconds<1200)System.Threading.Thread.Sleep(15);
            if(!Native.IsWindowVisible(main)||Native.IsIconic(main))throw new Fault("application_restore_required","The application's tray activation did not restore its main window.");
            // Keep the guard attached and hold the restored window at HWND_BOTTOM for 350ms so deferred Qt/Win32
            // activateWindow()/raise() timers fire INSIDE protection instead of after guard.Dispose()!
            Native.SetWindowPos(main,new IntPtr(1),0,0,0,0,0x0013);
            var settle=Stopwatch.StartNew();
            while(settle.ElapsedMilliseconds<350){
                System.Threading.Thread.Sleep(20);
                if(foreground==IntPtr.Zero||IsWindowAbove(main,foreground))Native.SetWindowPos(main,new IntPtr(1),0,0,0,0,0x0013);
                IntPtr fgCur=Native.GetForegroundWindow();
                if(fgCur!=foreground&&fgCur!=IntPtr.Zero){
                    uint fpid;Native.GetWindowThreadProcessId(fgCur,out fpid);
                    if(fpid==pid&&(lastInputBefore==0||Native.LastInputTick()==lastInputBefore)){
                        Native.SetWindowPos(fgCur,new IntPtr(1),0,0,0,0,0x0013);
                        if(foreground!=IntPtr.Zero&&Native.IsWindow(foreground)){
                            if(fgLocked){Native.LockSetForegroundWindow(2);fgLocked=false;}
                            Native.SetForegroundWindow(foreground);
                            fgLocked=Native.LockSetForegroundWindow(1);
                        }
                    }
                }
            }
            var keyboardAfter=ReadForegroundInput();
            bool userSwitched=lastInputBefore!=0&&Native.LastInputTick()!=lastInputBefore;
            IntPtr fgEnd=Native.GetForegroundWindow();
            uint fgEndPid=0;if(fgEnd!=IntPtr.Zero)Native.GetWindowThreadProcessId(fgEnd,out fgEndPid);
            if((fgEnd!=foreground&&(!userSwitched||fgEndPid==pid))||(!userSwitched&&KeyboardFocusChanged(keyboardBefore,keyboardAfter)==true))
                throw new Fault("foreground_interference","Application restore changed the user's foreground or keyboard focus.");
            var restored=Engine.Windows(IntPtr.Zero).Find(item=>item.Handle==main&&item.Pid==pid);
            if(restored==null)throw new Fault("window_changed","Application window identity changed during restore.");
            return new{window=restored.Export(),windowId=restored.Handle.ToInt64().ToString(),foregroundUnchanged=fgEnd==foreground,keyboardFocusChanged=KeyboardFocusChanged(keyboardBefore,keyboardAfter),restoreMethod="verified-application-tray",activationProtection=guard.Receipt()};
        }
        }finally{if(fgLocked)Native.LockSetForegroundWindow(2);}
    }
    internal sealed class ForegroundInput {
        internal IntPtr Window,Active,Focus;
        internal bool Known;
        internal object Export(){return new{foregroundWindowId=Window.ToInt64().ToString(),activeWindowId=Active.ToInt64().ToString(),keyboardFocusWindowId=Focus.ToInt64().ToString(),keyboardFocusKnown=Known};}
    }
    internal static ForegroundInput ReadForegroundInput(){
        var result=new ForegroundInput{Window=Native.GetForegroundWindow()};
        var info=new Native.GuiThreadInfo{Size=(uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.GuiThreadInfo))};
        bool read=Native.GetGUIThreadInfo(0,ref info);
        result.Active=info.Active;result.Focus=info.Focus;
        // Activation transitions can return stale handles even when the API succeeds.
        result.Known=read&&result.Window!=IntPtr.Zero&&Native.GetForegroundWindow()==result.Window&&info.Active==result.Window&&info.Focus!=IntPtr.Zero&&Native.IsWindow(info.Focus)&&Native.GetAncestor(info.Focus,2)==result.Window;
        return result;
    }
    internal static bool? KeyboardFocusChanged(ForegroundInput before,ForegroundInput after){return before.Known&&after.Known?(bool?)(before.Focus!=after.Focus):null;}
    internal static object InputState(IntPtr window){
        uint pid;uint thread=Native.GetWindowThreadProcessId(window,out pid);
        var info=new Native.GuiThreadInfo{Size=(uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.GuiThreadInfo))};
        if(!Native.GetGUIThreadInfo(thread,ref info))return null;
        return new{threadId=thread,captureWindowId=info.Capture.ToInt64().ToString(),activeWindowId=info.Active.ToInt64().ToString(),focusWindowId=info.Focus.ToInt64().ToString(),flags=info.Flags};
    }
    internal static bool Quarantined(string name){
        name=name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?name.Substring(0,name.Length-4):name;
        return name.Equals("Weixin",StringComparison.OrdinalIgnoreCase)||name.Equals("WeChat",StringComparison.OrdinalIgnoreCase)||name.Equals("WeChatAppEx",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool PilotMatches(string grant,uint pid,long started){return grant==pid.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+started.ToString(System.Globalization.CultureInfo.InvariantCulture);}
    internal static string NativePilot(uint pid){
        string grant=Environment.GetEnvironmentVariable("AGENTMOUSE_NATIVE_PILOT");if(string.IsNullOrEmpty(grant))return null;
        try{using(var process=Process.GetProcessById((int)pid))return PilotMatches(grant,pid,process.StartTime.ToUniversalTime().Ticks)?grant:null;}
        catch(ArgumentException){return null;}catch(System.ComponentModel.Win32Exception){return null;}
    }
    internal static void RequireAutomationAllowed(uint pid,bool accessibility=false){
        try{using(var process=Process.GetProcessById((int)pid))if(Quarantined(process.ProcessName)&&(accessibility||(!ActivationGuard.Available&&NativePilot(pid)==null)))throw new Fault("target_quarantined","This target requires the installed activation guard for native operations. Accessibility inspection remains quarantined.");}
        catch(ArgumentException){throw new Fault("window_changed","Target process no longer exists.");}
    }
    internal static object Query(Dictionary<string,object> request){
        string method=Json.Text(request,"method","");
        if(method=="list_windows")return Engine.Windows(IntPtr.Zero).ConvertAll<object>(w=>w.Export());
        if(method=="show_window")return ShowBackground(Json.Text(request,"windowId",""));
        if(method=="inspect_window")return Inspect(Json.Text(request,"windowId",""));
        if(method=="launch_app")return LaunchBackground(Json.Text(request,"target",""),Json.Text(request,"url",""),Json.Text(request,"args",""));
        if(method!="list_apps")throw new Fault("unknown_method","Unknown read-only desktop query.");
        string query=Json.Text(request,"query","").Trim();
        if(query.Length==0||query.Length>128)throw new Fault("invalid_argument","Provide an application name (1-128 characters).");
        var windows=Engine.Windows(IntPtr.Zero);var found=new List<object>();
        foreach(var process in Process.GetProcesses())using(process){
            try{
                string name=process.ProcessName;int pid=process.Id;
                var owned=windows.FindAll(w=>w.Pid==(uint)pid);
                bool match=Matches(name,query)||owned.Exists(w=>Matches(w.Name,query));
                if(match)found.Add(new{pid=pid,process=name,running=true,windows=owned.ConvertAll<object>(w=>w.Export()),note=owned.Count==0?"Running process without a listed window; may be in the tray. Do not relaunch automatically.":null});
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
        return new{query=query,processes=found,notFoundDoesNotProveNotInstalled=true};
    }
    private static object ShowBackground(string windowId){
        long id;if(!long.TryParse(windowId,out id)||id<=0)throw new Fault("invalid_argument","An exact existing windowId is required.");
        var target=Engine.Windows(IntPtr.Zero).Find(w=>w.Handle.ToInt64()==id);
        if(target==null)throw new Fault("window_missing","Window no longer exists; list apps again.");
        RequireAutomationAllowed(target.Pid);
        if(Native.GetAncestor(target.Handle,2)!=target.Handle)throw new Fault("invalid_argument","A top-level window is required.");
        if(Native.IsIconic(target.Handle)){
            try{
                return RestoreFromTray(target.Handle,target.Pid);
            }catch(Fault error){
                // Non-quarantined taskbar-minimized apps (e.g. Chrome/Notepad) have no tray icon; restore them safely at HWND_BOTTOM under ActivationGuard.
                if(error.Code!="application_restore_required"||Quarantined(target.ProcessName))throw;
                IntPtr fg=Native.GetForegroundWindow();
                bool locked=Native.LockSetForegroundWindow(1);
                try{
                    using(var guard=ActivationGuard.Available?new ActivationGuard(target.Handle,true):null){
                        Native.ShowWindow(target.Handle,4);
                        Native.SetWindowPos(target.Handle,new IntPtr(1),0,0,0,0,0x0013);
                        System.Threading.Thread.Sleep(200);
                        if(fg==IntPtr.Zero||IsWindowAbove(target.Handle,fg))Native.SetWindowPos(target.Handle,new IntPtr(1),0,0,0,0,0x0013);
                        var restored=Engine.Windows(IntPtr.Zero).Find(item=>item.Handle==target.Handle&&item.Pid==target.Pid);
                        if(restored==null||Native.IsIconic(target.Handle))throw new Fault("window_show_failed","Could not restore minimized window in the background.");
                        return new{window=restored.Export(),windowId=restored.Handle.ToInt64().ToString(),foregroundUnchanged=Native.GetForegroundWindow()==fg,restoreMethod="background-unminimize",activationProtection=guard!=null?guard.Receipt():null};
                    }
                }finally{if(locked)Native.LockSetForegroundWindow(2);}
            }
        }
        int cloaked;if(Native.DwmGetWindowAttribute(target.Handle,14,out cloaked,4)==0&&cloaked!=0)throw new Fault("unsupported","Window belongs to a hidden desktop.");
        // Native visibility does not restore Qt's hidden widget state.
        if(!Native.IsWindowVisible(target.Handle)){
            return RestoreFromTray(target.Handle,target.Pid);

        }
        IntPtr foreground=Native.GetForegroundWindow();
        if(!Native.IsWindowVisible(target.Handle)&&!Native.SetWindowPos(target.Handle,new IntPtr(1),0,0,0,0,0x53))throw new Fault("window_show_failed","Could not show the existing window without activation.");
        System.Threading.Thread.Sleep(150);
        uint pid;Native.GetWindowThreadProcessId(target.Handle,out pid);if(pid!=target.Pid||!Native.IsWindow(target.Handle))throw new Fault("window_changed","Window identity changed while showing it.");
        if(Native.GetForegroundWindow()!=foreground)throw new Fault("foreground_interference","Foreground changed while showing the window; inspect before continuing.");
        return new{window=target.Export(),foregroundUnchanged=true,note="Existing window shown at the bottom without activation. Take a fresh background screenshot before input."};
    }
    private static string ReadAppPathKey(RegistryKey root,string exeName){
        try{
            using(var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exeName)){
                if(key==null)return null;
                var val=key.GetValue("") as string;
                if(string.IsNullOrWhiteSpace(val))return null;
                val=val.Trim().Trim('"');
                return File.Exists(val)?val:null;
            }
        }catch(Exception){return null;}
    }
    private static string ResolveShortcutTarget(string lnkPath){
        try{
            var shellType=Type.GetTypeFromProgID("WScript.Shell");
            if(shellType==null)return null;
            object shell=Activator.CreateInstance(shellType);
            try{
                object sc=shellType.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,new object[]{lnkPath});
                if(sc==null)return null;
                try{
                    string target=sc.GetType().InvokeMember("TargetPath",System.Reflection.BindingFlags.GetProperty,null,sc,null) as string;
                    if(!string.IsNullOrWhiteSpace(target)&&File.Exists(target)&&target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return Path.GetFullPath(target);
                }finally{Marshal.FinalReleaseComObject(sc);}
            }finally{Marshal.FinalReleaseComObject(shell);}
        }catch(Exception){}
        return null;
    }
    private static string FindShortcutApp(string query){
        string clean=query.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?query.Substring(0,query.Length-4):query;
        var dirs=new[]{
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),"Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),"Programs")
        };
        foreach(string dir in dirs){
            if(string.IsNullOrEmpty(dir)||!Directory.Exists(dir))continue;
            try{
                foreach(string lnk in Directory.EnumerateFiles(dir,"*.lnk",SearchOption.AllDirectories)){
                    string name=Path.GetFileNameWithoutExtension(lnk);
                    if(name.Equals(clean,StringComparison.OrdinalIgnoreCase)||name.IndexOf(clean,StringComparison.OrdinalIgnoreCase)>=0){
                        string resolved=ResolveShortcutTarget(lnk);
                        if(resolved!=null)return resolved;
                    }
                }
            }catch(Exception){}
        }
        return null;
    }
    internal static string ResolveAppPath(string target){
        if(string.IsNullOrWhiteSpace(target))throw new Fault("invalid_argument","target is required (e.g. 'chrome', 'msedge', 'notepad', or a full .exe path).");
        target=target.Trim().Trim('"');
        if(target.Length>260||target.IndexOfAny(new[]{'\r','\n','\0'})>=0)throw new Fault("invalid_argument","Invalid target executable path or name.");
        if(File.Exists(target)){
            if(target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)){
                string resolved=ResolveShortcutTarget(target);
                if(resolved!=null)return resolved;
                throw new Fault("app_not_found","Could not resolve shortcut \""+target+"\" to an .exe file.");
            }
            return Path.GetFullPath(target);
        }
        string lower=target.ToLowerInvariant();
        string[] names;
        switch(lower){
        case "chrome":case "google chrome":case "谷歌浏览器":names=new[]{"chrome.exe"};break;
        case "edge":case "msedge":case "microsoft edge":names=new[]{"msedge.exe"};break;
        case "firefox":names=new[]{"firefox.exe"};break;
        case "notepad":case "记事本":names=new[]{"notepad.exe"};break;
        case "wechat":case "weixin":case "微信":names=new[]{"Weixin.exe","WeChat.exe"};break;
        case "qq":case "qqnt":names=new[]{"QQ.exe"};break;
        case "calc":case "calculator":case "计算器":names=new[]{"calc.exe"};break;
        case "code":case "vscode":case "visual studio code":names=new[]{"Code.exe"};break;
        default:names=lower.EndsWith(".exe",StringComparison.Ordinal)?new[]{target}:new[]{target+".exe"};break;
        }
        var wellKnown=new List<string>();
        string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach(string exe in names){
            string reg=ReadAppPathKey(Registry.CurrentUser,exe)??ReadAppPathKey(Registry.LocalMachine,exe);
            if(reg!=null)return reg;
            if(exe.Equals("chrome.exe",StringComparison.OrdinalIgnoreCase)){
                wellKnown.Add(Path.Combine(pf,@"Google\Chrome\Application\chrome.exe"));
                wellKnown.Add(Path.Combine(pf86,@"Google\Chrome\Application\chrome.exe"));
                wellKnown.Add(Path.Combine(local,@"Google\Chrome\Application\chrome.exe"));
            }else if(exe.Equals("msedge.exe",StringComparison.OrdinalIgnoreCase)){
                wellKnown.Add(Path.Combine(pf86,@"Microsoft\Edge\Application\msedge.exe"));
                wellKnown.Add(Path.Combine(pf,@"Microsoft\Edge\Application\msedge.exe"));
            }else if(exe.Equals("Weixin.exe",StringComparison.OrdinalIgnoreCase)){
                wellKnown.Add(Path.Combine(pf,@"Tencent\Weixin\Weixin.exe"));
                wellKnown.Add(Path.Combine(pf86,@"Tencent\Weixin\Weixin.exe"));
            }else if(exe.Equals("WeChat.exe",StringComparison.OrdinalIgnoreCase)){
                wellKnown.Add(Path.Combine(pf,@"Tencent\WeChat\WeChat.exe"));
                wellKnown.Add(Path.Combine(pf86,@"Tencent\WeChat\WeChat.exe"));
            }else if(exe.Equals("Code.exe",StringComparison.OrdinalIgnoreCase)){
                wellKnown.Add(Path.Combine(local,@"Programs\Microsoft VS Code\Code.exe"));
                wellKnown.Add(Path.Combine(pf,@"Microsoft VS Code\Code.exe"));
            }else if(exe.Equals("QQ.exe",StringComparison.OrdinalIgnoreCase)){
                wellKnown.Add(Path.Combine(pf,@"Tencent\QQNT\QQ.exe"));
                wellKnown.Add(Path.Combine(pf86,@"Tencent\QQNT\QQ.exe"));
            }
        }
        foreach(string p in wellKnown)if(!string.IsNullOrEmpty(p)&&File.Exists(p))return p;
        string sys32=Environment.GetFolderPath(Environment.SpecialFolder.System);
        foreach(string exe in names){
            string candidate=Path.Combine(sys32,exe);
            if(File.Exists(candidate))return candidate;
        }
        string pathEnv=Environment.GetEnvironmentVariable("PATH")??"";
        foreach(string dir in pathEnv.Split(';')){
            if(string.IsNullOrWhiteSpace(dir))continue;
            foreach(string exe in names){
                try{string candidate=Path.Combine(dir.Trim().Trim('"'),exe);if(File.Exists(candidate))return candidate;}catch(Exception){}
            }
        }
        string fromShortcut=FindShortcutApp(target);
        if(fromShortcut!=null)return fromShortcut;
        throw new Fault("app_not_found","Could not locate executable for \""+target+"\". Pass the full .exe path.");
    }
    private static bool IsWindowAbove(IntPtr first,IntPtr second){
        if(first==IntPtr.Zero||second==IntPtr.Zero||first==second)return false;
        bool result=false;
        Native.EnumWindows(delegate(IntPtr w,IntPtr unused){if(w==first){result=true;return false;}return w!=second;},IntPtr.Zero);
        return result;
    }
    private static object LaunchBackground(string target,string url,string args){
        string exePath=ResolveAppPath(target);
        string exeName=Path.GetFileNameWithoutExtension(exePath);
        if(!string.IsNullOrEmpty(url)&&(url.Length>2048||url.IndexOfAny(new[]{'\r','\n','\0','"'})>=0))throw new Fault("invalid_argument","Invalid url argument.");
        if(!string.IsNullOrEmpty(args)&&(args.Length>2048||args.IndexOfAny(new[]{'\r','\n','\0'})>=0))throw new Fault("invalid_argument","Invalid args argument.");
        if(Quarantined(exeName)){
            var existingQuarantined=Engine.Windows(IntPtr.Zero).FindAll(w=>Quarantined(w.ProcessName));
            if(existingQuarantined.Count>0){
                // Pick the real main Weixin/WeChat window (non-WeChatAppEx, unowned, non-toolwindow, titled) over auxiliary popups.
                WindowItem primary=null;int bestScore=int.MinValue;
                foreach(var w in existingQuarantined){
                    int score=0;
                    if(!w.ProcessName.Equals("WeChatAppEx",StringComparison.OrdinalIgnoreCase))score+=100;
                    if(Native.GetWindow(w.Handle,4)==IntPtr.Zero)score+=40;
                    if((Native.GetWindowLongPtr(w.Handle,-20).ToInt64()&0x80L)==0)score+=30;
                    if(Matches(w.Name,"微信"))score+=50;
                    else if(!string.IsNullOrEmpty(w.Name))score+=10;
                    if(Native.IsWindowVisible(w.Handle)&&!Native.IsIconic(w.Handle))score+=5;
                    if(score>bestScore){bestScore=score;primary=w;}
                }
                if(Native.IsWindowVisible(primary.Handle)&&!Native.IsIconic(primary.Handle)){
                    return new{launched=false,alreadyRunning=true,restored=false,windowId=primary.Handle.ToInt64().ToString(),window=primary.Export(),foregroundUnchanged=true,note="Application is already running and visible in the background; reuse this windowId directly without relaunching."};
                }
                return ShowBackground(primary.Handle.ToInt64().ToString());
            }
            foreach(var p in Process.GetProcesses())using(p){
                try{if(Quarantined(p.ProcessName))throw new Fault("already_running","WeChat/Weixin is already running (possibly in the tray). Use App(mode='find', query='微信') and App(mode='show', window_id=...) instead of launching a duplicate instance.");}
                catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            }
        }
        bool isBrowser=exeName.Equals("chrome",StringComparison.OrdinalIgnoreCase)||exeName.Equals("msedge",StringComparison.OrdinalIgnoreCase);
        var beforeList=Engine.Windows(IntPtr.Zero);
        var beforeHandles=new HashSet<IntPtr>();
        var existingThreads=new Dictionary<uint,IntPtr>();
        foreach(var w in beforeList){
            beforeHandles.Add(w.Handle);
            if(w.ProcessName.Equals(exeName,StringComparison.OrdinalIgnoreCase)){
                uint wp;uint wt=Native.GetWindowThreadProcessId(w.Handle,out wp);
                if(wt!=0&&!existingThreads.ContainsKey(wt))existingThreads[wt]=w.Handle;
            }
        }
        var cmdArgs=new List<string>();
        if(isBrowser&&(existingThreads.Count>0||!string.IsNullOrWhiteSpace(url))){
            if(string.IsNullOrWhiteSpace(args)||(args.IndexOf("--new-window",StringComparison.OrdinalIgnoreCase)<0&&args.IndexOf("--app=",StringComparison.OrdinalIgnoreCase)<0))
                cmdArgs.Add("--new-window");
        }
        if(!string.IsNullOrWhiteSpace(args))cmdArgs.Add(args.Trim());
        if(!string.IsNullOrWhiteSpace(url))cmdArgs.Add("\""+url.Trim()+"\"");
        var cmdLine=new StringBuilder("\""+exePath+"\"");
        if(cmdArgs.Count>0){cmdLine.Append(' ');cmdLine.Append(string.Join(" ",cmdArgs.ToArray()));}
        IntPtr foregroundBefore=Native.GetForegroundWindow();
        uint lastInputBefore=Native.LastInputTick();
        bool fgWasTopmost=foregroundBefore!=IntPtr.Zero&&(Native.GetWindowLongPtr(foregroundBefore,-20).ToInt64()&0x8L)!=0;
        bool fgShielded=false;
        var guards=new List<ActivationGuard>();
        var guardedThreads=new HashSet<uint>();
        var threadAttachAttempts=new Dictionary<uint,int>();
        bool suppressed=false;
        bool fgLocked=false;
        try{
            // Temporarily shield the user's current foreground window (e.g. ZCode) in the TOPMOST band during launch:
            // DWM physically cannot render a newly spawned normal window (Electron/QQ/VSCode/Chrome/Tauri) above it for even 1 frame!
            if(foregroundBefore!=IntPtr.Zero&&Native.IsWindow(foregroundBefore)&&!fgWasTopmost){
                fgShielded=Native.SetWindowPos(foregroundBefore,new IntPtr(-1),0,0,0,0,0x0013);
            }
            // Lock foreground transitions so child processes (e.g. cold-started Chrome/Electron) do NOT inherit ASFW rights from ZCode!
            fgLocked=Native.LockSetForegroundWindow(1);
            // Protect existing browser/app UI threads BEFORE spawning so single-instance IPC handoff cannot steal foreground!
            if(ActivationGuard.Available){
                foreach(var entry in existingThreads){
                    try{guards.Add(new ActivationGuard(entry.Value,true,400));guardedThreads.Add(entry.Key);}catch(Fault){}
                }
            }
            var startup=new Native.StartupInfo{Size=(uint)Marshal.SizeOf(typeof(Native.StartupInfo)),Flags=1u,ShowWindow=4};
            Native.ProcessInfo pi;
            if(!Native.CreateProcess(exePath,cmdLine,IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,Path.GetDirectoryName(exePath),ref startup,out pi))
                throw new Fault("launch_failed","Failed to launch \""+exePath+"\" (Win32 error "+Marshal.GetLastWin32Error()+").");
            Native.CloseHandle(pi.Process);Native.CloseHandle(pi.Thread);
            var spawnedFamily=new HashSet<uint>{pi.ProcessId};
            WindowItem found=null;
            var clock=Stopwatch.StartNew();
            long lastRenew=0,lastFamilyScan=0;
            Action unshieldFg=delegate{
                if(fgShielded&&foregroundBefore!=IntPtr.Zero&&Native.IsWindow(foregroundBefore)){
                    Native.SetWindowPos(foregroundBefore,new IntPtr(-2),0,0,0,0,0x0013);
                }
                fgShielded=false;
            };
            Action<IntPtr> tuckBehind=delegate(IntPtr win){
                if(win==IntPtr.Zero||!Native.IsWindow(win))return;
                // Strip WS_EX_TOPMOST if present, then place strictly at HWND_BOTTOM behind all user windows.
                if((Native.GetWindowLongPtr(win,-20).ToInt64()&0x8L)!=0)Native.SetWindowPos(win,new IntPtr(-2),0,0,0,0,0x0013);
                Native.SetWindowPos(win,new IntPtr(1),0,0,0,0,0x0013);
                suppressed=true;
            };
            Action<IntPtr> restoreFg=delegate(IntPtr rogue){
                if(foregroundBefore==IntPtr.Zero||!Native.IsWindow(foregroundBefore)||Native.GetForegroundWindow()==foregroundBefore)return;
                if(fgLocked){Native.LockSetForegroundWindow(2);fgLocked=false;}
                bool yielded=false;
                foreach(var g in guards)if(g.Window==rogue){yielded=g.YieldForeground(foregroundBefore);if(yielded)break;}
                if(!yielded&&ActivationGuard.Available&&rogue!=IntPtr.Zero&&Native.IsWindow(rogue)){
                    try{using(var tmp=new ActivationGuard(rogue,true,200))yielded=tmp.YieldForeground(foregroundBefore);}catch(Fault){}
                }
                if(!yielded)Native.SetForegroundWindow(foregroundBefore);
                fgLocked=Native.LockSetForegroundWindow(1);
            };
            while(clock.ElapsedMilliseconds<6000){
                if(clock.ElapsedMilliseconds-lastRenew>=1000){
                    foreach(var g in guards)g.Renew();
                    lastRenew=clock.ElapsedMilliseconds;
                }
                if(clock.ElapsedMilliseconds-lastFamilyScan>=120){
                    lastFamilyScan=clock.ElapsedMilliseconds;
                    var parents=ActivationGuard.ReadProcessParents();
                    if(parents!=null){
                        bool grew;
                        do{grew=false;foreach(var kv in parents)if(kv.Key!=kv.Value&&spawnedFamily.Contains(kv.Value)&&spawnedFamily.Add(kv.Key))grew=true;}while(grew);
                    }
                }
                // Early-attach ActivationGuard as soon as a newly created UI thread starts pumping messages (verified via 15ms WM_NULL probe,
                // so we never stall the loop or give up while Electron/QQ/VSCode is still initializing V8 before BrowserWindow.show()!).
                if(ActivationGuard.Available){
                    var earlyWindows=new List<Tuple<uint,IntPtr>>();
                    Native.EnumWindows(delegate(IntPtr w,IntPtr unused){
                        if(beforeHandles.Contains(w))return true;
                        uint wp;uint wt=Native.GetWindowThreadProcessId(w,out wp);
                        int tried;
                        if(wt==0||guardedThreads.Contains(wt)||(threadAttachAttempts.TryGetValue(wt,out tried)&&tried>=6))return true;
                        bool match=spawnedFamily.Contains(wp);
                        if(!match){try{using(var fp=Process.GetProcessById((int)wp))match=fp.ProcessName.Equals(exeName,StringComparison.OrdinalIgnoreCase);}catch(Exception){}}
                        if(match)earlyWindows.Add(Tuple.Create(wt,w));
                        return true;
                    },IntPtr.Zero);
                    foreach(var ew in earlyWindows){
                        if(guardedThreads.Contains(ew.Item1))continue;
                        UIntPtr pong;
                        if(Native.SendMessageTimeout(ew.Item2,0,UIntPtr.Zero,IntPtr.Zero,2,15,out pong)==IntPtr.Zero)continue;
                        int tried;threadAttachAttempts.TryGetValue(ew.Item1,out tried);
                        threadAttachAttempts[ew.Item1]=tried+1;
                        try{guards.Add(new ActivationGuard(ew.Item2,true,200));guardedThreads.Add(ew.Item1);}catch(Fault){}
                    }
                }
                bool userIdle=lastInputBefore==0||Native.LastInputTick()==lastInputBefore;
                IntPtr fgNow=Native.GetForegroundWindow();
                if(fgNow!=IntPtr.Zero&&fgNow!=foregroundBefore){
                    uint fpid;Native.GetWindowThreadProcessId(fgNow,out fpid);
                    string fproc=null;try{using(var fp=Process.GetProcessById((int)fpid))fproc=fp.ProcessName;}catch(Exception){}
                    bool isSpawned=!beforeHandles.Contains(fgNow)&&(spawnedFamily.Contains(fpid)||(fproc!=null&&fproc.Equals(exeName,StringComparison.OrdinalIgnoreCase)));
                    if(isSpawned){
                        tuckBehind(fgNow);
                        if(userIdle)restoreFg(fgNow);
                    }else if(!userIdle){
                        // User themselves clicked into another app during launch: release the temporary shield immediately!
                        unshieldFg();
                    }
                }
                var current=Engine.Windows(IntPtr.Zero);
                foreach(var w in current){
                    if(beforeHandles.Contains(w.Handle)||!Native.IsWindowVisible(w.Handle)||Native.IsIconic(w.Handle))continue;
                    if(spawnedFamily.Contains(w.Pid)||w.ProcessName.Equals(exeName,StringComparison.OrdinalIgnoreCase)){found=w;break;}
                }
                if(found!=null){
                    tuckBehind(found.Handle);
                    // Settle pass (450ms): browsers/Electron apps often call ShowWindow/SetForegroundWindow once more after initial load.
                    var settle=Stopwatch.StartNew();
                    while(settle.ElapsedMilliseconds<450){
                        System.Threading.Thread.Sleep(15);
                        if(foregroundBefore==IntPtr.Zero||IsWindowAbove(found.Handle,foregroundBefore)||Native.GetForegroundWindow()==found.Handle){
                            tuckBehind(found.Handle);
                            if(lastInputBefore==0||Native.LastInputTick()==lastInputBefore)restoreFg(found.Handle);
                        }
                    }
                    tuckBehind(found.Handle);
                    unshieldFg();
                    var fresh=Engine.Windows(IntPtr.Zero).Find(w=>w.Handle==found.Handle);
                    if(fresh!=null)found=fresh;
                    break;
                }
                System.Threading.Thread.Sleep(10);
            }
            unshieldFg();
            bool fgUnchanged=Native.GetForegroundWindow()==foregroundBefore;
            return new{
                launched=true,
                executable=exePath,
                pid=pi.ProcessId,
                windowId=found!=null?found.Handle.ToInt64().ToString():null,
                window=found!=null?found.Export():null,
                alreadyRunning=existingThreads.Count>0,
                foregroundUnchanged=fgUnchanged,
                suppressedActivation=suppressed,
                note=found!=null
                    ?"Application launched in the background without activating it. Call Snapshot/Screenshot or FindText with this windowId."
                    :"Process launched in the background, but no new visible top-level window appeared within 6s; call App(mode='list') to inspect."
            };
        }finally{
            if(fgShielded&&foregroundBefore!=IntPtr.Zero&&Native.IsWindow(foregroundBefore))
                Native.SetWindowPos(foregroundBefore,new IntPtr(-2),0,0,0,0,0x0013);
            if(fgLocked)Native.LockSetForegroundWindow(2);
            foreach(var g in guards)g.Dispose();
        }
    }
    internal static bool Matches(string value,string query){
        if(value.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)return true;
        bool wechat=query=="微信"||query.Equals("wechat",StringComparison.OrdinalIgnoreCase)||query.Equals("weixin",StringComparison.OrdinalIgnoreCase);
        return wechat&&(value.IndexOf("wechat",StringComparison.OrdinalIgnoreCase)>=0||value.IndexOf("weixin",StringComparison.OrdinalIgnoreCase)>=0||value.Contains("微信"));
    }
    private static object Inspect(string windowId){
        long id;if(!long.TryParse(windowId,out id)||id<=0)throw new Fault("invalid_argument","A native windowId is required.");
        var window=Engine.Windows(IntPtr.Zero).Find(w=>w.Handle.ToInt64()==id);
        if(window==null)throw new Fault("window_missing","Window no longer exists; list windows/apps again.");
        RequireAutomationAllowed(window.Pid,true);
        var nodes=new List<object>();bool truncated=false;var started=Stopwatch.StartNew();
        try{
            var root=AutomationElement.FromHandle(window.Handle);var queue=new Queue<Tuple<AutomationElement,int,int>>();
            queue.Enqueue(Tuple.Create(root,0,-1));
            while(queue.Count>0){
                if(nodes.Count>=200||started.ElapsedMilliseconds>2000){truncated=true;break;}
                var item=queue.Dequeue();var element=item.Item1;var state=element.Current;
                // Do not enter another application's provider or collect password values.
                if(state.ProcessId!=(int)window.Pid)continue;
                int index=nodes.Count;var r=state.BoundingRectangle;if(r.IsEmpty)r=new System.Windows.Rect(0,0,0,0);
                nodes.Add(new{index=index,parentIndex=item.Item3,name=state.IsPassword?"[password]":state.Name,controlType=state.ControlType.ProgrammaticName,automationId=state.AutomationId,enabled=state.IsEnabled,offscreen=state.IsOffscreen,password=state.IsPassword,bounds=new{x=r.X,y=r.Y,width=r.Width,height=r.Height}});
                if(item.Item2>=8){truncated=true;continue;}
                var child=TreeWalker.ControlViewWalker.GetFirstChild(element);
                while(child!=null){
                    if(queue.Count+nodes.Count>=400||started.ElapsedMilliseconds>2000){truncated=true;break;}
                    queue.Enqueue(Tuple.Create(child,item.Item2+1,index));child=TreeWalker.ControlViewWalker.GetNextSibling(child);
                }
            }
        }catch(ElementNotAvailableException){throw new Fault("window_changed","Accessibility elements changed; inspect again.");}
        uint pid;Native.GetWindowThreadProcessId(window.Handle,out pid);
        if(!Native.IsWindow(window.Handle)||pid!=window.Pid)throw new Fault("window_changed","Window identity changed during inspection.");
        return new{window=window.Export(),source="Windows.UIAutomation",readOnly=true,nodes=nodes,truncated=truncated,note="Control names/roles only; no activation, focus, invocation or input. Empty trees may mean the app exposes no accessibility provider. These nodes are not mouse observation tokens."};
    }
}
}
