using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Pictelier;

internal sealed partial class Studio
{
    private static string U(string zh,string en)=>Localize.English?en:zh;
    private static string UpdateRoot=>Path.Combine(Service.ConfigDir,"desktop-updates");
    private static string UpdatePrefs=>Path.Combine(Service.ConfigDir,"update-settings.json");
    private bool autoCheck=true,autoApply,previews,automaticHandoff;
    private DateTimeOffset checkedAt,checkAfter,installAfter;
    private string updateMessage="",failedTag="",lastResult="";
    private WindowsRelease? available;
    private CancellationTokenSource? updateWork;
    private Process? preparedUpdate;
    private Action? refreshUpdatePage;
    private long hiddenSince,downloaded;
    private int runningActions;
    private bool gettingPackage,remindOnShow;

    private void ReadUpdatePrefs(){
        try{
            if(File.Exists(UpdatePrefs)){
                var p=JsonNode.Parse(File.ReadAllText(UpdatePrefs));
                autoCheck=p.Flag("check",true);previews=p.Flag("preview");autoApply=autoCheck&&!previews&&p.Num("policy")==2&&p.Flag("tray");
                if(p.Str("build")==WindowsBuild.Tag&&DateTimeOffset.TryParse(p.Str("checked"),out var date)&&date<=DateTimeOffset.UtcNow){
                    checkedAt=date;
                    if(!p.Flag("pending"))checkAfter=date.AddHours(24);
                }
            }
        }catch{ /* Corrupt optional preferences must never prevent startup. */ }
        ReadUpdateReceipt();
    }
    private void ReadUpdateReceipt(){
        try{
            string receipt=Path.Combine(UpdateRoot,"last.txt");
            if(!File.Exists(receipt)||new FileInfo(receipt).Length>1024)return;
            var result=File.ReadAllText(receipt).Split('\t');
            if(result.Length!=5||!Guid.TryParseExact(result[3],"N",out _))return;
            if(result[0]!="installed" && result[1]==WindowsBuild.Tag)failedTag=result[2];
            lastResult=result[0] switch{
                "installed"=>U("已安装 ","Installed ")+result[2]+U("，上一版程序已保留。",". Previous files retained."),
                "rollback"=>U("上次更新失败，已恢复上一版：","Update failed. Restored ")+result[1],
                _=>U("上次更新未完成，请检查更新记录。","Previous update did not finish. Check the update log.")};
        }catch{ /* The updater can still be finalizing its receipt at startup. */ }
    }
    private void PersistUpdatePrefs(){
        try{
            var p=new JsonObject{["policy"]=2,["check"]=autoCheck,["preview"]=previews,["tray"]=autoApply,["build"]=WindowsBuild.Tag,
                ["checked"]=checkedAt==default?"":checkedAt.ToString("o",CultureInfo.InvariantCulture),["pending"]=available!=null};
            var tmp=UpdatePrefs+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(tmp,p.ToJsonString());File.Move(tmp,UpdatePrefs,true);
        }catch{Notify(U("无法保存本机更新偏好。","Cannot save update preferences."),true);}
    }
    private void UpdateStatus(string text){updateMessage=text;refreshUpdatePage?.Invoke();}
    private static string UpdateError(Exception ex)=>ex switch {
        OperationCanceledException=>U("已取消或连接超时，未安装更新。","Cancelled or timed out. Nothing installed."),
        InvalidDataException or InvalidOperationException=>ex.Message,
        HttpRequestException when ex.InnerException==null=>ex.Message,
        HttpRequestException=>U("无法连接 GitHub，请检查网络后重试。","Could not reach GitHub. Check connectivity and retry."),
        _=>U("更新失败，请检查可用空间、路径长度、文件权限与程序完整性。","Update failed. Check space, path length, permissions and files.")};
    private bool UpdateAllowed=>IsAdmin&&connected&&!transition&&!exitRequested&&!fatal&&!done&&!loggingOut;
    private bool CanInstall(bool unattended)=>UpdateAllowed&&pendingExit==null&&state=="running"&&!dialogOpen&&overlay.Visibility!=Visibility.Visible
        &&!Auth.Obj("maintenance").Flag("active")&&runningActions<=(unattended?0:1)
        &&(unattended?AutoReady:page=="updates")&&composer?.CanRestartForUpdate(unattended)!=false;
    private bool AutoReady=>autoCheck&&autoApply&&!previews&&page=="home"&&composer!=null&&tray.Active&&!AppWindow.IsVisible&&hiddenSince!=0
        &&Environment.TickCount64-hiddenSince>=300000&&available is {Preview:false,Immutable:true} r&&r.Core==WindowsBuild.Core&&r.Tag!=failedTag;
    private void UpdatePulse(){
        if(AppWindow.IsVisible)hiddenSince=0;else if(hiddenSince==0)hiddenSince=Environment.TickCount64;
        if(!autoCheck||!UpdateAllowed||updateWork!=null||preparedUpdate!=null)return;
        var now=DateTimeOffset.UtcNow;
        if(now>=checkAfter)_=CheckUpdateAsync(false);
        else if(now>=installAfter&&CanInstall(true))_=InstallAsync(true);
    }
    private async Task CheckUpdateAsync(bool manual){
        if(!UpdateAllowed||updateWork!=null||preparedUpdate!=null)return;
        using var cancel=updateWork=new CancellationTokenSource();
        try{
            checkAfter=DateTimeOffset.UtcNow.AddHours(1);
            UpdateStatus(U("正在检查 Windows 版本…","Checking Windows releases…"));
            using var feed=new WindowsFeed();
            var release=await feed.LatestAsync(WindowsBuild.Tag,previews,cancel.Token);
            if(!UpdateAllowed||cancel.IsCancellationRequested)return;
            available=release;checkedAt=DateTimeOffset.UtcNow;checkAfter=checkedAt.AddHours(24);
            remindOnShow=release!=null&&!AppWindow.IsVisible&&page!="updates";
            PersistUpdatePrefs();
            UpdateStatus(release==null?U("未发现更高的 Windows 版本。","No newer Windows build found."):U("发现新版本：","Update available: ")+release.Tag);
            if(release!=null&&page!="updates"&&AppWindow.IsVisible)Notify(updateMessage+U("。请打开“设置 → 应用更新”。",". Open Settings → App updates."));
        }catch(Exception e){available=null;UpdateStatus(UpdateError(e));if(manual&&page!="updates")Notify(updateMessage,true);}
        finally{updateWork=null;refreshUpdatePage?.Invoke();}
    }

