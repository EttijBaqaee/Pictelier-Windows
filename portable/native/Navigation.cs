using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
namespace Pictelier;

internal sealed partial class Studio
{
    private void DropWorkspace(){
        updateWork?.Cancel();
        CloseEditor();ClearSheets();composer?.Retire();composer=null;gallery=null;work=null;lastReminder=DateTime.MinValue;
    }
    private void Back(){
        if(stack.Count>0){Dismiss();return;}
        if(page=="recovery"){LeaveRecovery();return;}
        if(page is "events" or "reminderAdmin")Navigate("distribution");
        else if(page is "providers" or "distribution" or "backup" or "sync" or "updates") Navigate("settings");
        else Navigate(IsAdmin?"home":"login");
    }
    private void SetPage(FrameworkElement content){
        ClearSheets();
        if(overlay.Visibility==Visibility.Visible)CloseEditor();
        if(body.Child!=content)body.Child=content;
        ViewerUi.Hint(logo,U("在浏览器中打开绘坊 Windows 版的 GitHub 仓库","Open Pictelier for Windows on GitHub")+" · "+WindowsFeed.Repository);
        if(back.Content is StackPanel row&&row.Children.LastOrDefault() is TextBlock label)label.Text=Localize.T("返回");
        back.Visibility=connected&&page is not ("connecting" or "home" or "login" or "starting")?Visibility.Visible:Visibility.Collapsed;
        actions.Children.Clear();
        if(connected&&IsAdmin){
            var count=Auth.Num("unreadSyncMessages");actions.Children.Add(Ui.Button(count>0?$"{Localize.T("同步")} · {count}":"同步",()=>Navigate("sync"),false,"\uE895"));
            actions.Children.Add(Ui.Button("公告",()=>Navigate("announcements"),false,"\uE789"));
            actions.Children.Add(Ui.Button("设置",()=>Navigate("settings"),false,"\uE713"));
            var signout=Ui.Async(U("注销","Sign out"),this,LogoutAsync,false,"\uF3B1");
            signout.Tag="signout";actions.Children.Add(signout);
        }else if(page is not ("starting" or "connecting" or "portable" or "error"))actions.Children.Add(Ui.Button("便携设置",()=>Navigate("portable"),false,"\uE713"));
        var menu=new MenuFlyout();
        void Add(string label,Action handler,string glyph){var item=new MenuFlyoutItem{Text=Localize.T(label),Icon=new FontIcon{Glyph=glyph}};item.Click+=(_,_)=>handler();menu.Items.Add(item);}
        if(IsAdmin&&connected)Add("管理员账户",()=>Navigate("account"),"\uE77B");
        if(IsAdmin&&connected)Add(U("应用更新","App updates"),()=>Navigate("updates"),"\uE895");
        if(!fatal){
            Add("便携设置",()=>Navigate("portable"),"\uE713");
            if(WebEnabled)Add("复制服务地址",CopyAddress,"\uE8C8");
            if(connected&&IsAdmin)Add("数据目录",()=>Send("data"),"\uE8B7");
        }
        Add("帮助与关于",()=>Navigate("help"),"\uE897");
        if(tray.Active)Add("收起到系统托盘",tray.Hide,"\uE921");
        if(IsAdmin&&connected)Add("退出登录",()=>_=Run(LogoutAsync),"\uF3B1");
        menu.Items.Add(new MenuFlyoutSeparator());Add("退出绘坊",()=>_=Run(ExitAsync),"\uE7E8");
        actions.Children.Add(new DropDownButton{Content=Localize.T(IsAdmin?"管理员":"更多"),Flyout=menu,MinHeight=34});
        FitHeader(shell.ActualWidth);
        Localize.Apply(content);
    }
    public void Navigate(string name){
        try{
            if(done||transition||exitRequested){Notify("正在切换服务，请稍后再试。");return;}
            if(overlay.Visibility==Visibility.Visible){Notify("请先结束当前预览或编辑。");return;}
            if(name=="portable"){Send("settings");return;}
            if(name is not ("help" or "recovery")&&!connected){if(!fatal)Send("settings");return;}
            if(name is not ("help" or "recovery")&&!IsAdmin)name="login";
            if(name=="recovery"&&fatal)return;
            if(name=="login"&&IsAdmin)name="account";
            if(stack.Any(item=>item.Route==name)&&page!=name){while(page!=name&&stack.Count>0)PopSheet();return;}
            FrameworkElement view=name switch{
                "home"=>HomeView(),"login"=>LoginView(),"settings"=>PreferencesView(),"updates"=>UpdatesView(),
                "recovery"=>RecoveryView(),
                "account"=>AccountView(),"providers"=>new ProviderPage(this),"distribution"=>new DistributionPage(this),
                "events"=>new UsageEvents(this),"reminderAdmin"=>new ReminderAdmin(this),
                "backup"=>new BackupPage(this),"sync"=>new SyncPage(this),"announcements"=>AnnouncementView(),
                "help"=>HelpView(),_=>throw new ArgumentException("无法打开该页面。")};
            if(name is not ("home" or "login") && connected && IsAdmin)ShowSheet(name,view);
            else {page=name;SetPage(view);}
        }catch(Exception error){Notify(error.Message,true);}
    }
    private Grid HomeView(){
        if(work!=null)return work;
        var surface=new Grid{RowSpacing=8,Padding=new Thickness(16,8,16,14),MaxWidth=1820};
        surface.RowDefinitions.Add(new(){Height=Star});surface.RowDefinitions.Add(new(){Height=Auto});
        gallery=new Gallery(this);composer=new Composer(this);Grid.SetRow(composer,1);
        surface.Children.Add(gallery);surface.Children.Add(composer);work=surface;return surface;
    }
    public void RefreshGallery(bool newTask=false){if(newTask)gallery?.Refresh();else gallery?.RefreshInPlace();}
    public void ShowDetail(string id){if(!connected||!IsAdmin)return;ShowSheet("detail",new DetailPage(this,id));}
    public void Reuse(JsonObject task){Navigate("home");if(composer!=null)_=Run(()=>composer.ReuseAsync(task));}
    public void AddReference(byte[] bytes,string name){Navigate("home");if(composer!=null)_=Run(()=>composer.AddReferenceAsync(bytes,name));}
    public void AddEditedReference(EditResult edit,string name){Navigate("home");if(composer!=null)_=Run(()=>composer.AddEditedReferenceAsync(edit,name));}
    public void ShowEditor(FrameworkElement surface){
        if(!IsAdmin||!connected)throw new InvalidOperationException("请先登录管理员账户。");
        editorOrigin=Focused();Localize.Apply(surface);overlay.Child=surface;overlay.Visibility=Visibility.Visible;desktopSurface.Visibility=Visibility.Collapsed;
    }
    public void CloseEditor(){
        if(overlay.Visibility!=Visibility.Visible)return;
        overlay.Visibility=Visibility.Collapsed;overlay.Child=null;desktopSurface.Visibility=Visibility.Visible;
        RestoreFocus(editorOrigin);editorOrigin=null;
    }
    private FrameworkElement LoginView(){
        var title=Ui.Text("管理员登录",26,true);
        var input=new PasswordBox{PlaceholderText=Localize.T("输入管理员密码"),MaxLength=2048,PasswordRevealMode=PasswordRevealMode.Peek};
        var feedback=Ui.Text("",13);feedback.Visibility=Visibility.Collapsed;
        var busy=false;
        async Task Submit(){
            if(busy)return;busy=true;
            try{
                string value=input.Password.Trim();if(value.Length==0)throw new ArgumentException(input.PlaceholderText);
                input.Password="";await AdminLoginAsync(value);
            }catch(Exception e){feedback.Text=Localize.T(e.Message);feedback.Visibility=Visibility.Visible;}
            finally{busy=false;}
        }
        var login=Ui.Async("登录",this,Submit,true);login.HorizontalAlignment=HorizontalAlignment.Stretch;
        input.KeyDown+=async (_,e)=>{if(e.Key==VirtualKey.Enter){e.Handled=true;await Submit();}};
        var emblem=new Image{Height=64,Width=64,Source=new BitmapImage(new Uri("ms-appx:///Icon.png")),HorizontalAlignment=HorizontalAlignment.Left};
        var form=Ui.Stack(emblem,title,Ui.Text(config.Str("INSTANCE_NAME","Pictelier")+"    ·    "+Localize.T("本机工作区"),14,false,true),input,feedback,login,
            Ui.Button(U("忘记密码？打开凭据恢复中心","Forgot password? Open recovery"),()=>{input.Password="";Navigate("recovery");},false,"\uE72E"),
            Ui.Text("仅允许管理员登录。使用码只能在网页端使用。",13,false,true),
            Ui.Text("关闭或最小化窗口后服务仍在托盘运行。要停止服务，请选择「退出绘坊」。",12,false,true));
        form.Margin=new Thickness(16);form.Spacing=15;return Center(form);
    }
    private FrameworkElement AccountView(){
        var actions=Ui.Row(Ui.Button("便携设置",()=>Navigate("portable")));
        if(WebEnabled)actions.Children.Add(Ui.Button("复制服务地址",CopyAddress));
        var items=Ui.Stack(Ui.Card(Ui.Stack(Ui.Text(config.Str("INSTANCE_NAME"),20,true),Ui.Text(WebEnabled?appUrl:OnlineStatus,14),
            Ui.Text(!WebEnabled?"桌面客户端独立运行，未监听网页端口。":config.Str("HOST")=="::"?U("网页服务同时监听 IPv4 和 IPv6。IPv6 地址请用方括号包裹。","Web listens on IPv4 and IPv6. Enclose IPv6 addresses in brackets."):config.Str("HOST")=="0.0.0.0"?"网页服务已监听所有网卡。其他设备请使用此电脑的 IP 地址替换 127.0.0.1。":"网页服务仅限本机访问。",13,false,true),
            actions,Ui.Async("退出登录",this,LogoutAsync))));
        return Ui.Page("管理员账户",U("注销不停止网页服务。退出绘坊后再启动需重新登录。","Signing out leaves Web running. Restarting requires a new sign-in."),items,740);
    }
}
