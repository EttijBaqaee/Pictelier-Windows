// This file replaces App.xaml.cs and the shell icon only in a temporary QA build.
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Numerics;
using System.Security.Cryptography;
namespace Pictelier;

internal sealed class Tray(Studio owner):IDisposable
{
    public bool Active=>true;
    public void Show(){App.Log("FAIL attempted to show a window");Environment.Exit(3);}
    public void Hide()=>owner.AppWindow.Hide();
    public void Update(string title){}
    public void Dispose(){}
}

public partial class App:Application
{
    private Studio? studio;
    private static string LogPath=>Path.Combine(Service.Home,"smoke.txt");
    internal static void Log(string text)=>File.AppendAllText(LogPath,text+Environment.NewLine);
    internal static void Check(bool test,string label){if(!test)throw new InvalidOperationException(label);}
    internal static void Fail(Exception e){Log($"FAIL {e.GetType().Name} {e.HResult:X8} {e.Message}\n{e.StackTrace}");Environment.Exit(2);}
    public App(){
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{if(e.ExceptionObject is Exception ex)Fail(ex);};
        UnhandledException+=(_,e)=>Fail(e.Exception??new InvalidOperationException(e.Message));
        InitializeComponent();
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args){
        try{
            bool again=Environment.GetCommandLineArgs().Contains("--relaunch-check");
            Check(File.Exists(Path.Combine(Service.Home,".test-only")),"dedicated QA directory");
            if(again)Check(File.Exists(Path.Combine(Service.Home,".relaunch"))&&File.Exists(LogPath),"missing QA restart marker");
            else Check(!Directory.Exists(Service.ConfigDir)&&!Directory.Exists(Path.Combine(Service.Home,"data")),"new QA directory required");
            Log("WinUI initialized");studio=new Studio();Check(!studio.AppWindow.IsVisible,"window visibility");
            if(again)await studio.RelaunchAsync();else await studio.SmokeAsync();
        }catch(Exception ex){Fail(ex);}
    }
}

internal sealed partial class SetupForm
{
    public static string ReadTestBackup(string path)=>ReadRecoveryFile(path);
    internal string TestOnlyCode {get;private set;}="";
    public async Task SmokeAsync(int port,string pass,bool web){
        App.Log("Construct setup controls");var surface=Build();App.Log("Setup constructed");
        foreach(var key in original.Select(e=>e.Key))App.Check(inputs.ContainsKey(key),key);
        App.Check(original.Count==27&&SetupRules.Paths.Count==7&&previews.Count==7,"public fields and access paths");
        ((ComboBox)inputs["HOST"]).SelectedIndex=0;
        ((TextBox)inputs["APP_PORT"]).Text=port.ToString();
        ((ToggleSwitch)inputs["WEB_ENABLED"]).IsOn=web;
        ((TextBox)inputs["APP_BASE_PATH"]).Text="web";
        ((TextBox)inputs["API_BASE_PATH"]).Text="qa";
        const string syncKey="SYNCSERVER_BASE_PATH";
        var sync=(TextBox)inputs[syncKey];
        App.Check(sync.Text==(first?"":"sync"),"default or saved sync prefix");
        sync.Text="";RefreshPreviews();
        App.Check(previews[syncKey].Text=="/syncserver"&&previews["APP_BASE_PATH"].Text=="/web/"&&previews["API_BASE_PATH"].Text=="/qa/api/","independent root sync path");
        sync.Text="sync";RefreshPreviews();
        App.Check(previews[syncKey].Text=="/sync/syncserver"&&SetupRules.Preview(syncKey,"/sync/","web")=="/sync/syncserver","sync path preview");
        ((TextBox)inputs["INSTANCE_NAME"]).Text="绘坊隔离验收";
        ((ToggleSwitch)inputs["AUTO_OPEN"]).IsOn=false;
        if(first){
            App.Check(original.Num("APP_PORT")==8787&&original.Flag("WEB_ENABLED")&&secret.Password.Length>=32,"defaults");
            password.Password=repeat.Password=pass;App.Check(newCode.Length==71&&!protectSecret.IsChecked.GetValueOrDefault(),"new credential defaults");
            App.Check(!CheckCredentials(),"unsaved recovery code");
            recoverySaved.IsChecked=true;TestOnlyCode=newCode;
            foreach(int mode in new[]{1,2,3}){
                recoverySource.SelectedIndex=mode;App.Check(Restoring&&!CheckCredentials(),"missing source credential");
                sourceCredential.Password=pass;
                App.Check(mode==3?!CheckCredentials():CheckCredentials(),"credential source selection");
            }
            recoverySource.SelectedIndex=0;App.Check(!Restoring&&sourceCredential.Password=="","reset source before submit");
            protectSecret.IsChecked=true;await SubmitAsync();App.Check(!choosingAccount,"wizard next");
        }else current.Password=pass;
        App.Log("Setup populated");foreach(int width in new[]{540,1280}){
            surface.Measure(new Windows.Foundation.Size(width,680));surface.Arrange(new Windows.Foundation.Rect(0,0,width,680));
        }
        App.Check(ReadPublic(out var cfg)&&cfg.Count==27&&cfg.Str(syncKey)=="sync"&&cfg.Str("HOST")=="127.0.0.1"&&cfg.Num("APP_PORT")==port&&port!=8787&&cfg.Flag("WEB_ENABLED")==web,"loopback settings");
        var clash=(JsonObject)cfg.DeepClone();clash["APP_BASE_PATH"]="sync/syncserver/page";
        App.Check(SetupRules.Overlap(clash)!=null&&SetupRules.CheckText(syncKey,"bad//path")!=null,"sync path validation");
        App.Log("Apply settings");await SubmitAsync();App.Check(password.Password==""&&secret.Password==""&&current.Password==""&&saving,"settings submission: "+feedback.Text);
    }
}

