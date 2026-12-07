using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AgentPointer {
internal sealed class Transport : IDisposable {
    private const int MaxClients=8;
    private readonly Engine engine;
    private readonly string name;
    private readonly object pipesLock=new object();
    private readonly List<NamedPipeServerStream> activePipes=new List<NamedPipeServerStream>();
    private Thread acceptor;
    private volatile bool stopping;
    private EventWaitHandle pauseEvent;
    private RegisteredWaitHandle pauseWatch;
    internal static string DefaultName {get{return "agentmouse-"+WindowsIdentity.GetCurrent().User.Value;}}
    internal Transport(Engine core,string pipe){engine=core;name=pipe;}
    internal void Start(){
        var security=new EventWaitHandleSecurity();security.SetAccessRuleProtection(true,false);
        security.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User,EventWaitHandleRights.FullControl,AccessControlType.Allow));
        bool created;pauseEvent=new EventWaitHandle(false,EventResetMode.AutoReset,"Local\\"+name+"-pause",out created,security);
        pauseWatch=ThreadPool.RegisterWaitForSingleObject(pauseEvent,delegate(object state,bool timeout){if(!stopping)engine.Pause("Agent 已请求暂停。");},null,Timeout.Infinite,false);
        acceptor=new Thread(AcceptLoop){IsBackground=true,Name="Agent pointer accept"};acceptor.Start();
    }
    internal static void SignalPause(string name){
        try{using(var signal=EventWaitHandle.OpenExisting("Local\\"+name+"-pause",EventWaitHandleRights.Modify)){signal.Set();}}
        catch(WaitHandleCannotBeOpenedException){throw new Fault("not_running","AgentMouse 控制器尚未启动。请直接调用 MCP 工具 pointer_open(allow_input=true) 自动启动，切勿搜索磁盘或手动运行 AgentMouse.exe。");}
    }
    internal static string ReadLine(TextReader reader,int max){
        var line=new StringBuilder();
        while(true){int c=reader.Read();if(c<0){if(line.Length==0)return null;throw new Fault("incomplete_request","请求必须以换行结束。");}
            if(c=='\n')return line.ToString();if(c!='\r')line.Append((char)c);
            if(line.Length>max)throw new Fault("request_too_large","请求长度超过限制。");}
    }
    private NamedPipeServerStream CreateServerPipe(){
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
        return new NamedPipeServerStream(name,PipeDirection.InOut,MaxClients,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,65536,65536,acl);
    }
    private void TrackPipe(NamedPipeServerStream pipe){lock(pipesLock)activePipes.Add(pipe);}
    private void UntrackPipe(NamedPipeServerStream pipe){lock(pipesLock)activePipes.Remove(pipe);}
    private void AcceptLoop(){
        try{
            while(!stopping){
                var pipe=CreateServerPipe();
                TrackPipe(pipe);
                if(stopping){UntrackPipe(pipe);pipe.Dispose();break;}
                try{pipe.WaitForConnection();}
                catch(ObjectDisposedException){UntrackPipe(pipe);if(stopping)break;throw;}
                catch(IOException){UntrackPipe(pipe);pipe.Dispose();if(stopping)break;continue;}
                var client=pipe;
                var worker=new Thread(()=>ServeClient(client)){IsBackground=true,Name="Agent pointer client"};
                worker.Start();
            }
        }catch(Exception ex){if(!stopping)engine.Pause("本地连接已停止："+ex.Message);}
        finally{try{engine.Touch.Cancel();}catch(Exception){engine.Message="触点释放失败，请停止使用触摸通道。";}}
    }
    private void ServeClient(NamedPipeServerStream pipe){
        try{
            using(pipe)
            using(var reader=new StreamReader(pipe,new UTF8Encoding(false),false,4096,true))
            using(var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true}){
                while(!stopping&&pipe.IsConnected){
                    object response;
                    try{
                        string raw=ReadLine(reader,128*1024);
                        if(raw==null)break;
                        if(raw.Length==0)continue;
                        var request=Json.Read(raw);
                        response=new{ok=true,result=engine.Dispatch(request)};
                    }catch(ObjectDisposedException){break;}
                    catch(IOException){break;}
                    catch(Exception ex){
                        if(ex is AggregateException)ex=((AggregateException)ex).GetBaseException();
                        var fault=ex as Fault;
                        response=new{ok=false,error=new{code=fault==null?"internal_error":fault.Code,message=ex.Message}};
                    }
                    try{writer.WriteLine(Json.Write(response));}catch(IOException){break;}catch(ObjectDisposedException){break;}
                }
            }
        }catch(Exception){}
        finally{UntrackPipe(pipe);}
    }
    internal static string Call(string pipeName,string request){
        using(var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous)){
            try{pipe.Connect(2500);}catch(TimeoutException){throw new Fault("not_running","AgentMouse 控制器尚未启动。请直接调用 MCP 工具 pointer_open(allow_input=true) 自动启动，切勿搜索磁盘或手动运行 AgentMouse.exe。");}
            using(var reader=new StreamReader(pipe,new UTF8Encoding(false),false,4096,true))
            using(var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true}){
                writer.WriteLine(request);
                var task=Task.Run(()=>ReadLine(reader,32*1024*1024));
                if(!task.Wait(15000))throw new Fault("response_timeout","响应超时，动作结果未知。请先观察，不要自动重试。");
                if(task.Result==null)throw new Fault("disconnected","连接已断开，动作结果未知。");return task.Result;
            }
        }
    }
    public void Dispose(){
        stopping=true;engine.Shutdown();
        if(pauseWatch!=null)pauseWatch.Unregister(null);if(pauseEvent!=null)pauseEvent.Dispose();
        List<NamedPipeServerStream> snapshot;
        lock(pipesLock){snapshot=new List<NamedPipeServerStream>(activePipes);}
        foreach(var p in snapshot)try{p.Dispose();}catch(Exception){}
        if(acceptor!=null)acceptor.Join(2000);
    }
}
}
