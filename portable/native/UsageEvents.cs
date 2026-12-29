using System.Globalization;

namespace Pictelier;

internal sealed partial class UsageEvents : UserControl
{
    private const string Route = "/api/admin/usage-codes";
    private static readonly TimeSpan Beijing = TimeSpan.FromHours(8);
    private static readonly string[] Periods = ["today", "yesterday", "last7days", "last30days", "custom"];
    private static readonly string[] Buckets = ["month", "day", "hour", "30m", "15m", "5m"];
    private static readonly (string Key,string Zh,string En)[] Categories = [
        ("create","创建使用码","Created"),("generate","生成","Generation"),("delete","删除","Deletion"),
        ("backup","备份","Backup"),("api_access_change","管理员调整 API","API access"),
        ("quota_increase","管理员加额","Quota added"),("quota_decrease","额度扣减","Quota deducted"),
        ("export","导出","Export"),("distribution_change","分发设置","Distribution"),
        ("rename","重命名","Rename"),("enable_disable","启用与禁用","Enabled / disabled")];
    private static string T(string zh,string en) => Localize.English ? en : zh;
    private static ComboBox Select(string title, string[] items, int index=0) => new()
        {Header=title, ItemsSource=items, SelectedIndex=index, MinWidth=122, HorizontalAlignment=HorizontalAlignment.Stretch};
    private readonly Studio app;
    private readonly ComboBox codes = new(){HorizontalAlignment=HorizontalAlignment.Stretch,IsTextSearchEnabled=true},
        time = Select(T("时间范围","Date range"),[T("今天","Today"),T("昨天","Yesterday"),T("近 7 天","7 days"),T("近 30 天","30 days"),T("自定义","Custom")]),
        bucket = Select(T("分组","Group by"),[T("月","Month"),T("日","Day"),T("小时","Hour"),"30 min","15 min","5 min"],2),
        size = Select(T("每页条数","Page size"),["20","50","100"],1);
    private readonly TextBox task = new(){PlaceholderText=T("按任务号查询（可选）","Task ID (optional)"),MaxLength=256};
    private readonly CalendarDatePicker start = new(){Header=T("开始日期","Start date"),Date=DateTimeOffset.UtcNow.ToOffset(Beijing)},
        end = new(){Header=T("结束日期","End date"),Date=DateTimeOffset.UtcNow.ToOffset(Beijing)};
    private readonly TimePicker startTime = new(){ClockIdentifier="24HourClock",Time=TimeSpan.Zero},
        endTime = new(){ClockIdentifier="24HourClock",Time=new TimeSpan(23,59,0)};
    private readonly List<CheckBox> checks=[];
    private readonly StackPanel results=Ui.Stack();
    private readonly TextBlock status=Ui.Text("",13,false,true);
    private CancellationTokenSource? active;
    private string SelectedId => (codes.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    public UsageEvents(Studio app)
    {
        this.app=app;
        if(!app.IsAdmin){Content=Ui.Text("仅管理员可使用此功能。");return;}
        var custom=Ui.Stack(new ViewerWrap(start,startTime),new ViewerWrap(end,endTime));
        custom.Visibility=Visibility.Collapsed;
        time.SelectionChanged+=(_,_)=>custom.Visibility=time.SelectedIndex==4 ? Visibility.Visible : Visibility.Collapsed;
        var list=new ViewerWrap();
        foreach(var (key,zh,en) in Categories){
            var item=new CheckBox{Content=T(zh,en),Tag=key};checks.Add(item);list.Children.Add(item);
        }
        var types=new Expander{Header=T("事件类别 · 可多选，留空显示全部","Event types · select any, leave blank for all"),
            Content=list,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        var options=Ui.Stack(Ui.Field(T("使用码备注","Code name"),codes),new ViewerWrap(time,bucket,size),custom,types,task,
            new ViewerWrap(Ui.Button(T("查询","Search"),()=>Request(),true,"\uE721"),Ui.Button(T("重置","Reset"),()=>{
                task.Text="";time.SelectedIndex=0;bucket.SelectedIndex=2;size.SelectedIndex=1;
                foreach(var box in checks)box.IsChecked=false;Request();
            }),Ui.Button(T("刷新使用码","Reload codes"),()=>Request(true)),Ui.Button(T("返回分发管理","Back to distribution"),()=>app.Navigate("distribution"))));
        Content=Ui.Page(T("使用流水","Usage history"),T("按北京时间统计。汇总覆盖所有匹配记录，分组仅统计当前页。","China time (UTC+8). Totals include all matches; groups reflect this page only."),Ui.Stack(Ui.Card(options),status,results),920);
        Loaded+=(_,_)=>Request(true);
        Unloaded+=(_,_)=>active?.Cancel();
    }

    private static string DateValue(DateTimeOffset? value,TimeSpan clock,bool last)
    {
        if(value is not DateTimeOffset d)throw new ArgumentException(T("请选择起止日期。","Select both dates."));
        var date=new DateTimeOffset(d.Year,d.Month,d.Day,clock.Hours,clock.Minutes,0,Beijing);
        return date.AddMinutes(last?1:0).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    }

    private string Query()
    {
        string id=SelectedId;
        if(id.Length==0)throw new ArgumentException(T("请先选择使用码。","Choose a code."));
        var terms=new List<string>{"timePreset="+Periods[time.SelectedIndex],"bucket="+Buckets[bucket.SelectedIndex],"pageSize="+size.SelectedItem};
        if(time.SelectedIndex==4){
            string a=DateValue(start.Date,startTime.Time,false),b=DateValue(end.Date,endTime.Time,true);
            if(string.CompareOrdinal(a,b)>=0)throw new ArgumentException(T("结束时间不得早于开始。","Check the start and end times."));
            terms.Add("startAt="+Uri.EscapeDataString(a));terms.Add("endAt="+Uri.EscapeDataString(b));
        }
        foreach(var item in checks.Where(x=>x.IsChecked==true))terms.Add("eventCategory="+item.Tag);
        if(task.Text.Trim() is {Length:>0} text)terms.Add("taskId="+Uri.EscapeDataString(text));
        return Route+"/"+Uri.EscapeDataString(id)+"/events?"+string.Join("&",terms);
    }

    private void Request(bool reload=false,string? query=null,int page=1) => _=app.Run(()=>LoadAsync(reload,query,page));

    private async Task LoadAsync(bool reload,string? query,int page)
    {
        if(!app.IsAdmin)return;
        active?.Cancel();using var run=active=new CancellationTokenSource();var ct=run.Token;
        results.Children.Clear();status.Text=T("正在读取流水…","Loading history…");
        try{
            if(reload){
                string old=SelectedId;
                var response=await app.Api.GetAsync(Route,ct);ct.ThrowIfCancellationRequested();
                codes.Items.Clear();int selected=0;
                foreach(var code in response.Arr("items")){
                    string id=code.Str("id");if(id.Length==0)continue;
                    if(id==old)selected=codes.Items.Count;
                    codes.Items.Add(new ComboBoxItem{Content=code.Str("name")+"  ·  "+id[..Math.Min(8,id.Length)],Tag=id});
                }
                if(codes.Items.Count==0){status.Text=T("尚无使用码，请先从分发管理创建。","Create a code in Distribution first.");return;}
                codes.SelectedIndex=selected;
            }
            query??=Query();
            var data=await app.Api.GetAsync(query+"&page="+page,ct);
            ct.ThrowIfCancellationRequested();if(!app.IsAdmin)return;
            Render(data,query);
        }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e){if(!ct.IsCancellationRequested)status.Text=e.Message;}
        finally{if(active==run)active=null;}
    }

    private static string Summary(JsonObject data)
    {
        var parts=new List<string>();
        void Add(string key,string zh,string en){var n=data.Str(key,"0");if(n!="0")parts.Add(T(zh,en)+" "+n);}
        Add("createCount","创建","Created");Add("generatedImageCount","生成图片","Images");Add("generatedVideoCount","生成视频","Videos");
        Add("deletedTaskCount","删除任务","Deleted");Add("backupCount","备份","Backup");Add("apiAccessChangeCount","调整 API","API changes");
        Add("imageQuotaIncreasedCredits","图片加额","Image credits added");Add("videoQuotaIncreasedCredits","视频加额","Video credits added");
        Add("imageQuotaDecreasedCredits","图片扣额","Image credits spent");Add("videoQuotaDecreasedCredits","视频扣额","Video credits spent");
        Add("exportCount","导出","Exports");Add("distributionChangeCount","分发变更","Distribution changes");
        Add("renameCount","重命名","Renames");Add("enableDisableCount","启停","Status changes");
        return string.Join("   ·   ",parts);
    }

    private static string Stamp(string raw)=>DateTimeOffset.TryParse(raw,out var date)?date.ToOffset(Beijing).ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture):"—";

