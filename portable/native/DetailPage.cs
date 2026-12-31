namespace Pictelier;

internal sealed partial class DetailPage : UserControl
{
    private readonly Studio app;
    private readonly string id, route;
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Grid layout = new() { ColumnSpacing = 18, RowSpacing = 10, Margin = new Thickness(16, 10, 16, 16) };
    private readonly Border preview = new() { Child = Ui.Text("正在读取作品…", 14, false, true) };
    private readonly ScrollViewer inspector = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid side;
    private readonly StackPanel data = Ui.Stack();
    private readonly StackPanel timeline = Ui.Stack();
    private readonly StackPanel assetInfo = Ui.Stack();
    private readonly StackPanel notices = Ui.Stack();
    private readonly Grid actions = new() { RowSpacing = 6, ColumnSpacing = 8 };
    private readonly TextBlock status = Ui.Text("正在加载…", 14, true);
    private readonly TextBlock subtitle = Ui.Text("", 13, false, true);
    private readonly TextBlock feedback = Ui.Text("", 13);
    private readonly ProgressBar progress = new() { Height = 5, IsIndeterminate = true };
    private readonly Expander history;
    private readonly Button refresh;
    private CancellationTokenSource? life, get;
    private JsonObject? current;
    private string mediaKey = "", selectedId = "", actionKey = "";
    private int lastEvent = -1;
    private bool busy, wide;

