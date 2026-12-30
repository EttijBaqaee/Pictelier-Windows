using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;
namespace Pictelier;

internal sealed partial class Studio
{
    private DateTime lastReminder=DateTime.MinValue;
    private static string LocalSettings=>Path.Combine(Service.ConfigDir,"appearance.json");
    private string ReminderFile=>Path.Combine(LocalDir,"reminder-history.json");
    private void ReadLocalPrefs(){
        try{
            var local=File.Exists(LocalSettings)?JsonNode.Parse(File.ReadAllText(LocalSettings)):null;
            Localize.English=local.Str("language")=="en";
            Prefs["theme"]=local.Str("theme","system");ApplyTheme(Prefs.Str("theme"));
        }catch{ApplyTheme("system");}
    }
    private void ApplyTheme(string value){shell.RequestedTheme=value switch{"dark"=>ElementTheme.Dark,"light"=>ElementTheme.Light,_=>ElementTheme.Default};Paint();}
    private void SaveAppearance(){
        try{File.WriteAllText(LocalSettings,new JsonObject{["theme"]=Prefs.Str("theme","system"),["language"]=Localize.English?"en":"zh"}.ToJsonString());}
        catch{Notify("无法保存本机外观设置。",true);}
    }
    private FrameworkElement PreferencesView(){
        var bodyStack=Ui.Stack();
        var switches=new Dictionary<string,ToggleSwitch>();
        var language=new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch,ItemsSource=new[]{"简体中文","English"},SelectedIndex=Localize.English?1:0};
        language.SelectionChanged+=(_,_)=>_=Run(async()=>{
            if(language.SelectedIndex<0||(language.SelectedIndex==1)==Localize.English)return;
            if(composer!=null)await composer.FlushDraftAsync();
            Localize.English=language.SelectedIndex==1;SaveAppearance();
            DropWorkspace();Navigate("settings");
        });
        var theme=new ComboBox {HorizontalAlignment=HorizontalAlignment.Stretch, ItemsSource=new[]{Localize.T("跟随系统"),Localize.T("浅色"),Localize.T("深色")},SelectedIndex=Prefs.Str("theme") switch {"light"=>1,"dark"=>2,_=>0}};
        theme.SelectionChanged+=(_,_)=>{
            var value=theme.SelectedIndex switch {1=>"light",2=>"dark",_=>"system"};
            Prefs["theme"]=value;ApplyTheme(value);
            SaveAppearance();
        };
        var links=Ui.Stack();
        void Link(string label,string detail,string route,string icon){
            var open=Ui.Button(label,()=>Navigate(route),false,icon);open.MinWidth=140;
            var grid=new Grid {ColumnSpacing=16};grid.ColumnDefinitions.Add(new(){Width=Auto});grid.ColumnDefinitions.Add(new(){Width=Star});
            var hint=Ui.Text(detail,13,false,true);Grid.SetColumn(hint,1);grid.Children.Add(open);grid.Children.Add(hint);links.Children.Add(grid);
        }
        if(IsAdmin){
            Link("API 配置","创建或编辑图像与视频节点、模型、代理和参考图策略。","providers","\uE774");
            Link("使用码与分发","管理用户额度、并发限制、使用情况和公告。","distribution","\uE716");
            Link("跨实例同步","配对、授权、定时接收和站内信。","sync","\uE895");
        }
        Link("数据管理","备份与恢复、存储清理、维护和管理日志。","backup","\uE8B7");
        Link("便携设置",OnlineStatus+"　·　"+Localize.T("端口、数据目录、密钥、密码、访问路径、同步源、资源和日志。"),"portable","\uE713");
        Link(U("应用更新","App updates"),available==null?"Windows "+WindowsBuild.Display:U("发现新版本：","Update available: ")+available.Tag,"updates","\uE895");
        Link(U("凭据恢复中心","Credential recovery"),U("管理恢复码、Windows 本机保护和跨系统密钥备份。","Manage recovery codes, Windows protection and portable key backups."),"recovery","\uE72E");
        Link("管理员账户",U("每次启动需重新登录。注销不会停止网页服务。","Sign in on every launch. Signing out leaves Web running."),"account","\uE77B");
        bodyStack.Children.Add(Ui.Card(links));
        var habits=Ui.Stack(Ui.Text("习惯配置",19,true),Ui.Field("外观",theme),Ui.Field("界面语言",language));
        foreach(var (key,label) in new[]{("clearInputAfterSubmit","成功提交后清空输入框"),("persistInputOnRestart","重启后加载上次的输入框和参考图"),("reuseTaskApiProfileTemporarily","复用任务时临时使用原 API 配置"),("alwaysShowRetryButton","始终显示重试按钮"),("showUsageCodeAliasOnTaskCard","在任务卡上显示使用码备注")}){
            if(!IsAdmin&&key=="showUsageCodeAliasOnTaskCard")continue;
            var toggle=new ToggleSwitch{Header=label,IsEnabled=IsAdmin,IsOn=Prefs.Flag(key,key=="persistInputOnRestart"),OnContent="开启",OffContent="关闭"};
            switches[key]=toggle;habits.Children.Add(toggle);
        }
        if(IsAdmin)habits.Children.Add(Ui.Async("保存习惯配置",this,async()=>{
            var patch=switches.ToDictionary(p=>p.Key,p=>p.Value.IsOn);
            await Api.PutAsync("/api/runtime-preferences",patch);await RefreshPrefsAsync();
            if(composer!=null)await composer.FlushDraftAsync();Notify("习惯配置已保存。");
        },true));
        else habits.Children.Add(Ui.Text("创作习惯由管理员统一设置。",13,false,true));
        bodyStack.Children.Add(Ui.Card(habits));
        bodyStack.Children.Add(Ui.Card(Ui.Stack(Ui.Text("本机数据",18,true),Ui.Text("草稿按当前登录账户加密保存。清除公告记录不会删除服务端作品。",13,false,true),
            Ui.Row(Ui.Button("数据目录",()=>Send("data")),Ui.Async("清除公告记录",this,async()=>{if(await ConfirmAsync("清除公告记录","清除后有效期内的公告可能再次提醒。","清除")){File.Delete(ReminderFile);Notify("已清除本机公告记录。");}})))));
        return Ui.Page("设置","管理绘坊的创作偏好、服务与数据。",bodyStack,840);
    }
    private static string? ReminderSlot(JsonObject item,DateTime now){
        if(!item.Flag("enabled")||string.IsNullOrWhiteSpace(item.Str("message"))||!DateTimeOffset.TryParse(item.Str("startAt"),out var start)||!DateTimeOffset.TryParse(item.Str("endAt"),out var end)||now<start.LocalDateTime||now>end.LocalDateTime)return null;
        if(!TimeOnly.TryParse(item.Str("startTime"),out var from)||!TimeOnly.TryParse(item.Str("endTime"),out var to))return null;
        int a=from.Hour*60+from.Minute,b=to.Hour*60+to.Minute,n=now.Hour*60+now.Minute;
        int length=a==b?1440:(b-a+1440)%1440,elapsed=a==b?n:(n-a+1440)%1440;
        if(elapsed>=length)return null;
        var day=a>b&&n<b?now.AddDays(-1):now;int count=Math.Max(1,item.Num("maxDailyShows",1));
        int slot=Math.Min(count-1,(int)Math.Floor(elapsed/Math.Max(1.0,(double)length/count)));
        return $"{item.Str("id")}:{end.ToUnixTimeMilliseconds()}:{day:yyyy-MM-dd}:{slot}";
    }
    private async Task CheckRemindersAsync(){
        if(dialogOpen||overlay.Visibility==Visibility.Visible||(DateTime.UtcNow-lastReminder).TotalSeconds<60)return;
        lastReminder=DateTime.UtcNow;
        try{
            var result=await Api.GetAsync("/api/reminders");var now=DateTime.Now;
            var seen=File.Exists(ReminderFile)?JsonNode.Parse(File.ReadAllText(ReminderFile))!.AsObject():new JsonObject();
            foreach(var item in result.Arr("items").OfType<JsonObject>().OrderBy(i=>i.Str("endAt"))){
                if(page!="home"||overlay.Visibility==Visibility.Visible||!AppWindow.IsVisible||dialogOpen||!Auth.Flag("authenticated"))break;
                var key=ReminderSlot(item,now);if(key==null||seen.ContainsKey(key))continue;
                var content=await ReminderContent(item);if(page!="home"||dialogOpen||pendingExit!=null||!AppWindow.IsVisible)break;
                var alert=new ContentDialog{Title=item.Str("title","绘坊公告"),Content=new ScrollViewer{Content=content,MaxHeight=460},CloseButtonText=Localize.T("知道了")};
                await ShowDialogAsync(alert);
                seen[key]=now.ToString("yyyy-MM-dd");while(seen.Count>500)seen.Remove(seen.First().Key);File.WriteAllText(ReminderFile,seen.ToJsonString());
            }
        }catch(Exception error)when(error is not OutOfMemoryException){/* Manual review remains available. */}
    }
    private async Task<StackPanel> ReminderContent(JsonObject item){
        var text=Ui.Text(item.Str("message"),15);text.IsTextSelectionEnabled=true;var stack=Ui.Stack(text);
        foreach(var value in item.Arr("imageDataUrls").Select(n=>n?.ToString()??"").Append(item.Str("imageDataUrl")).Where(s=>s.Length>0).Distinct()){
            try{
                byte[] bytes;
                if(value.StartsWith("data:image/")&&value.Contains(";base64,"))bytes=Convert.FromBase64String(value[(value.IndexOf(',')+1)..]);
                else if(value.StartsWith('/'))bytes=await Api.BytesAsync(value);
                else {if(Uri.TryCreate(value,UriKind.Absolute,out var u)&&u.Scheme is "http" or "https")stack.Children.Add(Ui.Button("复制外部图片地址",()=>Copy(value)));continue;}
                stack.Children.Add(new Image{MaxHeight=390,Source=await Ui.BitmapAsync(bytes,960),Stretch=Stretch.Uniform});
            }catch{stack.Children.Add(Ui.Text("此图片暂时不可用。",12,false,true));}
        }
        return stack;
    }
    private FrameworkElement AnnouncementView(){
        var list=Ui.Stack();
        async Task Load(){
            var result=await Api.GetAsync("/api/reminders");list.Children.Clear();
            foreach(var item in result.Arr("items").OfType<JsonObject>().OrderByDescending(n=>n.Str("updatedAt",n.Str("startAt"))).Take(30)){
                var start=DateTimeOffset.Parse(item.Str("startAt")).ToLocalTime();var end=DateTimeOffset.Parse(item.Str("endAt")).ToLocalTime();
                string phase=!item.Flag("enabled")?"已关闭":start>DateTimeOffset.Now?"未开始":end<DateTimeOffset.Now?"已结束":"进行中";
                var open=Ui.Async("查看详情",this,async()=>{
                    var message=await ReminderContent(item);
                    if(page=="announcements"&&IsAdmin&&list.IsLoaded)ShowSheet("message",Ui.Page(item.Str("title"),$"{phase}　{start:g} — {end:g}",message));
                });
                list.Children.Add(Ui.Card(ViewerUi.Columns((Ui.Stack(Ui.Text(item.Str("title"),16,true),Ui.Text($"{phase}　{start:g} — {end:g}",12,false,true)),true),(open,false))));
            }
            if(list.Children.Count==0)list.Children.Add(Ui.Card(Ui.Text("暂时没有公告。")));
        }
        _=Run(Load);return Ui.Page("最近公告","按更新时间排列，最多显示 30 条。",Ui.Stack(Ui.Async("刷新",this,Load),list),800);
    }
    private FrameworkElement HelpView(){
        var version=Ui.Text("Windows x64　·　WinUI 3　·　"+WindowsBuild.Display,13,false,true);
        var product=Ui.Stack(version,Ui.Text("AGPL-3.0-only　·　保留原作者与上游组件许可。",12,false,true));
        if(IsAdmin&&connected)product.Children.Add(Ui.Button(U("应用更新","App updates"),()=>Navigate("updates"),false,"\uE895"));
        return Ui.Page("绘坊 · Pictelier","Windows 便携版",Ui.Stack(
            Ui.Card(Ui.Stack(Ui.Text("开始创作",18,true),Ui.Text("管理员首次登录后，在「设置 → API 配置」创建节点并设为默认。返回工作区，在下方选择图片或视频、参数和参考图。确认模型和数量后提交。生成服务可能按次收费。"),Ui.Text("点击作品查看参数、下载原图或再次编辑。作品与任务数据都保存在本机配置的数据目录。"))),
            Ui.Card(Ui.Stack(Ui.Text("运行与迁移",18,true),Ui.Text("最小化或关闭窗口只收起到托盘。双击托盘图标还原，右键选择「退出绘坊」才能完全停止。迁移前请停机，并备份 config 和数据目录。换机后需要重新配对。"),Ui.Text("若要在同一台电脑上复制为第二套实例，请先打开副本的 Settings.exe，改端口、确认数据目录并勾选「作为新实例」。"))),
            Ui.Card(product),Ui.Async("退出绘坊",this,ExitAsync)),760);
    }
}