internal sealed partial class Gallery
{
    internal ScrollViewer TestViewport=>scroll;
    public void CheckCodes(){
        foreach(bool value in new[]{false,true,false}){
            codes.IsChecked=value;
            var label=value?CardStyle.L("已显示使用码","Showing usage codes"):CardStyle.L("未显示使用码","Usage codes hidden");
            App.Check(codes.Content is StackPanel row&&row.Children.Last() is TextBlock text&&text.Text==label,"code filter label");
            App.Check(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(codes)==label&&ToolTipService.GetToolTip(codes) as string==label,"code filter hint");
            App.Check(Route().Contains("showUsageCodeTasksForAdmin=1")==value,"code filter route");
        }
    }
    internal async Task CheckCardsAsync(Border host,Composer dock,JsonObject source){
        var original=pageItems;var oldWidth=host.Width;var oldHeight=host.Height;
        var oldPager=bottomPager.Visibility;
        poll.Stop();fetch?.Cancel();fetch=null;busy=true;
        try{
            var rows=Enumerable.Range(0,12).Select(i=>{
                var item=source.DeepClone().AsObject();item["id"]="card-"+i;item["status"]="done";
                item["prompt"]=string.Concat(Enumerable.Repeat("绘坊 123456789 long prompt · ",21));
                item["params"]=new JsonObject{["size"]="1024x1024",["n"]=2};
                item["actualParams"]=new JsonObject{["size"]="1536x1024"};
                return item;
            }).ToArray();
            rows[0]["ownerLabel"]="SAMPLE";rows[0]["ownerUsageCode"]=new JsonObject{["name"]="QA",["code"]="SAMPLE"};
            rows[1]["status"]="running";rows[1]["progressPercent"]=42;rows[1]["outputImages"]=new JsonArray();
            rows[2]["status"]="error";rows[2]["error"]="Synthetic failure";rows[2]["outputImages"]=new JsonArray();
            rows[3]["settlement"]=new JsonObject{["saved"]=1,["requested"]=2};
            rows[4]["taskType"]="video";rows[4]["outputImages"]=new JsonArray();rows[4]["outputVideos"]=new JsonArray("test-video");
            rows[5]["outputImages"]=new JsonArray("qa-a","qa-b");
            rows[6]["providerProfileName"]="管理员";
            rows[6]["actualParams"]=new JsonObject{["quality"]="high",["size"]="2496x3312",["output_format"]="png"};
            Apply(rows);host.Height=732;bottomPager.Visibility=Visibility.Visible;
            App.Check(Ratio(1920,1080)=="16:9"&&CardStyle.Parameter(rows[0],"size").Changed&&ProgressText(rows[1])=="42%"&&clock.IsEnabled,"ratio / API mismatch / progress");
            App.Check(tiles[0].Privacy!=null&&tiles[0].Hit.ContextFlyout is MenuFlyout&&tiles[0].Tags.Content is StackPanel tagsRow&&tagsRow.Children[0] is Button,"privacy, context menu and code button");
            static bool HasBar(DependencyObject root){
                if(root is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)return true;
                for(int i=0;i<Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);i++)
                    if(HasBar(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root,i)))return true;
                return false;
            }
            double minGap=double.PositiveInfinity;int measured=0;
            foreach(int w in new[]{560,639,640,925,1023,1024,1207,1304,1920,1304}){
                host.Width=w;host.UpdateLayout();host.UpdateLayout();
                int n=w>=1024?3:w>=640?2:1;var card=tiles[0];
                string sample=$"wall {w}: {columns} columns, tile {card.Shell.ActualWidth}x{card.Shell.ActualHeight}, preview {card.Preview.ActualWidth}x{card.Preview.ActualHeight}, dock {dock.ActualWidth}x{dock.ActualHeight}";
                App.Log(sample);
                App.Check(columns==n&&wall.ColumnDefinitions.Count==n&&wall.RowDefinitions.Count==rows.Length/n&&wall.ColumnSpacing==16&&wall.RowSpacing==16,sample);
                App.Check(Math.Abs(card.Shell.ActualHeight-162)<=1&&Math.Abs(card.Preview.ActualWidth-160)<=1&&Math.Abs(card.Preview.ActualHeight-160)<=1&&card.Title.MaxLines==3,sample);
                App.Check(dock.ActualWidth>0&&dock.ActualWidth<=865&&dock.ActualHeight>90&&dock.ActualHeight<390&&Math.Abs(scroll.ViewportHeight-host.ActualHeight)<2&&scroll.ScrollableWidth<=1,sample);
                var point=dock.TransformToVisual(host).TransformPoint(default);
                App.Check(Math.Abs(point.X*2+dock.ActualWidth-host.ActualWidth)<2&&Math.Abs(point.Y+dock.ActualHeight+dock.Margin.Bottom-host.ActualHeight)<2,"floating composer: "+sample);
                App.Check(listBody.Margin.Bottom>=dock.ActualHeight+dock.Margin.Bottom+10,"tail clearance: "+sample);
                var rail=card.Tags;var bar=(Grid)((Grid)rail.Parent).Children[1];
                App.Check(bar.ActualHeight==6&&bar.TransformToVisual(rail).TransformPoint(default).Y>=rail.ActualHeight+2,"separate slim track: "+sample);
                if(w==1024){
                    App.Check(rail.ScrollableWidth>0&&bar.Children[0].Visibility==Visibility.Visible,"overflow indicator");
                    rail.ScrollTo(rail.ScrollableWidth,0,new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    while(rail.HorizontalOffset<=0){await Task.Delay(25,timeout.Token);host.UpdateLayout();}
                    App.Check(rail.HorizontalOffset>0,"parameter rail remains scrollable");
                }
                foreach(var tile in tiles){
                    var strip=(Grid)tile.Tags.Parent;
                    var track=(Grid)strip.Children[1];var thumb=(Border)track.Children[0];
                    App.Check(!HasBar(strip),"system scrollbar cannot overlap tags: "+sample);
                    if(thumb.Visibility==Visibility.Visible){
                        double Top(FrameworkElement e)=>e.TransformToVisual(strip).TransformPoint(default).Y;
                        App.Check(thumb.ActualHeight>0&&thumb.ActualHeight<=4.5&&Top(thumb)+thumb.ActualHeight<Top(tile.Commands),"thumb outside commands: "+sample);
                        foreach(var tag in ((StackPanel)tile.Tags.Content).Children.OfType<FrameworkElement>()){
                            double gap=Top(thumb)-Top(tag)-tag.ActualHeight;
                            App.Check(tag.ActualHeight>0&&gap>=3,$"thumb over label: gap={gap}, "+sample);
                            minGap=Math.Min(minGap,gap);measured++;
                        }
                    }
                    var buttons=tile.Commands.Children.OfType<Button>().ToArray();
                    App.Check(buttons.Select(b=>b.Tag as string).SequenceEqual(new[]{"Star","Archive","Reuse","Edit","Delete"}),"card commands");
                    App.Check(buttons[3].IsEnabled==(tile.Data.Arr("outputImages").Count>0),"editing eligibility");
                    foreach(var button in buttons){
                        var pos=button.TransformToVisual(tile.Shell).TransformPoint(default);
                        App.Check(button.ActualWidth>=18&&pos.X>=159&&pos.X+button.ActualWidth<=tile.Shell.ActualWidth+1&&pos.Y+button.ActualHeight<=tile.Shell.ActualHeight+1,$"button {button.Tag} ({pos.X},{pos.Y}) {button.ActualWidth}: {sample}");
                    }
                }
            }
            App.Check(measured>50,"insufficient tag samples");
            App.Log($"PASS parameter strip: {measured} tag bounds, minimum clearance {minGap:F2} DIP, no built-in scrollbar");
            host.Width=1024;host.Height=532;host.UpdateLayout();host.UpdateLayout();
            var dockTop=dock.TransformToVisual(host).TransformPoint(default).Y;
            UIElement[] Hits(double x){
                var point=host.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(x,dockTop+38));
                return Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(point,host).ToArray();
            }
            foreach(var x in new[]{52d,host.ActualWidth-52}){
                var side=Hits(x);
                App.Check(side.Contains(scroll)&&!side.Contains(dock)&&tiles.Any(t=>side.Contains(t.Shell)),"gallery hit beside composer x="+x+" y="+dockTop+": "+string.Join(',',side.Select(item=>item.GetType().Name)));
            }
            App.Check(Hits(host.ActualWidth/2).Contains(dock),"composer handles center");
            App.Log("PASS native hit tests: gallery cards on both sides, composer in center");
            host.Width=1304;host.Height=732;host.UpdateLayout();host.UpdateLayout();
            var first=tiles[0];ToggleCover(first.Id);App.Check(tiles[0].Blurred!=first.Blurred&&tiles[0].Thumbnail.Source==null,"privacy must replace clear thumbnail");ToggleCover(first.Id);
            host.UpdateLayout();var p=tiles[0].Shell.TransformToVisual(marquee).TransformPoint(default);
            var rect=new Windows.Foundation.Rect(p.X+4,p.Y+4,26,26);initial.Clear();SelectArea(rect);host.UpdateLayout();
            App.Check(selected.SetEquals(new[]{first.Id})&&batchBar.Visibility==Visibility.Visible&&batchBar.TransformToVisual(dock).TransformPoint(default).Y+batchBar.ActualHeight<=1,"selection above composer");
            var height=dock.ActualHeight;var margin=listBody.Margin.Bottom;
            dock.WithTallDraft(true);host.UpdateLayout();host.UpdateLayout();
            App.Check(dock.ActualHeight>height+30&&listBody.Margin.Bottom>margin+30&&Math.Abs(scroll.ViewportHeight-host.ActualHeight)<2,"dynamic floating composer clearance");
            double Y(FrameworkElement item)=>item.TransformToVisual(host).TransformPoint(default).Y;
            App.Check(Y(batchBar)+batchBar.ActualHeight<=Y(dock)-7&&listBody.Margin.Bottom>=host.ActualHeight-Y(batchBar),"stacked batch bar");
            scroll.ChangeView(null,scroll.ScrollableHeight,null,true);await Task.Delay(70);host.UpdateLayout();
            App.Check(Y(bottomPager)+bottomPager.ActualHeight<=Y(batchBar)-5&&Y(tiles.Last().Shell)+CardHeight<=Y(bottomPager),$"pager above floating controls {Y(bottomPager)} + {bottomPager.ActualHeight} <= {Y(batchBar)}");
            App.Log($"PASS native full-height wall {scroll.ViewportHeight}/{host.ActualHeight}, expanded dock {height}->{dock.ActualHeight}, tail {margin}->{listBody.Margin.Bottom}, pager bottom {Y(bottomPager)+bottomPager.ActualHeight}, batch top {Y(batchBar)}");
            scroll.ChangeView(null,0,null,true);dock.WithTallDraft(false);await Task.Delay(70);host.UpdateLayout();
            App.Check(Math.Abs(dock.ActualHeight-height)<2&&Math.Abs(listBody.Margin.Bottom-margin)<2,"restore collapsed clearance");
            initial.UnionWith(selected);SelectArea(rect);App.Check(selected.Count==0&&batchBar.Visibility==Visibility.Collapsed,"invert rectangle");
            App.Log("PASS WinUI horizontal cards, states, breakpoints, action bounds, privacy and selection");
        }finally{
            initial.Clear();ClearSelection();bottomPager.Visibility=oldPager;host.Width=oldWidth;host.Height=oldHeight;Apply(original);host.UpdateLayout();busy=false;Request(false);
        }
    }
}