    private string PrepareWork(WindowsRelease release){
        var data=Path.GetFullPath(config.Str("APP_DATA_DIR"),Service.Home);
        var first=Path.GetRelativePath(Service.Home,data).Split(Path.DirectorySeparatorChar)[0];
        if(new[]{"core","licenses","LICENSE","NOTICE","Pictelier.exe","Settings.exe","使用说明.txt","config"}.Contains(first,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(U("数据位于程序目录内，请先将数据迁到独立目录。","Move the data outside program files first."));
        var stamp=File.ReadAllText(Path.Combine(Service.Core,"portable","windows-version.txt")).Trim();
        if(stamp!=WindowsBuild.Tag)throw new InvalidDataException(U("本机版本标记与程序不匹配。","Installed version marker mismatch."));
        if(new DriveInfo(Path.GetPathRoot(Service.Home)!).AvailableFreeSpace<release.Size+768L*1024*1024)
            throw new InvalidOperationException(U("可用空间不足，需预留安装包大小加 768 MiB。","Reserve the package size plus 768 MiB of free space."));
        var dir=Path.Combine(UpdateRoot,Guid.NewGuid().ToString("N"));
        if(dir.Length>154)throw new InvalidOperationException(U("程序路径太长，建议移至 D:\\Pictelier 后再更新。","Move Pictelier to a shorter path before updating."));
        foreach(var d in new[]{Service.Home,Service.ConfigDir,UpdateRoot,dir}){
            Directory.CreateDirectory(d);
            if((File.GetAttributes(d)&FileAttributes.ReparsePoint)!=0)throw new IOException();
        }
        return dir;
    }
    private static void ReplyToHelper(Process helper,string command){
        try{helper.StandardInput.WriteLine(command);helper.StandardInput.Flush();}
        finally{helper.Dispose();}
    }
    private void AbortUpdate(string message){
        var helper=preparedUpdate;preparedUpdate=null;
        if(helper!=null)try{ReplyToHelper(helper,"abort");}catch{ }
        exitRequested=false;main.IsHitTestVisible=true;UpdateStatus(message);
    }
    private void CommitUpdate(){
        if(preparedUpdate is {} helper){
            preparedUpdate=null;
            try{ReplyToHelper(helper,"commit");}
            catch{exitRequested=false;main.IsHitTestVisible=true;Failure(U("更新程序意外结束，请重新启动绘坊。","Updater stopped. Restart Pictelier."),true);return;}
        }
        Finish();
    }
    private async Task InstallAsync(bool unattended){
        if(updateWork!=null||preparedUpdate!=null||available is not {} release)return;
        if(composer?.HasVolatileInput==true){
            UpdateStatus(U("创作区还有未保存的输入或参考图。请先保存、清空，或在设置中启用重启后加载输入和参考图。","Save or clear your draft, or enable restoring the prompt and references after restart."));return;
        }
        if(!CanInstall(unattended)){UpdateStatus(U("当前有操作未完成，请稍后重试。","Finish current operations first."));return;}
        int ticket=generation;installAfter=DateTimeOffset.UtcNow.AddHours(1);
        using var cancel=updateWork=new CancellationTokenSource();
        Process? helper=null;string? dir=null;bool helperStarted=false;
        try{
            if(!unattended&&!await ConfirmAsync(U("下载并安装 ","Download and install ")+release.Tag+"?",
                U("请先备份配置和作品。校验通过后将停止本实例并重启，网页会临时中断。若服务正忙将取消安装。","Back up settings and works first. Installation restarts this instance and temporarily stops Web access. Busy services will postpone installation."),U("下载并安装","Install")))return;
            if(ticket!=generation||!CanInstall(unattended))return;
            var ct=cancel.Token;
            using var feed=new WindowsFeed();
            UpdateStatus(U("正在复核发布记录…","Rechecking the release…"));
            var live=await feed.LatestAsync(WindowsBuild.Tag,previews,ct);
            if(live==null||live.Tag!=release.Tag||live.Sha256!=release.Sha256||live.Size!=release.Size||live.Preview!=release.Preview||live.Immutable!=release.Immutable){
                available=null;throw new InvalidDataException(U("发布信息有变，请重新检查更新。","Release changed. Check again."));
            }
            if(ticket!=generation||!CanInstall(unattended))throw new OperationCanceledException();
            dir=PrepareWork(live);downloaded=0;gettingPackage=true;
            UpdateStatus(U("正在下载并校验 SHA-256…","Downloading and verifying SHA-256…"));
            await feed.DownloadAsync(live,Path.Combine(dir,"package.zip"),new Progress<long>(n=>{
                if(updateWork!=cancel||!gettingPackage)return;
                if(n-downloaded>=524288||n==live.Size){downloaded=n;refreshUpdatePage?.Invoke();}
            }),ct);
            gettingPackage=false;ct.ThrowIfCancellationRequested();
            if(ticket!=generation||!CanInstall(unattended))throw new OperationCanceledException();
            UpdateStatus(U("正在验证安装包并准备新版本…","Checking and staging the package…"));
            string target=Path.Combine(dir,"Updater.exe");
            File.Copy(Path.Combine(Service.Core,"portable","Updater.exe"),target,false);
            var info=new ProcessStartInfo(target,"--handoff"){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),RedirectStandardOutput=true,StandardOutputEncoding=Encoding.ASCII};
            helper=Process.Start(info)??throw new IOException();helperStarted=true;
            helper.StandardInput.WriteLine($"{Environment.ProcessId}\t{WindowsBuild.Tag}\t{live.Tag}\t{live.Sha256}\t{(unattended?"tray":"normal")}");
            helper.StandardInput.Flush();
            var response=await helper.StandardOutput.ReadLineAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(110),ct);
            if(response!="ready")throw new InvalidDataException(U("更新包、程序版本或目录检查失败。原版未更改。","Package, version or directory check failed. No changes made."));
            await RefreshAuthAsync();
            if(composer!=null)await composer.FlushDraftAsync();
            ct.ThrowIfCancellationRequested();
            if(ticket!=generation||!CanInstall(unattended)||helper.HasExited)throw new OperationCanceledException();
            preparedUpdate=helper;helper=null;automaticHandoff=unattended;
            exitRequested=true;main.IsHitTestVisible=false;
            UpdateStatus(U("等待服务安全停止，随后将自动重启…","Waiting for safe shutdown and restart…"));
            if(!service.Send("exit"))AbortUpdate(U("未能通知服务退出，没有安装更新。","Service unavailable. Nothing installed."));
        }catch(Exception e){UpdateStatus(UpdateError(e));if(!unattended&&page!="updates")Notify(updateMessage,true);}
        finally{
            if(helper!=null)try{ReplyToHelper(helper,"abort");}catch{ }
            if(!helperStarted&&dir!=null){try{File.Delete(Path.Combine(dir,"package.zip"));File.Delete(Path.Combine(dir,"Updater.exe"));Directory.Delete(dir);}catch{ }}
            gettingPackage=false;updateWork=null;refreshUpdatePage?.Invoke();
        }
    }
}
