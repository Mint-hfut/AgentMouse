using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace AgentPointer {
internal sealed class Fault : Exception {
    internal readonly string Code;
    internal Fault(string code,string message):base(message){Code=code;}
}
internal static class Json {
    internal static string Write(object value){return new JavaScriptSerializer{MaxJsonLength=32*1024*1024}.Serialize(value);}
    internal static Dictionary<string,object> Read(string value,int maxLength=128*1024){
        try{var result=new JavaScriptSerializer{MaxJsonLength=maxLength,RecursionLimit=20}.Deserialize<Dictionary<string,object>>(value);if(result==null)throw new Exception();return result;}
        catch(Exception){throw new Fault("invalid_json","请求必须是有效的 JSON 对象。");}
    }
    internal static string Text(Dictionary<string,object> a,string key,string fallback){
        object v;if(!a.TryGetValue(key,out v))return fallback;
        if(!(v is string))throw new Fault("invalid_argument",key+" 必须是字符串。");return (string)v;
    }
    internal static int Number(Dictionary<string,object> a,string key,int min,int max,int? fallback=null){
        object v;if(!a.TryGetValue(key,out v)){if(fallback.HasValue)return fallback.Value;throw new Fault("invalid_argument","缺少 "+key);}
        if(!(v is int)&&!(v is long))throw new Fault("invalid_argument",key+" 必须是整数。");
        long n=Convert.ToInt64(v);if(n<min||n>max)throw new Fault("invalid_argument",key+" 超出允许范围。");return (int)n;
    }
    internal static bool Flag(Dictionary<string,object> a,string key,bool fallback){
        object v;if(!a.TryGetValue(key,out v))return fallback;
        if(!(v is bool))throw new Fault("invalid_argument",key+" 必须是布尔值。");return (bool)v;
    }
}
internal sealed class WindowItem {
    internal IntPtr Handle;
    internal uint Pid;
    internal uint? ParentPid;
    internal string Name,ProcessName;
    internal int ZOrder;
    public override string ToString(){return Name+"  ·  "+ProcessName;}
    internal object Export(){
        Native.Rect r;Native.GetWindowRect(Handle,out r);int cloaked;bool hidden=Native.DwmGetWindowAttribute(Handle,14,out cloaked,4)==0&&cloaked!=0;
        bool visible=Native.IsWindowVisible(Handle),minimized=Native.IsIconic(Handle);
        var covering=new List<string>();
        if(visible&&!minimized&&!hidden){
            IntPtr above=Native.GetWindow(Handle,3);
            for(int i=0;above!=IntPtr.Zero&&i<1024;i++,above=Native.GetWindow(above,3)){
                Native.Rect b;int c;long style=Native.GetWindowLongPtr(above,-20).ToInt64();
                if(!Native.IsWindowVisible(above)||Native.IsIconic(above)||(style&0x80020)==0x80020||(Native.DwmGetWindowAttribute(above,14,out c,4)==0&&c!=0))continue;
                if(Native.GetWindowRect(above,out b)&&b.Right>r.Left&&b.Left<r.Right&&b.Bottom>r.Top&&b.Top<r.Bottom)covering.Add(above.ToInt64().ToString());
            }
        }
        string pilot=DesktopInventory.NativePilot(Pid);
        return new {windowId=Handle.ToInt64().ToString(),title=Name,process=ProcessName,pid=Pid,parentPid=ParentPid,className=Native.Class(Handle),ownerWindowId=Native.GetWindow(Handle,4).ToInt64().ToString(),zOrder=ZOrder,zOrderDirection="front-to-back",foreground=Native.GetForegroundWindow()==Handle,visible=visible,enabled=Native.IsWindowEnabled(Handle),hung=Native.IsHungAppWindow(Handle),inputState=DesktopInventory.InputState(Handle),minimized=minimized,cloaked=hidden,canCapture=visible&&!minimized&&!hidden,automationQuarantined=DesktopInventory.Quarantined(ProcessName)&&pilot==null&&!ActivationGuard.Available,activationGuard=ActivationGuard.Available,accessibilityQuarantined=DesktopInventory.Quarantined(ProcessName),nativePilot=pilot,bounds=new{x=r.Left,y=r.Top,width=r.Width,height=r.Height},overlappingWindowsAbove=covering,occlusionAssessment="bounding-rectangle overlap; transparent/shaped windows may differ"};
    }
}
internal sealed class Observation {
    internal string Token;
    internal Native.Rect Bounds;
    internal long At;
    internal List<ObservedWindow> Windows;
    internal ObservedWindow Target;
    internal long FrameTimestamp;
    internal string ImageHash;
    internal string RelatedWindows;
    internal int Uses;
}
internal sealed class CaptureImage {
    public string mimeType,data,captureMethod,contentHash,cropHash;
    public int x,y,width,height,sourceWidth,sourceHeight;
    public int diffPixels=-1,diffWidth,diffHeight;
    public double scaleX,scaleY;
    public long frameTimestamp100ns;
    public bool frameChanged;
    public OcrOutput ocr;
}
internal sealed class ObservedWindow {
    internal IntPtr Handle;
    internal uint Pid;
    internal Native.Rect Bounds;
    internal bool Explicit;
}
internal sealed class InputTracker {
    private static readonly int[] PhysicalButtons={1,2,4,5,6};
    private long last;
    private long lastSwitchInput;
    private int sequence;
    private readonly object pointerLock=new object();
    private readonly Dictionary<ushort,long> pressedKeys=new Dictionary<ushort,long>();
    private bool hasPointer;
    private Native.Point previousPointer;
    internal long Last {get{return Interlocked.Read(ref last);}}
    internal long LastSwitchInput {get{return Interlocked.Read(ref lastSwitchInput);}}
    internal int Sequence {get{return Interlocked.CompareExchange(ref sequence,0,0);}}
    internal static long Now {get{return Stopwatch.GetTimestamp();}}
    internal static double Milliseconds(long start){return (Now-start)*1000.0/Stopwatch.Frequency;}
    internal void Mark(){Interlocked.Exchange(ref last,Now);Interlocked.Increment(ref sequence);}
    internal void TrackPointer(Native.Point point){
        lock(pointerLock){
            if(hasPointer&&(point.X!=previousPointer.X||point.Y!=previousPointer.Y))Mark();
            previousPointer=point;hasPointer=true;
        }
    }
    internal void Read(IntPtr raw){
        uint size=0,header=(uint)Marshal.SizeOf(typeof(Native.RawHeader));
        if(Native.GetRawInputData(raw,0x10000003,IntPtr.Zero,ref size,header)==uint.MaxValue||size<header||size>4096)return;
        IntPtr data=Marshal.AllocHGlobal((int)size);
        try{
            if(Native.GetRawInputData(raw,0x10000003,data,ref size,header)!=size)return;
            var h=(Native.RawHeader)Marshal.PtrToStructure(data,typeof(Native.RawHeader));
            if(h.device==IntPtr.Zero&&h.type!=1)return;
            if(h.type==0&&size>=header+24){
                IntPtr m=IntPtr.Add(data,(int)header);
                short btnFlags=Marshal.ReadInt16(m,4);
                if(btnFlags!=0||Marshal.ReadInt32(m,12)!=0||Marshal.ReadInt32(m,16)!=0)Mark();
                // Physical mouse button press (left/right/middle/x1/x2 down) can intentionally switch windows.
                if((btnFlags&0x0155)!=0)Interlocked.Exchange(ref lastSwitchInput,Now);
            } else if(h.type==1&&size>=header+16){
                Mark();
                ushort flags=(ushort)Marshal.ReadInt16(IntPtr.Add(data,(int)header+2));
                ushort vkey=(ushort)Marshal.ReadInt16(IntPtr.Add(data,(int)header+6));
                bool isUp=(flags&1)!=0;
                if(StandardKey(vkey)){
                    lock(pressedKeys){
                        if(isUp)pressedKeys.Remove(vkey);
                        else pressedKeys[vkey]=Now;
                    }
                }
                // Physical Alt, Win, or Tab press can intentionally switch foreground windows (Alt+Tab / Win+Tab).
                if(!isUp&&(vkey==0x12||vkey==0x5B||vkey==0x5C||vkey==0x09))Interlocked.Exchange(ref lastSwitchInput,Now);
            }
        }finally{Marshal.FreeHGlobal(data);}
    }
    internal static bool AnyMouseButtonDown(){
        foreach(int b in PhysicalButtons)if((Native.GetAsyncKeyState(b)&0x8000)!=0)return true;
        return false;
    }
    private bool AnyKeyboardKeyDown(){
        lock(pressedKeys){
            if(pressedKeys.Count==0)return false;
            List<ushort> stale=null;
            foreach(var kv in pressedKeys)if(Milliseconds(kv.Value)>8000){if(stale==null)stale=new List<ushort>();stale.Add(kv.Key);}
            if(stale!=null)foreach(var k in stale)pressedKeys.Remove(k);
            return pressedKeys.Count>0;
        }
    }
    private static bool StandardKey(int key){
        return (key>=0x08&&key<=0x09)||key==0x0D||(key>=0x10&&key<=0x12)||key==0x1B||(key>=0x20&&key<=0x2E)||(key>=0x30&&key<=0x5D)||(key>=0x60&&key<=0x87)||(key>=0xA0&&key<=0xA5)||(key>=0xBA&&key<=0xDF);
    }
    internal bool Busy(){
        Native.Point p;if(Native.GetCursorPos(out p))TrackPointer(p);
        if(Last!=0&&Milliseconds(Last)<650)return true;
        if(AnyMouseButtonDown())return true;
        // Track held keys from RawInput instead of calling GetAsyncKeyState(0x08..0xDF),
        // which would globally consume Windows' bit-0 key-press latch for Esc/Ctrl in other apps.
        return AnyKeyboardKeyDown();
    }
}
internal sealed class TouchBackend {
    internal volatile bool Active;
    internal Native.Point Last;
    private bool ready;
    private void Ensure(){if(!ready){if(!Native.InitializeTouchInjection(1,3))throw new Fault("touch_unavailable","系统无法初始化触摸输入："+Marshal.GetLastWin32Error());ready=true;}}
    private void Frame(Native.Point point,uint flags){
        Ensure();
        var c=new Native.TouchInfo();
        c.pointer.pointerType=2;c.pointer.pointerId=0;c.pointer.pointerFlags=flags;c.pointer.pixel=point;
        c.mask=7;c.contact=new Native.Rect{Left=point.X-2,Top=point.Y-2,Right=point.X+2,Bottom=point.Y+2};
        c.orientation=90;c.pressure=512;
        for(int attempt=0;attempt<5;attempt++){
            if(Native.InjectTouchInput(1,new[]{c})){Last=point;return;}
            int error=Marshal.GetLastWin32Error();
            if(error!=21)throw new Fault("touch_failed","触摸输入失败："+error+" (flags="+flags+")。结果可能未完成，请重新观察。");
            Thread.Sleep(2);
        }
        throw new Fault("touch_failed","触摸通道暂未就绪，请重新观察。");
    }
    internal void Down(Native.Point p){Frame(p,Native.INRANGE|Native.INCONTACT|Native.DOWN);Active=true;}
    internal void Move(Native.Point p){Frame(p,Native.INRANGE|Native.INCONTACT|Native.UPDATE);}
    internal void Up(){if(!Active)return;Frame(Last,Native.UP);Active=false;}
    internal void Cancel(){if(!Active)return;Frame(Last,Native.CANCELED|Native.UP);Active=false;}
}
internal struct GestureSample { public double T; public Native.Point P; }
/// <summary>Pointer trajectories. Humanized paths use a minimum-jerk speed profile, smooth lateral tremor,
/// a small overshoot with correction and irregular 7-16 ms sampling, like a real hand on a mouse.</summary>
internal static class Motion {
    internal static double MinJerk(double x){return x*x*x*(10-15*x+6*x*x);}
    private static double Clamp(double v,double lo,double hi){return v<lo?lo:v>hi?hi:v;}
    internal static List<GestureSample> Trajectory(List<Native.Point> path,int duration,bool humanize,Random rng){
        var pts=new List<double[]>();
        foreach(var p in path)if(pts.Count==0||pts[pts.Count-1][0]!=p.X||pts[pts.Count-1][1]!=p.Y)pts.Add(new double[]{p.X,p.Y});
        if(pts.Count==1)pts.Add(new double[]{pts[0][0],pts[0][1]});
        if(humanize&&pts.Count>=2){
            var a=pts[pts.Count-2];var b=pts[pts.Count-1];double dx=b[0]-a[0],dy=b[1]-a[1],len=Math.Sqrt(dx*dx+dy*dy);
            if(len>=40){double over=Math.Min(9,2+len*0.025)*(0.6+rng.NextDouble()*0.7);pts.Insert(pts.Count-1,new double[]{b[0]+dx/len*over,b[1]+dy/len*over+(rng.NextDouble()-0.5)*2});}
        }
        var cumulative=new double[pts.Count];
        for(int i=1;i<pts.Count;i++){double dx=pts[i][0]-pts[i-1][0],dy=pts[i][1]-pts[i-1][1];cumulative[i]=cumulative[i-1]+Math.Sqrt(dx*dx+dy*dy);}
        double total=cumulative[pts.Count-1];
        double amp=humanize?Math.Min(1.8,0.35+total*0.004):0,f1=1+rng.NextDouble()*1.5,f2=2.5+rng.NextDouble()*2,p1=rng.NextDouble()*6.283,p2=rng.NextDouble()*6.283;
        var samples=new List<GestureSample>();double t=0;Native.Point previous=new Native.Point(int.MinValue,int.MinValue);
        while(true){
            double frac=duration<=0?1:Math.Min(1,t/duration),s=humanize?MinJerk(frac):frac,d=s*total;
            int seg=1;while(seg<pts.Count-1&&cumulative[seg]<d)seg++;
            double length=cumulative[seg]-cumulative[seg-1],u=length<=0?1:(d-cumulative[seg-1])/length;
            double x=pts[seg-1][0]+(pts[seg][0]-pts[seg-1][0])*u,y=pts[seg-1][1]+(pts[seg][1]-pts[seg-1][1])*u;
            if(humanize&&length>0){
                double ux=(pts[seg][0]-pts[seg-1][0])/length,uy=(pts[seg][1]-pts[seg-1][1])/length;
                double n=amp*Math.Sin(Math.PI*frac)*(0.7*Math.Sin(f1*frac*6.283+p1)+0.3*Math.Sin(f2*frac*6.283+p2));
                x+=-uy*n;y+=ux*n;
            }
            var point=frac>=1?path[path.Count-1]:new Native.Point((int)Math.Round(x),(int)Math.Round(y));
            if(point.X!=previous.X||point.Y!=previous.Y||frac>=1){samples.Add(new GestureSample{T=t,P=point});previous=point;}
            if(frac>=1)break;
            t+=humanize?7+rng.NextDouble()*9:12;
        }
        return samples;
    }
    /// <summary>A short approach from a nearby point, so targets receive hover moves before a press.</summary>
    internal static List<Native.Point> Approach(Native.Point to,Native.Rect bounds,Random rng){
        var result=new List<Native.Point>();
        if(bounds.Width<12||bounds.Height<12)return result;
        double angle=rng.NextDouble()*Math.PI*2,distance=24+rng.NextDouble()*48;
        double sx=Clamp(to.X+Math.Cos(angle)*distance,bounds.Left+2,bounds.Right-3),sy=Clamp(to.Y+Math.Sin(angle)*distance,bounds.Top+2,bounds.Bottom-3);
        int steps=3+rng.Next(3);
        for(int i=0;i<steps;i++){double f=MinJerk((double)i/steps);result.Add(new Native.Point((int)Math.Round(sx+(to.X-sx)*f),(int)Math.Round(sy+(to.Y-sy)*f)));}
        return result;
    }
}
/// <summary>Activation protection kept across consecutive actions on one target; hooks stay attached while
/// protection itself is toggled on only while an agent action is in flight so the user is never blocked between actions.</summary>
internal sealed class GuardSession : IDisposable {
    internal IntPtr Target;internal uint Pid;internal ActivationGuard Main;
    internal List<ActivationGuard> Companions=new List<ActivationGuard>();
    internal HashSet<uint> GuardedCompanionThreads=new HashSet<uint>();
    internal long LastUsed;
    internal long LastCompanionScan;
    internal bool FocusActivated;
    internal IntPtr LastVirtualFocus;
    internal void BeginAction(){Main.SetProtecting(true);foreach(var c in Companions)c.SetProtecting(true);LastUsed=InputTracker.Now;}
    internal void EndAction(){if(Main!=null)Main.SetProtecting(false);foreach(var c in Companions)c.SetProtecting(false);LastUsed=InputTracker.Now;}
    internal void Renew(){Main.Renew();foreach(var c in Companions)c.Renew();LastUsed=InputTracker.Now;}
    internal void RenewLease(){if(Main!=null)Main.Renew();foreach(var c in Companions)c.Renew();}
    internal void SetModifiers(int mask){Main.SetModifiers(mask);}
    /// <summary>Synthesizes virtual focus messages directly to the background window while protection is active.
    /// For Qt windows, only sends WM_SETFOCUS (not WM_ACTIVATE) to avoid triggering QEvent::WindowActivate foreground raises.</summary>
    internal void EnsureVirtualFocus(IntPtr receiver,bool sendActivate=false,bool force=false){
        if(Main==null||receiver==IntPtr.Zero)return;
        Main.SetVirtualFocus(receiver);
        if(Native.GetForegroundWindow()==Target)return;
        UIntPtr unused;
        if(sendActivate&&(!FocusActivated||force)){
            Native.SendMessageTimeout(Target,Native.ACTIVATE,new UIntPtr(1),IntPtr.Zero,2,200,out unused);
            FocusActivated=true;
        }
        if(LastVirtualFocus!=receiver||force){
            Native.SendMessageTimeout(receiver,Native.SETFOCUS,UIntPtr.Zero,IntPtr.Zero,2,200,out unused);
            LastVirtualFocus=receiver;
        }
    }
    internal void RefreshCompanions(){
        if(Main==null||InputTracker.Milliseconds(LastCompanionScan)<800)return;
        LastCompanionScan=InputTracker.Now;
        try{
            var added=ActivationGuard.ProtectRelatedWindows(Target,GuardedCompanionThreads);
            foreach(var c in added){Companions.Add(c);GuardedCompanionThreads.Add(c.Thread);}
        }catch(Fault){}
    }
    internal void ReleaseVirtualFocus(){
        if(Target==IntPtr.Zero||!Native.IsWindow(Target))return;
        if(Native.GetForegroundWindow()==Target){FocusActivated=false;LastVirtualFocus=IntPtr.Zero;return;}
        UIntPtr unused;
        if(LastVirtualFocus!=IntPtr.Zero&&Native.IsWindow(LastVirtualFocus)){
            Native.SendMessageTimeout(LastVirtualFocus,Native.KILLFOCUS,UIntPtr.Zero,IntPtr.Zero,2,150,out unused);
        }
        if(FocusActivated){
            Native.SendMessageTimeout(Target,Native.ACTIVATE,UIntPtr.Zero,IntPtr.Zero,2,150,out unused);
        }
        if(Main!=null)Main.SetVirtualFocus(IntPtr.Zero);
        FocusActivated=false;LastVirtualFocus=IntPtr.Zero;
    }
    public void Dispose(){
        try{ReleaseVirtualFocus();}catch(Exception){}
        foreach(var c in Companions)c.Dispose();Companions.Clear();GuardedCompanionThreads.Clear();
        if(Main!=null)Main.Dispose();Main=null;FocusActivated=false;LastVirtualFocus=IntPtr.Zero;
    }
}
internal sealed class KeyStroke { internal uint Vk; internal int Modifiers; internal char Char; }
internal sealed class Engine {
    internal const string Version="0.8.3";
    internal const int GuardIdleMilliseconds=20000;
    internal const int ObservationValidMs=1800000;
    internal const int MaxObservationUses=1000;
    internal static int FlushTimeoutMs=3000;
    internal static readonly string[] Buttons={"left","right","middle","x1","x2"};
    internal readonly InputTracker Human=new InputTracker();
    internal readonly TouchBackend Touch=new TouchBackend();
    private readonly object sync=new object();
    private readonly object operation=new object();
    private Observation observation;
    private readonly Dictionary<IntPtr,Tuple<uint,long,string>> actionFrames=new Dictionary<IntPtr,Tuple<uint,long,string>>();
    private readonly Dictionary<IntPtr,string> actionWindows=new Dictionary<IntPtr,string>();
    private readonly Dictionary<IntPtr,Tuple<string,Native.Point>> actionPoints=new Dictionary<IntPtr,Tuple<string,Native.Point>>();
    private readonly Dictionary<IntPtr,Tuple<uint,string>> captureHashes=new Dictionary<IntPtr,Tuple<uint,string>>();
    private readonly Dictionary<IntPtr,IntPtr> keyboardReceivers=new Dictionary<IntPtr,IntPtr>();
    private readonly Dictionary<IntPtr,Native.Point> lastClickPoints=new Dictionary<IntPtr,Native.Point>();
    private readonly HashSet<IntPtr> wokenOcclusionWindows=new HashSet<IntPtr>();
    private readonly object sentinelLock=new object();
    private HashSet<uint> sentinelPids=new HashSet<uint>();
    private HashSet<string> sentinelNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private IntPtr sentinelUserForeground;
    private int sentinelRecoveries;
    private int sentinelBusy;
    private readonly Random random=new Random();
    private Task<object> windowCapture;
    private GuardSession guards;
    private volatile bool guardsStale;
    private IntPtr heldReceiver;
    private readonly System.Threading.Timer guardReaper;
    internal volatile bool Armed,Stopped,Busy;
    internal volatile bool InputMonitoringReady;
    internal volatile bool MessageButtonHeld;
    private long lastActivity=InputTracker.Now;
    internal double IdleSeconds {get{return InputTracker.Milliseconds(Interlocked.Read(ref lastActivity))/1000.0;}}
    internal void TouchActivity(){Interlocked.Exchange(ref lastActivity,InputTracker.Now);}
    internal volatile string Mode="background";
    internal volatile string Message="已暂停，等待 Agent 按本次任务授权启用。";
    internal volatile string PauseShortcut="尚未注册";
    internal volatile int X,Y;
    private int cancelGeneration;
    internal IntPtr Owner;
    internal IntPtr FixtureWindow;
    internal Engine(){guardReaper=new System.Threading.Timer(delegate{ReapGuards();},null,1000,1000);}
    internal void Enable(){
        if(Stopped||!InputMonitoringReady)throw new Fault("input_monitor_unavailable","输入监测尚未就绪，不能启用操作。");
        if(WindowCapture.HelperActive)throw new Fault("capture_busy","截图进程仍在运行，不能重新启用输入。");
        TryClearHeld();
        if(Touch.Active||MessageButtonHeld)throw new Fault("contact_unreleased","仍有未确认释放的按键或触点，禁止重新启用。");
        Armed=true;TouchActivity();Message="操作已按本次明确授权启用；检测到新的用户输入时会等待。";
    }
    internal void Pause(string reason){
        Armed=false;Interlocked.Increment(ref cancelGeneration);Message=reason;guardsStale=true;
        wokenOcclusionWindows.Clear();
        lock(sentinelLock){sentinelPids.Clear();sentinelNames.Clear();sentinelUserForeground=IntPtr.Zero;}
        ReapGuards();
        if(windowCapture!=null)try{WindowCapture.Reset();}catch(Fault error){Message=reason+" "+error.Message;}
    }
    internal void RegisterBackgroundTarget(uint pid,IntPtr userForeground){
        if(FixtureWindow!=IntPtr.Zero||pid==0)return;
        var fam=ProcessFamily(pid);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(uint p in fam){
            try{using(var proc=Process.GetProcessById((int)p))if(!string.IsNullOrEmpty(proc.ProcessName))names.Add(proc.ProcessName);}catch(Exception){}
        }
        if(names.Contains("Weixin")||names.Contains("WeChat")){names.Add("Weixin");names.Add("WeChat");names.Add("WeChatAppEx");}
        lock(sentinelLock){
            sentinelPids=fam;
            sentinelNames=names;
            if(userForeground!=IntPtr.Zero&&Native.IsWindow(userForeground)){
                uint fgPid;Native.GetWindowThreadProcessId(userForeground,out fgPid);
                if(!fam.Contains(fgPid))sentinelUserForeground=userForeground;
            }
        }
    }
    /// <summary>Event-driven WinEvent fallback: if a sub-window/popup of an actively automated background app
    /// unexpectedly steals foreground or rises above the user's window while the user did NOT click or press Alt/Win,
    /// immediately push it to HWND_BOTTOM and yield foreground back to the user's window.</summary>
    internal void HandleSentinelEvent(uint eventType,IntPtr hwnd){
        if(!Armed||Stopped||FixtureWindow!=IntPtr.Zero||hwnd==IntPtr.Zero||hwnd==Owner)return;
        if(IdleSeconds>25.0)return;
        if(!Native.IsWindow(hwnd)||Native.GetAncestor(hwnd,2)!=hwnd)return;
        uint pid;Native.GetWindowThreadProcessId(hwnd,out pid);
        if(pid==0)return;
        IntPtr userFg;bool watched;
        lock(sentinelLock){
            watched=sentinelPids.Contains(pid);
            if(!watched&&sentinelNames.Count>0){
                try{using(var proc=Process.GetProcessById((int)pid))if(sentinelNames.Contains(proc.ProcessName)){sentinelPids.Add(pid);watched=true;}}catch(Exception){}
            }
            if(!watched){
                // Track the user's real foreground window whenever they switch among non-target apps.
                if(eventType==0x0003u&&Native.IsWindowVisible(hwnd))sentinelUserForeground=hwnd;
                return;
            }
            userFg=sentinelUserForeground;
        }
        // Never interfere if the user physically clicked a mouse button or pressed Alt/Win/Tab within the last 450ms!
        long sw=Human.LastSwitchInput;
        if((sw!=0&&InputTracker.Milliseconds(sw)<450.0)||InputTracker.AnyMouseButtonDown()){
            // If the user deliberately brought the watched app to foreground, yield ownership so its popups aren't tucked.
            if(eventType==0x0003u&&Native.IsWindowVisible(hwnd)){
                lock(sentinelLock){sentinelPids.Clear();sentinelNames.Clear();sentinelUserForeground=hwnd;}
            }
            return;
        }
        if(userFg==IntPtr.Zero||!Native.IsWindow(userFg)||userFg==hwnd)return;
        bool stoleFg=Native.GetForegroundWindow()==hwnd;
        bool roseAbove=eventType==0x8002u&&Native.IsWindowVisible(hwnd)&&Above(hwnd,userFg);
        if(!stoleFg&&!roseAbove)return;
        // Synchronously tuck to HWND_BOTTOM (<0.1ms, never blocks MainForm's UI pump).
        if((Native.GetWindowLongPtr(hwnd,-20).ToInt64()&0x8L)!=0)Native.SetWindowPos(hwnd,new IntPtr(-2),0,0,0,0,0x0013);
        Native.SetWindowPos(hwnd,new IntPtr(1),0,0,0,0,0x0013);
        Interlocked.Increment(ref sentinelRecoveries);
        if(stoleFg&&Interlocked.CompareExchange(ref sentinelBusy,1,0)==0){
            IntPtr rogue=hwnd,restore=userFg;
            ThreadPool.QueueUserWorkItem(delegate{
                try{RecoverForeground(rogue,restore,null);}
                catch(Exception){}
                finally{Interlocked.Exchange(ref sentinelBusy,0);}
            });
        }
    }
    internal void Shutdown(){
        Stopped=true;Pause("程序正在退出。");
        try{guardReaper.Dispose();}catch(Exception){}
        lock(operation){ReleaseGuards();}
        try{WindowCapture.Reset();}catch(Exception){}
    }
    private void ReapGuards(){
        if(!Monitor.TryEnter(operation))return;
        try{
            var g=guards;
            if(g!=null){
                if(guardsStale||InputTracker.Milliseconds(g.LastUsed)>GuardIdleMilliseconds){guards=null;g.Dispose();}
                else g.RenewLease();
            }
        }
        catch(Exception){}
        finally{Monitor.Exit(operation);}
    }
    private void ReleaseGuards(){var g=guards;guards=null;if(g!=null)g.Dispose();}
    /// <summary>Walks GW_OWNER on the same (PID, thread) to find the stable root window for ActivationGuard,
    /// avoiding subclassing transient popups like Qt51514QWindowToolSaveBits.</summary>
    private static IntPtr GuardAnchor(IntPtr target,uint pid,uint thread){
        IntPtr cur=target;
        for(int i=0;i<8;i++){
            IntPtr owner=Native.GetWindow(cur,4);
            if(owner==IntPtr.Zero||!Native.IsWindow(owner))break;
            uint opid;uint othread=Native.GetWindowThreadProcessId(owner,out opid);
            if(opid!=pid||othread!=thread)break;
            cur=owner;
        }
        if(cur==target&&(Native.GetWindowLongPtr(target,-20).ToInt64()&0x80L)!=0){
            IntPtr fallback=IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr w,IntPtr unused){
                if(w==target||!Native.IsWindowVisible(w)||Native.IsIconic(w))return true;
                uint wpid;uint wthread=Native.GetWindowThreadProcessId(w,out wpid);
                if(wpid==pid&&wthread==thread&&(Native.GetWindowLongPtr(w,-20).ToInt64()&0x80L)==0){fallback=w;return false;}
                return true;
            },IntPtr.Zero);
            if(fallback!=IntPtr.Zero)cur=fallback;
        }
        return cur;
    }
    private GuardSession AcquireGuards(ObservedWindow target){
        uint pid;uint thread=Native.GetWindowThreadProcessId(target.Handle,out pid);
        var g=guards;
        if(g!=null&&(guardsStale||InputTracker.Milliseconds(g.LastUsed)>GuardIdleMilliseconds||!g.Main.Alive)){
            guards=null;g.Dispose();g=null;
        }
        guardsStale=false;
        // Seamless zero-gap promotion when switching between parent/child processes (e.g. Weixin <-> WeChatAppEx):
        // if the new target's thread is ALREADY guarded as a companion on the exact anchor HWND, swap Main <-> Companion
        // with ZERO teardown and ZERO unguarded millisecond gap!
        if(g!=null&&(g.Pid!=target.Pid||g.Main.Thread!=thread)){
            IntPtr anchor=GuardAnchor(target.Handle,target.Pid,thread);
            int idx=g.Companions.FindIndex(c=>c.Thread==thread&&c.Window==anchor&&c.Alive);
            if(idx>=0){
                var promoted=g.Companions[idx];
                var demoted=g.Main;
                g.Companions[idx]=demoted;
                g.GuardedCompanionThreads.Remove(promoted.Thread);
                g.GuardedCompanionThreads.Add(demoted.Thread);
                g.Main=promoted;g.Target=anchor;g.Pid=target.Pid;g.FocusActivated=false;g.LastVirtualFocus=IntPtr.Zero;
            }else{
                // Overlapping handoff: attach the NEW guard FIRST (incrementing global_guard_active refcount)
                // BEFORE disposing the old guard so there is ZERO unguarded gap where a newly loaded page can flash!
                var old=g;guards=null;g=null;
                try{
                    var main=new ActivationGuard(anchor,true);
                    g=new GuardSession{Target=anchor,Pid=target.Pid,Main=main,LastCompanionScan=InputTracker.Now};
                    try{
                        g.Companions=ActivationGuard.ProtectRelatedWindows(anchor,g.GuardedCompanionThreads);
                        foreach(var c in g.Companions)g.GuardedCompanionThreads.Add(c.Thread);
                    }catch(Fault){}
                    guards=g;
                }finally{
                    old.Dispose();
                }
            }
        }
        if(g==null){
            IntPtr anchor=GuardAnchor(target.Handle,target.Pid,thread);
            var main=new ActivationGuard(anchor,true);
            g=new GuardSession{Target=anchor,Pid=target.Pid,Main=main,LastCompanionScan=InputTracker.Now};
            try{
                g.Companions=ActivationGuard.ProtectRelatedWindows(anchor,g.GuardedCompanionThreads);
                foreach(var c in g.Companions)g.GuardedCompanionThreads.Add(c.Thread);
            }catch(Fault){}
            guards=g;
        }else{
            g.RefreshCompanions();
        }
        g.BeginAction();return g;
    }
    /// <summary>A release that timed out is still queued; once the receiver drains its sent queue it was processed.</summary>
    private void TryClearHeld(){
        if(!MessageButtonHeld)return;
        IntPtr receiver=heldReceiver;if(receiver==IntPtr.Zero)return;
        if(!Native.IsWindow(receiver)||Native.Flush(receiver,80)){MessageButtonHeld=false;heldReceiver=IntPtr.Zero;}
    }
    internal static List<WindowItem> Windows(IntPtr exclude){
        var items=new List<WindowItem>();
        var parents=ActivationGuard.ReadProcessParents();
        Native.EnumWindows(delegate(IntPtr w,IntPtr unused){
            uint pid;Native.GetWindowThreadProcessId(w,out pid);
            if(w==exclude)return true;
            if((Native.GetWindowLongPtr(w,-20).ToInt64()&0x80020)==0x80020)return true;
            string title=Native.Title(w);if(title.Length==0&&!Native.IsWindowVisible(w))return true;
            Native.Rect r;if(!Native.GetWindowRect(w,out r)||(!Native.IsIconic(w)&&(r.Width<20||r.Height<20)))return true;
            string process="未知程序";try{process=Process.GetProcessById((int)pid).ProcessName;}catch(ArgumentException){}
            uint parent;items.Add(new WindowItem{Handle=w,Pid=pid,ParentPid=parents!=null&&parents.TryGetValue(pid,out parent)?(uint?)parent:null,Name=title,ProcessName=process,ZOrder=items.Count});return true;
        },IntPtr.Zero);return items;
    }
    private static HashSet<uint> ProcessFamily(uint pid){
        var parents=ActivationGuard.ReadProcessParents();
        uint rootPid=pid;string rootName=null;
        try{using(var p=Process.GetProcessById((int)pid))rootName=p.ProcessName;}catch(Exception){}
        if(parents!=null){
            for(int hop=0;hop<4;hop++){
                uint ppid;if(!parents.TryGetValue(rootPid,out ppid)||ppid==0||ppid==rootPid)break;
                string pname=null;try{using(var p=Process.GetProcessById((int)ppid))pname=p.ProcessName;}catch(Exception){}
                if(string.IsNullOrEmpty(pname))break;
                bool same=(!string.IsNullOrEmpty(rootName)&&pname.Equals(rootName,StringComparison.OrdinalIgnoreCase))
                    ||(DesktopInventory.Quarantined(rootName??"")&&DesktopInventory.Quarantined(pname));
                if(!same)break;
                rootPid=ppid;rootName=pname;
            }
        }
        var family=new HashSet<uint>{rootPid,pid};if(parents==null)return family;
        bool changed;do{changed=false;foreach(var entry in parents)if(entry.Key!=entry.Value&&family.Contains(entry.Value)&&family.Add(entry.Key))changed=true;}while(changed);
        return family;
    }
    internal object Status(){
        Native.Point real;bool available=Native.GetCursorPos(out real);
        IntPtr foreground=Native.GetForegroundWindow();uint foregroundPid;Native.GetWindowThreadProcessId(foreground,out foregroundPid);
        string foregroundProcess=null;try{if(foregroundPid!=0)using(var p=Process.GetProcessById((int)foregroundPid))foregroundProcess=p.ProcessName;}catch(Exception){}
        return new{controllerVersion=Version,activationGuard=ActivationGuard.Available,captureSettleMilliseconds=WindowCapture.SettleMilliseconds,backgroundWindowCapture=true,isolatedWindowCapture=true,windowIdentityGuard=true,targetQuarantine=true,postActionFrameGuard=true,windowMessageGestures=true,
            backgroundKeyboard=true,nativeHover=true,buttons=Buttons,maxClickCount=3,humanizedGestures=true,horizontalWheel=true,modifierClicks=true,reusableObservations=true,localOcr=Ocr.Available,backgroundSentinel=true,sentinelRecoveries=Interlocked.CompareExchange(ref sentinelRecoveries,0,0),
            foregroundWindowId=foreground.ToInt64().ToString(),foregroundProcessId=foregroundPid,foregroundProcess=foregroundProcess,windowZOrder=CaptureWindows().ConvertAll<string>(w=>w.Handle.ToInt64().ToString()),humanInputSequence=Human.Sequence,backgroundButtonHeld=MessageButtonHeld,armed=Armed,mode=Mode,scope="desktop",pointer=new{x=X,y=Y,visible=false},
        systemPointer=new{x=real.X,y=real.Y,available=available},overlayBounds=(object)null,message=Message,pauseShortcut=PauseShortcut,
        limitations=new[]{"后台窗口消息的兼容性取决于目标程序；键盘以窗口消息投递，不经过系统输入法和真实键盘焦点。","跨窗口系统拖放未实现；Chromium 内嵌页面的键盘请改用浏览器通道。","当前同一时刻仅支持一个 Agent 控制会话。","没有 SendInput 或真实鼠标瞬移兜底。"}};}
    internal object Dispatch(Dictionary<string,object> request){
        string method=Json.Text(request,"method","");
        switch(method){
        case "status":return Status();
        case "list_windows":TouchActivity();var ws=Windows(Owner);return ws.ConvertAll<object>(w=>w.Export());
        case "pause":Pause("Agent 已请求暂停。");return Status();
        case "enable":if(Mode!="background")throw new Fault("unsupported","MCP 启用仅支持后台消息模式，不会自动启用实验性触摸。");Enable();return Status();
        case "release_capture":if(windowCapture!=null)WindowCapture.Reset();guardsStale=true;ReapGuards();return Status();
        case "observe":TouchActivity();lock(operation){Busy=true;try{return Observe(request);}finally{Busy=false;TouchActivity();}}
        case "read_text":TouchActivity();lock(operation){Busy=true;try{return ReadText(request);}finally{Busy=false;TouchActivity();}}
        case "scroll_find":TouchActivity();lock(operation){Busy=true;try{return ScrollFind(request);}finally{Busy=false;TouchActivity();}}
        case "move":{
            TouchActivity();
            if(request.ContainsKey("observationId")){lock(operation){Busy=true;try{return Act(request,"hover");}finally{Busy=false;TouchActivity();}}}
            var p=ReadPoint(request,"x","y");X=p.X;Y=p.Y;return new{x=X,y=Y,note="仅更新 Agent 坐标；带 observationId 与 windowId 时执行后台悬停。"};
        }
        case "hover":TouchActivity();lock(operation){Busy=true;try{return Act(request,"hover");}finally{Busy=false;TouchActivity();}}
        case "click":TouchActivity();lock(operation){Busy=true;try{return Act(request,"click");}finally{Busy=false;TouchActivity();}}
        case "drag":TouchActivity();lock(operation){Busy=true;try{return Act(request,"drag");}finally{Busy=false;TouchActivity();}}
        case "scroll":TouchActivity();lock(operation){Busy=true;try{return Act(request,"scroll");}finally{Busy=false;TouchActivity();}}
        case "type":TouchActivity();lock(operation){Busy=true;try{return Keyboard(request,true);}finally{Busy=false;TouchActivity();}}
        case "key":TouchActivity();lock(operation){Busy=true;try{return Keyboard(request,false);}finally{Busy=false;TouchActivity();}}
        default:throw new Fault("unknown_method","未知操作："+method);
        }
    }
    private static Native.Rect Bounds(IntPtr window){Native.Rect r;if(!Native.GetWindowRect(window,out r)||r.Width<=0||r.Height<=0)throw new Fault("window_missing","无法取得窗口位置。");return r;}
    private static Native.Rect DesktopBounds(){var r=SystemInformation.VirtualScreen;return new Native.Rect{Left=r.Left,Top=r.Top,Right=r.Right,Bottom=r.Bottom};}
    private static bool SameBounds(Native.Rect a,Native.Rect b){return a.Left==b.Left&&a.Top==b.Top&&a.Right==b.Right&&a.Bottom==b.Bottom;}
    private List<ObservedWindow> CaptureWindows(){
        var list=new List<ObservedWindow>();
        Native.EnumWindows(delegate(IntPtr w,IntPtr unused){
            if(w==Owner||!Native.IsWindowVisible(w)||Native.IsIconic(w))return true;
            long style=Native.GetWindowLongPtr(w,-20).ToInt64();int cloaked;
            if((style&0x80020)==0x80020||(Native.DwmGetWindowAttribute(w,14,out cloaked,4)==0&&cloaked!=0))return true;
            Native.Rect bounds;if(!Native.GetWindowRect(w,out bounds)||bounds.Width<=0||bounds.Height<=0)return true;
            uint pid;Native.GetWindowThreadProcessId(w,out pid);list.Add(new ObservedWindow{Handle=w,Pid=pid,Bounds=bounds});return true;
        },IntPtr.Zero);return list;
    }
    private static Native.Rect? ReadRegion(Dictionary<string,object> a){
        object value;if(!a.TryGetValue("region",out value)||value==null)return null;
        var map=value as Dictionary<string,object>;
        if(map==null)throw new Fault("invalid_argument","region 必须是 {x, y, width, height} 对象。");
        int x=Json.Number(map,"x",-50000,50000),y=Json.Number(map,"y",-50000,50000),w=Json.Number(map,"width",16,50000),h=Json.Number(map,"height",16,50000);
        return new Native.Rect{Left=x,Top=y,Right=x+w,Bottom=y+h};
    }
    private object Observe(Dictionary<string,object> a){
        return Observe(Json.Flag(a,"screenshot",true),Json.Text(a,"windowId",""),Json.Text(a,"capture","desktop"),Json.Number(a,"maxDimension",200,4096,1280),Json.Text(a,"format","png"),ReadRegion(a),Json.Text(a,"regionSpace","window"),Json.Flag(a,"ocr",false),Json.Text(a,"query",""));
    }
    private object Observe(bool screenshot,string windowId,string capture="desktop",int maxDimension=1280,string format="png",Native.Rect? regionCrop=null,string regionSpace="window",bool runOcr=false,string ocrQuery=""){
        lock(sync){observation=null;}
        if(capture!="desktop"&&capture!="window")throw new Fault("invalid_argument","capture 必须为 desktop 或 window。");
        if(windowId!=""&&capture=="desktop")throw new Fault("invalid_argument","提供 windowId 时必须使用 capture=window，不能把前台屏幕裁剪误认为后台画面。");
        if(capture=="window"&&windowId=="")throw new Fault("invalid_argument","后台窗口采集需要 windowId；这只是本次观察的地址，不是长期绑定。");
        if(capture=="window"&&!screenshot&&!runOcr)throw new Fault("invalid_argument","后台窗口操作必须先取得真实后台截图或本地 OCR 识别结果，不能跳过画面采集。");
        var desktop=DesktopBounds();Rectangle region=new Rectangle(desktop.Left,desktop.Top,desktop.Width,desktop.Height);object window=null;
        ObservedWindow target=null;
        if(windowId!=""){
            long id;if(!long.TryParse(windowId,out id)||id<=0)throw new Fault("invalid_argument","windowId 必须是有效的窗口编号。");
            IntPtr handle=new IntPtr(id);
            uint observedPid;Native.GetWindowThreadProcessId(handle,out observedPid);if(observedPid!=0)DesktopInventory.RequireAutomationAllowed(observedPid);
            if(!Native.IsWindow(handle)||!Native.IsWindowVisible(handle)||Native.IsIconic(handle))throw new Fault("window_missing","要查看的窗口已关闭、不可见或最小化。");
            var r=Bounds(handle);region=Rectangle.Intersect(region,new Rectangle(r.Left,r.Top,r.Width,r.Height));
            var listed=Windows(Owner).Find(w=>w.Handle==handle);if(listed==null)throw new Fault("window_missing","目标窗口不在当前窗口清单内，请重新列出窗口。");window=listed.Export();
            if(capture=="window"){
                if(Native.GetAncestor(handle,2)!=handle)throw new Fault("invalid_argument","windowId 必须来自可见顶层窗口列表。");
                uint pid;Native.GetWindowThreadProcessId(handle,out pid);target=new ObservedWindow{Handle=handle,Pid=pid,Bounds=r,Explicit=true};
            }
        }
        if(region.Width<=0||region.Height<=0)throw new Fault("offscreen","截图区域不在显示器内。");
        if(target!=null)ValidateTarget(target);
        IntPtr captureForeground=Native.GetForegroundWindow();bool coveredBefore=target!=null&&Above(captureForeground,target.Handle);
        if(target!=null&&coveredBefore)RegisterBackgroundTarget(target.Pid,captureForeground);
        // For occluded Chromium/Electron/WeChatAppEx windows, attach the guard and wake NativeWindowOcclusionTrackerWin
        // BEFORE capturing so paused background tabs render their real web content instead of blank white!
        if(target!=null&&FixtureWindow==IntPtr.Zero&&coveredBefore&&ActivationGuard.Available&&Native.Class(target.Handle).StartsWith("Chrome_",StringComparison.Ordinal)){
            try{
                bool firstWake=!wokenOcclusionWindows.Contains(target.Handle);
                var og=AcquireGuards(target);
                try{og.Main.WakeOcclusion();}finally{og.EndAction();}
                if(firstWake){
                    if(wokenOcclusionWindows.Count>=64)wokenOcclusionWindows.Clear();
                    wokenOcclusionWindows.Add(target.Handle);
                    Thread.Sleep(450);
                }
            }catch(Fault){}
        }else{
            // Keep the cached session alive (unprotected) so consecutive actions/hovers/popups on the same process don't pay hook attach latency.
            var g=guards;if(target!=null&&g!=null&&g.Pid==target.Pid&&!guardsStale)g.Renew();
        }
        int captureInputSequence=Human.Sequence;
        object picture=null;
        if((screenshot||runOcr)&&target!=null){
            if(windowCapture!=null&&!windowCapture.IsCompleted)throw new Fault("capture_busy","上次后台画面采集尚未结束，请稍后再观察。");
            windowCapture=Task.Run(()=>WindowCapture.Capture(target.Handle,target.Bounds,screenshot,runOcr,ocrQuery,maxDimension,format,regionCrop,regionSpace));
            try{if(!windowCapture.Wait(6000)){WindowCapture.Reset();throw new Fault("capture_timeout","后台画面采集超时，已停止截图进程；没有激活目标窗口。");}picture=windowCapture.Result;}
            catch(AggregateException error){throw error.GetBaseException();}
        }else if(screenshot){
            double areaScale=Math.Min(1,Math.Sqrt(4000000.0/((long)region.Width*region.Height)));
            double dimScale=Math.Min(1,(double)maxDimension/Math.Max(region.Width,region.Height));
            double scale=Math.Min(areaScale,dimScale);
            int width=Math.Max(1,(int)Math.Round(region.Width*scale)),height=Math.Max(1,(int)Math.Round(region.Height*scale));
            double scaleX=(double)region.Width/width,scaleY=(double)region.Height/height;
            using(var image=new Bitmap(width,height))using(var gr=Graphics.FromImage(image))using(var stream=new MemoryStream()){
                gr.Clear(Color.Black);
                foreach(Screen monitor in Screen.AllScreens){
                    var piece=Rectangle.Intersect(region,monitor.Bounds);if(piece.Width<=0||piece.Height<=0)continue;
                    using(var tile=new Bitmap(piece.Width,piece.Height))using(var tg=Graphics.FromImage(tile)){
                        tg.CopyFromScreen(piece.Left,piece.Top,0,0,piece.Size);
                        gr.DrawImage(tile,new RectangleF((float)((piece.Left-region.Left)/scaleX),(float)((piece.Top-region.Top)/scaleY),(float)(piece.Width/scaleX),(float)(piece.Height/scaleY)));
                    }
                }
                image.Save(stream,ImageFormat.Png);
                picture=new{mimeType="image/png",data=Convert.ToBase64String(stream.ToArray()),x=region.Left,y=region.Top,width=width,height=height,sourceWidth=region.Width,sourceHeight=region.Height,scaleX=scaleX,scaleY=scaleY};
            }
        }
        if(target!=null)ValidateTarget(target);
        var captured=picture as CaptureImage;
        if(captured!=null&&target!=null){
            Tuple<uint,string> previous;captured.frameChanged=!captureHashes.TryGetValue(target.Handle,out previous)||previous.Item1!=target.Pid||previous.Item2!=captured.contentHash;
            if(captureHashes.Count>=64)captureHashes.Clear();captureHashes[target.Handle]=Tuple.Create(target.Pid,captured.contentHash);
        }
        var o=new Observation{Token=Guid.NewGuid().ToString("N"),Bounds=desktop,At=InputTracker.Now,Windows=CaptureWindows(),Target=target,FrameTimestamp=captured==null?0:captured.frameTimestamp100ns,ImageHash=captured==null?null:captured.contentHash};
        if(target!=null)o.RelatedWindows=RelatedWindowState(o.Windows,target);
        bool userInputDuringCapture=Human.Sequence!=captureInputSequence;
        if(target!=null&&!userInputDuringCapture){
            IntPtr now=Native.GetForegroundWindow();bool tookForeground=false;
            if(now!=captureForeground){uint pid;Native.GetWindowThreadProcessId(now,out pid);tookForeground=ProcessFamily(target.Pid).Contains(pid);}
            if(tookForeground||(coveredBefore&&now==captureForeground&&Above(target.Handle,captureForeground))){
                Pause("后台画面采集期间目标程序抢占了前台或层级，已暂停。");throw new Fault("capture_interference","采集期间目标程序改变了焦点或层级，没有把本次画面当成无干扰操作。");
            }
        }
        bool fresh=FreshAfterAction(o);
        lock(sync){observation=o;}
        return new{scope=target==null?"desktop":"window",capture=capture,observationId=o.Token,validForMs=ObservationValidMs,maxUses=MaxObservationUses,window=window,inputAllowed=true,frameChangedSinceLastAction=fresh,userInputDuringCapture=userInputDuringCapture,foregroundWindowId=Native.GetForegroundWindow().ToInt64().ToString(),bounds=new{x=desktop.Left,y=desktop.Top,width=desktop.Width,height=desktop.Height},screenshot=screenshot?picture:null,ocr=captured!=null?captured.ocr:null,
            coordinateFormula=target==null?null:"screenX = screenshot.x + round(imageX * screenshot.scaleX); screenY = screenshot.y + round(imageY * screenshot.scaleY)",
            note=target==null?"桌面落点路由。windowId 仅裁剪屏幕截图。":"后台句柄观察，不切前台。x/y 为屏幕物理像素，可传 keepObservation=true 连续复用（最长 5 分钟 / 200 次）。"};
    }
    /// <summary>Local Windows OCR on a background window without returning a base64 image (saves ~95% vision tokens).</summary>
    private object ReadText(Dictionary<string,object> a){
        string windowId=Json.Text(a,"windowId","");
        if(string.IsNullOrEmpty(windowId))throw new Fault("invalid_argument","read_text 需要 windowId。");
        string query=Json.Text(a,"query","");
        var crop=ReadRegion(a);
        string space=Json.Text(a,"regionSpace","window");
        var raw=Observe(false,windowId,"window",1280,"png",crop,space,true,query);
        var map=Json.Read(Json.Write(raw),32*1024*1024);
        var ocr=map["ocr"] as Dictionary<string,object>;
        return new{windowId=windowId,observationId=map["observationId"],validForMs=ObservationValidMs,maxUses=MaxObservationUses,inputAllowed=true,coordinateSpace="physical-screen-pixels",
            query=query,language=ocr!=null?ocr["language"]:"",
            matches=ocr!=null?ocr["matches"]:new object[0],
            lines=string.IsNullOrEmpty(query)&&ocr!=null?ocr["lines"]:new object[0]};
    }
    /// <summary>Scrolls a background list and runs local OCR after each step until query appears or the list reaches the end.</summary>
    private object ScrollFind(Dictionary<string,object> a){
        string windowId=Json.Text(a,"windowId","");
        string query=Json.Text(a,"query","");
        if(string.IsNullOrEmpty(windowId)||string.IsNullOrEmpty(query))throw new Fault("invalid_argument","scroll_find 需要 windowId 与 query。");
        var at=ReadPoint(a,"x","y");
        int delta=Json.Number(a,"delta",-2400,2400,-360);
        if(delta==0)throw new Fault("invalid_argument","delta 不能为零。");
        int maxScrolls=Json.Number(a,"maxScrolls",1,30,12);
        int delayMs=Json.Number(a,"delayMs",80,1500,220);
        var crop=ReadRegion(a);
        string space=Json.Text(a,"regionSpace","window");
        int scrolls=0;string lastHash=null;int unchanged=0;
        while(true){
            var raw=Observe(false,windowId,"window",1280,"png",crop,space,true,query);
            var obs=observation;
            var map=Json.Read(Json.Write(raw),32*1024*1024);
            var ocr=map["ocr"] as Dictionary<string,object>;
            var matches=ocr!=null?ocr["matches"] as System.Collections.IList:null;
            if(matches!=null&&matches.Count>0){
                return new{found=true,scrolls=scrolls,windowId=windowId,observationId=map["observationId"],validForMs=ObservationValidMs,maxUses=MaxObservationUses,coordinateSpace="physical-screen-pixels",matches=matches};
            }
            string hash=obs!=null?obs.ImageHash:null;
            if(scrolls>0&&hash!=null&&hash==lastHash){if(++unchanged>=2)break;} else unchanged=0;
            lastHash=hash;
            if(scrolls>=maxScrolls)break;
            Act(new Dictionary<string,object>{{"windowId",windowId},{"observationId",map["observationId"]},{"x",at.X},{"y",at.Y},{"delta",delta}}, "scroll");
            scrolls++;
            Thread.Sleep(delayMs);
        }
        return new{found=false,scrolls=scrolls,reachedEnd=unchanged>=2,windowId=windowId,observationId=observation!=null?observation.Token:null,matches=new object[0]};
    }
    private Observation Validate(Dictionary<string,object> a){
        Observation o;lock(sync){o=observation;}
        if(o==null||o.Token!=Json.Text(a,"observationId",""))throw new Fault("stale_observation","请先 observe，再使用返回的 observationId。");
        if(InputTracker.Milliseconds(o.At)>ObservationValidMs)throw new Fault("stale_observation","观察已过期，请重新观察。");
        if(!SameBounds(DesktopBounds(),o.Bounds))throw new Fault("window_changed","显示器布局已改变，请重新观察。");
        return o;
    }
    private bool FreshAfterAction(Observation o){
        Tuple<uint,long,string> previous;
        if(o.Target==null||!actionFrames.TryGetValue(o.Target.Handle,out previous)||FrameAdvanced(o.Target.Pid,o.FrameTimestamp,o.ImageHash,previous))return true;
        string windows;return actionWindows.TryGetValue(o.Target.Handle,out windows)&&windows!=o.RelatedWindows;
    }
    /// <summary>An unchanged frame only blocks repeating the same gesture at the same spot, not the whole window.</summary>
    private bool RepeatsLastAction(Observation o,string kind,Native.Point at){
        Tuple<string,Native.Point> last;
        if(o.Target==null||!actionPoints.TryGetValue(o.Target.Handle,out last))return false;
        return last.Item1==kind&&Math.Abs(last.Item2.X-at.X)<=8&&Math.Abs(last.Item2.Y-at.Y)<=8;
    }
    private static string RelatedWindowState(List<ObservedWindow> windows,ObservedWindow target){
        var handles=new List<long>();foreach(var window in windows)if(window.Pid==target.Pid&&window.Handle!=target.Handle)handles.Add(window.Handle.ToInt64());
        handles.Sort();return string.Join(",",handles.ConvertAll<string>(value=>value.ToString()).ToArray());
    }
    internal static bool FrameAdvanced(uint pid,long timestamp,string hash,Tuple<uint,long,string> previous){return previous.Item1!=pid||(timestamp>previous.Item2&&!string.IsNullOrEmpty(hash)&&hash!=previous.Item3);}
    private static Native.Point ReadPoint(Dictionary<string,object> a,string x,string y){
        var p=new Native.Point(Json.Number(a,x,-100000,100000),Json.Number(a,y,-100000,100000));
        bool inside=false;foreach(Screen s in Screen.AllScreens)if(s.Bounds.Contains(p.X,p.Y)){inside=true;break;}
        if(!inside)throw new Fault("offscreen","坐标不在任何实际显示器内。");return p;
    }
    private ObservedWindow Hit(Observation o,Native.Point p){
        if(o.Target!=null){ValidateTarget(o.Target);if(!o.Target.Bounds.Contains(p.X,p.Y))throw new Fault("offscreen","坐标超出本次后台窗口观察的范围。");return o.Target;}
        IntPtr hit=Native.WindowFromPoint(p);
        IntPtr root=Native.GetAncestor(hit,2);if(root==IntPtr.Zero)root=hit;
        var saved=o.Windows.Find(w=>w.Handle==root);
        uint pid;Native.GetWindowThreadProcessId(root,out pid);
        if(saved==null||saved.Pid!=pid||!SameBounds(Bounds(root),saved.Bounds))
            throw new Fault("window_changed","落点处的窗口或遮挡关系已变化，请重新观察。");
        var previous=o.Windows.FindAll(w=>w.Bounds.Contains(p.X,p.Y));
        var current=CaptureWindows().FindAll(w=>w.Bounds.Contains(p.X,p.Y));
        if(previous.Count!=current.Count)throw new Fault("window_changed","落点处的窗口或遮挡关系已变化，请重新观察。");
        for(int i=0;i<previous.Count;i++)if(previous[i].Handle!=current[i].Handle||previous[i].Pid!=current[i].Pid||!SameBounds(previous[i].Bounds,current[i].Bounds))
            throw new Fault("window_changed","落点处的窗口或遮挡关系已变化，请重新观察。");
        if(!Native.IsWindowEnabled(hit))throw new Fault("disabled","目标控件当前不可用。");
        return saved;
    }
    private static void ValidateTarget(ObservedWindow target){
        uint pid;Native.GetWindowThreadProcessId(target.Handle,out pid);
        if(!Native.IsWindow(target.Handle)||!Native.IsWindowVisible(target.Handle)||Native.IsIconic(target.Handle)||pid!=target.Pid||!SameBounds(Bounds(target.Handle),target.Bounds))throw new Fault("window_changed","后台目标窗口已关闭、移动、最小化或发生变化，请重新观察。");
        DesktopInventory.RequireAutomationAllowed(pid);
        if(!Native.IsWindowEnabled(target.Handle))throw new Fault("disabled","后台窗口当前不可用，请处理其对话框。");
        int cloaked;if(Native.DwmGetWindowAttribute(target.Handle,14,out cloaked,4)==0&&cloaked!=0)throw new Fault("window_changed","后台窗口被系统隐藏，请在原桌面恢复可采集状态。");
    }
    private void Gate(int generation){
        if(!Armed||Stopped||generation!=Interlocked.CompareExchange(ref cancelGeneration,0,0))throw new Fault("paused","操作已暂停。");
    }
    private bool InputConflicts(ObservedWindow target){
        if(!target.Explicit)return Human.Busy();
        uint foregroundPid;Native.GetWindowThreadProcessId(Native.GetForegroundWindow(),out foregroundPid);
        if(foregroundPid==target.Pid)return Human.Busy();
        if(InputTracker.AnyMouseButtonDown()){
            Native.Point real;
            if(Native.GetCursorPos(out real)){
                IntPtr over=Native.WindowFromPoint(real);
                uint overPid;Native.GetWindowThreadProcessId(over,out overPid);
                if(overPid==target.Pid)return true;
            }
        }
        return false;
    }
    private void WaitForIdle(int generation,ObservedWindow target){
        long start=InputTracker.Now;
        while(InputConflicts(target)){
            Gate(generation);Message="等待你的键鼠操作结束…";
            if(InputTracker.Milliseconds(start)>2500)throw new Fault("human_busy","你正在操作键鼠；本次动作没有执行。");
            Thread.Sleep(25);
        }
        Gate(generation);
    }
    private static IntPtr ChildAt(IntPtr root,Native.Point p){
        IntPtr current=root;
        for(int i=0;i<16;i++){
            var local=p;Native.ScreenToClient(current,ref local);
            IntPtr child=Native.ChildWindowFromPointEx(current,local,7u);
            if(child==IntPtr.Zero||child==current)break;
            // Chromium's Chrome_RenderWidgetHostHWND (and Intermediate D3D Window) return HTTRANSPARENT to WM_NCHITTEST
            // and drop WM_LBUTTONDOWN/WM_KEYDOWN — real mouse & keyboard input must go to the parent Chrome_WidgetWin_1!
            string cls=Native.Class(child);
            if(cls=="Chrome_RenderWidgetHostHWND"||cls=="Intermediate D3D Window")break;
            UIntPtr hit;
            if(Native.SendMessageTimeout(child,0x0084u,UIntPtr.Zero,Native.Pack(p.X,p.Y),2,80,out hit)!=IntPtr.Zero&&unchecked((long)hit.ToUInt64())==-1L)break;
            current=child;
        }return current;
    }
    private static bool Above(IntPtr first,IntPtr second){
        bool result=false;Native.EnumWindows(delegate(IntPtr window,IntPtr unused){if(window==first){result=true;return false;}return window!=second;},IntPtr.Zero);return first!=second&&result;
    }
    private static List<Native.Point> GesturePath(Dictionary<string,object> request,Native.Point from,Native.Point to){
        var result=new List<Native.Point>{from};object value;
        if(request.TryGetValue("path",out value)){
            var points=value as System.Collections.IList;if(points==null||points.Count>256)throw new Fault("invalid_argument","path 必须是最多 256 个中间坐标的数组。");
            foreach(object item in points){var row=item as Dictionary<string,object>;if(row==null||row.Count!=2||!row.ContainsKey("x")||!row.ContainsKey("y"))throw new Fault("invalid_argument","path 每个坐标只能包含整数 x、y。");result.Add(ReadPoint(row,"x","y"));}
        }
        result.Add(to);return result;
    }
    private static Native.Point ClientPoint(IntPtr receiver,Native.Point screen){
        if(!Native.ScreenToClient(receiver,ref screen)||screen.X<short.MinValue||screen.X>short.MaxValue||screen.Y<short.MinValue||screen.Y>short.MaxValue)throw new Fault("unsupported","控件坐标超出窗口消息范围。");return screen;
    }
    private static int ModifierBit(string name){
        switch(name.Trim().ToLowerInvariant()){
        case "shift":return 1;
        case "ctrl":case "control":return 2;
        case "alt":case "menu":case "option":return 4;
        case "win":case "meta":case "cmd":case "super":case "windows":return 8;
        default:return 0;
        }
    }
    private static int ModifierMask(Dictionary<string,object> a){
        object value;if(!a.TryGetValue("modifiers",out value))return 0;
        var list=value as System.Collections.IList;if(list==null||list.Count>4)throw new Fault("invalid_argument","modifiers 必须是 ctrl/shift/alt/win 组成的数组。");
        int mask=0;foreach(object item in list){var name=item as string;int bit=name==null?0:ModifierBit(name);if(bit==0)throw new Fault("invalid_argument","未知修饰键："+item);mask|=bit;}
        return mask;
    }
    private static uint ModifierMk(int mask){uint mk=0;if((mask&1)!=0)mk|=4;if((mask&2)!=0)mk|=8;return mk;}
    private static uint ButtonMk(string button){switch(button){case "left":return 1;case "right":return 2;case "middle":return 0x10;case "x1":return 0x20;default:return 0x40;}}
    private static uint ButtonBit(string button){switch(button){case "left":return 1;case "right":return 2;case "middle":return 4;case "x1":return 8;default:return 16;}}
    private static void ButtonMessages(string button,out uint down,out uint up,out uint twice,out uint high){
        high=0;
        switch(button){
        case "left":down=Native.LEFTDOWN;up=Native.LEFTUP;twice=Native.LEFTDOUBLE;break;
        case "right":down=Native.RIGHTDOWN;up=Native.RIGHTUP;twice=Native.RIGHTDOUBLE;break;
        case "middle":down=Native.MIDDLEDOWN;up=Native.MIDDLEUP;twice=Native.MIDDLEDOUBLE;break;
        default:down=Native.XDOWN;up=Native.XUP;twice=Native.XDOUBLE;high=(button=="x1"?1u:2u)<<16;break;
        }
    }
    private sealed class GestureState {
        internal IntPtr Receiver;internal uint ReceiverPid;internal ObservedWindow Target;
        internal int Generation,HumanSequence;internal IntPtr Foreground;internal uint LastInputBefore;internal bool WasBehind;
        internal HashSet<uint> Family;internal GuardSession Session;internal long LastFull;internal bool Pending;
        internal string SuppressedPopup;
    }
    /// <summary>Clears any accidental TopMost bit and tucks target behind foreground without activating anything.</summary>
    private static bool TuckBelow(IntPtr target,IntPtr foreground){
        if(target==IntPtr.Zero||!Native.IsWindow(target))return true;
        if((Native.GetWindowLongPtr(target,-20).ToInt64()&0x8L)!=0)Native.SetWindowPos(target,new IntPtr(-2),0,0,0,0,0x0013);
        Native.SetWindowPos(target,new IntPtr(1),0,0,0,0,0x0013);
        if(foreground!=IntPtr.Zero&&Native.IsWindow(foreground)&&Above(target,foreground))
            Native.SetWindowPos(target,foreground,0,0,0,0,0x0013);
        return foreground==IntPtr.Zero||!Native.IsWindow(foreground)||!Above(target,foreground);
    }
    /// <summary>Tucks a rogue foreground window back to HWND_BOTTOM and yields OS foreground back to restoreWindow
    /// from inside the rogue process itself (which holds foreground transfer permission).</summary>
    private static bool RecoverForeground(IntPtr rogue,IntPtr restoreWindow,GuardSession session){
        if(rogue==IntPtr.Zero||rogue==restoreWindow||!Native.IsWindow(rogue))return false;
        bool yielded=false;
        if(session!=null&&session.Main!=null&&session.Target==rogue){
            yielded=session.Main.YieldForeground(restoreWindow);
        }
        if(!yielded&&ActivationGuard.Available){
            try{using(var g=new ActivationGuard(rogue,true,250))yielded=g.YieldForeground(restoreWindow);}catch(Fault){}
        }
        TuckBelow(rogue,restoreWindow);
        if(restoreWindow!=IntPtr.Zero&&Native.IsWindow(restoreWindow)&&Native.GetForegroundWindow()!=restoreWindow)Native.SetForegroundWindow(restoreWindow);
        Thread.Sleep(20);
        return Native.GetForegroundWindow()==restoreWindow;
    }
    /// <summary>Only the target application taking the foreground or rising above it is interference;
    /// the user switching among unrelated windows is not.</summary>
    private bool Interfered(GestureState st){
        IntPtr now=Native.GetForegroundWindow();
        if(now!=st.Foreground){
            if(st.Family==null)return Human.Sequence==st.HumanSequence;
            uint pid;Native.GetWindowThreadProcessId(now,out pid);return st.Family.Contains(pid);
        }
        return st.WasBehind&&Above(st.Target.Handle,st.Foreground);
    }
    private void CheckGesture(GestureState st,bool forceFull,string stage="gesture"){
        Gate(st.Generation);
        if(Human.Sequence!=st.HumanSequence&&InputConflicts(st.Target))throw new Fault("interrupted","检测到目标窗口中的用户输入，后台操作已取消并释放按键。");
        IntPtr curFg=Native.GetForegroundWindow();
        if(curFg!=IntPtr.Zero&&curFg!=st.Foreground&&st.Family!=null){
            uint curPid=0;Native.GetWindowThreadProcessId(curFg,out curPid);
            if(!st.Family.Contains(curPid)&&Human.Sequence!=st.HumanSequence){
                // User deliberately switched to another unrelated foreground window; track it as the new baseline.
                st.Foreground=curFg;
                st.WasBehind=Above(curFg,st.Target.Handle);
            }
        }
        bool full=forceFull||InputTracker.Milliseconds(st.LastFull)>=100;
        if((full||Native.GetForegroundWindow()!=st.Foreground)&&Interfered(st)){
            IntPtr fgNow=Native.GetForegroundWindow();uint fgPid=0;if(fgNow!=IntPtr.Zero)Native.GetWindowThreadProcessId(fgNow,out fgPid);
            bool userSwitched=Human.LastSwitchInput!=0&&InputTracker.Milliseconds(Human.LastSwitchInput)<400;
            if(fgNow==st.Foreground&&st.WasBehind&&Above(st.Target.Handle,st.Foreground)){
                // Foreground did not change; user never switched to target. Always tuck target back even if user is moving mouse elsewhere.
                if(TuckBelow(st.Target.Handle,st.Foreground)&&Native.GetForegroundWindow()==st.Foreground)return;
            }
            if(!userSwitched){
                if(fgNow!=IntPtr.Zero&&fgNow!=st.Foreground){
                    if(RecoverForeground(fgNow,st.Foreground,st.Session)){
                        if(fgNow!=st.Target.Handle)st.SuppressedPopup=fgNow.ToInt64().ToString();
                        if(!st.WasBehind||TuckBelow(st.Target.Handle,st.Foreground))return;
                    }
                }
                if(st.WasBehind&&Above(st.Target.Handle,st.Foreground)){
                    if(TuckBelow(st.Target.Handle,st.Foreground)&&Native.GetForegroundWindow()==st.Foreground)return;
                }
            }
            fgNow=Native.GetForegroundWindow();if(fgNow!=IntPtr.Zero)Native.GetWindowThreadProcessId(fgNow,out fgPid);
            throw new Fault("foreground_interference","目标程序抢占了前台或层级，已取消并释放。 [stage="+stage+" fgBefore="+st.Foreground.ToInt64()+" fgNow="+fgNow.ToInt64()+" fgPid="+fgPid+" target="+st.Target.Handle.ToInt64()+" targetPid="+st.Target.Pid+" above="+Above(st.Target.Handle,st.Foreground)+"]");
        }
        if(!full)return;
        st.LastFull=InputTracker.Now;
        ValidateTarget(st.Target);
        uint pid;Native.GetWindowThreadProcessId(st.Receiver,out pid);
        if(!Native.IsWindow(st.Receiver)||pid!=st.ReceiverPid)throw new Fault("window_changed","手势接收控件已经变化。");
        if(st.Session!=null)st.Session.Renew();
    }
    private void WaitMs(GestureState st,int ms){
        if(ms<=0)return;long start=InputTracker.Now;
        while(true){double left=ms-InputTracker.Milliseconds(start);if(left<=0)break;CheckGesture(st,false);Thread.Sleep((int)Math.Max(1,Math.Min(10,left)));}
    }
    private Action Renewal(GestureState st){return delegate{if(st.Session!=null)st.Session.Renew();};}
    private void Drain(GestureState st,int maxMilliseconds){
        if(!st.Pending)return;
        if(!Native.Flush(st.Receiver,maxMilliseconds,Renewal(st)))throw new Fault("delivery_failed","目标窗口长时间未处理上一条输入。请重新观察后判断结果，不要直接重试。");
        st.Pending=false;
    }
    private void EmitMouse(GestureState st,uint msg,uint wparam,Native.Point screen,uint buttons){
        Drain(st,FlushTimeoutMs);
        var client=ClientPoint(st.Receiver,screen);
        if(st.Session!=null)st.Session.Main.UpdatePointer(screen,buttons);
        if(Native.Deliver(st.Receiver,msg,new UIntPtr(wparam),Native.Pack(client.X,client.Y))==Native.Delivery.Pending)st.Pending=true;
    }
    private void EmitRaw(GestureState st,uint msg,uint wparam,IntPtr lparam){
        Drain(st,FlushTimeoutMs);
        if(Native.Deliver(st.Receiver,msg,new UIntPtr(wparam),lparam)==Native.Delivery.Pending)st.Pending=true;
    }
    private static Native.Rect ReceiverBounds(IntPtr receiver,Native.Rect fallback){Native.Rect r;return Native.GetWindowRect(receiver,out r)&&r.Width>0&&r.Height>0?r:fallback;}
    private void MessageGesture(GestureState st,List<Native.Point> path,bool drag,int duration,int count,int hold,string button,int modifiers,bool humanize){
        foreach(var point in path)ClientPoint(st.Receiver,point);
        uint down,up,twice,high;ButtonMessages(button,out down,out up,out twice,out high);
        uint pressed=ButtonMk(button)|ModifierMk(modifiers)|high,released=ModifierMk(modifiers)|high,bit=ButtonBit(button),idle=ModifierMk(modifiers);
        if(st.Session!=null)st.Session.SetModifiers(modifiers);
        var start=path[0];var last=start;
        if(humanize)foreach(var point in Motion.Approach(start,ReceiverBounds(st.Receiver,st.Target.Bounds),random)){EmitMouse(st,Native.MOVE,idle,point,0);WaitMs(st,10+random.Next(12));}
        EmitMouse(st,Native.MOVE,idle,start,0);
        if(humanize)WaitMs(st,30+random.Next(50));
        for(int click=0;click<count;click++){
            CheckGesture(st,true,"before_down");
            bool started=false,uncertain=false;
            try{
                started=true;MessageButtonHeld=true;heldReceiver=st.Receiver;
                EmitMouse(st,click==1?twice:down,pressed,last,bit);
                CheckGesture(st,false,"after_down");
                if(drag){
                    WaitMs(st,humanize?40+random.Next(60):0);
                    var samples=Motion.Trajectory(path,duration,humanize,random);var clock=Stopwatch.StartNew();
                    for(int i=1;i<samples.Count;i++){
                        while(clock.Elapsed.TotalMilliseconds<samples[i].T){CheckGesture(st,false);double left=samples[i].T-clock.Elapsed.TotalMilliseconds;if(left>1)Thread.Sleep((int)Math.Min(10,left));}
                        CheckGesture(st,false);
                        EmitMouse(st,Native.MOVE,pressed,samples[i].P,bit);last=samples[i].P;X=last.X;Y=last.Y;
                    }
                    WaitMs(st,humanize?50+random.Next(90):0);
                }else WaitMs(st,hold>0?hold:humanize?45+random.Next(65):0);
            }catch(Fault error){uncertain=error.Code=="delivery_failed";throw;}
            finally{
                if(started){
                    if(st.Session!=null)st.Session.Main.UpdatePointer(last,0);
                    uint pid;Native.GetWindowThreadProcessId(st.Receiver,out pid);
                    if(!Native.IsWindow(st.Receiver)||pid!=st.ReceiverPid){MessageButtonHeld=false;heldReceiver=IntPtr.Zero;}
                    else{
                        bool released2=false;
                        if(!uncertain){
                            try{EmitMouse(st,up,released,last,0);released2=!st.Pending||Native.Flush(st.Receiver,FlushTimeoutMs,Renewal(st));if(released2)st.Pending=false;}
                            catch(Fault){}
                        }
                        if(released2){MessageButtonHeld=false;heldReceiver=IntPtr.Zero;}
                        else{
                            var client=last;Native.ScreenToClient(st.Receiver,ref client);
                            bool queued=Native.QueueMouseCancel(st.Receiver,up,client);
                            Pause("后台按键释放未确认；禁止继续输入。");
                            throw new Fault("button_release_unconfirmed","目标消息处理超时；"+(queued?"已排队取消和释放，目标恢复响应后会自动解除锁定":"取消或释放未能完整排队")+"。禁止重试点击或切换物理输入兜底。");
                        }
                    }
                }
            }
            if(click+1<count)WaitMs(st,humanize?70+random.Next(60):40);
        }
    }
    private void Hover(GestureState st,List<Native.Point> path,int duration,bool humanize,int modifiers){
        if(st.Session!=null)st.Session.SetModifiers(modifiers);
        uint idle=ModifierMk(modifiers);var end=path[path.Count-1];
        bool sameEndpoints=path.Count==2&&path[0].X==path[1].X&&path[0].Y==path[1].Y;
        if(sameEndpoints&&humanize&&duration>0){
            var approach=Motion.Approach(end,ReceiverBounds(st.Receiver,st.Target.Bounds),random);
            if(approach.Count>0){path=new List<Native.Point>(approach);path.Add(end);sameEndpoints=false;}
        }
        if(duration<=0||sameEndpoints){
            var bounds=ReceiverBounds(st.Receiver,st.Target.Bounds);
            var near=new Native.Point(end.X>bounds.Left?end.X-1:end.X+1,end.Y);
            EmitMouse(st,Native.MOVE,idle,near,0);EmitMouse(st,Native.MOVE,idle,end,0);
        }else{
            var samples=Motion.Trajectory(path,duration,humanize,random);var clock=Stopwatch.StartNew();
            foreach(var sample in samples){
                while(clock.Elapsed.TotalMilliseconds<sample.T){CheckGesture(st,false);double left=sample.T-clock.Elapsed.TotalMilliseconds;if(left>1)Thread.Sleep((int)Math.Min(10,left));}
                EmitMouse(st,Native.MOVE,idle,sample.P,0);X=sample.P.X;Y=sample.P.Y;
            }
        }
        X=end.X;Y=end.Y;Drain(st,FlushTimeoutMs);
    }
    private void Wheel(GestureState st,Native.Point at,int delta,int deltaX,int modifiers,bool humanize){
        if(st.Session!=null)st.Session.SetModifiers(modifiers);
        uint mk=ModifierMk(modifiers);
        EmitMouse(st,Native.MOVE,mk,at,0);
        foreach(var axis in new[]{new{msg=Native.WHEEL,value=delta},new{msg=Native.HWHEEL,value=deltaX}}){
            int left=axis.value;
            while(left!=0){
                CheckGesture(st,false);
                int chunk=humanize?Math.Sign(left)*Math.Min(120,Math.Abs(left)):left;left-=chunk;
                EmitRaw(st,axis.msg,((uint)(ushort)(short)chunk<<16)|mk,Native.Pack(at.X,at.Y));
                if(left!=0)WaitMs(st,25+random.Next(40));
            }
        }
        Drain(st,FlushTimeoutMs);
    }
    /// <summary>Best-effort zero-token WGC probe returning full-window hash, localized crop hash, optional pixel diff, and optional local OCR.</summary>
    private static CaptureImage SampleWindow(ObservedWindow target,Native.Rect? crop,bool runOcr,string ocrQuery,string diffMode=""){
        if(target==null||!Native.IsWindow(target.Handle)||!Native.IsWindowVisible(target.Handle)||Native.IsIconic(target.Handle))return null;
        try{
            Native.Rect r;if(!Native.GetWindowRect(target.Handle,out r)||r.Width<=0||r.Height<=0)return null;
            return WindowCapture.Capture(target.Handle,r,false,runOcr,ocrQuery??"",1280,"png",crop,"screen",diffMode) as CaptureImage;
        }catch(Exception){return null;}
    }
    internal static bool IsMeaningfulLocalDiff(CaptureImage before,CaptureImage after,bool filterCaretBlink){
        if(before==null||after==null)return false;
        if(after.diffPixels>=0){
            if(after.diffPixels==0)return false;
            // Filter out 1-3px vertical blinking caret toggles or tiny 1px subpixel jitter so empty shortcuts/types never false-positive!
            if(filterCaretBlink&&after.diffWidth<=3&&after.diffPixels<=45)return false;
            return after.diffPixels>=(filterCaretBlink?15:8);
        }
        return !string.IsNullOrEmpty(before.cropHash)&&!string.IsNullOrEmpty(after.cropHash)&&after.cropHash!=before.cropHash;
    }
    internal static Native.Rect LocalCrop(Native.Point center,int halfW,int halfH){
        return new Native.Rect{Left=center.X-halfW,Top=center.Y-halfH,Right=center.X+halfW,Bottom=center.Y+halfH};
    }
    internal static Native.Rect InputCrop(Native.Point center){
        // Left-biased strip (-380..+220, ±50) captures left-aligned text in wide input boxes while staying clear of right-hand animated sidebars.
        return new Native.Rect{Left=center.X-380,Top=center.Y-50,Right=center.X+220,Bottom=center.Y+50};
    }
    internal static Native.Rect SpanCrop(Native.Point a,Native.Point b,int pad){
        int left=Math.Min(a.X,b.X)-pad,top=Math.Min(a.Y,b.Y)-pad,right=Math.Max(a.X,b.X)+pad,bottom=Math.Max(a.Y,b.Y)+pad;
        return new Native.Rect{Left=left,Top=top,Right=Math.Max(left+32,right),Bottom=Math.Max(top+32,bottom)};
    }
    internal static string OcrProbeText(string content){
        if(string.IsNullOrEmpty(content))return null;
        var lines=content.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
        for(int i=lines.Length-1;i>=0;i--){
            string trimmed=lines[i].Trim();
            if(trimmed.Length==0)continue;
            bool hasAlphaNum=false;
            foreach(char ch in trimmed)if(char.IsLetterOrDigit(ch)){hasAlphaNum=true;break;}
            if(!hasAlphaNum)continue;
            return trimmed.Length>12?trimmed.Substring(trimmed.Length-12):trimmed;
        }
        return null;
    }
    private static bool ShouldPause(Exception error,string mode){
        if(mode=="touch")return true;
        var fault=error as Fault;if(fault==null)return true;
        switch(fault.Code){case "human_busy":case "interrupted":case "paused":case "window_changed":case "offscreen":case "invalid_argument":case "guard_timeout":case "guard_unavailable":case "wrong_target":case "stale_observation":case "unverified_frame":case "unsupported":return false;default:return true;}
    }
    private object Act(Dictionary<string,object> a,string kind){
        bool drag=kind=="drag",scroll=kind=="scroll",hover=kind=="hover",click=kind=="click";
        int generation=Interlocked.CompareExchange(ref cancelGeneration,0,0);Gate(generation);
        TryClearHeld();
        if(Touch.Active||MessageButtonHeld){Pause("仍有未确认释放的按键或触点，请手动取消目标操作。");throw new Fault("contact_unreleased","仍有未确认释放的按键或触点，请手动取消目标操作后重开控制器。");}
        string mode=Mode;
        int count=click?Json.Number(a,"clickCount",1,3,1):1,hold=click?Json.Number(a,"holdMs",0,5000,0):0;
        if(count>1&&hold>0)throw new Fault("invalid_argument","多击不能同时设置长按。");
        bool humanize=Json.Flag(a,"humanize",false),keep=Json.Flag(a,"keepObservation",false),verify=Json.Flag(a,"verify",(click||scroll)&&!keep);
        int modifiers=ModifierMask(a);
        if(mode=="touch"&&(count>1||hold>0||a.ContainsKey("path")||humanize||modifiers!=0||hover))throw new Fault("unsupported","多击、长按、路径、拟人轨迹、修饰键和悬停仅支持后台消息模式。");
        int delta=scroll?Json.Number(a,"delta",-12000,12000,0):0,deltaX=scroll?Json.Number(a,"deltaX",-12000,12000,0):0;
        if(scroll&&delta==0&&deltaX==0)throw new Fault("invalid_argument","delta 与 deltaX 不能同时为零；delta 负数向下、正数向上，deltaX 正数向右。");
        string button=Json.Text(a,"button","left");
        if(Array.IndexOf(Buttons,button)<0)throw new Fault("invalid_argument","button 只能为 left、right、middle、x1 或 x2。");
        if(mode=="touch"&&button!="left")throw new Fault("unsupported","触摸通道只提供左键。");
        var from=ReadPoint(a,"x","y");var to=drag?ReadPoint(a,"toX","toY"):from;
        if(scroll&&mode=="touch"){
            to=ReadPoint(new Dictionary<string,object>{{"x",from.X},{"y",from.Y+delta}},"x","y");drag=true;
        }
        int duration=drag?Json.Number(a,"durationMs",50,mode=="touch"?2000:10000,400):hover?Json.Number(a,"durationMs",0,5000,humanize?220:0):40;
        var path=drag?GesturePath(a,from,to):new List<Native.Point>{from,to};
        var o=Validate(a);
        if(hover){
            var start=new Native.Point(X,Y);
            if(o.Target!=null&&o.Target.Bounds.Contains(start.X,start.Y)&&duration>0)path=GesturePath(a,start,to);
            else path=GesturePath(a,to,to);
        }
        if(!hover&&o.Uses==0&&!FreshAfterAction(o)&&RepeatsLastAction(o,kind,from))throw new Fault("unverified_frame","上次在同一位置的操作后目标画面没有变化，已阻止原地重复操作。请等待新帧、检查控件树或改用其他位置；不要改点前台窗口或重启应用。");
        if(o.Target!=null&&mode!="background")throw new Fault("unsupported","被遮挡窗口仅支持后台消息通道；不会使用触摸或置前窗口兜底。");
        var initialTarget=Hit(o,from);DesktopInventory.RequireAutomationAllowed(initialTarget.Pid);foreach(var point in path)if(mode=="background"&&Hit(o,point).Handle!=initialTarget.Handle)throw new Fault("unsupported","后台拖动仅支持同一窗口内部的手势，不执行跨窗口系统拖放。");
        WaitForIdle(generation,initialTarget);
        o=Validate(a);var target=Hit(o,from);Hit(o,to);
        string expected=Json.Text(a,"windowId",target.Handle.ToInt64().ToString());
        if(expected!=target.Handle.ToInt64().ToString())throw new Fault("wrong_target","声明的目标窗口与观察/落点窗口不一致，未发送输入。请重新列出并观察目标窗口。");
        if(FixtureWindow!=IntPtr.Zero&&target.Handle!=FixtureWindow)throw new Fault("unsupported","隔离测试仅允许操作自建测试窗口。");
        if(Mode!=mode)throw new Fault("mode_changed","执行通道已更换，请重新观察。");
        int uses;lock(sync){uses=++o.Uses;if(!keep||uses>=MaxObservationUses)observation=null;}
        var inputFocusBefore=DesktopInventory.ReadForegroundInput();IntPtr foreground=inputFocusBefore.Window;Native.Point cursor;Native.GetCursorPos(out cursor);uint lastInputBefore=Native.LastInputTick();
        bool behindForeground=Above(foreground,target.Handle);
        var family=o.Target!=null?ProcessFamily(target.Pid):null;
        int humanSequence=Human.Sequence;bool delivered=false;
        IntPtr receiver=IntPtr.Zero;Native.Point receiverPoint=new Native.Point();
        object activationReceipt=null;GuardSession session=null;
        X=from.X;Y=from.Y;
        Native.Rect? localCrop=null;
        if(verify&&o.Target!=null&&FixtureWindow==IntPtr.Zero){
            localCrop=drag?SpanCrop(from,to,80):LocalCrop(from,160,80);
        }
        CaptureImage beforeSample=(verify&&o.Target!=null&&FixtureWindow==IntPtr.Zero)?SampleWindow(target,localCrop,false,"","save"):null;
        string suppressedFromGesture=null;
        Native.timeBeginPeriod(1);
        bool fgLocked=mode=="background"&&o.Target!=null&&Native.LockSetForegroundWindow(1);
        try{
            if(o.Target!=null&&behindForeground)RegisterBackgroundTarget(target.Pid,foreground);
            if(o.Target!=null&&!hover){
                if(actionFrames.Count>=64){actionFrames.Clear();actionWindows.Clear();actionPoints.Clear();}
                actionFrames[target.Handle]=Tuple.Create(target.Pid,o.FrameTimestamp,o.ImageHash);actionWindows[target.Handle]=o.RelatedWindows;actionPoints[target.Handle]=Tuple.Create(kind,from);
            }
            Message=mode=="touch"?"正在执行触摸操作…":"正在执行后台操作…";
            if(mode=="background"){
                if(o.Target!=null)session=AcquireGuards(target);
                IntPtr child=ChildAt(target.Handle,from);receiver=child;receiverPoint=ClientPoint(child,from);
                uint receiverPid;Native.GetWindowThreadProcessId(child,out receiverPid);
                var st=new GestureState{Receiver=child,ReceiverPid=receiverPid,Target=target,Generation=generation,HumanSequence=humanSequence,Foreground=foreground,LastInputBefore=lastInputBefore,WasBehind=o.Target!=null&&behindForeground,Family=family,Session=session,LastFull=InputTracker.Now};
                // Only synthesize WM_ACTIVATE/WM_SETFOCUS for Chromium windows on mouse gestures; Qt/Weixin windows
                // should not receive synthetic WM_ACTIVATE on a click (which triggers QEvent::WindowActivate foreground raises).
                if((click||drag)&&o.Target!=null){
                    if(keyboardReceivers.Count>=64)keyboardReceivers.Clear();keyboardReceivers[target.Handle]=child;
                    if(lastClickPoints.Count>=64)lastClickPoints.Clear();lastClickPoints[target.Handle]=from;
                }
                if((click||drag||scroll||hover)&&o.Target!=null&&session!=null&&target.Handle==session.Target){
                    bool isChrome=Native.Class(target.Handle).StartsWith("Chrome_",StringComparison.Ordinal);
                    if(isChrome)session.EnsureVirtualFocus(child,true,true);
                    else session.Main.SetVirtualFocus(child);
                }
                if(scroll)Wheel(st,from,delta,deltaX,modifiers,humanize);
                else if(hover)Hover(st,path,duration,humanize,modifiers);
                else MessageGesture(st,path,drag,duration,count,hold,button,modifiers,humanize);
                delivered=true;
                suppressedFromGesture=st.SuppressedPopup;
                if(session!=null)activationReceipt=session.Main.Receipt();
            }else{
                try{
                    Touch.Down(from);
                    if(drag){
                        long start=InputTracker.Now;
                        while(true){
                            Gate(generation);
                            if(Human.Sequence!=humanSequence||Human.Busy())throw new Fault("interrupted","检测到你的输入，Agent 触摸已取消。");
                            double t=Math.Min(1,InputTracker.Milliseconds(start)/duration);
                            var point=new Native.Point((int)Math.Round(from.X+(to.X-from.X)*t),(int)Math.Round(from.Y+(to.Y-from.Y)*t));
                            if(!Native.IsWindow(target.Handle))throw new Fault("window_missing","起始窗口已经关闭。");
                            Touch.Move(point);X=point.X;Y=point.Y;
                            if(t>=1)break;Thread.Sleep(12);
                        }
                    }else{
                        Thread.Sleep(duration);Gate(generation);
                        if(Human.Sequence!=humanSequence)throw new Fault("interrupted","检测到你的输入，Agent 触摸已取消。");
                    }
                    Touch.Up();delivered=true;
                }finally{Touch.Cancel();}
            }
            int settleMs=verify?45:15;
            var settleWatch=Stopwatch.StartNew();
            while(settleWatch.ElapsedMilliseconds<settleMs){
                if(o.Target!=null&&family!=null&&Human.Sequence==humanSequence&&(lastInputBefore==0||Native.LastInputTick()==lastInputBefore)){
                    IntPtr fgCur=Native.GetForegroundWindow();
                    if(fgCur!=IntPtr.Zero&&fgCur!=foreground){
                        uint fpid;Native.GetWindowThreadProcessId(fgCur,out fpid);
                        if(family.Contains(fpid))RecoverForeground(fgCur,foreground,session);
                    }
                }
                Thread.Sleep(6);
            }
            bool? screenChanged=null,localChanged=null;
            if(beforeSample!=null){
                var afterSample=SampleWindow(target,localCrop,false,"","compare");
                if(afterSample!=null){
                    if(!string.IsNullOrEmpty(beforeSample.contentHash)&&!string.IsNullOrEmpty(afterSample.contentHash))screenChanged=afterSample.contentHash!=beforeSample.contentHash;
                    if(localCrop.HasValue)localChanged=IsMeaningfulLocalDiff(beforeSample,afterSample,false);
                }
            }
            return Receipt(kind,delivered,mode,o,target,inputFocusBefore,cursor,lastInputBefore,behindForeground,family,humanSequence,activationReceipt,receiver,receiverPoint,screenChanged,localChanged,null,suppressedFromGesture,new{clickCount=count,holdMs=hold,button=button,modifiers=modifiers,humanize=humanize,dragCompleted=drag&&delivered,observationUses=uses,observationReusable=keep&&uses<MaxObservationUses});
        }catch(Exception error){if(ShouldPause(error,mode))Pause("动作中断，已暂停。结果可能未完成，请重新观察。");throw;}
        finally{if(fgLocked)Native.LockSetForegroundWindow(2);Native.timeEndPeriod(1);if(session!=null)session.EndAction();}
    }
    private object Receipt(string kind,bool delivered,string mode,Observation o,ObservedWindow target,DesktopInventory.ForegroundInput inputFocusBefore,Native.Point cursor,uint lastInputBefore,bool behindForeground,HashSet<uint> family,int humanSequence,object activationReceipt,IntPtr receiver,Native.Point receiverPoint,bool? screenChanged,bool? localChanged,bool? textVerified,string suppressedPopupInitial,object details){
        IntPtr foreground=inputFocusBefore.Window;
        Native.Point after;Native.GetCursorPos(out after);uint lastInputAfter=Native.LastInputTick();
        var inputFocusAfter=DesktopInventory.ReadForegroundInput();
        bool focusChanged=inputFocusAfter.Window!=foreground;
        bool? keyboardFocusChanged=DesktopInventory.KeyboardFocusChanged(inputFocusBefore,inputFocusAfter);
        bool appTookForeground=false;
        if(focusChanged&&family!=null){uint pid;Native.GetWindowThreadProcessId(inputFocusAfter.Window,out pid);appTookForeground=family.Contains(pid);}
        bool raisedAboveForeground=behindForeground&&!focusChanged&&Above(target.Handle,foreground);
        // Check BOTH RawInput sequence AND kernel GetLastInputInfo tick so normal user mouse motion never races with MainForm's message queue.
        bool externalInput=Human.Sequence!=humanSequence||(lastInputBefore!=0&&lastInputAfter!=lastInputBefore);
        bool cursorChanged=!externalInput&&(cursor.X!=after.X||cursor.Y!=after.Y);
        bool explicitTarget=o==null||o.Target!=null;
        string suppressedPopup=suppressedPopupInitial;
        // If a newly spawned child-process popup (e.g. WeChatAppEx mini-program) or target jumped in front while the user wasn't switching to it,
        // yield foreground back to the user's window from inside the rogue process and tuck it behind immediately!
        bool userSwitchedToTarget=(externalInput&&InputConflicts(target))||(Human.LastSwitchInput!=0&&InputTracker.Milliseconds(Human.LastSwitchInput)<400);
        if(explicitTarget&&appTookForeground&&!userSwitchedToTarget&&inputFocusAfter.Window!=IntPtr.Zero&&inputFocusAfter.Window!=foreground){
            IntPtr rogue=inputFocusAfter.Window;
            RecoverForeground(rogue,foreground,guards);
            inputFocusAfter=DesktopInventory.ReadForegroundInput();
            focusChanged=inputFocusAfter.Window!=foreground;
            if(!focusChanged){appTookForeground=false;suppressedPopup=rogue.ToInt64().ToString();keyboardFocusChanged=DesktopInventory.KeyboardFocusChanged(inputFocusBefore,inputFocusAfter);}
        }
        if(explicitTarget&&raisedAboveForeground&&!(externalInput&&InputConflicts(target))){
            if(TuckBelow(target.Handle,foreground))raisedAboveForeground=false;
        }
        if(explicitTarget&&(appTookForeground||raisedAboveForeground||(focusChanged&&!externalInput&&family==null)))Pause("检测到目标程序抢占前台或层级，已暂停；请根据键盘焦点记录核对实际影响。");
        else if(cursorChanged||(externalInput&&InputConflicts(target)))Pause(externalInput?"检测到目标窗口中的用户输入，已暂停。":"检测到系统指针位置变化，已暂停。");
        else Message=suppressedPopup!=null?"已压回目标新弹出的后台窗口("+suppressedPopup+")；前台保持不变。":focusChanged?"输入已送达；前台由你切换，未受 Agent 影响。":"输入已送达；请重新观察目标窗口确认结果。";
        IntPtr over=Native.WindowFromPoint(new Native.Point(X,Y));IntPtr overRoot=Native.GetAncestor(over,2);
        bool verified=kind=="type"&&localChanged==true&&textVerified==true;
        string warning=null;
        if(kind=="type"){
            if(localChanged==false)warning="Pixels near the input point did not change after typing (even if other parts of the window animated). Focus is likely NOT inside an editable field; click the input box and verify coordinates before retrying.";
            else if(localChanged==true&&textVerified==false)warning="Pixels near the input point changed (e.g. caret blink, animation, or password mask), but typed text was not confirmed by local OCR. Verify with Snapshot or FindText.";
            else if(localChanged==null&&screenChanged==false)warning="Window pixels did not change after typing; focus may not be inside an editable field. Click the input box first.";
            else if(localChanged==null&&screenChanged==true)warning="Window pixels changed, but no input coordinates were recorded to verify the typed text locally; confirm with Snapshot or FindText.";
        }else if(kind=="key"){
            if((localChanged==false&&screenChanged!=true)||(localChanged==null&&screenChanged==false))warning="Window pixels did not change after key input; focus may not be in the expected control.";
            else if(localChanged==false&&screenChanged==true)warning="Pixels near the focused point did not change after key input (other parts of the window animated or changed). Verify selection/focus with Snapshot or FindText.";
        }else if(screenChanged==false&&localChanged!=true){
            warning="Window pixels did not change after pointer action; the target control may not have responded or coordinates may be misaligned.";
        }
        return new{inputDelivered=delivered,businessResultVerified=verified,screenChanged=screenChanged,localChanged=localChanged,textVerified=textVerified,warning=warning,action=kind,backend=mode,details=details,buttonReleased=!MessageButtonHeld,focusChanged=focusChanged,foregroundChangedByUser=focusChanged&&!appTookForeground&&externalInput,targetTookForeground=appTookForeground,suppressedPopupWindowId=suppressedPopup,raisedAboveForeground=raisedAboveForeground,backgroundTarget=explicitTarget,targetOccludedAtPoint=explicitTarget&&overRoot!=target.Handle,
            backgroundInterferenceFree=explicitTarget&&!appTookForeground&&!raisedAboveForeground&&!cursorChanged&&!(externalInput&&InputConflicts(target))&&(keyboardFocusChanged!=true||(focusChanged&&externalInput)),
            foregroundWindowChanged=focusChanged,keyboardFocusChanged=keyboardFocusChanged,keyboardDeliveryTested=kind=="type"||kind=="key",
            activationProtection=activationReceipt,
            windowId=target.Handle.ToInt64().ToString(),receiverClass=receiver==IntPtr.Zero?null:Native.Class(receiver),receiverPoint=new{x=receiverPoint.X,y=receiverPoint.Y},
            cursorChangedWithoutHumanInput=cursorChanged,externalInputDuringAction=externalInput,paused=!Armed};
    }
    // ---------------- Background keyboard ----------------
    private ObservedWindow KeyboardTarget(Dictionary<string,object> a){
        string id=Json.Text(a,"windowId","");long value;
        if(!long.TryParse(id,out value)||value<=0)throw new Fault("invalid_argument","键盘输入需要 pointer_list_windows 返回的 windowId。");
        var handle=new IntPtr(value);
        if(!Native.IsWindow(handle)||!Native.IsWindowVisible(handle)||Native.IsIconic(handle))throw new Fault("window_missing","目标窗口已关闭、不可见或最小化。");
        if(Native.GetAncestor(handle,2)!=handle||handle==Owner)throw new Fault("invalid_argument","windowId 必须是可见顶层窗口。");
        uint pid;Native.GetWindowThreadProcessId(handle,out pid);
        var target=new ObservedWindow{Handle=handle,Pid=pid,Bounds=Bounds(handle),Explicit=true};
        ValidateTarget(target);
        if(FixtureWindow!=IntPtr.Zero&&handle!=FixtureWindow)throw new Fault("unsupported","隔离测试仅允许操作自建测试窗口。");
        return target;
    }
    private IntPtr KeyboardReceiver(Dictionary<string,object> a,ObservedWindow target){
        if(a.ContainsKey("x")||a.ContainsKey("y")){var p=ReadPoint(a,"x","y");if(!target.Bounds.Contains(p.X,p.Y))throw new Fault("offscreen","坐标超出目标窗口。");return ChildAt(target.Handle,p);}
        IntPtr saved;
        if(keyboardReceivers.TryGetValue(target.Handle,out saved)&&Native.IsWindow(saved)&&Native.IsWindowVisible(saved)&&Native.GetAncestor(saved,2)==target.Handle)return saved;
        uint pid;uint thread=Native.GetWindowThreadProcessId(target.Handle,out pid);
        var info=new Native.GuiThreadInfo{Size=(uint)Marshal.SizeOf(typeof(Native.GuiThreadInfo))};
        if(Native.GetGUIThreadInfo(thread,ref info)&&info.Focus!=IntPtr.Zero&&Native.GetAncestor(info.Focus,2)==target.Handle)return info.Focus;
        return target.Handle;
    }
    private static uint NamedKey(string name){
        switch(name.ToLowerInvariant()){
        case "enter":case "return":return 0x0D;case "tab":return 0x09;case "esc":case "escape":return 0x1B;
        case "backspace":case "back":return 0x08;case "delete":case "del":return 0x2E;case "insert":case "ins":return 0x2D;
        case "home":return 0x24;case "end":return 0x23;case "pageup":case "page_up":case "pgup":return 0x21;case "pagedown":case "page_down":case "pgdn":return 0x22;
        case "left":case "arrowleft":return 0x25;case "up":case "arrowup":return 0x26;case "right":case "arrowright":return 0x27;case "down":case "arrowdown":return 0x28;
        case "space":case "spacebar":return 0x20;case "capslock":return 0x14;case "apps":case "contextmenu":return 0x5D;case "printscreen":case "prtsc":return 0x2C;
        case "plus":case "equal":case "equals":return 0xBB;case "add":return 0x6B;
        case "minus":case "dash":return 0xBD;case "subtract":return 0x6D;
        case "comma":return 0xBC;case "period":case "dot":return 0xBE;case "slash":return 0xBF;case "backslash":return 0xDC;
        case "semicolon":return 0xBA;case "quote":case "apostrophe":return 0xDE;case "bracketleft":return 0xDB;case "bracketright":return 0xDD;case "backquote":case "grave":return 0xC0;
        case "shift":return 0x10;case "ctrl":case "control":return 0x11;case "alt":return 0x12;
        }
        if(name.Length>=2&&name.Length<=3&&(name[0]=='F'||name[0]=='f')){int n;if(int.TryParse(name.Substring(1),out n)&&n>=1&&n<=24)return (uint)(0x6F+n);}
        if(name.Length==4&&name.StartsWith("num",StringComparison.OrdinalIgnoreCase)&&char.IsDigit(name[3]))return (uint)(0x60+(name[3]-'0'));
        return 0;
    }
    internal static KeyStroke ParseCombo(string combo){
        if(string.IsNullOrEmpty(combo)||combo.Length>40)throw new Fault("invalid_argument","key 必须是 1-40 个字符的组合键，例如 Enter、ctrl+a、shift+Tab。");
        var parts=new List<string>();
        if(combo=="+")parts.Add("+");
        else{
            string body=combo;bool plusKey=combo.EndsWith("++");if(plusKey)body=combo.Substring(0,combo.Length-2);
            foreach(var piece in body.Split('+'))if(piece.Trim().Length>0)parts.Add(piece.Trim());
            if(plusKey)parts.Add("+");
        }
        if(parts.Count==0)throw new Fault("invalid_argument","无效的组合键："+combo);
        var stroke=new KeyStroke();
        for(int i=0;i<parts.Count-1;i++){int bit=ModifierBit(parts[i]);if(bit==0)throw new Fault("invalid_argument","未知修饰键："+parts[i]);stroke.Modifiers|=bit;}
        string key=parts[parts.Count-1];
        uint vk=NamedKey(key);
        if(vk==0&&key.Length==1){
            short scan=Native.VkKeyScan(key[0]);
            if(scan==-1)throw new Fault("unsupported","当前键盘布局无法直接按出 \""+key+"\"；请改用 type 输入文字。");
            vk=(uint)(scan&0xFF);int shifts=(scan>>8)&7;if((shifts&1)!=0)stroke.Modifiers|=1;if((shifts&2)!=0)stroke.Modifiers|=2;if((shifts&4)!=0)stroke.Modifiers|=4;
            stroke.Char=key[0];
        }
        if(vk==0){int bit=ModifierBit(key);if(bit!=0)vk=bit==1?0x10u:bit==2?0x11u:bit==4?0x12u:0x5Bu;}
        if(vk==0)throw new Fault("invalid_argument","未知按键："+key);
        stroke.Vk=vk;return stroke;
    }
    private static bool Extended(uint vk){return vk==0x2D||vk==0x2E||vk==0x24||vk==0x23||vk==0x21||vk==0x22||(vk>=0x25&&vk<=0x28)||vk==0x6F||vk==0x90||vk==0x2C||vk==0x5B||vk==0x5C||vk==0x5D;}
    private static IntPtr KeyLParam(uint vk,bool up,bool alt){
        uint scan=Native.MapVirtualKey(vk,0)&0xFF;
        uint value=1u|(scan<<16)|(Extended(vk)?1u<<24:0)|(alt?1u<<29:0)|(up?0xC0000000u:0);
        return new IntPtr(unchecked((int)value));
    }
    private static char CharFor(uint vk,int modifiers,char explicitChar){
        if((modifiers&(4|8))!=0)return '\0';
        if((modifiers&2)!=0){
            if(vk>='A'&&vk<='Z')return (char)(vk-'A'+1);
            if(vk==0x0D)return '\n';if(vk==0x08)return (char)0x7F;return '\0';
        }
        switch(vk){case 0x0D:return '\r';case 0x09:return '\t';case 0x08:return '\b';case 0x1B:return (char)0x1B;case 0x20:return ' ';}
        if(explicitChar!='\0')return explicitChar;
        if(vk>='A'&&vk<='Z')return (modifiers&1)!=0?(char)vk:char.ToLowerInvariant((char)vk);
        if(vk>='0'&&vk<='9'&&(modifiers&1)==0)return (char)vk;
        return '\0';
    }
    private static bool IsQt(IntPtr window){return Native.Class(window).StartsWith("Qt",StringComparison.Ordinal);}
    private void Stroke(GestureState st,KeyStroke stroke,bool qt,bool humanize,List<uint> held){
        int mods=stroke.Modifiers;bool alt=(mods&4)!=0;int current=0;
        // Shift/Ctrl get real key messages; Alt/Win stay virtual so DefWindowProc never enters menu mode in the background window.
        foreach(var pair in new[]{new{bit=2,vk=0x11u},new{bit=1,vk=0x10u},new{bit=4,vk=0x12u},new{bit=8,vk=0x5Bu}}){
            if((mods&pair.bit)==0||pair.vk==stroke.Vk)continue;
            current|=pair.bit;if(st.Session!=null)st.Session.SetModifiers(current);
            if(pair.bit<=2){Native.Post(st.Receiver,alt?Native.SYSKEYDOWN:Native.KEYDOWN,new UIntPtr(pair.vk),KeyLParam(pair.vk,false,alt));held.Add(pair.vk);}
        }
        if(st.Session!=null)st.Session.SetModifiers(mods);
        CheckGesture(st,false);
        // Native Win32 multiline EDIT controls ignore Ctrl+A in WM_KEYDOWN; EM_SETSEL selects all reliably.
        string cls=Native.Class(st.Receiver);
        bool isEdit=cls.Equals("Edit",StringComparison.OrdinalIgnoreCase)||cls.IndexOf(".EDIT.",StringComparison.OrdinalIgnoreCase)>=0;
        if(isEdit&&mods==2&&stroke.Vk=='A'){EmitRaw(st,0x00B1u,0,new IntPtr(-1));WaitMs(st,10);}
        // Post keystrokes through the thread queue so PreProcessMessage / TranslateAccelerator / Qt filters all run.
        // TranslateMessage is hooked while virtual Ctrl/Alt/Win are active so it won't emit spurious WM_CHAR.
        Native.Post(st.Receiver,alt?Native.SYSKEYDOWN:Native.KEYDOWN,new UIntPtr(stroke.Vk),KeyLParam(stroke.Vk,false,alt));
        if(!qt&&(mods&(2|4|8))==0){
            char ch=CharFor(stroke.Vk,mods,stroke.Char);
            if(ch=='\r'||ch=='\t'||ch=='\b'){} /* TranslateMessage generates WM_CHAR from posted WM_KEYDOWN */
            else if(ch!='\0'&&stroke.Char!='\0'){}
        }
        WaitMs(st,humanize?30+random.Next(50):12);
        Native.Post(st.Receiver,alt?Native.SYSKEYUP:Native.KEYUP,new UIntPtr(stroke.Vk),KeyLParam(stroke.Vk,true,alt));
        for(int i=held.Count-1;i>=0;i--){
            uint vk=held[i];Native.Post(st.Receiver,alt?Native.SYSKEYUP:Native.KEYUP,new UIntPtr(vk),KeyLParam(vk,true,alt));held.RemoveAt(i);
        }
        // Wait for the target UI thread to actually dequeue and process WM_KEYDOWN/WM_KEYUP before clearing virtual modifiers.
        if(st.Session!=null)st.Session.Main.WaitQueueDrain(1500);
        else WaitMs(st,25);
        if(st.Session!=null)st.Session.SetModifiers(0);
    }
    private object Keyboard(Dictionary<string,object> a,bool text){
        int generation=Interlocked.CompareExchange(ref cancelGeneration,0,0);Gate(generation);
        TryClearHeld();
        if(Touch.Active||MessageButtonHeld)throw new Fault("contact_unreleased","仍有未确认释放的按键或触点。");
        if(Mode!="background")throw new Fault("unsupported","后台键盘只支持后台消息模式。");
        var target=KeyboardTarget(a);
        string content=null;var strokes=new List<KeyStroke>();int repeat=1;
        if(text){
            content=Json.Text(a,"text","");
            if(content.Length==0||content.Length>10000)throw new Fault("invalid_argument","text 必须是 1-10000 个字符。");
        }else{
            object list;
            if(a.TryGetValue("keys",out list)){
                var items=list as System.Collections.IList;if(items==null||items.Count==0||items.Count>50)throw new Fault("invalid_argument","keys 必须是 1-50 个组合键字符串。");
                foreach(object item in items){var s=item as string;if(s==null)throw new Fault("invalid_argument","keys 只能包含字符串。");strokes.Add(ParseCombo(s));}
            }else strokes.Add(ParseCombo(Json.Text(a,"key","")));
            int extra=ModifierMask(a);foreach(var s in strokes)s.Modifiers|=extra;
            repeat=Json.Number(a,"repeat",1,100,1);
        }
        string newline=Json.Text(a,"newline","shift+enter");
        KeyStroke newlineStroke=null;
        if(newline!="char")newlineStroke=ParseCombo(newline=="enter"?"Enter":newline);
        int interval=Json.Number(a,"intervalMs",0,1000,0);bool humanize=Json.Flag(a,"humanize",false);bool verify=Json.Flag(a,"verify",true);
        var receiver=KeyboardReceiver(a,target);
        WaitForIdle(generation,target);
        var inputFocusBefore=DesktopInventory.ReadForegroundInput();IntPtr foreground=inputFocusBefore.Window;Native.Point cursor;Native.GetCursorPos(out cursor);uint lastInputBefore=Native.LastInputTick();
        bool behindForeground=Above(foreground,target.Handle);var family=ProcessFamily(target.Pid);int humanSequence=Human.Sequence;
        uint receiverPid;Native.GetWindowThreadProcessId(receiver,out receiverPid);
        GuardSession session=null;object activationReceipt=null;int sent=0;var held=new List<uint>();
        bool qt=IsQt(receiver)||IsQt(target.Handle);
        GestureState st=null;
        Native.Point? focusAnchor=null;
        if(a.ContainsKey("x")||a.ContainsKey("y"))focusAnchor=ReadPoint(a,"x","y");
        else{
            Native.Point savedPt;
            if(lastClickPoints.TryGetValue(target.Handle,out savedPt)&&target.Bounds.Contains(savedPt.X,savedPt.Y))focusAnchor=savedPt;
            else{
                uint tpid;uint tthread=Native.GetWindowThreadProcessId(target.Handle,out tpid);
                var gti=new Native.GuiThreadInfo{Size=(uint)Marshal.SizeOf(typeof(Native.GuiThreadInfo))};
                if(Native.GetGUIThreadInfo(tthread,ref gti)&&gti.Caret!=IntPtr.Zero&&(gti.CaretBounds.Width>0||gti.CaretBounds.Height>0)){
                    var cp=new Native.Point((gti.CaretBounds.Left+gti.CaretBounds.Right)/2,(gti.CaretBounds.Top+gti.CaretBounds.Bottom)/2);
                    if(Native.ClientToScreen(gti.Caret,ref cp)&&target.Bounds.Contains(cp.X,cp.Y))focusAnchor=cp;
                }
            }
        }
        Native.Rect? localCrop=focusAnchor.HasValue?(Native.Rect?)(text?InputCrop(focusAnchor.Value):LocalCrop(focusAnchor.Value,240,50)):null;
        CaptureImage beforeSample=null;
        Message="正在后台输入…";
        Native.timeBeginPeriod(1);
        bool fgLocked=Native.LockSetForegroundWindow(1);
        try{
            if(behindForeground)RegisterBackgroundTarget(target.Pid,foreground);
            session=AcquireGuards(target);session.Main.SetKeys(true);session.EnsureVirtualFocus(receiver,!qt,true);
            // Capture the baseline AFTER virtual focus activation so WM_ACTIVATE/WM_SETFOCUS repaints are never mistaken for keystroke effects!
            if(verify&&FixtureWindow==IntPtr.Zero){
                Thread.Sleep(15);
                beforeSample=SampleWindow(target,localCrop,false,"","save");
            }
            st=new GestureState{Receiver=receiver,ReceiverPid=receiverPid,Target=target,Generation=generation,HumanSequence=humanSequence,Foreground=foreground,LastInputBefore=lastInputBefore,WasBehind=behindForeground,Family=family,Session=session,LastFull=InputTracker.Now};
            if(text){
                for(int i=0;i<content.Length;i++){
                    char c=content[i];
                    CheckGesture(st,false);
                    if(c=='\r'){if(i+1<content.Length&&content[i+1]=='\n')continue;c='\n';}
                    if(c=='\n'&&newlineStroke!=null)Stroke(st,newlineStroke,qt,humanize,held);
                    else Native.Post(st.Receiver,Native.CHAR,new UIntPtr(c=='\n'?'\r':c),new IntPtr(1));
                    sent++;
                    int wait=humanize?Math.Max(interval,25+random.Next(75)):interval;
                    if(wait>0&&i+1<content.Length)WaitMs(st,wait);
                }
                session.Main.WaitQueueDrain(2500);
            }else{
                for(int r=0;r<repeat;r++)foreach(var stroke in strokes){Stroke(st,stroke,qt,humanize,held);sent++;if(interval>0||humanize)WaitMs(st,humanize?Math.Max(interval,40+random.Next(60)):interval);}
            }
            Drain(st,FlushTimeoutMs);
            activationReceipt=session.Main.Receipt();
        }catch(Exception error){
            if(st!=null)foreach(var vk in held)try{Native.PostMessage(receiver,Native.KEYUP,new UIntPtr(vk),KeyLParam(vk,true,false));}catch(Exception){}
            if(ShouldPause(error,"background"))Pause("键盘输入中断，已暂停。部分内容可能已输入，请重新观察。");
            throw;
        }finally{if(fgLocked)Native.LockSetForegroundWindow(2);Native.timeEndPeriod(1);if(session!=null)session.EndAction();}
        if(keyboardReceivers.Count>=64)keyboardReceivers.Clear();keyboardReceivers[target.Handle]=receiver;
        Thread.Sleep(verify?50:15);
        bool? screenChanged=null,localChanged=null,textVerified=null;
        int localDiffPixels=-1;string ocrObserved=null;
        if(beforeSample!=null){
            string probe=(text&&localCrop.HasValue)?OcrProbeText(content):null;
            var afterSample=SampleWindow(target,localCrop,!string.IsNullOrEmpty(probe),probe??"","compare");
            if(afterSample!=null){
                localDiffPixels=afterSample.diffPixels;
                if(!string.IsNullOrEmpty(beforeSample.contentHash)&&!string.IsNullOrEmpty(afterSample.contentHash))screenChanged=afterSample.contentHash!=beforeSample.contentHash;
                if(localCrop.HasValue)localChanged=IsMeaningfulLocalDiff(beforeSample,afterSample,true);
                if(!string.IsNullOrEmpty(probe)&&afterSample.ocr!=null){
                    textVerified=afterSample.ocr.matches!=null&&afterSample.ocr.matches.Count>0;
                    if(textVerified==false&&!string.IsNullOrEmpty(afterSample.ocr.observedText))ocrObserved=afterSample.ocr.observedText;
                }
            }
        }
        return Receipt(text?"type":"key",true,"background",null,target,inputFocusBefore,cursor,lastInputBefore,behindForeground,family,humanSequence,activationReceipt,receiver,new Native.Point(),screenChanged,localChanged,textVerified,st!=null?st.SuppressedPopup:null,new{units=sent,qtKeyRouting=qt,delivery="window-message",localDiffPixels=localDiffPixels>=0?(int?)localDiffPixels:null,ocrObserved=ocrObserved});
    }
}
}
