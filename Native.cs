using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentPointer {
internal static class Native {
    internal const uint MOVE=0x200, LEFTDOWN=0x201, LEFTUP=0x202, RIGHTDOWN=0x204, RIGHTUP=0x205;
    internal const uint LEFTDOUBLE=0x203,RIGHTDOUBLE=0x206;
    internal const uint WHEEL=0x20a, CANCELMODE=0x1f;
    internal const uint ACTIVATE=0x0006,SETFOCUS=0x0007,KILLFOCUS=0x0008;
    internal const uint MIDDLEDOWN=0x207,MIDDLEUP=0x208,MIDDLEDOUBLE=0x209,XDOWN=0x20B,XUP=0x20C,XDOUBLE=0x20D,HWHEEL=0x20E;
    internal const uint KEYDOWN=0x100,KEYUP=0x101,CHAR=0x102,SYSKEYDOWN=0x104,SYSKEYUP=0x105;
    internal enum Delivery {Done,Pending}
    internal const uint INRANGE=2, INCONTACT=4, DOWN=0x10000, UPDATE=0x20000, UP=0x40000, CANCELED=0x8000;
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X,Y; public Point(int x,int y){X=x;Y=y;} }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect {
        public int Left,Top,Right,Bottom;
        public int Width { get {return Right-Left;} } public int Height { get {return Bottom-Top;} }
        public bool Contains(int x,int y){return x>=Left&&x<Right&&y>=Top&&y<Bottom;}
    }
    [StructLayout(LayoutKind.Sequential)] internal struct PointerInfo {
        public uint pointerType,pointerId,frameId,pointerFlags;
        public IntPtr sourceDevice,hwndTarget;
        public Point pixel,himetric,pixelRaw,himetricRaw;
        public uint time,historyCount;
        public int inputData;
        public uint keyStates;
        public ulong performanceCount;
        public uint buttonChangeType;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct TouchInfo {
        public PointerInfo pointer;
        public uint flags,mask;
        public Rect contact,contactRaw;
        public uint orientation,pressure;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct RawDevice {
        public ushort page,usage;
        public uint flags;
        public IntPtr target;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct RawHeader {
        public uint type,size;
        public IntPtr device,wParam;
    }
    internal delegate bool EnumCallback(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumCallback callback,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetWindowText(IntPtr w,StringBuilder text,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetClassName(IntPtr w,StringBuilder text,int count);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr w,out uint pid);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr w);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(IntPtr w);
    [DllImport("user32.dll")] internal static extern bool IsHungAppWindow(IntPtr w);
    [StructLayout(LayoutKind.Sequential)] internal struct GuiThreadInfo {public uint Size,Flags;public IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;public Rect CaretBounds;}
    [DllImport("user32.dll")] internal static extern bool GetGUIThreadInfo(uint thread,ref GuiThreadInfo info);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr w);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr w,int command);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr w,out Rect rect);
    [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr w,out Rect rect);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] internal static extern bool ScreenToClient(IntPtr w,ref Point point);
    [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr w,ref Point point);
    [DllImport("user32.dll")] internal static extern IntPtr ChildWindowFromPointEx(IntPtr parent,Point point,uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr w,uint flags);
    [DllImport("user32.dll")] internal static extern bool IsChild(IntPtr parent,IntPtr child);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] internal static extern bool LockSetForegroundWindow(uint lockCode);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window,uint command);
    // Keep pointer observations in physical pixels even across callers with different DPI contexts.
    [DllImport("user32.dll",EntryPoint="GetPhysicalCursorPos")] private static extern bool ReadPhysicalCursor(out Point point);
    internal static bool GetCursorPos(out Point point){return ActivationGuard.TryReadSystemPointer(out point)||ReadPhysicalCursor(out point);}
    [DllImport("user32.dll",SetLastError=true)] internal static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    internal static extern IntPtr SendMessageTimeout(IntPtr w,uint message,UIntPtr wp,IntPtr lp,uint flags,uint timeout,out UIntPtr result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern bool PostMessage(IntPtr w,uint message,UIntPtr wp,IntPtr lp);
    [DllImport("user32.dll",SetLastError=true)] internal static extern bool InitializeTouchInjection(uint contacts,uint mode);
    [DllImport("user32.dll",SetLastError=true)] internal static extern bool InjectTouchInput(uint count,[In] TouchInfo[] contacts);
    [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll",SetLastError=true)] internal static extern bool RegisterRawInputDevices(RawDevice[] devices,uint count,uint size);
    [DllImport("user32.dll")] internal static extern uint GetRawInputData(IntPtr input,uint command,IntPtr data,ref uint size,uint headerSize);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr w,int id,uint modifiers,uint key);
    [StructLayout(LayoutKind.Sequential)] internal struct LastInputInfo { public uint Size,Time; }
    [DllImport("user32.dll")] internal static extern bool GetLastInputInfo(ref LastInputInfo info);
    internal static uint LastInputTick(){var i=new LastInputInfo{Size=8};return GetLastInputInfo(ref i)?i.Time:0;}
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr w,int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern short VkKeyScan(char c);
    [DllImport("user32.dll")] internal static extern uint MapVirtualKey(uint code,uint type);
    [DllImport("winmm.dll")] internal static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] internal static extern uint timeEndPeriod(uint period);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    internal struct StartupInfo {
        public uint Size;
        public string Reserved,Desktop,Title;
        public uint X,Y,XSize,YSize,XCountChars,YCountChars,FillAttribute,Flags;
        public ushort ShowWindow,Reserved2;
        public IntPtr ReservedPtr,StdInput,StdOutput,StdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInfo {
        public IntPtr Process,Thread;
        public uint ProcessId,ThreadId;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    internal static extern bool CreateProcess(string application,StringBuilder commandLine,IntPtr procAttr,IntPtr threadAttr,bool inheritHandles,uint flags,IntPtr env,string currentDir,ref StartupInfo startup,out ProcessInfo info);
    [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
    internal delegate void WinEventProc(IntPtr hook,uint eventType,IntPtr hwnd,int idObject,int idChild,uint thread,uint time);
    [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint eventMin,uint eventMax,IntPtr mod,WinEventProc proc,uint idProcess,uint idThread,uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr hook);
    internal static string Title(IntPtr w){var b=new StringBuilder(512);GetWindowText(w,b,b.Capacity);return b.ToString();}
    internal static string Class(IntPtr w){var b=new StringBuilder(256);GetClassName(w,b,b.Capacity);return b.ToString();}
    internal static IntPtr Pack(int x,int y){return new IntPtr(unchecked((int)(((uint)(ushort)y<<16)|(ushort)x)));}
    internal static void Send(IntPtr w,uint msg,UIntPtr wp,IntPtr lp){
        UIntPtr result;
        if(SendMessageTimeout(w,msg,wp,lp,2,200,out result)==IntPtr.Zero)
            throw new Fault("delivery_failed","目标窗口没有及时接收输入（系统错误 "+Marshal.GetLastWin32Error()+"，消息 "+msg+"）。请重新观察后判断结果，不要直接重试。");
    }
    internal static void Post(IntPtr w,uint msg,UIntPtr wp,IntPtr lp){
        if(!PostMessage(w,msg,wp,lp))throw new Fault("delivery_failed","窗口消息未能排队："+Marshal.GetLastWin32Error());
    }
    private static bool Hung(IntPtr w){IntPtr root=GetAncestor(w,2);return IsHungAppWindow(root==IntPtr.Zero?w:root);}
    /// <summary>
    /// Sends a message synchronously. A timeout on a responsive window means the message is queued or its handler is
    /// still running (modal dialog, popup menu, drag loop); it is reported as Pending instead of lost.
    /// </summary>
    internal static Delivery Deliver(IntPtr w,uint msg,UIntPtr wp,IntPtr lp,uint timeout=200){
        UIntPtr result;
        if(SendMessageTimeout(w,msg,wp,lp,2,timeout,out result)!=IntPtr.Zero)return Delivery.Done;
        int error=Marshal.GetLastWin32Error();
        if(IsWindow(w)&&(error==1460||error==0)&&!Hung(w))return Delivery.Pending;
        throw new Fault("delivery_failed","目标窗口没有接收输入（系统错误 "+error+"，消息 "+msg+"）。请重新观察后判断结果，不要直接重试。");
    }
    /// <summary>
    /// Sent messages from one thread are processed in order, so a completed WM_NULL proves every earlier sent message
    /// was dispatched. Modal loops pump sent messages, so a click that opened a dialog flushes quickly.
    /// </summary>
    internal static bool Flush(IntPtr w,int maxMilliseconds,Action tick=null){
        var clock=System.Diagnostics.Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<maxMilliseconds){
            if(!IsWindow(w))return false;
            UIntPtr result;
            if(SendMessageTimeout(w,0,UIntPtr.Zero,IntPtr.Zero,2,150,out result)!=IntPtr.Zero)return true;
            if(Hung(w))return false;
            if(tick!=null)tick();
        }
        return false;
    }
    internal static bool QueueMouseCancel(IntPtr w,uint up,Point last){
        // A timed-out sent handler can still finish later; queue cleanup behind it, without another DOWN.
        bool before=PostMessage(w,CANCELMODE,UIntPtr.Zero,IntPtr.Zero);
        bool release=PostMessage(w,up,UIntPtr.Zero,Pack(last.X,last.Y));
        bool after=PostMessage(w,CANCELMODE,UIntPtr.Zero,IntPtr.Zero);
        return before&&release&&after;
    }
    internal static void DpiAware(){try{SetProcessDpiAwarenessContext(new IntPtr(-4));}catch(EntryPointNotFoundException){}}
}
}