internal sealed partial class Composer
{
    private string previousText="";
    internal void WithTallDraft(bool expanded){
        App.Check(Content is ScrollViewer {Content:Border {Background: Microsoft.UI.Xaml.Media.AcrylicBrush {TintOpacity:>=.89}}},"native acrylic");
        changing=true;
        try{
            if(expanded){
                previousText=prompt.Text;prompt.Text=string.Concat(Enumerable.Repeat("synthetic prompt\n",11));
                App.Check(thumbs.Children.Count==0,"new synthetic draft");
                thumbs.Children.Add(new Border{Width=64,Height=56});strip.Visibility=Visibility.Visible;
            }else{
                prompt.Text=previousText;thumbs.Children.Clear();strip.Visibility=Visibility.Collapsed;
            }
        }finally{changing=false;}
    }

    internal async Task CheckEditAsync(JsonObject task){
        var asset=ViewerMedia.Assets(task).Single(x=>x.Output);var copy=task.DeepClone().AsObject();
        copy["outputImages"]=new JsonArray(asset.Id,"second");copy["mediaUrlsById"]=new JsonObject{[asset.Id]=asset.Route,["second"]=asset.Route};
        prompt.Text="keep this prompt";var settings=image.ToJsonString();var count=references.Count;
        App.Check(await EditOutputsAsync(copy)==1&&references.Count==count+1,"append and deduplicate output images");
        App.Check(await EditOutputsAsync(copy)==0&&references.Count==count+1&&prompt.Text=="keep this prompt"&&image.ToJsonString()==settings,"preserve draft on edit");
        copy["outputImages"]=new JsonArray("missing");
        try{await EditOutputsAsync(copy);throw new InvalidOperationException("missing output accepted");}catch(IOException){}
        App.Check(references.Count==count+1&&prompt.Text=="keep this prompt","failed edit left draft intact");
        App.Log("PASS append outputs, deduplicate, preserve draft and handle unavailable media");
    }
    public async Task ExerciseSubmitAsync(string endpoint){
        await LoadAsync(CancellationToken.None);
        App.Check(selected.Str("id").Length>0&&(await app.Api.GetAsync("/api/admin/provider-profiles")).AsArray().Single().Str("baseUrl")==endpoint,"mock profile only");
        references.Clear();RefreshOptions();
        prompt.Text="synthetic-pictelier-test";
        await SubmitAsync();
        App.Check(File.Exists(DraftIndex)&&!File.ReadAllText(DraftIndex).Contains("synthetic-pictelier-test"),"encrypted draft");
    }
}

internal sealed partial class UsageEvents
{
    public async Task ExerciseAsync(){
        await LoadAsync(true,null,1);
        App.Check(SelectedId.Length>0&&results.Children.Count>1,"usage code creation history: "+status.Text);
        time.SelectedIndex=4;bucket.SelectedIndex=5;checks[0].IsChecked=checks[1].IsChecked=true;
        var result=await app.Api.GetAsync(Query());
        App.Check(result.Obj("summary").Num("createCount")==1&&result.Obj("filters").Arr("eventCategories").Count==2,"custom range, event filters and summary");
        task.Text=Guid.NewGuid().ToString();await LoadAsync(false,null,1);
        App.Check(results.Children.Count==1,"empty task filter");
        App.Log("PASS native usage history, time range, multiple categories, task filter");
    }
}

