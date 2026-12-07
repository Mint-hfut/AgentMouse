using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AgentPointer {
// Direct WinRT/D3D11 ABI keeps the .NET Framework build independent of Windows SDK/WinMD packages.
internal static class WindowCapture {
    internal const int SettleMilliseconds=25;
    [StructLayout(LayoutKind.Sequential)] private struct Size {internal int Width,Height;}
    [StructLayout(LayoutKind.Sequential)] private struct Texture {internal uint Width,Height,Mips,Array,Format,Samples,Quality,Usage,Bind,Access,Misc;}
    [StructLayout(LayoutKind.Sequential)] private struct Mapped {internal IntPtr Data;internal uint Pitch,Depth;}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetObject(IntPtr self,out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetSize(IntPtr self,out Size value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetTime(IntPtr self,out long value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateItem(IntPtr self,IntPtr window,ref Guid iid,out IntPtr item);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreatePool(IntPtr self,IntPtr device,int format,int buffers,Size size,out IntPtr pool);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateSession(IntPtr self,IntPtr item,out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Invoke(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetBoolean(IntPtr self,[MarshalAs(UnmanagedType.U1)]bool value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Protect(IntPtr self,[MarshalAs(UnmanagedType.Bool)]bool value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInterface(IntPtr self,ref Guid iid,out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetDescription(IntPtr self,out Texture description);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTexture(IntPtr self,ref Texture description,IntPtr data,out IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyResource(IntPtr self,IntPtr destination,IntPtr source);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapResource(IntPtr self,IntPtr resource,uint subresource,uint mode,uint flags,out Mapped mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapResource(IntPtr self,IntPtr resource,uint subresource);
    [DllImport("combase.dll")] private static extern int RoInitialize(uint mode);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll",CharSet=CharSet.Unicode)] private static extern int WindowsCreateString(string text,uint length,out IntPtr value);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name,ref Guid iid,out IntPtr factory);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter,int type,IntPtr software,uint flags,IntPtr levels,uint count,uint version,out IntPtr device,out int level,out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr device,out IntPtr result);
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] private static extern int ExtendedBounds(IntPtr window,int attribute,out Native.Rect bounds,int bytes);
    private static T Method<T>(IntPtr value,int slot){return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value),slot*IntPtr.Size),typeof(T));}
    private static void Check(int hr,string step){if(hr<0)throw new Fault("capture_unavailable",step+" failed (0x"+hr.ToString("X8")+"). No foreground/screen-copy fallback was used.");}
    private static IntPtr Query(IntPtr value,string iid){IntPtr result;Guid id=new Guid(iid);Check(Marshal.QueryInterface(value,ref id,out result),"QueryInterface");return result;}
    private static IntPtr Factory(string name,string iid){
        IntPtr text=IntPtr.Zero,result;Guid id=new Guid(iid);Check(WindowsCreateString(name,(uint)name.Length,out text),"WindowsCreateString");
        try{Check(RoGetActivationFactory(text,ref id,out result),"Windows Graphics Capture (requires Windows 10 1903+)");return result;}finally{WindowsDeleteString(text);}
    }
    private static void Close(IntPtr value){
        IntPtr close=IntPtr.Zero;Guid iid=new Guid("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
        if(value!=IntPtr.Zero&&Marshal.QueryInterface(value,ref iid,out close)>=0){try{Method<Invoke>(close,6)(close);}finally{Marshal.Release(close);}}
    }
    private sealed class Session : IDisposable {
        internal IntPtr Window,Device,Context,Pool,CaptureSession,Frame;
        internal uint Pid;
        internal Native.Rect Bounds;
        internal readonly List<IntPtr> Owned=new List<IntPtr>();
        public void Dispose(){if(Frame!=IntPtr.Zero){Close(Frame);Marshal.Release(Frame);Frame=IntPtr.Zero;}Close(CaptureSession);CaptureSession=IntPtr.Zero;Close(Pool);Pool=IntPtr.Zero;for(int i=Owned.Count-1;i>=0;i--)Marshal.Release(Owned[i]);Owned.Clear();}
    }
    private static readonly object helperLock=new object();
    private static Process helper;
    private static readonly object daemonLock=new object();
    private static Process daemon;
    private static StreamWriter daemonIn;
    private static StreamReader daemonOut;
    private static volatile bool daemonBusy;
    internal static bool HelperActive {get{lock(helperLock)return (helper!=null&&!helper.HasExited)||daemonBusy;}}
    internal static object Capture(IntPtr window,Native.Rect outer,bool includeImage=true,bool runOcr=false,string ocrQuery="",int maxDimension=1280,string format="png",Native.Rect? crop=null,string cropSpace="window",string diffMode=""){
        uint pid;Native.GetWindowThreadProcessId(window,out pid);
        var req=new Dictionary<string,object>{{"windowId",window.ToInt64().ToString()},{"pid",(int)pid},{"x",outer.Left},{"y",outer.Top},{"width",outer.Width},{"height",outer.Height},{"includeImage",includeImage},{"ocr",runOcr},{"query",ocrQuery??""},{"maxDimension",maxDimension},{"format",format??"png"}};
        if(!string.IsNullOrEmpty(diffMode))req["diffMode"]=diffMode;
        if(crop.HasValue){req["cropX"]=crop.Value.Left;req["cropY"]=crop.Value.Top;req["cropW"]=crop.Value.Width;req["cropH"]=crop.Value.Height;req["cropSpace"]=cropSpace??"window";}
        string request=Json.Write(req);
        var response=Json.Read(RequestDaemon(request,4500),32*1024*1024);
        if(!Json.Flag(response,"ok",false)){
            var error=response["error"] as Dictionary<string,object>;throw new Fault(Json.Text(error,"code","capture_unavailable"),Json.Text(error,"message","Capture helper failed."));
        }
        return new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=32*1024*1024}.Deserialize<CaptureImage>(Json.Write(response["result"]));
    }
    private static void StopDaemonLocked(){
        var p=daemon;daemon=null;daemonIn=null;daemonOut=null;daemonBusy=false;
        if(p==null)return;
        try{StopHelper(p);}finally{p.Dispose();}
    }
    private static string RequestDaemon(string jsonLine,int timeout){
        lock(daemonLock){
            try{
                if(daemon==null||daemon.HasExited){
                    StopDaemonLocked();
                    var path=Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),"AgentMouse.Cli.exe");
                    var process=new Process{StartInfo=new ProcessStartInfo(path,"--capture-daemon"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=new System.Text.UTF8Encoding(false)}};
                    process.Start();
                    daemon=process;
                    daemonIn=new StreamWriter(process.StandardInput.BaseStream,new System.Text.UTF8Encoding(false)){AutoFlush=true};
                    daemonOut=process.StandardOutput;
                    process.StandardError.ReadToEndAsync();
                }
                daemonBusy=true;
                daemonIn.WriteLine(jsonLine);
                var read=daemonOut.ReadLineAsync();
                if(!read.Wait(timeout)){StopDaemonLocked();throw new Fault("capture_timeout","Window capture timed out; the isolated helper was stopped. No foreground fallback.");}
                string line=read.GetAwaiter().GetResult();
                if(string.IsNullOrWhiteSpace(line)){StopDaemonLocked();throw new Fault("capture_interrupted","Capture helper exited without an image; no input was sent.");}
                return line;
            }catch(Fault){throw;}
            catch(Exception error){StopDaemonLocked();throw new Fault("capture_unavailable","Capture helper error: "+error.Message);}
            finally{daemonBusy=false;}
        }
    }
    internal static int RunDaemon(){
        int code=0;Exception failure=null;
        var worker=new Thread(delegate(){
            int hr=RoInitialize(1);
            IntPtr device=IntPtr.Zero,context=IntPtr.Zero,direct=IntPtr.Zero;
            var owned=new List<IntPtr>();
            try{
                CreateDevice(out device,out context,out direct,owned);
                using(var stdin=new StreamReader(Console.OpenStandardInput(),new System.Text.UTF8Encoding(false))){
                string line;
                while((line=stdin.ReadLine())!=null){
                    if(string.IsNullOrWhiteSpace(line))continue;
                    try{
                        var req=Json.Read(line);
                        Console.WriteLine(Json.Write(new{ok=true,result=CaptureWithDevice(req,device,context,direct)}));
                    }catch(Exception ex){
                        var fault=ex as Fault;
                        Console.WriteLine(Json.Write(new{ok=false,error=new{code=fault==null?"capture_unavailable":fault.Code,message=ex.Message}}));
                    }
                }
                }
            }catch(Exception ex){failure=ex;code=1;}
            finally{
                for(int i=owned.Count-1;i>=0;i--)Marshal.Release(owned[i]);
                if(hr>=0)RoUninitialize();
            }
        }){IsBackground=true,Name="AgentMouse capture daemon"};
        worker.SetApartmentState(ApartmentState.MTA);worker.Start();worker.Join();
        if(failure!=null)throw failure;
        return code;
    }
    internal static string RunHelper(string arguments,int timeout){
        var path=Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),"AgentMouse.Cli.exe");
        var process=new Process{StartInfo=new ProcessStartInfo(path,arguments){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=new System.Text.UTF8Encoding(false)}};
        lock(helperLock){
            if(helper!=null&&helper.HasExited){helper.Dispose();helper=null;}
            if(helper!=null){process.Dispose();throw new Fault("capture_busy","Previous capture helper has not exited.");}
            try{process.Start();helper=process;}catch{process.Dispose();throw;}
        }
            try{
                var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
                if(!process.WaitForExit(timeout))throw new Fault("capture_timeout","Window capture timed out; the isolated helper was stopped. No foreground fallback.");
                string text=output.GetAwaiter().GetResult();errors.GetAwaiter().GetResult();
                if(string.IsNullOrWhiteSpace(text))throw new Fault("capture_interrupted","Capture helper exited without an image; no input was sent.");
                return text;
            }finally{
                // Keep a live handle for retry if termination fails; never retain a disposed Process.
                StopHelper(process);lock(helperLock){if(ReferenceEquals(helper,process))helper=null;process.Dispose();}
            }
    }
    private static void StopHelper(Process process){
        if(process.HasExited)return;
        try{process.Kill();}catch(System.ComponentModel.Win32Exception){if(!process.HasExited)throw new Fault("capture_cleanup_failed","The capture helper could not be stopped; input remains paused.");}
        if(!process.WaitForExit(1000))throw new Fault("capture_cleanup_failed","The capture helper did not exit; input remains paused.");
    }
    internal static void Reset(){
        lock(helperLock){if(helper!=null)StopHelper(helper);}
        var p=daemon;if(p!=null)try{if(!p.HasExited)p.Kill();}catch(Exception){}
        lock(daemonLock){StopDaemonLocked();}
    }
    private static void CreateDevice(out IntPtr device,out IntPtr context,out IntPtr direct,List<IntPtr> owned){
        if(IntPtr.Size!=8||Marshal.SizeOf(typeof(Texture))!=44||Marshal.SizeOf(typeof(Mapped))!=16||Marshal.SizeOf(typeof(Size))!=8)throw new Fault("capture_unavailable","Unexpected x64 graphics ABI layout.");
        Func<IntPtr,IntPtr> keep=delegate(IntPtr value){if(value==IntPtr.Zero)throw new Fault("capture_unavailable","A capture object was unavailable.");owned.Add(value);return value;};
        int level;
        int hr=D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context);
        if(hr<0)hr=D3D11CreateDevice(IntPtr.Zero,5,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out device,out level,out context);
        Check(hr,"D3D11CreateDevice");keep(device);keep(context);
        IntPtr protection=keep(Query(context,"9b7e4e00-342c-4106-a19f-4f2704f689f0"));Method<Protect>(protection,5)(protection,true);
        IntPtr dxgi=keep(Query(device,"54ec77fa-1377-44e6-8c32-88fd5f44c84c")),inspectable;
        Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out inspectable),"CreateDirect3D11Device");keep(inspectable);
        direct=keep(Query(inspectable,"a37624ab-8d5f-4650-9d3e-9eae3d9bc670"));
    }
    private sealed class CaptureOptions {
        internal bool IncludeImage=true,RunOcr;
        internal string Query="",Format="png",DiffMode="";
        internal int MaxDimension=1280;
        internal Native.Rect? Crop;
        internal static CaptureOptions Parse(Dictionary<string,object> r){
            var o=new CaptureOptions{
                IncludeImage=Json.Flag(r,"includeImage",true),
                RunOcr=Json.Flag(r,"ocr",false),
                Query=Json.Text(r,"query",""),
                MaxDimension=Json.Number(r,"maxDimension",200,4096,1280),
                Format=Json.Text(r,"format","png"),
                DiffMode=Json.Text(r,"diffMode","")
            };
            if(r.ContainsKey("cropW")){
                int cx=Json.Number(r,"cropX",-50000,50000,0),cy=Json.Number(r,"cropY",-50000,50000,0);
                int cw=Json.Number(r,"cropW",16,50000),ch=Json.Number(r,"cropH",16,50000);
                o.Crop=new Native.Rect{Left=cx,Top=cy,Right=cx+cw,Bottom=cy+ch};
                o.CropScreen=Json.Text(r,"cropSpace","window")=="screen";
            }
            return o;
        }
        internal bool CropScreen;
    }
    // Single-slot in-memory baseline crop cached inside the persistent capture daemon for <0.5ms real pixel-diff filtering.
    private static IntPtr diffBaselineWindow;
    private static int diffBaselineX,diffBaselineY,diffBaselineW,diffBaselineH;
    private static byte[] diffBaselineBytes;
    private static object CaptureWithDevice(Dictionary<string,object> request,IntPtr device,IntPtr context,IntPtr direct){
        long id;if(!long.TryParse(Json.Text(request,"windowId",""),out id)||id<=0)throw new Fault("invalid_argument","An exact capture window is required.");
        var window=new IntPtr(id);uint pid;Native.GetWindowThreadProcessId(window,out pid);
        if(pid!=(uint)Json.Number(request,"pid",1,int.MaxValue)||!Native.IsWindowVisible(window)||Native.IsIconic(window))throw new Fault("window_changed","Capture target identity or visibility changed.");
        DesktopInventory.RequireAutomationAllowed(pid);
        Native.Rect outer;if(!Native.GetWindowRect(window,out outer)||outer.Left!=Json.Number(request,"x",-100000,100000)||outer.Top!=Json.Number(request,"y",-100000,100000)||outer.Width!=Json.Number(request,"width",1,50000)||outer.Height!=Json.Number(request,"height",1,50000))throw new Fault("window_changed","Capture target geometry changed.");
        var opts=CaptureOptions.Parse(request);
        using(var active=StartWithDevice(window,outer,device,context,direct))return ReadFrame(active,window,outer,opts);
    }
    internal static object CaptureInProcess(Dictionary<string,object> request){
        long id;if(!long.TryParse(Json.Text(request,"windowId",""),out id)||id<=0)throw new Fault("invalid_argument","An exact capture window is required.");
        var window=new IntPtr(id);uint pid;Native.GetWindowThreadProcessId(window,out pid);
        if(pid!=(uint)Json.Number(request,"pid",1,int.MaxValue)||!Native.IsWindowVisible(window)||Native.IsIconic(window))throw new Fault("window_changed","Capture target identity or visibility changed.");
        DesktopInventory.RequireAutomationAllowed(pid);
        Native.Rect outer;if(!Native.GetWindowRect(window,out outer)||outer.Left!=Json.Number(request,"x",-100000,100000)||outer.Top!=Json.Number(request,"y",-100000,100000)||outer.Width!=Json.Number(request,"width",1,50000)||outer.Height!=Json.Number(request,"height",1,50000))throw new Fault("window_changed","Capture target geometry changed.");
        var opts=CaptureOptions.Parse(request);
        var done=new TaskCompletionSource<object>();
        var worker=new Thread(delegate(){
            int hr=RoInitialize(1);
            try{done.SetResult(Snapshot(window,outer,opts));}catch(Exception error){done.SetException(error);}
            finally{if(hr>=0)RoUninitialize();}
        }){IsBackground=true,Name="AgentMouse isolated capture"};worker.SetApartmentState(ApartmentState.MTA);worker.Start();
        return done.Task.GetAwaiter().GetResult();
    }
    private static Session StartWithDevice(IntPtr window,Native.Rect outer,IntPtr device,IntPtr context,IntPtr direct){
        var state=new Session{Window=window,Bounds=outer,Device=device,Context=context};
        Native.GetWindowThreadProcessId(window,out state.Pid);
        Func<IntPtr,IntPtr> keep=delegate(IntPtr value){if(value==IntPtr.Zero)throw new Fault("capture_unavailable","A capture object was unavailable.");state.Owned.Add(value);return value;};
        try{
            IntPtr pool,session;
            IntPtr itemFactory=keep(Factory("Windows.Graphics.Capture.GraphicsCaptureItem","3628e81b-3cac-4c60-b7f4-23ce0e0c3356")),item;
            Guid itemId=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");Check(Method<CreateItem>(itemFactory,3)(itemFactory,window,ref itemId,out item),"CreateForWindow");keep(item);
            Size size;Check(Method<GetSize>(item,7)(item,out size),"Capture item size");
            if(size.Width<=0||size.Height<=0||(long)size.Width*size.Height>32000000)throw new Fault("capture_unavailable","Invalid or oversized window capture.");
            IntPtr factory=keep(Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool","589b103f-6bbc-5df5-a991-02e28b3b66d5"));
            Check(Method<CreatePool>(factory,6)(factory,direct,87,2,size,out pool),"CreateFreeThreaded");keep(pool);state.Pool=pool;
            Check(Method<CreateSession>(pool,10)(pool,item,out session),"CreateCaptureSession");keep(session);state.CaptureSession=session;
            IntPtr cursor=IntPtr.Zero;Guid cursorId=new Guid("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
            if(Marshal.QueryInterface(session,ref cursorId,out cursor)>=0){keep(cursor);Check(Method<SetBoolean>(cursor,7)(cursor,false),"Disable captured cursor");}
            // Hide the Windows 11 yellow capture border when supported (IGraphicsCaptureSession3).
            IntPtr border=IntPtr.Zero;Guid borderId=new Guid("f2cdd966-22ae-5ea1-9596-392894480c25");
            if(Marshal.QueryInterface(session,ref borderId,out border)>=0){keep(border);Method<SetBoolean>(border,7)(border,false);}
            Check(Method<Invoke>(session,6)(session),"StartCapture");
            return state;
        }catch{state.Dispose();throw;}
    }
    private static Session Start(IntPtr window,Native.Rect outer){
        var state=new Session{Window=window,Bounds=outer};
        Native.GetWindowThreadProcessId(window,out state.Pid);
        try{
            IntPtr device,context,direct;CreateDevice(out device,out context,out direct,state.Owned);
            IntPtr pool,session;
            Func<IntPtr,IntPtr> keep=delegate(IntPtr value){if(value==IntPtr.Zero)throw new Fault("capture_unavailable","A capture object was unavailable.");state.Owned.Add(value);return value;};
            IntPtr itemFactory=keep(Factory("Windows.Graphics.Capture.GraphicsCaptureItem","3628e81b-3cac-4c60-b7f4-23ce0e0c3356")),item;
            Guid itemId=new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");Check(Method<CreateItem>(itemFactory,3)(itemFactory,window,ref itemId,out item),"CreateForWindow");keep(item);
            Size size;Check(Method<GetSize>(item,7)(item,out size),"Capture item size");
            if(size.Width<=0||size.Height<=0||(long)size.Width*size.Height>32000000)throw new Fault("capture_unavailable","Invalid or oversized window capture.");
            IntPtr factory=keep(Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool","589b103f-6bbc-5df5-a991-02e28b3b66d5"));
            Check(Method<CreatePool>(factory,6)(factory,direct,87,2,size,out pool),"CreateFreeThreaded");keep(pool);state.Pool=pool;
            Check(Method<CreateSession>(pool,10)(pool,item,out session),"CreateCaptureSession");keep(session);state.CaptureSession=session;
            IntPtr cursor=IntPtr.Zero;Guid cursorId=new Guid("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
            if(Marshal.QueryInterface(session,ref cursorId,out cursor)>=0){keep(cursor);Check(Method<SetBoolean>(cursor,7)(cursor,false),"Disable captured cursor");}
            IntPtr border=IntPtr.Zero;Guid borderId=new Guid("f2cdd966-22ae-5ea1-9596-392894480c25");
            if(Marshal.QueryInterface(session,ref borderId,out border)>=0){keep(border);Method<SetBoolean>(border,7)(border,false);}
            Check(Method<Invoke>(session,6)(session),"StartCapture");
            state.Device=device;state.Context=context;return state;
        }catch{state.Dispose();throw;}
    }
    private static object Snapshot(IntPtr window,Native.Rect outer,CaptureOptions opts){
        using(var active=Start(window,outer))return ReadFrame(active,window,outer,opts);
    }
    private static void SaveEncoded(Bitmap bmp,MemoryStream bytes,string format,out string mime){
        if(string.Equals(format,"jpeg",StringComparison.OrdinalIgnoreCase)||string.Equals(format,"jpg",StringComparison.OrdinalIgnoreCase)){
            mime="image/jpeg";
            ImageCodecInfo jpeg=null;
            foreach(var codec in ImageCodecInfo.GetImageEncoders())if(codec.FormatID==ImageFormat.Jpeg.Guid){jpeg=codec;break;}
            if(jpeg!=null){
                using(var ep=new EncoderParameters(1)){ep.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,82L);bmp.Save(bytes,jpeg,ep);return;}
            }
        }
        mime="image/png";bmp.Save(bytes,ImageFormat.Png);
    }
    private static object ReadFrame(Session active,IntPtr window,Native.Rect outer,CaptureOptions opts){
        IntPtr pool=active.Pool,device=active.Device,context=active.Context,frame=active.Frame;bool changed=false;
        var owned=new List<IntPtr>();
        Func<IntPtr,IntPtr> keep=delegate(IntPtr value){if(value==IntPtr.Zero)throw new Fault("capture_unavailable","A frame object was unavailable.");owned.Add(value);return value;};
        try{
            long start=InputTracker.Now,firstFrameAt=0;int frames=0;
            bool singleFrameFast=opts.DiffMode=="save"||opts.DiffMode=="compare";
            while(InputTracker.Milliseconds(start)<2200){
                IntPtr next;Check(Method<GetObject>(pool,7)(pool,out next),"TryGetNextFrame");
                if(next!=IntPtr.Zero){
                    if(frame!=IntPtr.Zero){Close(frame);Marshal.Release(frame);}
                    active.Frame=frame=next;changed=true;frames++;
                    if(firstFrameAt==0)firstFrameAt=InputTracker.Now;
                }
                if(frame!=IntPtr.Zero&&(singleFrameFast||frames>=2||InputTracker.Milliseconds(firstFrameAt)>=SettleMilliseconds))break;
                Thread.Sleep(2);
            }
            if(frame==IntPtr.Zero)throw new Fault("capture_unavailable","Windows Graphics Capture produced no frame; the window was not activated.");
            IntPtr surface;Check(Method<GetObject>(frame,6)(frame,out surface),"Capture surface");keep(surface);
            Size content;Check(Method<GetSize>(frame,8)(frame,out content),"Frame size");
            long timestamp;Check(Method<GetTime>(frame,7)(frame,out timestamp),"Frame timestamp");
            IntPtr access=keep(Query(surface,"a9b3d012-3df2-4ee3-b8d1-8695f457d3c1")),texture;
            Guid textureId=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");Check(Method<GetInterface>(access,3)(access,ref textureId,out texture),"Capture texture");keep(texture);
            Texture description;Method<GetDescription>(texture,10)(texture,out description);
            int width=Math.Min(content.Width,(int)description.Width),height=Math.Min(content.Height,(int)description.Height);
            if(width<=0||height<=0||(long)width*height>32000000||description.Format!=87)throw new Fault("capture_unavailable","Unexpected capture texture format/size.");
            Native.Rect source=outer,extended;
            if(ExtendedBounds(window,9,out extended,Marshal.SizeOf(typeof(Native.Rect)))==0&&extended.Width==width&&extended.Height==height)source=extended;
            else if(outer.Width!=width||outer.Height!=height)throw new Fault("window_changed","Capture geometry changed; observe the window again.");
            description.Usage=3;description.Bind=0;description.Access=0x20000;description.Misc=0;
            IntPtr staging;Check(Method<CreateTexture>(device,5)(device,ref description,IntPtr.Zero,out staging),"Create staging texture");keep(staging);
            Method<CopyResource>(context,47)(context,staging,texture);Mapped mapped;
            Check(Method<MapResource>(context,14)(context,staging,0,1,0,out mapped),"Read capture pixels");
            try{
                if(mapped.Data==IntPtr.Zero||mapped.Pitch<(uint)width*4)throw new Fault("capture_unavailable","Invalid mapped capture buffer.");
                int cropX=0,cropY=0,cropW=width,cropH=height;
                bool hasCrop=false;
                if(opts.Crop.HasValue){
                    var c=opts.Crop.Value;
                    int relX=opts.CropScreen?c.Left-source.Left:c.Left;
                    int relY=opts.CropScreen?c.Top-source.Top:c.Top;
                    cropX=Math.Max(0,Math.Min(width-1,relX));cropY=Math.Max(0,Math.Min(height-1,relY));
                    cropW=Math.Max(1,Math.Min(width-cropX,c.Width));cropH=Math.Max(1,Math.Min(height-cropY,c.Height));
                    hasCrop=cropX!=0||cropY!=0||cropW!=width||cropH!=height;
                }
                using(var fullBitmap=new Bitmap(width,height,PixelFormat.Format32bppArgb)){
                    var bits=fullBitmap.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                    byte[] hashSample,cropHashSample=null;
                    byte[] cropPixels=null;
                    bool trackCropPixels=hasCrop&&(opts.DiffMode=="save"||opts.DiffMode=="compare")&&(long)cropW*cropH<=2000000;
                    if(trackCropPixels)cropPixels=new byte[checked(cropW*cropH*4)];
                    try{
                        var row=new byte[checked(width*4)];
                        using(var sha=System.Security.Cryptography.SHA256.Create())
                        using(var cropSha=hasCrop?System.Security.Cryptography.SHA256.Create():null){
                            int strideStep=2,cropByteOffset=cropX*4,cropByteLen=cropW*4,cropEndY=cropY+cropH;
                            for(int y=0;y<height;y++){
                                Marshal.Copy(IntPtr.Add(mapped.Data,checked(y*(int)mapped.Pitch)),row,0,row.Length);
                                Marshal.Copy(row,0,IntPtr.Add(bits.Scan0,y*bits.Stride),row.Length);
                                if(y%strideStep==0)sha.TransformBlock(row,0,row.Length,null,0);
                                if(cropSha!=null&&y>=cropY&&y<cropEndY){
                                    cropSha.TransformBlock(row,cropByteOffset,cropByteLen,null,0);
                                    if(cropPixels!=null)Buffer.BlockCopy(row,cropByteOffset,cropPixels,(y-cropY)*cropByteLen,cropByteLen);
                                }
                            }
                            sha.TransformFinalBlock(new byte[0],0,0);
                            hashSample=sha.Hash;
                            if(cropSha!=null){cropSha.TransformFinalBlock(new byte[0],0,0);cropHashSample=cropSha.Hash;}
                        }
                    }finally{fullBitmap.UnlockBits(bits);}
                    int diffPixels=-1,diffW=0,diffH=0;
                    if(opts.DiffMode=="save"){
                        diffBaselineWindow=window;diffBaselineX=cropX;diffBaselineY=cropY;diffBaselineW=cropW;diffBaselineH=cropH;diffBaselineBytes=cropPixels;
                    }else if(opts.DiffMode=="compare"&&cropPixels!=null&&diffBaselineBytes!=null&&diffBaselineWindow==window&&diffBaselineX==cropX&&diffBaselineY==cropY&&diffBaselineW==cropW&&diffBaselineH==cropH&&diffBaselineBytes.Length==cropPixels.Length){
                        int minX=cropW,minY=cropH,maxX=-1,maxY=-1,changedCount=0;
                        int rowBytes=cropW*4;
                        for(int cy=0;cy<cropH;cy++){
                            int baseOff=cy*rowBytes;
                            for(int cx=0;cx<cropW;cx++){
                                int idx=baseOff+cx*4;
                                int d=Math.Abs(cropPixels[idx]-diffBaselineBytes[idx])+Math.Abs(cropPixels[idx+1]-diffBaselineBytes[idx+1])+Math.Abs(cropPixels[idx+2]-diffBaselineBytes[idx+2]);
                                if(d>=45){
                                    changedCount++;
                                    if(cx<minX)minX=cx;if(cx>maxX)maxX=cx;
                                    if(cy<minY)minY=cy;if(cy>maxY)maxY=cy;
                                }
                            }
                        }
                        diffPixels=changedCount;
                        if(changedCount>0){diffW=maxX-minX+1;diffH=maxY-minY+1;}
                    }
                    string rawHash=BitConverter.ToString(hashSample).Replace("-","").ToLowerInvariant();
                    string cropHash=cropHashSample!=null?BitConverter.ToString(cropHashSample).Replace("-","").ToLowerInvariant():rawHash;
                    Bitmap targetBmp=fullBitmap;bool disposeTarget=false;
                    if(hasCrop){
                        targetBmp=fullBitmap.Clone(new Rectangle(cropX,cropY,cropW,cropH),PixelFormat.Format32bppArgb);disposeTarget=true;
                    }
                    try{
                        int originX=source.Left+cropX,originY=source.Top+cropY;
                        OcrOutput ocr=opts.RunOcr?Ocr.Recognize(targetBmp,originX,originY,opts.Query):null;
                        if(!opts.IncludeImage){
                            return new CaptureImage{mimeType=null,data=null,contentHash=rawHash,cropHash=cropHash,diffPixels=diffPixels,diffWidth=diffW,diffHeight=diffH,x=originX,y=originY,width=cropW,height=cropH,sourceWidth=cropW,sourceHeight=cropH,scaleX=1.0,scaleY=1.0,captureMethod="Windows.Graphics.Capture",frameTimestamp100ns=timestamp,frameChanged=changed,ocr=ocr};
                        }
                        double areaScale=Math.Min(1,Math.Sqrt(4000000.0/((long)cropW*cropH)));
                        double dimScale=opts.MaxDimension>0?Math.Min(1,(double)opts.MaxDimension/Math.Max(cropW,cropH)):1;
                        double scale=Math.Min(areaScale,dimScale);
                        int w=Math.Max(1,(int)Math.Round(cropW*scale)),h=Math.Max(1,(int)Math.Round(cropH*scale));
                        using(var bytes=new MemoryStream()){
                            string mime;
                            if(w==cropW&&h==cropH){SaveEncoded(targetBmp,bytes,opts.Format,out mime);}
                            else{using(var resized=new Bitmap(w,h))using(var graphics=Graphics.FromImage(resized)){graphics.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;graphics.DrawImage(targetBmp,new Rectangle(0,0,w,h));SaveEncoded(resized,bytes,opts.Format,out mime);}}
                            byte[] encoded=bytes.ToArray();string hash;using(var sha=System.Security.Cryptography.SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(encoded)).Replace("-","").ToLowerInvariant();
                            return new CaptureImage{mimeType=mime,data=Convert.ToBase64String(encoded),contentHash=hash,cropHash=cropHash,diffPixels=diffPixels,diffWidth=diffW,diffHeight=diffH,x=originX,y=originY,width=w,height=h,sourceWidth=cropW,sourceHeight=cropH,scaleX=(double)cropW/w,scaleY=(double)cropH/h,captureMethod="Windows.Graphics.Capture",frameTimestamp100ns=timestamp,frameChanged=changed,ocr=ocr};
                        }
                    }finally{if(disposeTarget)targetBmp.Dispose();}
                }
            }finally{Method<UnmapResource>(context,15)(context,staging,0);}
        }finally{
            for(int i=owned.Count-1;i>=0;i--)Marshal.Release(owned[i]);
        }
    }
}
}