    public DetailPage(Studio app, string id)
    {
        this.app = app;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        this.id = id;
        route = ViewerMedia.TaskRoute(id);
        parameterSection = Ui.Stack(Ui.Text("参数配置", 12, true, true), parameterGrid);
        parameterSection.Spacing = 8;
        data.VerticalAlignment = VerticalAlignment.Top;
        feedback.Visibility = Visibility.Collapsed;
        refresh = ViewerUi.Icon("刷新任务", "\uE72C", Reload);
        history = new Expander { Header = "任务事件", Content = timeline, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, IsExpanded = false };
        var badge = new Border { Child = status, CornerRadius = new(12), Padding = new Thickness(10, 4, 10, 4), Background = ViewerUi.Tint(25) };
        var header = ViewerUi.Columns((badge, false), (subtitle, true), (refresh, false));
        var info = Ui.Stack(header, progress, feedback, notices, data, assetInfo, history);
        info.Margin = new Thickness(1, 1, 10, 12);
        inspector.Content = Ui.ScrollBody(info);
        var footer = new ScrollViewer { Content = actions, MaxHeight = 132, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        side = ViewerUi.Rows((inspector, true), (new Border { Height = 1, Background = ViewerUi.Tint(34, 135, 142, 160) }, false), (footer, false));
        side.RowSpacing = 8;
        layout.Children.Add(preview);
        layout.Children.Add(side);
        ArrangePanels(false);
        layout.SizeChanged += (_, e) => {
            bool horizontal = e.NewSize.Width >= 702 || (e.NewSize.Height < 390 && e.NewSize.Width >= 580);
            if (wide != horizontal) ArrangePanels(horizontal);
            footer.MaxHeight = Math.Clamp(e.NewSize.Height * (horizontal ? .4 : .24), 40, 132);
        };
        Content = layout;
        poll.Tick += (_, _) => { poll.Stop(); Reload(); };
        Loaded += (_, _) => { if (life == null) { life = new(); Reload(); } };
        Unloaded += (_, _) => { poll.Stop(); ClearReferences(); life?.Cancel(); life?.Dispose(); life = get = null; };
    }

    private void ArrangePanels(bool horizontal)
    {
        wide = horizontal;
        layout.RowDefinitions.Clear(); layout.ColumnDefinitions.Clear();
        layout.RowDefinitions.Add(new() { Height = new GridLength(1.22, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        if (horizontal) layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        else layout.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(side, horizontal ? 1 : 0);
        Grid.SetRow(side, horizontal ? 0 : 1);
    }

    internal bool Step(int delta) => preview.Child is Viewer viewer && viewer.Step(delta);

    private void Reload()
    {
        if (life == null || busy) return;
        poll.Stop();
        get?.Cancel();
        get = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var request = get;
        _ = app.Observe(() => ReadAsync(request));
    }

    private async Task ReadAsync(CancellationTokenSource request)
    {
        var ct = request.Token;
        bool repeat = false;
        try
        {
            var result = await app.Api.GetAsync(route, ct);
            if (ct.IsCancellationRequested || get != request) return;
            var task = result.Obj("task");
            if (task.Str("id") != id) throw new InvalidDataException("未收到对应的任务记录。");
            repeat = task.Str("status") == "running";
            feedback.Visibility = Visibility.Collapsed;
            Render(task, result.Arr("events"));
            poll.Interval = TimeSpan.FromSeconds(2);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || get != request) return;
            feedback.Text = "读取任务失败：" + ex.Message;
            feedback.Visibility = Visibility.Visible;
            progress.IsIndeterminate = false;
            progress.Visibility = Visibility.Collapsed;
            if (ex is ApiError { Status: 401 or 403 or 404 })
            {
                current = null; actionKey = mediaKey = selectedId = ""; lastEvent = -1; ClearReferences();
                actions.Children.Clear(); notices.Children.Clear(); assetInfo.Children.Clear(); data.Children.Clear(); timeline.Children.Clear();
                history.Visibility = Visibility.Collapsed; subtitle.Text = "";
            }
            if (current == null) { status.Text = "无法读取"; preview.Child = Ui.Button("重新加载", Reload); }
            else if (current.Str("status") == "running") { repeat = true; poll.Interval = TimeSpan.FromSeconds(8); }
        }
        finally
        {
            if (get == request)
            {
                get = null;
                if (repeat && life != null && !busy) poll.Start();
            }
            request.Dispose();
        }
    }

    private void Render(JsonObject task, JsonArray events)
    {
        bool running = task.Str("status") == "running";
        // A sync repair deliberately preserves the original task timestamps.
        bool rebuild = current == null || current.Str("status") != task.Str("status") || current.Str("updatedAt") != task.Str("updatedAt")
            || current.Str("error") != task.Str("error");
        current = task;
        status.Text = ViewerMedia.Status(task);
        if (status.Text.Length > 24) status.Text = status.Text[..24] + "…";
        subtitle.Text = ViewerUi.Join(task.Str("taskType") == "video" ? "视频生成" : "图片生成",
            ViewerMedia.Time(task["createdAt"]), ViewerMedia.Elapsed(task), task.Str("providerProfileName"));
        progress.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        progress.IsIndeterminate = running && task.Num("progressPercent") <= 0;
        progress.Value = Math.Clamp(task.Num("progressPercent"), 0, 100);
        var files = ViewerMedia.Assets(task);
        var outputs = files.Where(f => f.Output).ToList();
        var key = string.Join('|', files.Select(f => f.Id + ":" + f.Route + ":" + f.Preview + ":" + f.Output));
        rebuild |= key != mediaKey;
        if (outputs.Count == 0)
        {
            var message = running ? "生成完成后，作品会自动出现在这里。" : "本条记录没有可预览的媒体。";
            var blank = Ui.Stack(new FontIcon { Glyph = running ? "\uE823" : "\uEB9F", FontSize = 38, Foreground = ViewerUi.Tint(200) },
                Ui.Text(message, 14, false, true));
            blank.Margin = new Thickness(8, 50, 8, 50);
            blank.HorizontalAlignment = HorizontalAlignment.Center;
            preview.Child = blank;
            assetInfo.Children.Clear();
            selectedId = "";
            mediaKey = key;
        }
        else if (key != mediaKey)
        {
            mediaKey = key;
            if (outputs.All(a => a.Id != selectedId)) selectedId = outputs[0].Id;
            preview.Child = new Viewer(app, task, selectedId, false, file => {
                if (current == null) return;
                selectedId = file.Id;
                ShowAssetInfo(file);
                ShowParameters(current);
                if (referencesHidden != ViewerPrivacy.For(app).IsHidden(id)) ShowReferences(current);
            });
        }
        else if (rebuild && files.FirstOrDefault(a => a.Id == selectedId) is { } file) ShowAssetInfo(file);
        string flags = string.Join("|", task.Str("status"), task.Flag("isFavorite"), task.Flag("isArchived"), outputs.Count);
        if (actionKey != flags) { actionKey = flags; BuildActions(task, outputs.Count); }
        if (rebuild) { ShowNotices(task); ShowData(task); }
        ShowEvents(events);
    }

    private void BuildActions(JsonObject task, int count)
    {
        actions.Children.Clear();
        actions.RowDefinitions.Clear(); actions.ColumnDefinitions.Clear();
        for (int i=0; i<2; i++) actions.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        for (int i=0; i<3; i++) actions.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bool favorite = task.Flag("isFavorite"), archived = task.Flag("isArchived");
        Button Place(Button button, int color) {
            int pos=actions.Children.Count;
            button.Height=38;button.CornerRadius=new(12);button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.BorderThickness=new(0);button.Background=CardStyle.Paint(color,25);button.Padding=new(4,0,4,0);
            Grid.SetColumn(button,pos%2);Grid.SetRow(button,pos/2);actions.Children.Add(button);return button;
        }
        bool video=task.Str("taskType")=="video", editable=task.Arr("outputImages").Count>0&&!video;
        Task Edit(string type)=>MutateAsync(ct=>preview.Child is Viewer view?view.EditOutputAsync(type,ct):Task.CompletedTask);
        Place(Ui.Button("复用配置",()=>Reuse(0),false,"\uE7A7"),0x3b82f6);
        Place(Ui.Async("遮罩编辑",app,()=>Edit("mask"),false,"\uE790"),0x3b82f6).IsEnabled=editable;
        if(video)Place(Ui.Async("下载视频",app,()=>MutateAsync(ct=>{
            var files=ViewerMedia.Assets(task).Where(f=>f.Output&&f.Video).ToList();
            var file=files.FirstOrDefault(f=>f.Id==selectedId)??files.FirstOrDefault();
            return file==null?Task.CompletedTask:ViewerMedia.SaveAsync(app,file,ct);
        }),false,"\uE896"),0x22c55e).IsEnabled=count>0;
        else Place(Ui.Async("高级编辑",app,()=>Edit("edit"),false,"\uE70F"),0x22c55e).IsEnabled=editable;
        Place(Ui.Async("删除记录",app,()=>MutateAsync(DeleteAsync),false,"\uE74D"),0xef4444);
        Place(CardStyle.ActionIcon(Localize.T(favorite?"取消收藏":"收藏"),CardStyle.Mark.Star,()=>_=app.Run(()=>MutateAsync(ct=>FlagAsync("isFavorite",!favorite,ct))),favorite),favorite?0xeab308:0x94a3b8).Width=double.NaN;
        Place(CardStyle.ActionIcon(Localize.T(archived?"取消归档":"归档"),CardStyle.Mark.Archive,()=>_=app.Run(()=>MutateAsync(ct=>FlagAsync("isArchived",!archived,ct))),archived),0x94a3b8).Width=double.NaN;
    }

    private async Task MutateAsync(Func<CancellationToken, Task> action)
    {
        if (busy || life == null) return;
        busy = true;
        var ct = life.Token;
        actions.IsHitTestVisible = notices.IsHitTestVisible = refresh.IsEnabled = false;
        poll.Stop(); get?.Cancel();
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            busy = false;
            actions.IsHitTestVisible = notices.IsHitTestVisible = refresh.IsEnabled = true;
            if (!ct.IsCancellationRequested) Reload();
        }
    }

    private async Task FlagAsync(string name, bool value, CancellationToken ct)
    {
        await app.Api.PatchAsync(route, new JsonObject { [name] = value }, ct);
        if (ct.IsCancellationRequested) return;
        string action = name == "isArchived" ? "归档" : "收藏";
        app.Notify((value ? "已" : "已取消") + action);
    }

    private async Task DeleteAsync(CancellationToken ct)
    {
        if (current == null || !await ViewerMedia.ConfirmDeleteAsync(app, [current])) return;
        ct.ThrowIfCancellationRequested();
        await app.Api.DeleteAsync(route, ct);
        if (ct.IsCancellationRequested) return;
        app.Notify("记录已删除");
        app.CloseDetails();
    }

    private void Reuse(int count)
    {
        if (current == null) return;
        var draft = current.DeepClone().AsObject();
        if (count > 0) draft.Obj("params")["n"] = count;
        app.Reuse(draft);
    }

    private async Task RecoverKieAsync(CancellationToken ct)
    {
        if (!app.IsAdmin || !await app.ConfirmAsync("恢复 Kie 结果", "尝试从原上游任务找回生成结果，并更新本条记录，不会新建生成任务。", "尝试恢复")) return;
        ct.ThrowIfCancellationRequested();
        var result = await app.Api.PostAsync("/api/tasks/recover-kie-failed", new { taskIds = new[] { id } }, ct);
        if (ct.IsCancellationRequested) return;
        var item = result.Arr("items").FirstOrDefault();
        app.Notify(result.Num("recovered") > 0 ? "已恢复生成结果。" : item.Str("message", "没有可恢复的上游结果。"), result.Num("failed") > 0);
    }

    private void ShowNotices(JsonObject task)
    {
        notices.Children.Clear();
        if (task["settlement"] is JsonObject s)
        {
            int count = s.Num("requested") - s.Num("saved") - s.Num("pending");
            var text = $"请求 {s.Num("requested")} 张，已保存 {s.Num("saved")} 张，已返还 {s.Num("refund")} 次。";
            if (s.Num("pending") > 0) text += $"有 {s.Num("pending")} 次上游结果待核对，补生成前请先确认计费。";
            var content = Ui.Stack(Ui.Text(text));
            if (count > 0) content.Children.Add(Ui.Button($"只补缺少的 {count} 张（回填后确认）", () => Reuse(count)));
            notices.Children.Add(Ui.Card(content));
        }
        var error = task.Str("error");
        if (task.Str("status") == "error" || error.Length > 0)
        {
            var actions = new ViewerWrap();
            if (error.Length > 0) actions.Children.Add(Ui.Button("复制完整报错", () => app.Copy(error)));
            if (app.IsAdmin && task.Str("providerProfileApiMode") == "kie" && task.Str("serverStatus") == "failed")
                actions.Children.Add(Ui.Async("恢复 Kie 结果", app, () => MutateAsync(RecoverKieAsync)));
            var message = Selectable(error.Length > 0 ? error : ViewerMedia.Status(task));
            message.Foreground = ViewerUi.Tint(255, 219, 91, 81);
            notices.Children.Add(Ui.Card(Ui.Stack(message, actions)));
        }
        notices.Visibility = notices.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static TextBlock Selectable(string text)
    {
        var block = Ui.Text(text);
        block.IsTextSelectionEnabled = true;
        return block;
    }

    private static void Field(StackPanel panel, string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var label = Ui.Text(key, 13, false, true);
        label.Width = 104;
        label.VerticalAlignment = VerticalAlignment.Top;
        panel.Children.Add(ViewerUi.Columns((label, false), (Selectable(value), true)));
    }

    private static void Parameters(StackPanel panel, JsonObject p)
    {
        string Display(string raw) => raw switch
        {
            "auto" => "自动", "low" => "低", "medium" => "中", "high" => "高", "xhigh" => "极高", "max" => "最高",
            "standard" => "标准", "fast" => "快速", "none" => "无", "minimal" => "最低", "markup" => "标注", _ => raw
        };
        void Param(string key, string label, string unit = "")
        {
            string text = Display(p.Str(key));
            if (text.Length > 0) Field(panel, label, text + unit);
        }
        Param("size", "尺寸"); Param("size_tier", "分辨率档位"); Param("aspect_ratio", "画面比例");
        Param("resolution", "分辨率"); Param("duration", "时长", " 秒"); Param("quality", "质量");
        Field(panel, "输出格式", p.Str("output_format").ToUpperInvariant());
        Param("output_compression", "压缩率", "%"); Param("moderation", "审核"); Param("n", "数量", " 张");
        Param("complexity", "规划程度"); Param("frame_count", "帧数"); Param("frame_duration_ms", "每帧时长", " 毫秒");
        Param("annotation_mode", "标注方式"); Field(panel, "方舟模式", Display(p.Obj("ark").Str("quality")));
        Field(panel, "矢量模型", p.Obj("svg").Str("model")); Field(panel, "推理强度", Display(p.Obj("svg").Obj("reasoning").Str("effort")));
    }

    private void ShowData(JsonObject task)
    {
        data.Children.Clear();
        string prompt = task.Str("prompt");
        var title = ViewerUi.Columns((Ui.Text("提示词", 12, true, true), true), (ViewerUi.Icon(Localize.T("复制提示词"), "\uE8C8", () => app.Copy(prompt)), false));
        var text = Selectable(prompt.Length == 0 ? "（无提示词）" : prompt);
        text.LineHeight = 23;
        var promptCard = Ui.Stack(title, text); promptCard.Spacing = 5;
        data.Children.Add(promptCard);
        ShowReferences(task);
        data.Children.Add(referenceSection);
        ShowParameters(task);
        data.Children.Add(parameterSection);
        int count = task.Arr("outputImages").Count + task.Arr("outputVideos").Count;
        if (task.Str("status")=="error"||app.Prefs.Flag("alwaysShowRetryButton")) data.Children.Add(Ui.Button("重试（回填后确认）",()=>Reuse(0),false,"\uE72C"));
        if (count>1) data.Children.Add(Ui.Async("下载全部",app,()=>MutateAsync(ct=>ViewerMedia.ExportAsync(app,[task],ct,message=>{feedback.Text=message;feedback.Visibility=Visibility.Visible;})),false,"\uE896"));
        var detail = Ui.Stack(ViewerUi.Columns((Ui.Text("任务信息", 16, true), true), (Ui.Button("复制任务号", () => app.Copy(id)), false)));
        detail.Spacing = 8;
        Field(detail, "任务号", id);
        Field(detail, "创建时间", ViewerMedia.Time(task["createdAt"]));
        Field(detail, "完成时间", ViewerMedia.Time(task["finishedAt"]));
        Field(detail, "来源", task.Str("ownerLabel"));
        if (count > 0) Field(detail, "实际产出", count + (task.Str("taskType") == "video" ? " 个视频" : " 张图片"));
        if (app.IsAdmin) Field(detail, "接口模式", task.Str("providerProfileApiMode"));
        var extras = task.Obj("params").DeepClone().AsObject();
        foreach (var key in new[] { "size", "quality", "output_format", "moderation", "n", "complexity", "frame_count", "frame_duration_ms", "output_compression" }) extras.Remove(key);
        if (task.Str("taskType") == "video") {
            foreach (var key in new[] { "aspect_ratio", "resolution", "duration" }) extras.Remove(key);
            Field(detail, "API 配置", task.Str("providerProfileName"));
            if (app.IsAdmin) Field(detail, "模型", task.Str("providerProfileModel"));
        }
        Parameters(detail, extras);
        if (task["ownerUsageCode"] is JsonObject owner)
        {
            var code = owner.Str("code");
            if (code.Length > 0) detail.Children.Add(Ui.Button("复制使用码", () => app.Copy(code,true)));
            Field(detail, "使用码别名", owner.Str("name"));
            string type = task.Str("taskType") == "video" ? "Video" : "Image";
            Field(detail, "本节点已用", owner.Str($"currentProviderUsed{type}Credits"));
            Field(detail, "本节点剩余", owner.Str($"currentProviderRemaining{type}Credits", "不限"));
            Field(detail, "任务总数", owner.Str("taskCount"));
        }
        data.Children.Add(Ui.Card(detail));
    }

    private void ShowAssetInfo(ViewerAsset file)
    {
        assetInfo.Children.Clear();
        if (current == null) return;
        var fields = Ui.Stack(Ui.Text(file.Label + " · 文件信息", 16, true)); fields.Spacing = 8;
        Field(fields, "文件大小", ViewerMedia.FormatBytes(file.Bytes));
        Field(fields, "像素尺寸", file.Size);
        if (file.Video)
        {
            var seconds = current.Obj("videoMetadataById").Obj(file.Id).Str("duration");
            if (seconds.Length > 0) Field(fields, "实际时长", seconds + " 秒");
        }
        if (file.Output && !file.Video)
        {
            Field(fields, "图片返回时间", ViewerMedia.Time(current.Obj("outputImageReturnedAtById")[file.Id]));
            Field(fields, "上游完成时间", ViewerMedia.Time(current.Obj("outputImageUpstreamCompletedAtById")[file.Id]));
            var detail = current.Obj("actualParamsByImage")[file.Id] as JsonObject ?? current.Obj("actualParams");
            if (detail.Count > 0) { fields.Children.Add(Ui.Text("实际参数", 14, true)); Parameters(fields, detail); }
            var revised = current.Obj("revisedPromptByImage").Str(file.Id);
            if (revised.Length > 0 && revised.Trim() != current.Str("prompt").Trim()) Field(fields, "修订提示词", revised);
        }
        if (fields.Children.Count > 1) assetInfo.Children.Add(Ui.Card(fields));
    }

    private void ShowEvents(JsonArray events)
    {
        history.Visibility = Visibility.Visible;
        int latest = events.LastOrDefault().Num("id");
        if (lastEvent == latest) return;
        lastEvent = latest;
        timeline.Children.Clear();
        history.Header = $"任务事件  ·  {events.Count} 条";
        if (events.Count == 0) timeline.Children.Add(Ui.Text("暂无任务事件。", 13, false, true));
        foreach (var ev in events.OfType<JsonObject>().Reverse())
        {
            var at = DateTimeOffset.TryParse(ev.Str("createdAt"), out var when) ? when.ToLocalTime().ToString("MM-dd HH:mm:ss") : "";
            var phase = ViewerMedia.Step(ev.Str("step", ev.Str("status")));
            var line = ViewerUi.Join(at, phase, $"{ev.Num("percent")}%");
            var item = Ui.Stack(Ui.Text(line, 13, true)); item.Spacing = 4;
            var message = ev.Str("message");
            if (message.Length > 0 && (app.IsAdmin || ev.Str("status") != "failed")) item.Children.Add(Selectable(message));
            timeline.Children.Add(item);
        }
    }
}