internal sealed partial class SyncPage
{
    // No network: test the actual controls on a detached page with a synthetic slot.
    internal void CheckReceiverControls(){
        var source = new JsonObject { ["sourceEnabled"] = true, ["grants"] = new JsonArray(), ["uploadMiB"] = 5 };
        SetGrants(source,Environment.TickCount64);
        App.Check(uploadLimit.Text=="5"&&uploadForm.Visibility==Visibility.Visible,"default source upload limit");
        uploadLimit.Text="1.75";SetGrants(source,Environment.TickCount64);
        App.Check(uploadLimit.Text=="1.75","rate edit survives polling");
        SetSlots(new JsonArray(),true);
        App.Check(!Reuse&&pairedControls.Visibility==Visibility.Collapsed,"pair before sync");
        JsonObject State()=>new(){["slot"]=1,["address"]="https://example.invalid",["paired"]=true,["planRevision"]=new string('a',64),["enabled"]=false,
            ["automatic"]=true,["scheduleUtc"]=UtcHours("23:15","01:05",(int)DateTimeOffset.Now.Offset.TotalMinutes)};
        var entry=State();SetSlots(new JsonArray(entry),true);
        var old=new JsonObject{["schedule"]=new JsonObject{["window"]=new JsonObject{["start"]="01:00",["end"]="02:00"}}};
        App.Check(LocalHours(old,0)==("17:00","18:00")&&LocalHours(old,345)==("22:45","23:45"),"old window preserved");
        App.Check(sourceHoursCard.Visibility==Visibility.Visible&&sourceWindow.Text.Contains("23:15")&&sourceWindow.Text.Contains("01:05")&&
            sourceWindow.Text.Contains(CardStyle.L("次日","next day"))&&sourceZone.Text.Contains("UTC")&&refreshHours.IsEnabled,"overnight hours and refresh");
        App.Check(effectivePlan.Text.Contains(Cadence(null))&&draftPlan.Visibility==Visibility.Collapsed,"active manual, no unsaved changes");
        App.Check(Reuse&&pairedControls.Visibility==Visibility.Visible&&startHost.IsEnabled&&!savePlanHost.IsEnabled,"paired, manual only");
        schedule.IsOn=true;hours.Text="0";minutes.Text="10";PaintSlot();
        App.Check(Reuse&&startHost.IsEnabled&&!savePlanHost.IsEnabled&&!SavedConfig(entry).Flag("enabled"),"manual ignores invalid draft");
        minutes.Text="15";PaintSlot();
        App.Check(draftPlan.Visibility==Visibility.Visible&&draftPlan.Text.Contains("15")&&effectivePlan.Text.Contains(Cadence(null)),"draft does not replace live cadence");
        App.Check(Reuse&&startHost.IsEnabled&&savePlanHost.IsEnabled&&codeField.Visibility==Visibility.Collapsed,"change local plan without a code");
        var cooling=State();cooling["cooldownUntil"]=DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds();
        SetSlots(new JsonArray(cooling));
        App.Check(!startHost.IsEnabled&&savePlanHost.IsEnabled&&cooldownNotice.Visibility==Visibility.Visible,"cooldown only locks manual start");
        SetSlots(new JsonArray(State()));App.Check(startHost.IsEnabled,"manual unlock");
        var stale=State();stale["planRevision"]=new string('b',64);SetSlots(new JsonArray(stale));
        App.Check(minutes.Text=="15"&&!savePlanHost.IsEnabled&&planNotice.Visibility==Visibility.Visible,"refresh cannot silently rebase a pending edit");
        var blocked=State();blocked["automatic"]=false;SetSlots(new JsonArray(blocked));
        App.Check(!schedule.IsEnabled&&!schedule.IsOn&&startHost.IsEnabled&&sourceHoursCard.Visibility==Visibility.Visible,"source manual only");
        var live=State();live["enabled"]=true;live["interval"]=new JsonObject{["unit"]="days",["days"]=3};live["nextAt"]=DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeMilliseconds();
        SetSlots(new JsonArray(live),true);schedule.IsOn=false;PaintSlot();
        App.Check(effectivePlan.Text.Contains("3")&&nextPlan.Visibility==Visibility.Visible&&draftPlan.Visibility==Visibility.Visible&&savePlanHost.IsEnabled,"pending disable keeps active schedule");
        SelectSlot(slot);App.Check(schedule.IsOn&&byDays&&planActions.Visibility==Visibility.Collapsed,"discard draft restores saved days");
        address.Text="https://other.invalid";PaintSlot();
        App.Check(!Reuse&&pairedControls.Visibility==Visibility.Collapsed&&sourceHoursCard.Visibility==Visibility.Collapsed,"different source needs pairing");
        var digest=new string('a',64);
        maintenance=new JsonObject{["active"]=true,["operation"]="instance_sync_send",["syncId"]="synthetic",["progressPercent"]=0,
            ["sync"]=new JsonObject{["peer"]=digest,["slot"]=1,["trigger"]="manual",["files"]=6,["bytes"]=28000000L,["plan"]=new JsonObject{["neededBytes"]=31700000000L}}};
        PaintActivity();App.Check(activityTitle.Text.Contains("<1%")&&!activityTitle.Text.Contains(SlotLabel(1,true))&&syncNumber.Text.Contains(SlotLabel(1,true))&&!syncNumber.Text.Contains(digest),"sender direction, tiny progress and masked remote slot");
        maintenance=new JsonObject();PaintActivity();
        JsonObject Mail(bool read)=>new(){["id"]=Guid.NewGuid().ToString(),["slot"]=1,["read"]=read,["reason"]="channel-source",["createdAt"]=12345L};
        StackPanel MailCard(int i)=>(StackPanel)((Border)inbox.Children[i]).Child;
        Button[] Actions()=>((ViewerWrap)MailCard(0).Children[1]).Children.OfType<Button>().ToArray();
        SetInbox(new JsonArray(Mail(true), Mail(false)));
        App.Check(Actions() is [{IsEnabled:true},{IsEnabled:true}],"mixed inbox actions");
        foreach (int i in new[]{1,2}) {
            var row=(Grid)MailCard(i).Children[0];
            App.Check(row.Children[1] is Button {Content:FontIcon { Glyph:"\uE74D" }},"message trash icon");
        }
        SetInbox(new JsonArray(Mail(false)));App.Check(Actions() is [{IsEnabled:true},{IsEnabled:false}],"unread only");
        SetInbox(new JsonArray(Mail(true)));App.Check(Actions() is [{IsEnabled:false},{IsEnabled:true}],"read only");
        SetInbox(new JsonArray());App.Check(Actions() is [{IsEnabled:false},{IsEnabled:false}],"empty inbox");
        App.Log("PASS native per-message trash and both bulk inbox actions for mixed/read/unread/empty states");
        App.Log("PASS native UTC and overnight hours, draft, stale, disable, direction, peer privacy and small progress");
        App.Log("PASS native pairing, manual, independent plan editing and cooldown controls");
    }
}

internal sealed partial class BackupPage
{
    internal async Task<Border> ShowLogsAsync(){
        var section=(StackPanel)tools.Content;
        var selector=(SelectorBar)section.Children[0];
        selector.SelectedItem=selector.Items[3];
        await RefreshAsync(CancellationToken.None);
        App.Check(tab==3&&logs.Children.Count>0,"backup log tab");
        return (Border)((ContentControl)section.Children[1]).Content;
    }
}

internal sealed partial class Viewer
{
    internal async Task WaitForMediaLayoutAsync(CancellationToken ct){
        if(life!=null)return;
        var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ready(object sender,RoutedEventArgs e)=>loaded.TrySetResult();
        Loaded+=Ready;
        try{await loaded.Task.WaitAsync(ct);}finally{Loaded-=Ready;}
        App.Check(life!=null,"viewer loaded before measuring controls");
    }
    internal void CheckFilm(int count,int selected){
        App.Check(files.Count==count&&files.All(f=>f.Output)&&index==selected,"outputs only");
        App.Check(count==1?carousel.Visibility==Visibility.Collapsed&&film.Children.Count==0:
            carousel.Parent==surface&&carousel.Visibility==Visibility.Visible&&film.Children.Count==count&&position.Text==$"{selected+1} / {count}","result carousel visibility and position");
        App.Check(film.Children.OfType<Button>().All(b=>b.Width==36&&b.Height==36),"square output thumbnails");
        App.Check((previous.Visibility==Visibility.Visible)==(selected>0)&&(next.Visibility==Visibility.Visible)==(selected<count-1),$"direction arrows {selected}/{count}: {previous.Visibility}, {next.Visibility}");
    }
}

