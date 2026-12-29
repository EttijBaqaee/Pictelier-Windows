namespace Pictelier;

internal sealed partial class Studio
{
    private FrameworkElement UpdatesView(){
        remindOnShow=false;
        ReadUpdateReceipt();
        var title=Ui.Text("",18,true);var info=Ui.Text("",13,false,true);var notes=Ui.Text("",14);
        notes.IsTextSelectionEnabled=true;
        var details=Ui.Card(Ui.Stack(title,info,new ScrollViewer{Content=notes,MaxHeight=220,HorizontalScrollMode=ScrollMode.Disabled}));
        var message=Ui.Text("",14,true);var date=Ui.Text("",13,false,true);
        var progress=new ProgressBar{Minimum=0,Maximum=100,Height=5};
        var action=Ui.Async(U("检查更新","Check for updates"),this,()=>CheckUpdateAsync(true),true,"\uE72C");
        var install=Ui.Async(U("下载并安装","Download and install"),this,()=>InstallAsync(false),true,"\uE896");
        var cancel=Ui.Button(U("取消","Cancel"),()=>updateWork?.Cancel());
        var daily=new ToggleSwitch{IsOn=autoCheck,Header=U("每日检查更新 · 默认仅提醒","Check daily · notify only by default")};
        var beta=new ToggleSwitch{IsOn=previews,Header=U("包含预发布版","Include prereleases")};
        var trayInstall=new ToggleSwitch{IsOn=autoApply,Header=U("托盘空闲时自动安装稳定修订版","Install stable revisions while idle in the tray")};
        bool setting=false;
        void Refresh(){
            bool busy=updateWork!=null||preparedUpdate!=null;
            daily.IsEnabled=beta.IsEnabled=action.IsEnabled=!busy;trayInstall.IsEnabled=!busy&&autoCheck&&!previews;
            install.Visibility=available!=null&&!busy?Visibility.Visible:Visibility.Collapsed;
            cancel.Visibility=updateWork!=null&&preparedUpdate==null?Visibility.Visible:Visibility.Collapsed;
            progress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
            progress.IsIndeterminate=busy&&!gettingPackage;
            date.Text=checkedAt==default?U("尚未检查当前版本","Not checked yet"):U("上次成功检查：","Last checked: ")+checkedAt.LocalDateTime.ToString("g");
            message.Text=updateMessage.Length==0?U("更新来源：GitHub Releases","Source: GitHub Releases"):updateMessage;
            details.Visibility=available==null?Visibility.Collapsed:Visibility.Visible;
            if(available is not {} r)return;
            if(gettingPackage){progress.Value=downloaded*100.0/r.Size;message.Text+=$"   {downloaded/1048576.0:F1} / {r.Size/1048576.0:F1} MiB";}
            title.Text=$"v{r.Core} R{r.Revision}   ·   "+(r.Preview?U("预发布版","Prerelease"):U("稳定版","Stable"));
            info.Text=$"Windows x64   ·   {r.Size/1048576.0:F1} MiB   ·   "+(r.Immutable?U("不可变发布","Immutable"):U("仅手动确认安装","Manual install only"));
            notes.Text=r.Notes.Length==0?U("此版本没有附带更新说明。","No release notes."):r.Notes;
        }
        void Changed(){
            if(setting)return;setting=true;
            try{
                if(beta.IsOn!=previews){available=null;checkedAt=checkAfter=default;updateMessage="";}
                autoCheck=daily.IsOn;previews=beta.IsOn;
                autoApply=trayInstall.IsOn=autoCheck&&!previews&&trayInstall.IsOn;
                PersistUpdatePrefs();Refresh();
            }finally{setting=false;}
        }
        daily.Toggled+=(_,_)=>Changed();beta.Toggled+=(_,_)=>Changed();trayInstall.Toggled+=(_,_)=>Changed();
        var current=Ui.Card(Ui.Stack(Ui.Text("Pictelier   ·   "+WindowsBuild.Display,21,true),
            Ui.Text("Windows x64   /   WinUI 3   ·   "+WindowsFeed.Repository,13,false,true),date,message,progress,new ViewerWrap(action,install,cancel)));
        var policy=Ui.Card(Ui.Stack(Ui.Text(U("更新偏好","Update preferences"),18,true),daily,beta,trayInstall,
            Ui.Text(U("仅在管理员已登录且作品墙收起到托盘至少 5 分钟时尝试自动安装。只接受同一核心版本的不可变稳定发布。跨核心版本、测试版及其他发布需手动确认。","Automatic installation requires an administrator session and the gallery hidden in the tray for 5 minutes. Only immutable stable releases for the same core qualify. Other releases need confirmation."),13,false,true)));
        var history=Ui.Card(Ui.Stack(Ui.Text(U("更新与恢复","Update and recovery"),18,true),Ui.Text(lastResult.Length>0?lastResult:U("暂无安装记录。","No install history.")),
            Ui.Text(U("更新会重启本实例。保留配置、作品和之前的程序文件，不会为数据库自动做降级。升级前请备份。","Installation restarts this instance. Settings, works and the previous program are retained. Back up before upgrading; database changes are not rolled back."),13,false,true),
            Ui.Button(U("打开数据管理","Open data management"),()=>Navigate("backup"))));
        var view=Ui.Page(U("应用更新","App updates"),U("仅更新本机 Windows 便携版，不影响独立部署的网页或容器。","Updates this portable Windows installation only."),Ui.Stack(current,details,policy,history),800);
        Action refresh=Refresh;refreshUpdatePage=refresh;Refresh();
        view.Unloaded+=(_,_)=>{if(refreshUpdatePage==refresh)refreshUpdatePage=null;};
        return view;
    }
}