    private void Render(JsonNode data,string query)
    {
        var code=data.Obj("usageCode");var paging=data.Obj("pagination");int page=paging.Num("page",1),pages=paging.Num("totalPages",1);
        status.Text=$"{code.Str("name")}   ·   {T("全部任务","Total tasks")} {code.Num("taskCount")}   ·   {T("上次使用","Last used")} {Stamp(code.Str("lastUsedAt"))}";
        ViewerWrap Pager(){
            var prev=Ui.Button(T("上一页","Previous"),()=>Request(false,query,page-1));prev.IsEnabled=page>1;
            var next=Ui.Button(T("下一页","Next"),()=>Request(false,query,page+1));next.IsEnabled=page<pages;
            return new ViewerWrap(prev,Ui.Text($" {page} / {pages} "),next);
        }
        results.Children.Add(Ui.Card(Ui.Stack(Ui.Text(T("匹配事件","Matching events")+"  "+paging.Num("total"),19,true),Ui.Text(Summary(data.Obj("summary"))),Pager())));
        foreach(var group in data.Arr("groups")){
            var section=Ui.Stack(Ui.Text(group.Str("bucketLabel")+"   ·   "+group.Num("eventCount"),16,true),Ui.Text(Summary(group.Obj("summary")),13,false,true));
            foreach(var e in group.Arr("items")){
                string id=e.Str("taskId"),provider=e.Str("providerProfileName"),credits=e.Str("credits");
                var row=Ui.Stack(Ui.Text(e.Str("label",e.Str("eventType")),14,true),Ui.Text(string.Join("   ·   ",new[]{Stamp(e.Str("createdAt")),provider,e.Str("providerProfileApiMode"),credits.Length>0?T("额度 ","Credits ")+credits:""}.Where(x=>x.Length>0)),12,false,true));
                row.Spacing=4;
                if(id.Length>0){
                    var label=Ui.Text(id,12);label.IsTextSelectionEnabled=true;row.Children.Add(label);
                    row.Children.Add(new ViewerWrap(Ui.Button(T("查看任务","View task"),()=>app.ShowDetail(id)),Ui.Button(T("只看此任务","Filter by task"),()=>{task.Text=id;Request();}),Ui.Button("复制任务号",()=>app.Copy(id))));
                }
                section.Children.Add(row);
            }
            results.Children.Add(Ui.Card(section));
        }
        if(pages>1)results.Children.Add(Pager());
    }
}