internal sealed partial class DetailPage
{
    internal async Task TestDetailAsync(Border card){
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(9));
        while(current==null||preview.Child is not Viewer)await Task.Delay(30,timeout.Token);
        var copy=current.DeepClone().AsObject();
        var asset=ViewerMedia.Assets(copy).First();
        copy["prompt"]=string.Concat(Enumerable.Repeat("A long synthetic prompt. 合成的长提示词，用于检查图片和底部操作不会被挤出窗口。\n",140));
        copy["updatedAt"]=123;
        copy["inputImageIds"]=new JsonArray("qa-ref-1","qa-ref-2");
        copy["mediaUrlsById"]=new JsonObject{[asset.Id]=asset.Route,["qa-second"]=asset.Route,["qa-ref-1"]=asset.Route,["qa-ref-2"]=asset.Route};
        copy["params"]=new JsonObject{["size"]="auto",["quality"]="high",["moderation"]="auto",["output_format"]="png",["n"]=2};
        copy["actualParamsByImage"]=new JsonObject{[asset.Id]=new JsonObject{["size"]="2480x3312"},["qa-second"]=new JsonObject{["size"]="1536x1024"}};
        copy["imageBytesById"]=new JsonObject{[asset.Id]=1024,["qa-second"]=2048};
        Render(copy,new JsonArray());
        card.UpdateLayout();await ((Viewer)preview.Child).WaitForMediaLayoutAsync(timeout.Token);
        var width=card.Width;var height=card.Height;
        try {
            foreach(int w in new[]{1304,560,1920,1304}) {
                card.Width=Math.Min(896,w-32);card.Height=w==560?580:700;
                card.UpdateLayout();await Task.Delay(60,timeout.Token);card.UpdateLayout();
                double Y(FrameworkElement e)=>e.TransformToVisual(card).TransformPoint(default).Y;
                var sample=$"detail {w} preview={preview.ActualWidth}x{preview.ActualHeight} info={inspector.ViewportHeight}/{inspector.ExtentHeight} actions y={Y(actions)}";
                App.Log(sample);
                App.Check(wide==(w!=560)&&preview.ActualHeight>180&&inspector.ScrollableHeight>200&&inspector.ViewportHeight>70,sample);
                App.Check(actions.Children.Count==6&&actions.ColumnDefinitions.Count==2&&actions.RowDefinitions.Count==3&&(!wide||Math.Abs(preview.ActualWidth-side.ActualWidth)<2),"detail split and command grid: "+sample);
                ((Viewer)preview.Child).CheckFilm(1,0);
                App.Check(!Step(1)&&selectedId==asset.Id,"references cannot replace outputs");
                App.Check(data.Children[1]==referenceSection&&referenceSection.Visibility==Visibility.Visible&&referenceSection.Children[1] is ViewerWrap refs&&refs.Children.Count==2&&refs.Children.OfType<Button>().All(b=>b.ActualWidth==64&&b.ActualHeight==64),"two separate reference images");
                var cells=parameterGrid.Children.OfType<Border>().ToArray();
                App.Check(cells.Take(5).Select(c=>(string)c.Tag).SequenceEqual(new[]{"size","quality","output_format","moderation","n"})&&cells.All(c=>Math.Abs(c.ActualWidth*2+8-parameterGrid.ActualWidth)<3&&c.ActualHeight>=44),"two-column parameter cards: "+sample);
                App.Check(Y(actions)+34<=card.ActualHeight&&actions.ActualWidth>100&&inspector.ExtentWidth<=inspector.ViewportWidth+1,"actions in bounds: "+sample);
                double y=Y(preview),a=Y(actions);
                inspector.ChangeView(null,140,null,true);card.UpdateLayout();
                App.Check(Math.Abs(y-Y(preview))<1&&Math.Abs(a-Y(actions))<1,"inspector must not move media or actions");
            }
            copy=copy.DeepClone().AsObject();copy["outputImages"]=new JsonArray(asset.Id,"qa-second");copy["updatedAt"]=124;
            Render(copy,new JsonArray());card.UpdateLayout();await ((Viewer)preview.Child).WaitForMediaLayoutAsync(timeout.Token);card.UpdateLayout();
            string ActualSize(){
                var cell=(StackPanel)((Border)parameterGrid.Children[0]).Child;
                var values=(ViewerWrap)cell.Children[1];
                return ((TextBlock)values.Children.OfType<Border>().Single().Child).Text;
            }
            var view=(Viewer)preview.Child;view.CheckFilm(2,0);
            App.Check(ActualSize()=="2480x3312"&&Step(1)&&selectedId=="qa-second"&&ActualSize()=="1536x1024","per-image API parameters");
            view.CheckFilm(2,1);
            App.Check(!Step(1)&&Step(-1)&&selectedId==asset.Id&&ActualSize()=="2480x3312","result-only media arrows");
            var privacy=ViewerPrivacy.For(app);privacy.Toggle(id);view.RefreshPrivacy();
            App.Check(referencesHidden&&((ViewerWrap)referenceSection.Children[1]).Children.OfType<Button>().All(b=>((Grid)b.Content).Children.OfType<Image>().All(img=>img.Source==null)),"hidden reference thumbnails");
            privacy.Toggle(id);view.RefreshPrivacy();
            App.Check(!referencesHidden,"restore references");
            var video=new JsonObject{["taskType"]="video"};ShowParameters(video);
            App.Check(parameterGrid.Children.OfType<Border>().Select(b=>b.Tag as string).SequenceEqual(new[]{"type","aspect_ratio","resolution","duration"}),"video parameters");
            ShowParameters(copy);
            App.Log("PASS native reference grid, result-only carousel, per-image parameters, video fields and hidden previews");
            var failed=copy.DeepClone().AsObject();failed["outputImages"]=new JsonArray();failed["status"]="error";
            failed["serverStatus"]="failed";failed["error"]="生成失败，请联系管理员";
            Render(failed,new JsonArray());card.UpdateLayout();
            var repaired=failed.DeepClone().AsObject();repaired["error"]="HTTP 429 · rate_limit_exceeded";
            Render(repaired,new JsonArray());card.UpdateLayout();
            var notice=(StackPanel)((Border)notices.Children.Last()).Child;
            App.Check(notices.Visibility==Visibility.Visible&&notice.Children[0] is TextBlock diagnostic&&diagnostic.Text==repaired.Str("error")&&
                diagnostic.IsTextSelectionEnabled&&referenceSection.Children[1] is ViewerWrap inputs&&inputs.Children.Count==2&&preview.Child is not Viewer,
                "failure code backfilled with unchanged timestamp and references only");
            App.Log("PASS native failed sync detail: updated code without timestamp change, no output, two references");
            App.Log("PASS centered viewport detail zh");
        } finally {card.Width=width;card.Height=height;card.UpdateLayout();}
    }
}

