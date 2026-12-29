using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Pictelier;

internal sealed class Service : IDisposable
{
    public static readonly string Core=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
    public static readonly string Home=Path.GetDirectoryName(Core)!;
    public static readonly string ConfigDir=Path.Combine(Home,"config");
    private readonly Process manager=new();
    private readonly Action<string[]> receive;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue queue;
    private readonly Job job=new();
    private readonly Dictionary<string,TaskCompletionSource<JsonObject>> pending=new();
    private bool closed;
    public Service(Action<string[]> onMessage) {
        receive=onMessage;queue=Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    }
    public void Start(string command) {
        if(!Directory.Exists(ConfigDir)) {
            var acl=new DirectorySecurity();acl.SetAccessRuleProtection(true,false);
            using var current=WindowsIdentity.GetCurrent();
            foreach(var sid in new[]{current.User!,new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
                acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(ConfigDir).Create(acl);
        }
        if((File.GetAttributes(ConfigDir)&FileAttributes.ReparsePoint)!=0)throw new IOException("请勿将配置目录指向联接点。");
        var info=new ProcessStartInfo(Path.Combine(Core,"node.exe"),"portable/manager.mjs"){
            WorkingDirectory=Core,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,
            StandardInputEncoding=new UTF8Encoding(false),StandardErrorEncoding=Encoding.UTF8};
        foreach(var name in new[]{"NODE_OPTIONS","NODE_PATH","NODE_EXTRA_CA_CERTS","NODE_USE_ENV_PROXY","NODE_V8_COVERAGE","PICTELIER_PORTABLE","APP_SECRET","ADMIN_PASSWORD"})info.Environment.Remove(name);
        manager.StartInfo=info;
        manager.OutputDataReceived+=(_,e)=>{
            var fields=e.Data?.Split('\t')??["disconnected"];
            queue.TryEnqueue(()=>{
                if(closed)return;
                if(fields[0]=="answer"&&fields.Length==4){
                    if(pending.Remove(fields[1],out var source)){
                        try{
                            var payload=JsonNode.Parse(fields[3])!.AsObject();
                            if(fields[2]=="200")source.TrySetResult(payload);
                            else source.TrySetException(new ApiError(int.Parse(fields[2]),payload.Str("message","本机操作失败。")));
                        }catch(Exception ex){source.TrySetException(ex);}
                    }
                    return;
                }
                if(fields[0]=="disconnected")CancelPending();
                if(fields[0]=="limits"&&fields.Length==3) {
                    bool ok=uint.TryParse(fields[1],out var mb)&&uint.TryParse(fields[2],out var count)&&job.Limits(mb,count);
                    Send(ok?"limit-ok":"limit-error");return;
                }
                receive(fields);
            });
        };
        manager.ErrorDataReceived+=(_,_)=>{};
        manager.Start();
        if(!job.Attach(manager)){manager.Kill();throw new InvalidOperationException("系统不允许创建进程作业。请检查桌面策略。 ");}
        manager.BeginOutputReadLine();manager.BeginErrorReadLine();Send(command);
    }
    public bool Send(string command){
        if(closed)return false;
        try {
            if(manager.HasExited)return false;
            manager.StandardInput.WriteLine(command);manager.StandardInput.Flush();return true;
        }catch(Exception error)when(error is IOException or InvalidOperationException){return false;}
    }
    public async Task<JsonObject> RequestAsync(string op,object? payload=null){
        var id=Guid.NewGuid().ToString("N");
        var source=new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Add(id,source);
        try {
            var json=System.Text.Json.JsonSerializer.Serialize(payload??new{});
            if(!Send($"rpc\t{id}\t{op}\t{json}"))throw new IOException("本机管理进程已停止。");
            return await source.Task.WaitAsync(TimeSpan.FromSeconds(op is "save" or "resetAdmin" or "unlock"?145:35));
        } finally {pending.Remove(id);}
    }
    private void CancelPending(){foreach(var source in pending.Values)source.TrySetCanceled();pending.Clear();}
    public void Dispose(){if(closed)return;closed=true;CancelPending();job.Dispose();manager.Dispose();}

    private sealed class Job : IDisposable {
        [StructLayout(LayoutKind.Sequential)] struct Basic {
            public long PerProcess,PerJob;
            public uint Flags;
            public nuint Min,Max;
            public uint Processes;
            public nuint Affinity;
            public uint Priority,Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)] struct Extended {
            public Basic Basic;
            public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
            public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
        }
        [DllImport("kernel32.dll",SetLastError=true)] static extern nint CreateJobObjectW(nint attr,nint name);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetInformationJobObject(nint h,int info,ref Extended data,uint size);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(nint job,nint process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(nint obj);
        nint handle=CreateJobObjectW(0,0);
        public bool Attach(Process p)=>Limits(0,0)&&AssignProcessToJobObject(handle,p.Handle);
        public bool Limits(uint mb,uint count) {
            Extended e=new();e.Basic.Flags=0x2000;
            if(mb>0){e.Basic.Flags|=0x200;e.JobMemory=(nuint)mb<<20;}
            if(count>0){e.Basic.Flags|=8;e.Basic.Processes=count;}
            return SetInformationJobObject(handle,9,ref e,(uint)Marshal.SizeOf<Extended>());
        }
        public void Dispose(){if(handle!=0){CloseHandle(handle);handle=0;}}
    }
}
