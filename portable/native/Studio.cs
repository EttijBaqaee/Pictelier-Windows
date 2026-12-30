using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Diagnostics;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace Pictelier;

internal sealed partial class Studio : Window
{
    public IntPtr Hwnd {get;}
    public FrameworkElement Root=>shell;
    public ApiClient Api {get;}=new();
    public JsonObject Auth {get;private set;}=new();
    public bool IsAdmin=>Auth.Flag("authenticated")&&Auth.Str("role")=="admin";
    public JsonObject Prefs {get;private set;}=new();
    public string LocalDir {get;private set;}=Service.ConfigDir;
    private readonly Service service;
    private readonly Tray tray;
    private readonly Grid shell=new(),main=new(),header=new();
    private readonly Border headerSurface=new(){BorderThickness=new(0,0,0,1)};
    private readonly TextBlock themeCaption=Ui.Text("",12,true);
    private readonly FontIcon themeIcon=new(){FontSize=15};
    private Button? appearance;
    private readonly Border unreadDot=new(){Width=8,Height=8,CornerRadius=new(4),Background=CardStyle.Paint(0xf43f5e),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
    private readonly Border body=new(),overlay=new(){Visibility=Visibility.Collapsed};
    private readonly InfoBar toast=new(){IsOpen=false,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(20,60,20,0),MaxWidth=740};
    private readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(6)},pulse=new(){Interval=TimeSpan.FromSeconds(12)};
    private readonly TextBlock status=Ui.Text("正在启动",12,false,true);
    private readonly StackPanel actions=Ui.Row();
    private readonly Button back;
    private readonly HyperlinkButton logo;
    private JsonObject config=new();
    private string pipe="",pipeToken="";
    public bool WebEnabled=>connected&&config.Flag("WEB_ENABLED");
    private string OnlineStatus=>WebEnabled?$"Web · {config.Num("APP_PORT")}":Localize.T("仅桌面 · 网页已关闭");
    private string state="starting",page="starting",appUrl="",note="",cacheScope="";
    private bool loggingOut, checkedRecovery;
    private bool done,fatal,connected,transition,checking,exitRequested,started,forceTray,dialogOpen;
    private Grid? work;
    private Composer? composer;
    private Gallery? gallery;
    private int generation;
    private static readonly GridLength Auto=GridLength.Auto,Star=new(1,GridUnitType.Star);
    [System.Runtime.InteropServices.DllImport("user32.dll")]static extern uint GetDpiForWindow(IntPtr h);
    public Studio()
    {
        Title=WindowsBuild.Title("Pictelier 绘坊");
        ReadLocalPrefs();
        ReadUpdatePrefs();
        Hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory,"App.ico"));
        var area=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        double scale=Math.Clamp(GetDpiForWindow(Hwnd)/96.0,1.0,3.0);
        int width=Math.Min((int)(1320*scale),(int)(area.Width*.92)),height=Math.Min((int)(900*scale),(int)(area.Height*.92));
        AppWindow.MoveAndResize(new RectInt32(area.X+(area.Width-width)/2,area.Y+(area.Height-height)/2,width,height));
        if(Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())SystemBackdrop=new MicaBackdrop();
        service=new Service(OnMessage);
        tray=new Tray(this);
        AppWindow.Changed+=(window,change)=>{
            if(!change.DidVisibilityChange||!window.IsVisible)return;
            hiddenSince=0;
            if(remindOnShow&&IsAdmin&&available!=null&&page!="updates"&&!done){
                remindOnShow=false;
                Notify(U("发现 Windows 更新：","Windows update available: ")+available.Tag+U("。请打开“设置 → 应用更新”。",". Open Settings → App updates."));
            }
        };
        AppWindow.Closing+=(sender,e)=>{if(!done){e.Cancel=true;if(tray.Active)tray.Hide();else _=Run(ExitAsync);}};
        Closed+=(_,_)=>{pulse.Stop();toastTimer.Stop();pendingExit?.Cancel();updateWork?.Cancel();tray.Dispose();service.Dispose();Api.Dispose();};
        shell.ActualThemeChanged+=(_,_)=>Paint();Paint();
        main.RowDefinitions.Add(new(){Height=Auto});main.RowDefinitions.Add(new(){Height=Star});
        header.ColumnDefinitions.Add(new(){Width=Star});header.ColumnDefinitions.Add(new(){Width=Auto});
        header.Padding=new Thickness(16,0,16,0);header.ColumnSpacing=8;header.MaxWidth=1280;header.Height=56;actions.Spacing=4;
        back=Ui.Button("返回",Back,false,"\uE72B");back.Visibility=Visibility.Collapsed;
        var brand=Ui.Row(new Image{Width=24,Height=24,Source=new BitmapImage(new Uri("ms-appx:///Icon.png"))},Ui.Text("绘坊 · Pictelier",18,true));
        CardStyle.Theme(brand,dark=>((TextBlock)brand.Children[1]).Foreground=CardStyle.Paint(dark?0xf4f4f5:0x18181b));
        logo=new HyperlinkButton{NavigateUri=new Uri(WindowsFeed.ProjectUrl),Content=brand,
            Padding=new Thickness(0),HorizontalAlignment=HorizontalAlignment.Left};
        header.Children.Add(Ui.Row(back,logo,status));Grid.SetColumn(actions,1);header.Children.Add(actions);
        headerSurface.Child=header;main.Children.Add(headerSurface);Grid.SetRow(body,1);main.Children.Add(body);
        MountSurfaces();
        shell.SizeChanged+=(_,args)=>FitHeader(args.NewSize.Width);
        toastTimer.Tick+=(_,_)=>{toast.IsOpen=false;toastTimer.Stop();};
        pulse.Tick+=async (_,_)=>{
            if(checking||transition||!connected||!IsAdmin||done||exitRequested||pendingExit!=null||loggingOut)return;
            checking=true;
            try {
                var before=Auth.Str("cacheIdentity");await RefreshAuthAsync();
                if(!IsAdmin){DropWorkspace();Navigate("login");Notify("登录已过期，请重新登录。",true);}
                else if(before!=Auth.Str("cacheIdentity")){DropWorkspace();await SignedInAsync();}
                else if(page=="home"&&AppWindow.IsVisible)await CheckRemindersAsync();
                UpdatePulse();
            }catch(Exception e)when(e is HttpRequestException or OperationCanceledException or ApiError) {status.Text="正在重新连接";}
            finally{checking=false;}
        };
        Content=shell;
        ShowProgress("准备本地工作区", "正在启动绘坊服务…");
    }
    private void FitHeader(double width){
        if(width<=0)return;
        if(logo.Content is StackPanel brand)brand.Children[1].Visibility=width<510?Visibility.Collapsed:Visibility.Visible;
        themeCaption.Visibility=width<640?Visibility.Collapsed:Visibility.Visible;
        status.Visibility=width>=760&&status.Text!=OnlineStatus?Visibility.Visible:Visibility.Collapsed;
        actions.Spacing=width<450?0:4;
    }
    private void Paint(){
        bool dark=shell.ActualTheme==ElementTheme.Dark;
        shell.Background=CardStyle.Paint(dark?0x09090b:0xfafafa);
        headerSurface.Background=CardStyle.Paint(dark?0x18181b:0xffffff,232);
        headerSurface.BorderBrush=dark?CardStyle.Paint(0xffffff,22):CardStyle.Paint(0xe4e4e7);
        UpdateAppearance();
    }
    public void Start(bool configure,bool hidden){
        forceTray=hidden&&tray.Active;
        if(configure||!tray.Active)Activate();
        try {service.Start(configure?"configure":forceTray?"boot-tray":"boot");pulse.Start();}
        catch(Exception e){Failure("无法启动便携服务。请完整解压至可写的本机目录，检查系统作业策略和组件。 "+e.Message,true);}
    }
    public void Restore(){forceTray=false;tray.Show();}
    public void Send(string command){if(!service.Send(command))Failure("后台进程已退出。请重新启动绘坊。",true);}
    public void CopyAddress(){if(WebEnabled&&appUrl.Length>0)Copy(appUrl);else{Restore();Notify("网页服务未开启。请从便携设置中开启。",true);}}
    public Task<JsonObject> ReadConfigAsync()=>service.RequestAsync("read");
    public async Task<JsonObject> SaveConfigAsync(object changes){
        if(composer!=null)await composer.FlushDraftAsync();
        return await service.RequestAsync("save",changes);
    }
    public Task<JsonObject> VerifyPasswordAsync(string password,CancellationToken ct)=>service.RequestAsync("verify",new{password}).WaitAsync(ct);
    private void Finish(){if(done)return;done=true;tray.Dispose();service.Dispose();Close();Application.Current.Exit();}
    private void OnMessage(string[] fields){
        if(done)return;
        try {
            switch(fields[0]) {
                case "config":config=JsonNode.Parse(fields[1])!.AsObject();pipe=fields[2];pipeToken=fields[3];cacheScope=fields[4];break;
                case "show":if(!forceTray)Restore();break;
                case "setup":Restore();
                    if(connected&&IsAdmin)ShowSheet("portable",new PortablePage(this));
                    else {page="portable";SetPage(new PortablePage(this));}break;
                case "folder":
                    if(Directory.Exists(fields[1])&&Path.IsPathFullyQualified(fields[1])&&!fields[1].StartsWith(@"\\"))Process.Start(new ProcessStartInfo(fields[1]){UseShellExecute=true,Verb="open"});break;
                case "state":
                    state=fields[1];appUrl=fields[3];note=fields[4];Title=WindowsBuild.Title(fields[2]);
                    transition=state is "starting" or "saving";
                    connected=state is "running" or "warning";
                    status.Text=Localize.T(state switch{"running"=>OnlineStatus,"first"=>"首次启动","saving"=>"正在应用设置","starting"=>"正在启动","warning"=>"健康检查异常","stopped"=>"仅配置模式",_=>"未运行"});
                    tray.Update(fields[2]+" · "+status.Text);
                    if(connected) {
                        Api.Configure(config,appUrl,pipe,pipeToken);
                        if(!started&&page is not ("portable" or "recovery")){
                            if(!config.Flag("AUTO_OPEN",true)&&tray.Active)tray.Hide();
                            started=true;_=Run(ConnectAsync);
                        }else if(note.Length>0)Notify(note,state=="warning");
                    } else if(state=="first"&&forceTray&&page!="portable") {Send("settings");}
                    else if(state=="error"&&page!="portable"){started=false;Failure(note,false);}
                    else if(state=="starting"&&started&&!exitRequested){started=false;ShowProgress("重新连接",note);}
                    break;
                case "notice":
                    if(preparedUpdate!=null){AbortUpdate(fields[1]);if(automaticHandoff)break;}
                    Notify(fields[1],true);break;
                case "fatal":Failure(fields[1],true);break;
                case "disconnected":if(!fatal)Failure("管理服务已停止，请退出后重新打开绘坊。",true);break;
                case "bye":CommitUpdate();break;
            }
        }catch(Exception e){Failure(e.Message,false);}
    }
    private void Failure(string message,bool final){
        pendingExit?.Cancel();
        if(preparedUpdate!=null)AbortUpdate(message);
        fatal=final;connected=false;transition=false;page="error";Restore();
        var buttons=Ui.Row(Ui.Async("退出绘坊",this,ExitAsync));
        if(!final)buttons.Children.Insert(0,Ui.Button("修改便携设置",()=>Navigate("portable"),true));
        SetPage(Center(Ui.Stack(Ui.Text("暂时无法启动",24,true),Ui.Text(message),buttons)));
    }
    private static FrameworkElement Center(UIElement content)=>new ScrollViewer{
        VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Stretch,HorizontalScrollMode=ScrollMode.Disabled,
        Content=Ui.ScrollBody(new Border{MaxWidth=508,Margin=new Thickness(22),Child=Ui.Card(content)})};
    private void ShowProgress(string title,string message)=>SetPage(Center(Ui.Stack(new ProgressRing{IsActive=true,Width=40,Height=40},Ui.Text(title,22,true),Ui.Text(message,14,false,true))));
    public Task AppliedAsync(JsonObject cfg,string url){
        config=cfg;appUrl=url;started=true;connected=true;Api.Configure(cfg,url,pipe,pipeToken);return ConnectAsync();
    }
    private async Task ConnectAsync(){
        int ticket=++generation;
        try {
            DropWorkspace();Auth=new();page="connecting";ShowProgress("打开绘坊","正在读取账户与偏好设置…");
            // Only a live, in-process session can survive a configuration reload. Never import a disk session.
            var previous=Api.Session;Api.ClearSession();
            if(previous.Length>0)Api.Session=previous;
            await RefreshAuthAsync();if(ticket!=generation)return;
            if(IsAdmin)await SignedInAsync();else Navigate("login");
            if(note.Length>0)Notify(note);
        }catch(Exception error){Failure("无法连接到本地绘坊。"+error.Message,false);}
    }
    private void PrepareUserDir(){
        var identity=Auth.Str("cacheIdentity");
        if(identity.Length!=64||!identity.All(char.IsAsciiHexDigit))throw new InvalidDataException("无法确认当前账户。请重新登录。");
        if(cacheScope.Length!=64||!cacheScope.All(char.IsAsciiHexDigit))throw new InvalidDataException("本机工作区标识无效。");
        using var account=System.Security.Principal.WindowsIdentity.GetCurrent();
        var folder=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(cacheScope+":"+account.User!.Value)));
        LocalDir=Path.Combine(Service.ConfigDir,"accounts",folder);Directory.CreateDirectory(LocalDir);
    }
    private void AcceptDesktopAuth(JsonObject result){
        if(result.Flag("authenticated")&&result.Str("role")=="admin"){Auth=result;return;}
        Auth=new();Prefs=new();Api.ClearSession();
    }
    private async Task AdminLoginAsync(string password){
        var response=await Api.PostAsync("/api/auth/admin/login",new{password});
        AcceptDesktopAuth(response.AsObject());
        await SignedInAsync();
    }
    private async Task SignedInAsync(){
        if(!IsAdmin||Api.Session.Length==0)throw new InvalidOperationException("仅允许管理员登录。使用码只能在网页端使用。");
        PrepareUserDir();await RefreshPrefsAsync();Navigate("home");
        if(!checkedRecovery&&IsAdmin){
            try{
                var security=await ReadConfigAsync();checkedRecovery=true;
                if(IsAdmin&&!security.Flag("hasRecovery"))Notify(U("此旧版实例尚未启用跨系统恢复。请到“设置 → 凭据恢复中心”生成并单独保存恢复码。","This older installation has no recovery code. Create and save one under Settings → Credential recovery."));
            }catch(Exception e)when(e is ApiError or TimeoutException or IOException or OperationCanceledException) { /* A settings check cannot invalidate a good sign-in. */ }
        }
        if(page=="home"&&AppWindow.IsVisible)await CheckRemindersAsync();
    }
    private async Task LogoutAsync(){
        if(loggingOut||transition||exitRequested||!IsAdmin)return;
        loggingOut=true;updateWork?.Cancel();++generation;
        try{
            if(composer!=null)await composer.FlushDraftAsync();
            await Api.PostAsync("/api/auth/logout");
        }finally{
            ++generation;Api.ClearSession();DropWorkspace();Auth=new();Prefs=new();LocalDir=Service.ConfigDir;
            loggingOut=false;toast.IsOpen=false;Navigate("login");
        }
    }
    public async Task RefreshAuthAsync(){
        int ticket=generation;var token=Api.Session;
        var result=(await Api.GetAsync("/api/auth/status")).AsObject();
        if(ticket!=generation||token!=Api.Session&&Api.Session.Length>0)return;
        var previousJob=Auth.Obj("maintenance");
        bool signedIn=IsAdmin;AcceptDesktopAuth(result);
        if(signedIn&&!IsAdmin){DropWorkspace();Navigate("login");}
        if(connected){
            var job=Auth.Obj("maintenance");
            if(signedIn && IsAdmin && job.Str("operation")=="instance_sync_receive" && job.Str("phase")=="completed" &&
                (previousJob.Flag("active")||previousJob.Str("syncId")!=job.Str("syncId"))) gallery?.RefreshInPlace();
            status.Text=Auth.Flag("syncActive") ? (job.Str("operation")=="instance_sync_send" ? U("发送中","Sending") : U("接收中","Receiving"))+" · "+SyncPage.ProgressText(job) : Localize.T(job.Flag("active")?"正在维护":Auth.Flag("submissionsPaused")?"暂停接单":OnlineStatus);
            unreadDot.Visibility=Auth.Num("unreadSyncMessages")>0?Visibility.Visible:Visibility.Collapsed;
            FitHeader(shell.ActualWidth);
        }
    }
    public async Task RefreshPrefsAsync(){
        Prefs=(await Api.GetAsync("/api/runtime-preferences")).AsObject();
        ReadLocalPrefs();
    }
    public async Task Run(Func<Task> action){
        Interlocked.Increment(ref runningActions);
        try {await Observe(action);}
        finally{Interlocked.Decrement(ref runningActions);}
    }
    public async Task Observe(Func<Task> action){
        try {await action();}
        catch(OperationCanceledException){if(!done)Notify("操作已取消或等待超时，请检查任务状态。");}
        catch(Exception e){if(!done)Notify(e.Message,true);}
    }
    public void Notify(string text,bool error=false){
        if(!DispatcherQueue.HasThreadAccess){DispatcherQueue.TryEnqueue(()=>Notify(text,error));return;}
        if(done)return;toastTimer.Stop();toast.Message=Localize.T(text);toast.Severity=error?InfoBarSeverity.Error:InfoBarSeverity.Informational;toast.IsOpen=true;toastTimer.Start();
    }
    public async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog){
        if(dialogOpen||Root.XamlRoot==null)return ContentDialogResult.None;
        dialog.XamlRoot=Root.XamlRoot;dialog.RequestedTheme=shell.ActualTheme;
        dialog.CornerRadius=new CornerRadius(20);
        var origin=Focused();
        dialogOpen=true;try{return await dialog.ShowAsync();}finally{dialogOpen=false;if(origin!=null)RestoreFocus(origin);}
    }
    public async Task<bool> ConfirmAsync(string title,string message,string accept="确定")=>
        await ShowDialogAsync(new ContentDialog{Title=Localize.T(title),Content=Ui.Text(message),PrimaryButtonText=Localize.T(accept),CloseButtonText=Localize.T("取消"),DefaultButton=ContentDialogButton.Close})==ContentDialogResult.Primary;
    public void Copy(string text,bool sensitive=false){
        try{
            var data=new DataPackage();data.SetText(text);
            if(sensitive){
                if(!Clipboard.SetContentWithOptions(data,new ClipboardContentOptions{IsAllowedInHistory=false,IsRoamable=false}))throw new InvalidOperationException();
            }else{Clipboard.SetContent(data);Clipboard.Flush();}
            Notify("已复制到剪贴板。");
        }catch{Notify("剪贴板暂不可用。",true);}
    }
    public async Task<string?> PickFolderAsync(){var p=new FolderPicker();WinRT.Interop.InitializeWithWindow.Initialize(p,Hwnd);p.FileTypeFilter.Add("*");return (await p.PickSingleFolderAsync())?.Path;}
    public async Task<string[]> PickFilesAsync(bool multiple,params string[] extensions){
        var p=new FileOpenPicker();WinRT.Interop.InitializeWithWindow.Initialize(p,Hwnd);
        foreach(var ext in extensions.Length>0?extensions:new[]{"*"})p.FileTypeFilter.Add(ext);
        if(multiple)return (await p.PickMultipleFilesAsync()).Select(f=>f.Path).Where(s=>s.Length>0).ToArray();
        var f=await p.PickSingleFileAsync();return f==null?[]:[f.Path];
    }
    public async Task<string?> SaveAsAsync(string fileName){
        var p=new FileSavePicker();WinRT.Interop.InitializeWithWindow.Initialize(p,Hwnd);
        p.SuggestedFileName=Path.GetFileNameWithoutExtension(fileName);var ext=Path.GetExtension(fileName);if(ext.Length<2)ext=".bin";
        p.FileTypeChoices.Add(ext[1..].ToUpperInvariant()+" 文件",new List<string>{ext});return (await p.PickSaveFileAsync())?.Path;
    }
}