internal sealed partial class Studio
{
    private string firstRecovery="";
    private async Task CheckViewportAsync(string route){
        var body=ActiveHost;
        var viewer=route=="home"?gallery!.TestViewport:body.Child is PreferencesCard prefs?prefs.Preferences:body.Child is UserControl control?(ScrollViewer)control.Content:(ScrollViewer)body.Child;
        var content=(FrameworkElement)((Grid)viewer.Content).Children.Single();
        var targets=new List<FrameworkElement>();
        if(route is "announcements" or "backup"){
            var stack=(StackPanel)content;
            targets.Add((TextBlock)stack.Children[1]); // heading lives in the fixed bar
            var section=(StackPanel)stack.Children.Last();
            if(body.Child is BackupPage backup){
                targets.Add((Border)section.Children[0]);
                targets.Add(await backup.ShowLogsAsync());
            }else{
                var list=(StackPanel)section.Children.Last();
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while(list.Children.Count==0)await Task.Delay(20,limit.Token);
                targets.Add((Border)list.Children[0]);
            }
        }
        // Measure/Arrange alone can leave the attached hidden tree at its last window size.
        // Flush a real resize and include ScrollViewer's translation, not just ActualOffset.
        double original=body.Width;
        try{
            foreach(int width in new[]{1304,560,1920,1304}){
                body.Width=width;body.UpdateLayout();
                double viewport=viewer.ViewportWidth;
                double expected=Math.Min(content.MaxWidth,viewport-content.Margin.Left-content.Margin.Right);
                double Left(FrameworkElement target)=>target.TransformToVisual(body).TransformPoint(default).X;
                double left=Left(content),right=body.ActualWidth-left-content.ActualWidth;
                string sample=$"{route} body={body.ActualWidth} viewport={viewport} extent={viewer.ExtentWidth} left={left} width={content.ActualWidth} right={right}";
                App.Log("Layout "+sample);
                App.Check(!AppWindow.IsVisible&&Math.Abs(body.ActualWidth-width)<=1&&expected>0&&Math.Abs(viewer.ExtentWidth-viewport)<=1,"viewport: "+sample);
                if(route!="home")App.Check(Math.Abs(viewer.ActualWidth-width)<=1,"page width: "+sample);
                App.Check(left>=0&&right>=0&&Math.Abs(left-right)<=2&&Math.Abs(content.ActualWidth-expected)<=2,"centered content: "+sample);
                foreach(var target in targets){
                    // TextBlock reports the rendered text width, not the full layout slot.
                    double x=Left(target),w=target.ActualWidth;
                    string label=$"{target.GetType().Name} left={x} width={w}";
                    App.Log("  "+label);
                    App.Check(Math.Abs(x-left)<=2&&w>0&&x+w<=left+expected+2,$"misaligned {label}: {sample}");
                    if(target is Border)App.Check(Math.Abs(w-expected)<=2,"card width: "+sample);
                }
            }
        }finally{body.Width=original;body.UpdateLayout();}
        App.Log("PASS centered viewport "+route+" "+(Localize.English?"en":"zh"));
    }
    public async Task RelaunchAsync(){
        App.Check(!autoApply&&autoCheck,"legacy update settings must be notify-only on upgrade");
        service.Start("boot-tray");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while(page!="login")await Task.Delay(60,limit.Token);
        App.Check(!IsAdmin&&Api.Session==""&&connected&&!WebEnabled&&!AppWindow.IsVisible,"second process requires manual login");
        App.Log("PASS authenticated exit -> new desktop process shows login; R1 tray preference ignored");
        Closed+=(_,_)=>App.Log("PASS clean shutdown");await Run(ExitAsync);
    }
    private async Task ExerciseRecoveryAsync(string pass){
        var settings=await ReadConfigAsync();
        App.Check(settings.Flag("hasRecovery")&&settings.Flag("protectedSecret")&&!settings.Flag("locked"),"secure first launch");
        App.Check(actions.Children.OfType<Button>().Any(x=>x.Tag as string=="signout"),"top signout button");
        Navigate("recovery");
        foreach(bool english in new[]{false,true}){
            Localize.English=english;
            var locked=(JsonObject)settings.DeepClone();locked["locked"]=true;
            foreach(var view in new[]{BuildRecoveryView(settings),BuildRecoveryView(settings,true),BuildRecoveryView(locked),new SetupForm(this,locked,default).Build()}){
                foreach(int width in new[]{540,1250}){view.Measure(new Windows.Foundation.Size(width,710));view.Arrange(new Windows.Foundation.Rect(0,0,width,710));}
            }
        }
        Localize.English=false;
        var phrase=Guid.NewGuid().ToString("N");
        var backup=await ExportRecoveryAsync(new{revision=settings.Str("revision"),currentPassword=pass,passphrase=phrase});
        var path=Path.Combine(Directory.GetParent(Service.Home)!.FullName,"synthetic.pictelier-key");
        WriteRecoveryFile(path,backup);
        App.Check(SetupForm.ReadTestBackup(path)==backup&&!backup.Contains(phrase)&&!backup.Contains(pass),"encrypted file round trip");
        bool refused=false;try{WriteRecoveryFile(path,backup);}catch(IOException){refused=true;}
        App.Check(refused,"do not overwrite exported file");
        Navigate("home");App.Log("PASS recovery modes, locked setup, native encrypted export/import and visible signout");
    }
    // No network, timers, real tray or installer here. The separate console fixture drives the actual helper.
    private void ExerciseUpdatePolicy(){
        App.Check(autoCheck&&!autoApply&&!previews&&page=="home"&&!AppWindow.IsVisible&&IsAdmin,"update defaults");
        var revision=WindowsBuild.Revision+1;
        var stable=new WindowsRelease($"v{WindowsBuild.Core}-win.{revision}",WindowsBuild.Core,revision,false,"",123,new string('0',64),new Uri("https://example.invalid/fixture"),true);
        available=stable;hiddenSince=Environment.TickCount64-310000;
        App.Check(!CanInstall(true),"no automatic install by default");
        autoApply=true;
        App.Check(CanInstall(true),"eligible tray revision");
        hiddenSince=Environment.TickCount64-1000;App.Check(!CanInstall(true),"recently hidden");hiddenSince-=310000;
        foreach(var other in new[]{stable with{Preview=true},stable with{Immutable=false},stable with{Core="9.9.9.9"}}){
            available=other;App.Check(!CanInstall(true),"release ineligible for unattended use");
        }
        available=stable;failedTag=stable.Tag;App.Check(!CanInstall(true),"no automatic retry after failure");failedTag="";
        dialogOpen=true;App.Check(!CanInstall(true),"dialog blocks unattended use");dialogOpen=false;
        Prefs["persistInputOnRestart"]=false;App.Check(!CanInstall(true),"volatile input blocks unattended use");
        Navigate("updates");App.Check(!CanInstall(false),"volatile input blocks manual installation");
        Prefs["persistInputOnRestart"]=true;App.Check(CanInstall(false)&&!CanInstall(true),"manual installation on updates page");
        autoApply=false;hiddenSince=0;available=null;Navigate("home");
        App.Log("PASS update opt-in, 5 minute idle gate, release eligibility, failed tag, dialog and draft protection");
    }
    private async Task ExerciseTaskAsync(byte[] png,TcpListener mock,bool finish=false){
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint=$"http://127.0.0.1:{((IPEndPoint)mock.LocalEndpoint).Port}/v1";
        async Task Serve(){
            using var socket=await mock.AcceptTcpClientAsync(limit.Token);
            using var stream=socket.GetStream();using var reader=new StreamReader(stream,System.Text.Encoding.ASCII);
            var line=await reader.ReadLineAsync(limit.Token);App.Check(line!=null&&line.StartsWith("POST /v1/images/generations "),"provider method");
            int n=0;
            while(await reader.ReadLineAsync(limit.Token) is {Length:>0} header)if(header.StartsWith("content-length:",StringComparison.OrdinalIgnoreCase))n=int.Parse(header[15..]);
            App.Check(n>0&&n<65536,"provider body size");var chars=new char[n];await reader.ReadBlockAsync(chars,limit.Token);
            App.Check(new string(chars).Contains("synthetic-pictelier-test"),"provider prompt");
            started.TrySetResult();await release.Task.WaitAsync(limit.Token);
            var body=System.Text.Json.JsonSerializer.Serialize(new{data=new[]{new{b64_json=Convert.ToBase64String(png)}}});
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"),limit.Token);
        }
        if(!finish){
            var draft=new ProviderDraft(null,false,true);draft.Select(ProviderMode.All[0]);draft.ChangeAddress(endpoint);
            var node=draft.Payload();node["apiKey"]=Guid.NewGuid().ToString("N");node["timeoutSeconds"]=22;
            App.Check(node.Str("baseUrl")==endpoint,"loopback mock address");
            await Api.PostAsync("/api/admin/provider-profiles",node);App.Log("PASS native provider saved");
        }else await Api.PutAsync("/api/admin/distribution",new{enabled=true,maxConcurrentTasks=1});
        var reply=Serve();await composer!.ExerciseSubmitAsync(endpoint);await started.Task.WaitAsync(limit.Token);
        if(finish)await composer.ExerciseSubmitAsync(endpoint);
        int questions=0;
        Task<bool> Answer(ContentDialog question,bool accept){
            questions++;
            App.Check(question.DefaultButton==ContentDialogButton.Close&&question.CloseButtonText=="取消"&&question.PrimaryButtonText=="任务完成后退出","safe exit choices");
            App.Check(question.Content is TextBlock label&&label.Text.Contains($"运行中 1 项，排队中 {(finish?1:0)} 项")&&!label.Text.Contains("synthetic-pictelier-test"),"live queue count, no task contents: "+(question.Content as TextBlock)?.Text);
            return Task.FromResult(accept);
        }
        if(!finish){
            await ExitWhenIdleAsync(question=>Answer(question,false));
            App.Check(questions==1&&!done&&!exitRequested&&pendingExit==null&&desktopSurface.IsEnabled&&(await ReadConfigAsync()).Flag("running"),"decline retains running service");
            App.Log("PASS running task: native exit dialog defaults to Cancel, cancel retains service");
        }
        var waiting=ExitWhenIdleAsync(question=>Answer(question,true));
        while(cancelExit==null){if(waiting.IsCompleted){await waiting;throw new InvalidOperationException("missing wait");}await Task.Delay(30,limit.Token);}
        App.Check(exitRequested&&!desktopSurface.IsEnabled&&!UpdateAllowed&&cancelExit.IsEnabled&&(string)cancelExit.Content=="取消退出","cancellable busy indicator");
        await ExitWhenIdleAsync(question=>Answer(question,true));
        await Task.Delay(2250,limit.Token); // Keep the worker busy through a full retry.
        while(cancelExit?.IsEnabled==false)await Task.Delay(30,limit.Token);
        App.Check(questions==(finish?1:2)&&!waiting.IsCompleted&&pendingExit!=null,"busy retry never asks twice");
        if(finish){
            release.SetResult();await reply;await Serve();
            App.Log("PASS live queue: 1 running + 1 queued, confirmed once, both model requests completed");
            await waiting.WaitAsync(limit.Token);return;
        }
        pendingExit!.Cancel();await waiting;
        App.Check(pendingExit==null&&!done&&!exitRequested&&cancelExit==null&&desktopSurface.IsEnabled&&(await ReadConfigAsync()).Flag("running"),"revoke waiting");
        App.Log("PASS waiting can be revoked after a busy retry, no duplicate prompt, same service");
        release.SetResult();await reply;
        string id=(await Api.GetAsync("/api/tasks")).Arr("items").Single().Str("id");App.Check(Guid.TryParse(id,out _),"task id");
        JsonObject task;
        while(true){
            task=(await Api.GetAsync(ViewerMedia.TaskRoute(id),limit.Token)).Obj("task");
            if(task.Str("status") is "succeeded" or "done")break;
            App.Check(task.Str("status") is not ("failed" or "error"),"task failed");await Task.Delay(200,limit.Token);
        }
        var result=ViewerMedia.Assets(task).Single(x=>x.Output);var bytes=await Api.BytesAsync(result.Route);
        App.Check((await EditorPixels.DecodeAsync(bytes)).Width==120,"result PNG");
        var path=Path.Combine(Service.Home,"download.png");await Api.DownloadAsync(result.Route,path);App.Check(File.ReadAllBytes(path).SequenceEqual(bytes),"download");
        var updated=await Api.PatchAsync(ViewerMedia.TaskRoute(id),new{isFavorite=true});App.Check(updated.Obj("task").Flag("isFavorite"),"favorite");
        await gallery!.CheckCardsAsync(body,composer,task);
        var original=body.Child;var before=gallery.TestViewport.VerticalOffset;
        ShowDetail(id);App.Check(ActiveHost.Child is DetailPage&&stack.Count==1&&body.Child==original&&!workspaceLayer.IsEnabled,"detail over workspace");
        var detail=(DetailPage)ActiveHost.Child;
        await detail.TestDetailAsync(stack[^1].Card);
        Viewer.Open(this,task);Dismiss();App.Check(overlay.Child is Viewer&&ActiveHost.Child==detail,"viewer owns top layer");
        CloseEditor();App.Check(page=="detail"&&ActiveHost.Child==detail,"return to detail");
        Dismiss();App.Check(page=="home"&&stack.Count==0&&workspaceLayer.IsEnabled&&body.Child==original&&Math.Abs(gallery.TestViewport.VerticalOffset-before)<=1,"restore gallery and scroll");
        App.Log("PASS nested media, long prompt, gallery identity and scroll retention");
        Navigate("home");await composer.CheckEditAsync(task);await composer.ReuseAsync(task);await composer.AddReferenceAsync(bytes,"synthetic.png");await composer.FlushDraftAsync();
        App.Log("PASS native composer -> local synthetic provider -> gallery, detail, favorite, download, reuse, reference and draft");
    }
    private async Task FormAsync(int port,string pass,bool web){
        page="portable";App.Log("Read public config");var view=await ReadConfigAsync();App.Log("Config received");var form=new SetupForm(this,view,CancellationToken.None);
        await form.SmokeAsync(port,pass,web);
        if(view.Flag("first"))firstRecovery=form.TestOnlyCode;
        App.Check(WebEnabled==web&&connected&&config.Num("APP_PORT")==port,"settings apply");
        App.Check(Title=="绘坊隔离验收 · Windows "+WindowsBuild.Display,"title preserves custom name and version on restart");
        App.Log("PASS configured window title: "+Title);
        App.Log(web?"PASS private settings RPC: web on, custom API prefix":"PASS desktop only: web off, named pipe");
    }
    public async Task SmokeAsync(){
        App.Log("Hidden WinUI window created");
        App.Check(logo.NavigateUri.AbsoluteUri=="https://github.com/EttijBaqaee/Pictelier-Windows"&&logo.Content is StackPanel brand&&brand.Children[0] is Image&&brand.Children[1] is TextBlock,"logo GitHub hyperlink");
        App.Log("PASS native icon and title share the Windows GitHub hyperlink (offline)");
        App.Check(Title=="Pictelier 绘坊 · Windows "+WindowsBuild.Display&&File.ReadAllText(Path.Combine(Service.Core,"portable","windows-version.txt")).Trim()==WindowsBuild.Tag,"title and release tag");
        App.Log("PASS initial window title: "+Title);
        await WindowsFeedTests.RunAsync();App.Log("PASS offline GitHub release selection, download, integrity and cancellation");
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
        var pass=Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        service.Start("boot-tray");App.Log("Manager started");await FormAsync(port,pass,false);
        App.Check(page=="login"&&!IsAdmin,"initial admin login screen");
        await CheckViewportAsync("login");
        var icon1=(Microsoft.UI.Xaml.Shapes.Path)CardStyle.Icon(CardStyle.Mark.Star,16,0).Child;
        var icon2=(Microsoft.UI.Xaml.Shapes.Path)CardStyle.Icon(CardStyle.Mark.Star,16,0).Child;
        App.Check(icon1.Data!=null&&icon2.Data!=null&&icon1.Data!=icon2.Data,"independent card icon geometry");
        await AdminLoginAsync(pass);
        if(IsAdmin&&work==null){_ = new Gallery(this); _ = new Composer(this);throw new InvalidOperationException("home did not attach: "+toast.Message);}
        App.Check(IsAdmin&&page=="home"&&work!=null,"native sign-in: "+toast.Message);
        var sessionFile=Path.Combine(Service.ConfigDir,"desktop-session.bin");
        App.Check(!File.Exists(sessionFile),"no persisted desktop session");
        var initial=Auth.Str("cacheIdentity");await ExerciseRecoveryAsync(pass);
        App.Check(IsAdmin&&Auth.Str("cacheIdentity")==initial,"active process session");
        await VerifyPasswordAsync(pass,CancellationToken.None);await Api.GetAsync("/api/admin/data/media-stats");
        App.Log("PASS admin login, memory-only session, administrator recheck, pipe media stats");
        foreach(bool english in new[]{false,true}){
            // Mirror the language switch in PreferencesView: pages own localized captions.
            Localize.English=english;DropWorkspace();Navigate("home");
            var original=body.Child;
            Navigate("settings");var settings=ActiveHost.Child;Navigate("distribution");var distribution=ActiveHost.Child;Navigate("events");
            App.Check(stack.Count==3&&stack[0].Layer.Visibility==Visibility.Collapsed&&!workspaceLayer.IsHitTestVisible,"nested sheet stack");
            Back();App.Check(ActiveHost.Child==distribution,"return to distribution");
            Dismiss();App.Check(ActiveHost.Child==settings,"return to settings");
            Dismiss();App.Check(page=="home"&&body.Child==original&&workspaceLayer.IsHitTestVisible,"preserve workspace");
            App.Log("PASS nested cards and background input gate");
            foreach(var route in new[]{"settings","updates","providers","distribution","events","reminderAdmin","backup","sync","announcements","help","account","home"}){
                App.Log("Measure "+route);Navigate(route);shell.UpdateLayout();
                App.Check(page==route&&ActiveHost.Child!=null&&body.Child==original,"load "+route+": "+toast.Message);
                if(route!="home"){
                    var sheet=stack.Single();var card=sheet.Card;var point=card.TransformToVisual(sheet.Layer).TransformPoint(default);
                    App.Check(card.ActualHeight>0&&card.ActualHeight<=shell.ActualHeight*.96+1&&card.ActualWidth<shell.ActualWidth&&
                        Math.Abs(2*point.X+card.ActualWidth-sheet.Layer.ActualWidth)<3&&Math.Abs(2*point.Y+card.ActualHeight-sheet.Layer.ActualHeight)<3,
                         $"centered sheet {route}: {card.ActualWidth} x {card.ActualHeight}, offsets {point.X},{point.Y} in {sheet.Layer.ActualWidth} x {sheet.Layer.ActualHeight}");
                    if(route=="settings"){
                        App.Check(Math.Abs(card.ActualWidth-Math.Min(512,sheet.Layer.ActualWidth-32))<=1&&Math.Abs(card.ActualHeight-sheet.Layer.ActualHeight*.85)<=1,"settings size");
                        if(ActiveHost.Child is not PreferencesCard prefs)throw new InvalidOperationException("settings card missing");
                        var first=prefs.Pages.Children[0];
                        foreach(int i in new[]{1,2,3,0}){
                            prefs.Tabs.SelectedIndex=i;shell.UpdateLayout();
                            App.Check(prefs.Pages.Children.Single(c=>c.Visibility==Visibility.Visible)==prefs.Pages.Children[i],"selected settings tab");
                        }
                        App.Check(prefs.Pages.Children.Count==4&&prefs.Pages.Children[0]==first,"cache settings pages");
                        App.Log("PASS settings dimensions and four retained tabs");
                    }
                }
                foreach (int width in new[]{560,1250}){
                    FitHeader(width);header.Measure(new Windows.Foundation.Size(width,110));
                    App.Check(header.DesiredSize.Width<=width,"header overflow");
                    ActiveHost.Measure(new Windows.Foundation.Size(width,710));ActiveHost.Arrange(new Windows.Foundation.Rect(0,0,width,710));
                }
                if(route=="sync")new SyncPage(this).CheckReceiverControls();
                if(route is "settings" or "updates" or "backup" or "sync" or "announcements" or "help" or "account" or "home")await CheckViewportAsync(route);
                if(route!="home")Dismiss();
                await Task.Yield();
            }
            gallery!.CheckCodes();App.Log("PASS gallery code toggle off/on/off, tooltip, automation name and query "+(english?"en":"zh"));
            App.Log("PASS native page construction and layout (560/1250) "+(english?"en":"zh"));
        }
        Localize.English=false;DropWorkspace();Navigate("home");gallery!.CheckCodes();
        var raster=new EditorPixels(120,80);var dot=new EditorMark(EditorTool.Pen,new(26,26),new(26,26),28,0xff3355ff);
        var text=new EditorMark(EditorTool.Text,new(51,2),new(119,46),1,0xff222222){Text="绘坊",FontSize=18};
        var doc=new EditorDocument(120,80,Matrix3x2.Identity,null,[dot,text]);EditorRenderer.Render(raster,doc);
        int center=(26*120+26)*4+3;App.Check(raster.Bytes[center]>200,"paint");
        var png=await raster.PngAsync();var restored=await EditorPixels.DecodeAsync(png);
        EditorRenderer.Render(raster,doc,dot with{Tool=EditorTool.Erase,Width=10});App.Check(raster.Bytes[center]==0,"erase");
        var rotated=doc.Rotate(true).Flip(true).Crop(new(2,4,65,102));var bg=EditorRenderer.Background(restored,rotated,65,102);
        App.Check(bg.Width==65&&bg.Height==102&&bg.Bytes.Any(b=>b!=0),"rotate flip crop");
        restored.PrepareLayer("mask");var mask=await restored.PngAsync();var reopened=await raster.DecodeLayerAsync(mask,"mask");
        App.Check(reopened.Bytes[center]>200&&reopened.Bytes[3]==0,"mask polarity");
        App.Check((await ImageEditor.PreviewAsync(png,mask,"mask")).Length>60,"mask preview");
        foreach(var mode in new[]{"edit","mask","markup"}){_=ImageEditor.EditAsync(this,png,mode);App.Check(overlay.Child is ImageEditor,"editor");CloseEditor();}
        App.Log("PASS native WIC PNG, GDI+ text, pen/erase, rotate/flip/crop, mask, 3 editor views");
        using var mock=new TcpListener(IPAddress.Loopback,0);mock.Start();
        App.Check(((IPEndPoint)mock.LocalEndpoint).Port!=8787,"isolated mock port");
        await ExerciseTaskAsync(png,mock);
        await GalleryBenchAsync();
        ExerciseUpdatePolicy();
        await FormAsync(port,pass,true);App.Check(IsAdmin&&Auth.Str("cacheIdentity")==initial,"session after switch");
        await Api.PutAsync("/api/admin/distribution",new{enabled=true});var created=await Api.PostAsync("/api/admin/usage-codes",new{name="test"});
        await new UsageEvents(this).ExerciseAsync();
        var jar=new CookieContainer();using var web=new HttpClient(new HttpClientHandler{CookieContainer=jar,UseProxy=false,AllowAutoRedirect=false});
        var uri=new Uri($"http://127.0.0.1:{port}/qa/api/auth/code/login");
        using var result=await web.PostAsJsonAsync(uri,new{code=created.Str("code")});result.EnsureSuccessStatusCode();
        var user=jar.GetCookies(uri)[$"pictelier_{port}"]!.Value;
        var draftRoot=LocalDir;await LogoutAsync();
        App.Check(!IsAdmin&&page=="login"&&Api.Session==""&&WebEnabled,"signout returns to login with Web still running");
        Navigate("recovery");App.Check(page=="recovery"&&!IsAdmin,"public native recovery page");Navigate("login");
        Api.Session=user;await RefreshAuthAsync();Navigate("home");
        App.Check(!IsAdmin&&page=="login"&&Api.Session==""&&!File.Exists(sessionFile),"reject non-admin session");
        using var still=await web.GetAsync(new Uri(uri,"../status"));App.Check((await still.Content.ReadFromJsonAsync<JsonObject>()).Str("role")=="user","retain web login");
        await AdminLoginAsync(pass);App.Check(LocalDir==draftRoot,"draft folder independent from login token");
        await FormAsync(port,pass,false);App.Check(IsAdmin&&!AppWindow.IsVisible,"private desktop mode");
        await LogoutAsync();App.Check(!IsAdmin,"logout");
        Navigate("updates");App.Check(page=="login"&&!UpdateAllowed,"no updater without administrator login");
        App.Log("PASS desktop rejects Web user session, standalone Web usage code not revoked, admin re-login, logout");
        Navigate("recovery");var lockedState=await ReadConfigAsync();
        var replacement=Convert.ToHexString(RandomNumberGenerator.GetBytes(28));
        await ApplyRecoveryAsync("resetAdmin",new{revision=lockedState.Str("revision"),code=firstRecovery,password=replacement,newCode=RecoveryCodes.Create()});
        firstRecovery="";App.Check(page=="login"&&!IsAdmin&&Api.Session==""&&connected&&!WebEnabled,"manual login after recovery");
        await AdminLoginAsync(replacement);App.Check(IsAdmin&&!File.Exists(sessionFile),"fresh login before restart");
        App.Log("PASS native recovery -> sign-in required -> new password accepted with Web off");
        File.WriteAllText(UpdatePrefs,new JsonObject{["check"]=true,["tray"]=true,["build"]="v0.3.66.28-win.1"}.ToJsonString());
        File.WriteAllText(Path.Combine(Service.Home,".relaunch"),"synthetic");
        Closed+=(_,_)=>App.Log("PASS first process shutdown");await ExerciseTaskAsync(png,mock,true);
    }
}
