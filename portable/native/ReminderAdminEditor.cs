using System.Globalization;

namespace Pictelier;

internal sealed partial class ReminderAdmin
{
    private static readonly string[] AudienceLabels = ["全部使用码用户", "免费用户", "付费用户"];

    private static int AudienceIndex(JsonObject item)
    {
        var tiers = item.Arr("audienceTiers").Select(n => n?.ToString()).ToHashSet();
        return tiers.Contains("free") == tiers.Contains("paid") ? 0 : tiers.Contains("free") ? 1 : 2;
    }

    private static Grid Pair(FrameworkElement first, FrameworkElement second)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(first);
        grid.Children.Add(second);
        Grid.SetColumn(second, 1);
        grid.SizeChanged += (_, e) => {
            bool narrow = e.NewSize.Width < 560;
            Grid.SetColumnSpan(first, narrow ? 2 : 1);
            Grid.SetColumnSpan(second, narrow ? 2 : 1);
            Grid.SetColumn(second, narrow ? 0 : 1);
            Grid.SetRow(second, narrow ? 1 : 0);
        };
        return grid;
    }

    private static TimePicker Clock(TimeSpan value) => new() {
        ClockIdentifier = "24HourClock", Time = new TimeSpan(value.Hours, value.Minutes, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static string ClockText(TimePicker picker) => picker.Time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    private static (FrameworkElement Field, Func<DateTimeOffset> Get) DateField(string label, DateTimeOffset initial)
    {
        var date = new CalendarDatePicker { Date = initial, HorizontalAlignment = HorizontalAlignment.Stretch };
        var time = Clock(initial.TimeOfDay);
        DateTimeOffset Get()
        {
            if (date.Date is not { } day) throw new InvalidOperationException($"请选择{label}的日期。");
            var wall = DateTime.SpecifyKind(day.Date + time.Time, DateTimeKind.Unspecified);
            // Changing the end timestamp changes the reminder version. Preserve seconds when left alone.
            if (wall.Date == initial.Date && wall.Hour == initial.Hour && wall.Minute == initial.Minute) return initial;
            if (TimeZoneInfo.Local.IsInvalidTime(wall)) throw new InvalidOperationException($"{label}处于夏令时跳过的时段，请重新选择。");
            return new DateTimeOffset(wall);
        }
        return (Ui.Field(label, Ui.Stack(date, time)), Get);
    }

    private static string Iso(DateTimeOffset date) => date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private void Edit(JsonObject? source, bool copy = false)
    {
        JsonObject? original = copy ? null : source;
        string id = original?.Str("id") ?? Guid.NewGuid().ToString();
        var toggle = new ToggleSwitch { IsOn = original.Flag("enabled"), OnContent = "已启用", OffContent = "已关闭" };
        var title = new TextBox { MaxLength = 80, Text = source.Str("title", "数据备份提醒"), PlaceholderText = "输入公告标题" };
        var message = new TextBox { MaxLength = 5000, Text = source.Str("message"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 124, MaxHeight = 360, PlaceholderText = "输入向用户展示的内容" };
        var counter = Ui.Text("", 12, false, true);
        void Count() => counter.Text = $"{message.Text.Length} / 5000";
        message.TextChanged += (_, _) => Count();
        Count();
        var basic = Ui.Card(Ui.Stack(Pair(Ui.Text("公告内容", 18, true), toggle), Ui.Field("标题（最多 80 字）", title),
            Ui.Field("正文（必填）", message), counter));

        var audience = new ComboBox { ItemsSource = AudienceLabels, SelectedIndex = source == null ? 0 : AudienceIndex(source), HorizontalAlignment = HorizontalAlignment.Stretch };
        var frequency = new ComboBox { ItemsSource = Enumerable.Range(1, 24).Select(n => $"{n} 次").ToArray(),
            SelectedIndex = Math.Clamp(source.Num("maxDailyShows", 1), 1, 24) - 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var now = DateTimeOffset.Now;
        var start = DateField("开始时间", original == null ? now : LocalDate(original, "startAt"));
        var end = DateField("结束时间", original == null ? now.AddHours(24).ToLocalTime() : LocalDate(original, "endAt"));
        var from = Clock(TimeSpan.ParseExact(source.Str("startTime", "09:00"), @"hh\:mm", CultureInfo.InvariantCulture));
        var to = Clock(TimeSpan.ParseExact(source.Str("endTime", "21:00"), @"hh\:mm", CultureInfo.InvariantCulture));
        var hint = Ui.Text("", 13, false, true);
        void Explain() => hint.Text = $"{WindowLabel(ClockText(from), ClockText(to))}  ·  每天最多 {frequency.SelectedIndex + 1} 次。时段按次数均分，每段最多弹出一次。";
        from.TimeChanged += (_, _) => Explain();
        to.TimeChanged += (_, _) => Explain();
        frequency.SelectionChanged += (_, _) => Explain();
        Explain();
        var schedule = Ui.Card(Ui.Stack(Ui.Text("生效时间与频率", 18, true),
            Ui.Text("起止日期和时间按本机时区填写。日内时段按用户当地时间执行，起止相同表示全天，结束早于开始表示跨午夜。", 13, false, true),
            Pair(start.Field, end.Field), Pair(Ui.Field("日内开始", from), Ui.Field("日内结束", to)),
            Pair(Ui.Field("每天最多提醒", frequency), hint)));

        var pictures = Pictures(source);
        var imagePanel = PictureEditor(pictures, out var applyLinks);
        JsonObject ReadDraft()
        {
            string body = message.Text.Trim();
            if (body.Length == 0) throw new InvalidOperationException("请填写公告正文。");
            var begin = start.Get();
            var finish = end.Get();
            if (finish <= begin) throw new InvalidOperationException("结束时间必须晚于开始时间。");
            applyLinks();
            if (pictures.Count > PictureLimit) throw new InvalidOperationException("每条公告最多可添加 16 张图片。");
            var item = original?.DeepClone().AsObject() ?? new JsonObject();
            item["id"] = id;
            item["enabled"] = toggle.IsOn;
            item["title"] = title.Text.Trim();
            item["message"] = body;
            item["startAt"] = Iso(begin);
            item["endAt"] = Iso(finish);
            item["startTime"] = ClockText(from);
            item["endTime"] = ClockText(to);
            item["maxDailyShows"] = frequency.SelectedIndex + 1;
            item["audienceTiers"] = audience.SelectedIndex switch {
                0 => new JsonArray("free", "paid"), 1 => new JsonArray("free"), 2 => new JsonArray("paid"),
                _ => throw new InvalidOperationException("请选择投放对象。") };
            item["imageDataUrls"] = new JsonArray(pictures.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            item["imageDataUrl"] = pictures.FirstOrDefault();
            return item;
        }

        async Task Save()
        {
            var draft = ReadDraft();
            if (LocalDate(draft, "endAt") <= DateTimeOffset.Now && !await app.ConfirmAsync("结束时间已过", "保存后公告会直接进入历史记录，不会弹出提醒。仍要保存吗？", "保存")) return;
            await SaveAsync(original, draft);
        }
        async Task Cancel()
        {
            if (await app.ConfirmAsync("返回公告列表", "未保存的编辑将丢失。", "放弃编辑")) ShowList();
        }
        var actions = Ui.Row(Ui.Async("保存公告", app, Save, true, "\uE74E"),
            Ui.Async("预览", app, () => { Preview(ReadDraft(), true); return Task.CompletedTask; }), Ui.Async("取消", app, Cancel));
        var form = Ui.Stack(Ui.Async("返回列表", app, Cancel, false, "\uE72B"), basic, AudiencePanel(audience), schedule, imagePanel, actions);
        Content = Ui.Page(original == null ? "新建公告" : "编辑公告", "启用并保存后，符合条件的用户会在设定时段收到提醒。关闭后可作为草稿保留。", form, 820);
    }

    private FrameworkElement AudiencePanel(ComboBox audience)
    {
        var names = Ui.Text("", 13, false, true);
        var summary = Ui.Text("", 13, true);
        var details = Ui.Stack(summary, new ScrollViewer { MaxHeight = 150, Content = names, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        details.Visibility = Visibility.Collapsed;
        (string Name, string Tier, bool Enabled)[]? codes = null;
        void Render()
        {
            if (codes == null) return;
            string tier = audience.SelectedIndex switch { 1 => "free", 2 => "paid", _ => "" };
            var matched = codes.Where(c => tier == "" || c.Tier == tier).ToList();
            var enabled = matched.Where(c => c.Enabled).ToList();
            summary.Text = $"匹配 {enabled.Count} 个已启用的使用码，另有 {matched.Count - enabled.Count} 个已停用。";
            names.Text = string.Join("、", enabled.Select(c => c.Name + (c.Tier == "free" ? "（免费）" : "（付费）")));
            details.Visibility = Visibility.Visible;
        }
        audience.SelectionChanged += (_, _) => Render();
        var lookup = Ui.Async("查看匹配的使用码", app, async () => {
            var response = await app.Api.GetAsync("/api/admin/usage-codes", lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            // Only use aliases and tiers; never display or send the actual codes in a reminder.
            codes = ReadItems(response).Select(c => (c.Str("name"), c.Str("userTier"), c.Flag("isEnabled"))).ToArray();
            Render();
        });
        return Ui.Card(Ui.Stack(Ui.Text("投放范围", 18, true), Pair(Ui.Field("使用码套餐", audience), lookup),
            Ui.Text("用户持有的任一使用码符合所选套餐即可接收。投放按套餐动态匹配，不能单独指定某个使用码。", 13, false, true), details));
    }
}
