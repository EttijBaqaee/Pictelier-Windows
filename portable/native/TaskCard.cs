using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using static Pictelier.CardStyle;

namespace Pictelier;

internal sealed partial class Gallery
{
    // Every long-lived handler on a reusable card reads this same target.
    // Menus and flyouts take their own snapshot when created/opened.
    private sealed class CardTarget(JsonObject task, ViewerAsset? file)
    {
        public JsonObject Data = task;
        public ViewerAsset? File = file;
        public string Id => Data.Str("id");
    }

    private sealed record Tile(CardTarget Target, Border Shell, Border Ring, Button Box, Image Thumbnail,
        bool Blurred, bool Alias, TextBlock Title, TextBlock Stamp, ScrollPresenter Tags,
        Grid Commands, Button? Privacy, Button Hit, Grid Preview, Button Badge, StackPanel Placeholder)
    {
        public JsonObject Data => Target.Data;
        public string Id => Target.Id;
        public string Url => Target.File?.Preview ?? "";
        public CancellationTokenSource? PreviewLoad { get; set; }
        public void CancelPreview()
        {
            var load = PreviewLoad; PreviewLoad = null;
            load?.Cancel();
        }
    }

    private static string Ratio(int width, int height)
    {
        if (width <= 0 || height <= 0) return "";
        int a = width, b = height;
        while (b != 0) (a, b) = (b, a % b);
        int w = width / a, h = height / a;
        (int X, int Y)[] common = [(1,1),(4,3),(3,4),(3,2),(2,3),(16,9),(9,16),(21,9),(9,21)];
        if (common.Contains((w, h))) return $"{w}:{h}";
        double ratio = (double)width / height;
        if (Math.Abs(ratio - 1) <= .18) return "≈1:1";
        double Delta((int X, int Y) q) => Math.Abs(ratio * q.Y / q.X - 1);
        var near = common.MinBy(Delta);
        if (Delta(near) <= .01) return $"≈{near.X}:{near.Y}";
        var friendly = (from x in Enumerable.Range(1, 12) from y in Enumerable.Range(1, 12)
                        where x != w || y != h select (X:x, Y:y)).MinBy(q => Delta(q) + (q.X + q.Y) * .002);
        return Delta(friendly) <= .04 ? $"≈{friendly.X}:{friendly.Y}" : $"{w}:{h}";
    }

    private static string Duration(JsonObject task)
    {
        long created = ViewerMedia.Number(task["createdAt"]);
        long ms = task.Str("status") == "running" && created > 0 ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - created : ViewerMedia.Number(task["elapsed"]);
        long secs = Math.Max(0, ms / 1000);
        return $"{secs / 60:00}:{secs % 60:00}";
    }

    private static string ProgressText(JsonObject task)
    {
        if (task.Str("serverStatus") == "queued")
        {
            int position = task.Num("queuePosition");
            return position > 0 ? L($"排队中 第 {position} 位", $"Queued · #{position}") : Localize.T("排队中");
        }
        if (task["progressPercent"] != null) return $"{Math.Clamp(task.Num("progressPercent"), 0, 100)}%";
        return Localize.T(ViewerMedia.Step(task.Str("currentStep", "running"))) + "…";
    }

    private StackPanel TagRow(JsonObject task)
    {
        var row = Ui.Row(); row.Spacing = 6;
        bool video = task.Str("taskType") == "video";
        string owner = task.Str("ownerLabel");
        if (owner != "")
        {
            var info = task.Obj("ownerUsageCode");
            var code = info.Str("code", owner);
            var name = app.IsAdmin && app.Prefs.Flag("showUsageCodeAliasOnTaskCard") ? info.Str("name", owner) : code;
            var kind = video ? "Video" : "Image";
            var used = info.Str($"currentProviderUsed{kind}Credits", "0");
            var left = info.Str($"currentProviderRemaining{kind}Credits", Localize.T("不限"));
            var tip = L("点击复制分发码：", "Click to copy code: ") + code;
            if (info.Count > 0) tip += L($"\n当前 API 已用{(video ? "视频" : "图片")}数：{used}\n剩余：{left}", $"\n{kind} credits used: {used}\nRemaining: {left}");
            var label = ViewerUi.Line(name, 12); label.FontFamily = new("Cascadia Mono, Consolas"); label.MaxWidth = 140;
            var copy = Flat(tip, label, () => app.Copy(code, true));
            copy.Padding = new(8, 3, 8, 3); copy.Background = Paint(0x94a3b8, 26);
            row.Children.Add(copy);
        }
        string source = task.Str("providerProfileName", task.Str("providerProfileId"));
        if (source != "")
        {
            var tag = Tag(source, source, ProviderColor(task)); tag.MaxWidth = 112;
            row.Children.Add(tag);
        }
        string endpoint = task.Str("providerProfileApiMode") switch {
            "muse_images" => "Muse Images", "muse_videos" => "Muse Videos", "videos" => "Videos", "responses" => "Responses",
            "gemini" => "Gemini", "completions" => "Completions", "venice_images" => "Venice", "wavespeed" => "WaveSpeed",
            "kie" => "Kie", "" => "", _ => "Images" };
        if (endpoint != "") row.Children.Add(Tag(endpoint, ViewerUi.Join(endpoint, app.IsAdmin ? task.Str("providerProfileBaseUrl") : "")));
        if (video)
        {
            var p = task.Obj("params");
            row.Children.Add(Tag(Localize.T("视频"), color: 0x3b82f6));
            row.Children.Add(Tag(p.Str("aspect_ratio", "auto")));
            row.Children.Add(Tag(p.Str("resolution", "480p")));
            row.Children.Add(Tag(p.Str("duration", "6") + "s"));
        }
        else foreach (string key in new[] { "quality", "size", "output_format", "n" })
        {
            var (requested, display, changed) = Parameter(task, key);
            var tip = changed ? L("API 实际响应值", "Actual API response") + $" · {key}: {requested} → {display}" : $"{key}: {display}";
            row.Children.Add(Tag(display, tip, mismatch: changed));
        }
        if (task.Str("maskImageId") != "") row.Children.Add(Tag("mask", color: 0x3b82f6));
        if (app.IsAdmin && task.Str("providerProfileModel") is { Length: > 0 } model) row.Children.Add(Tag(model));
        return row;
    }

    private ScrollPresenter CardTags(JsonObject task)
    {
        var rail = new ScrollPresenter {
            Content = TagRow(task), ContentOrientation = ScrollingContentOrientation.Horizontal,
            HorizontalScrollMode = ScrollingScrollMode.Enabled, VerticalScrollMode = ScrollingScrollMode.Disabled,
            ZoomMode = ScrollingZoomMode.Disabled, MinHeight = 26,
        };
        rail.PointerWheelChanged += (_, e) => {
            if (rail.ScrollableWidth <= 0) return;
            var wheel = e.GetCurrentPoint(rail).Properties;
            if (wheel.IsHorizontalMouseWheel) return;
            double x = Math.Clamp(rail.HorizontalOffset - wheel.MouseWheelDelta * .58, 0, rail.ScrollableWidth);
            if (Math.Abs(rail.HorizontalOffset - x) < 1) return;
            e.Handled = true; rail.ScrollTo(x, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        };
        return rail;
    }

    private static Border OverlayLabel(string message, bool amber = false)
    {
        var text = ViewerUi.Line(message, amber ? 11 : 12);
        text.Foreground = Paint(amber ? 0xfef3c7 : 0xffffff);
        return new Border { Child = text, Padding = new(6, 2, 6, 2), CornerRadius = new(4),
            Background = amber ? Paint(0x451a03, 230) : Paint(0, 153), IsHitTestVisible = false };
    }

    private static Grid Cover(JsonObject task, ViewerAsset? file, Image image, bool blur, out StackPanel placeholder)
    {
        bool running = task.Str("status") == "running", error = task.Str("status") == "error";
        var cover = new Grid { Width = 160, Height = 160, CornerRadius = new(11, 0, 0, 11), IsHitTestVisible = false };
        Theme(cover, dark => cover.Background = dark ? Paint(0, 51) : Paint(0xf3f4f6));
        var center = Ui.Stack(); center.Spacing = 6; center.Margin = new(10, 20, 10, 10); center.VerticalAlignment = VerticalAlignment.Center;
        placeholder = center;
        void Line(string value, bool red = false, int lines = 1)
        {
            var text = ViewerUi.Line(value, lines > 1 ? 11 : 12, false, lines);
            text.Foreground = Paint(red ? 0xf87171 : 0x9ca3af); text.TextAlignment = TextAlignment.Center;
            center.Children.Add(text);
        }
        if (file == null && running)
        {
            center.Children.Add(new ProgressRing { Width = 32, Height = 32, IsActive = true, Foreground = Paint(0x60a5fa) });
            Line(ProgressText(task), lines: 2);
        }
        else if (file == null && error)
        {
            center.Children.Add(new FontIcon { Glyph = "\uEA39", FontSize = 26, Foreground = Paint(0xf87171) });
            Line(Localize.T("失败"), true); Line(task.Str("error", Localize.T("生成失败")).Trim(), true, 4);
        }
        else if (file?.Video != true)
        {
            center.Children.Add(new FontIcon { Glyph = blur ? "\uED1A" : file != null ? "\uE896" : "\uEB9F", FontSize = 32, Foreground = Paint(0x9ca3af) });
            if (file != null) Line(blur ? Localize.T("已隐藏预览") : L("点击查看", "Click to view"));
        }
        cover.Children.Add(center); cover.Children.Add(image);
        image.ImageOpened += (_, _) => center.Visibility = Visibility.Collapsed;
        if (file?.Video == true)
        {
            cover.Children.Add(new Border { Background = Paint(0, 51) });
            cover.Children.Add(new Border { Child = new FontIcon { Glyph = "\uE768", FontSize = 20, Foreground = Paint(0xffffff) },
                Width = 48, Height = 48, CornerRadius = new(24), Background = Paint(0, 115), BorderBrush = Paint(0xffffff, 51), BorderThickness = new(1),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
        var bottom = ViewerUi.Columns((new StackPanel(), true), (new StackPanel(), false));
        bottom.Margin = new(5); bottom.VerticalAlignment = VerticalAlignment.Bottom; bottom.ColumnSpacing = 3;
        var left = (StackPanel)bottom.Children[0]; left.Spacing = 3; left.HorizontalAlignment = HorizontalAlignment.Left;
        if (task["settlement"] is JsonObject s)
        {
            int n = s.Num("saved");
            string state = n > 0 ? L("部分成功", "Partial") : L("待核对", "Pending");
            left.Children.Add(OverlayLabel($"{state} {n}/{s.Num("requested")}", true));
        }
        if (running && file != null) left.Children.Add(OverlayLabel(task.Str("currentStep", ProgressText(task))));
        int count = task.Arr("outputImages").Count;
        if (count > 1) ((StackPanel)bottom.Children[1]).Children.Add(OverlayLabel(count.ToString()));
        cover.Children.Add(bottom);
        return cover;
    }

    private Button StampButton(CardTarget target, Image image, TextBlock stamp)
    {
        var task = target.Data; var file = target.File;
        bool video = task.Str("taskType") == "video";
        bool done = task.Str("status") == "done";
        var clock = Icon(Mark.Clock, 12, 0xffffff);
        var pair = Ui.Row(clock, stamp); pair.Spacing = 4;
        stamp.Foreground = Paint(0xffffff); stamp.FontFamily = new("Cascadia Mono, Consolas");
        void SetStamp(int width, int height)
        {
            var ratio = done ? Ratio(width, height) : "";
            stamp.Text = video ? task.Obj("params").Str("aspect_ratio", "auto") : ratio != "" ? ratio : Duration(task);
            clock.Visibility = !video && ratio == "" ? Visibility.Visible : Visibility.Collapsed;
        }
        SetStamp(file?.Width ?? 0, file?.Height ?? 0);
        if (done && !video && file?.Size == "") image.ImageOpened += (_, _) => {
            if (image.Source is BitmapSource bitmap && !privacy.IsHidden(task.Str("id"))) SetStamp(bitmap.PixelWidth, bitmap.PixelHeight);
        };
        var badge = Flat(Localize.T("任务号") + " · " + target.Id, pair, () => { });
        badge.Padding = new(6, 2, 6, 2); badge.CornerRadius = new(4); badge.Background = Paint(0, 128);
        badge.Resources["ButtonBackgroundPointerOver"] = Paint(0, 175);
        var pop = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        pop.Opening += (_, _) => {
            string id = target.Id;
            var number = Ui.Text(id, 12); number.IsTextSelectionEnabled = true;
            var stack = Ui.Stack(Ui.Text("任务号", 11, false, true), number, Ui.Button("复制任务号", () => { app.Copy(id); pop.Hide(); }));
            stack.Width = 196; stack.Spacing = 6; pop.Content = stack;
        };
        badge.Flyout = pop;
        return badge;
    }

    private MenuFlyout ContextActions(JsonObject task, ViewerAsset? file, bool blur)
    {
        var id = task.Str("id");
        var menu = new MenuFlyout();
        void Option(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = Localize.T(text) };
            item.Click += (_, _) => action(); menu.Items.Add(item);
        }
        Option("查看详情", () => app.ShowDetail(id));
        Option("选择这条记录", () => ToggleSelection(id));
        if (file != null)
        {
            Option(file.Video ? "查看视频" : "查看大图", () => Viewer.Open(app, task, file.Id, _ => Repaint()));
            Option(blur ? "显示此预览" : "隐藏此预览", () => ToggleCover(id));
            Option(file.Video ? "下载视频" : "下载原图", () => Invoke(ct => ViewerMedia.SaveAsync(app, file, ct)));
            if (!file.Video)
            {
                Option("复制原图", () => Invoke(ct => ViewerMedia.CopyAsync(app, file, ct)));
                Option("加入参考", () => Invoke(ct => ViewerMedia.ReferenceAsync(app, file, ct)));
            }
        }
        Option("复制提示词", () => app.Copy(task.Str("prompt")));
        Option("复制任务号", () => app.Copy(id));
        Option("删除记录…", () => Change(task, "delete"));
        return menu;
    }

    private void ToggleCover(string id) { privacy.Toggle(id); Repaint(); }

    private static string CardPrompt(JsonObject task) => string.IsNullOrWhiteSpace(task.Str("prompt"))
        ? L("(无提示词)", "(No prompt)") : task.Str("prompt");

    // Rebind only between pages, not under a pointer while scrolling. Special
    // states have their own overlays, stamp listeners or command styling.
    private bool Rebind(Tile tile, JsonObject task, bool alias)
    {
        static bool Standard(JsonObject t) => t.Str("taskType") == "image" && t.Str("status") == "done" &&
            t["settlement"] == null && t.Arr("outputImages").Count > 0;
        if (!Standard(tile.Data) || !Standard(task) || tile.Alias != alias || tile.Blurred != privacy.IsHidden(task.Str("id")) ||
            tile.Data.Flag("isFavorite") != task.Flag("isFavorite") || tile.Data.Flag("isArchived") != task.Flag("isArchived") ||
            tile.Data.Arr("outputImages").Count != task.Arr("outputImages").Count ||
            tile.Target.File is not { Video: false, Width: > 0, Height: > 0 }) return false;
        var file = ViewerMedia.Assets(task).FirstOrDefault(a => a.Output);
        if (file is not { Video: false, Width: > 0, Height: > 0 }) return false;
        tile.CancelPreview();
        tile.Hit.ContextFlyout?.Hide(); tile.Badge.Flyout?.Hide();
        tile.Thumbnail.Source = null; tile.Placeholder.Visibility = Visibility.Visible;
        tile.Target.Data = task; tile.Target.File = file;
        tile.Title.Text = CardPrompt(task); tile.Stamp.Text = Ratio(file.Width, file.Height);
        ViewerUi.Hint(tile.Badge, Localize.T("任务号") + " · " + tile.Id);
        tile.Hit.ContextFlyout = ContextActions(task, file, tile.Blurred);
        tile.Tags.Content = TagRow(task);
        if (tile.Tags.HorizontalOffset != 0) tile.Tags.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        return true;
    }

    private Tile BuildTile(JsonObject task, Tile? old)
    {
        string id = task.Str("id");
        var file = ViewerMedia.Assets(task).FirstOrDefault(a => a.Output);
        var target = new CardTarget(task, file);
        bool blur = privacy.IsHidden(id), running = task.Str("status") == "running";
        bool starred = task.Flag("isFavorite"), stored = task.Flag("isArchived");
        var url = file?.Preview ?? "";
        var image = new Image { Stretch = Stretch.UniformToFill };
        var preview = Cover(task, file, image, blur, out var placeholder);
        var stamp = ViewerUi.Line("", 12);
        var badge = StampButton(target, image, stamp);
        if (old != null && old.Blurred == blur && old.Url == url && url != "") image.Source = old.Thumbnail.Source;
        var badges = Ui.Row(); badges.Spacing = 4; badges.Margin = new(6);
        badges.VerticalAlignment = VerticalAlignment.Top; badges.HorizontalAlignment = HorizontalAlignment.Left;
        if (task.Str("taskType") == "video") badges.Children.Add(OverlayLabel(Localize.T("视频")));
        badges.Children.Add(badge);
        var title = ViewerUi.Line(CardPrompt(task), 14, false, 3);
        title.LineHeight = 22; title.VerticalAlignment = VerticalAlignment.Top; title.IsHitTestVisible = false;
        Theme(title, dark => title.Foreground = Paint(dark ? 0xd1d5db : 0x374151));
        var tags = CardTags(task);
        var star = ActionIcon(starred ? Localize.T("取消收藏") : L("收藏记录", "Favorite"), Mark.Star, () => Change(target.Data, "isFavorite"), starred);
        var store = ActionIcon(stored ? Localize.T("取消归档") : L("归档记录", "Archive"), Mark.Archive, () => Change(target.Data, "isArchived"), stored);
        var reuse = ActionIcon(Localize.T("复用配置"), Mark.Reuse, () => app.Reuse(target.Data));
        var edit = ActionIcon(L("编辑输出", "Edit outputs"), Mark.Edit, () => app.EditOutputs(target.Data));
        edit.IsEnabled = task.Arr("outputImages").Count > 0;
        if (!edit.IsEnabled) edit.Opacity = .3;
        var remove = ActionIcon(Localize.T("删除记录"), Mark.Delete, () => Change(target.Data, "delete"));
        var commands = ViewerUi.Columns((star, true), (store, true), (reuse, true), (edit, true), (remove, true));
        commands.Height = 28; commands.ColumnSpacing = 0; commands.MaxWidth = 160;
        foreach (var b in commands.Children.OfType<Button>()) { b.Width = double.NaN; b.MaxWidth = 28; b.HorizontalAlignment = HorizontalAlignment.Stretch; }
        // The spacer is zero on 640px two-column windows. Keep all five targets
        // inside their cells rather than clipping a fixed-width button row.
        var right = new Grid { Children = { commands } };
        right.SizeChanged += (_, e) => commands.Margin = new(Math.Max(0, e.NewSize.Width - 160), 0, 0, 0);
        var info = ViewerUi.Rows((title, true), (TagStrip(tags), false), (right, false));
        info.RowSpacing = 5; info.Padding = new(12);
        var content = ViewerUi.Columns((preview, false), (info, true)); content.ColumnSpacing = 0;
        var hit = Flat(L("查看详情；按住 Ctrl 多选", "Details · Ctrl-click to select"), "", () => OpenOrSelect(target.Id));
        hit.Tag = "task-hit"; hit.CornerRadius = new(11); hit.HorizontalAlignment = HorizontalAlignment.Stretch; hit.VerticalAlignment = VerticalAlignment.Stretch;
        hit.Resources["ButtonBackgroundPointerOver"] = Paint(0, 0);
        hit.Resources["ButtonBackgroundPressed"] = Paint(0x94a3b8, 16);
        hit.ContextFlyout = ContextActions(task, file, blur);
        if (task.Str("status") == "error") ToolTipService.SetToolTip(hit, task.Str("error", Localize.T("生成失败")));
        var ring = new Border { IsHitTestVisible = false, CornerRadius = new(11), BorderThickness = new(2) };
        var body = new Grid { Children = { hit, content, badges, ring } };
        var box = Flat(Localize.T("选择这条记录"), Icon(Mark.Tick, 13, 0xffffff), () => ToggleSelection(target.Id), 20);
        box.CornerRadius = new(10); box.Background = Paint(0x3b82f6); box.Margin = new(0, 8, file == null ? 8 : 40, 0);
        box.HorizontalAlignment = HorizontalAlignment.Right; box.VerticalAlignment = VerticalAlignment.Top;
        box.Resources["ButtonBackgroundPointerOver"] = Paint(0x2563eb);
        body.Children.Add(box);
        Button? privacyButton = null;
        if (file != null)
        {
            string tip = blur ? L("取消模糊预览图", "Unblur preview") : L("模糊预览图", "Blur preview");
            privacyButton = Flat(tip, Icon(blur ? Mark.Eye : Mark.Hide, 16, 0xffffff), () => ToggleCover(target.Id), 28);
            privacyButton.Background = blur ? Paint(0x3b82f6, 218) : Paint(0, 102);
            privacyButton.Resources["ButtonBackgroundPointerOver"] = blur ? Paint(0x2563eb) : Paint(0, 145);
            privacyButton.BorderThickness = new(1); privacyButton.BorderBrush = Paint(0xffffff, 78);
            privacyButton.CornerRadius = new(14); privacyButton.Margin = new(0, 8, 8, 0);
            privacyButton.HorizontalAlignment = HorizontalAlignment.Right; privacyButton.VerticalAlignment = VerticalAlignment.Top;
            body.Children.Add(privacyButton);
        }
        var shell = new Border { Child = body, Height = CardHeight, CornerRadius = new(12), BorderThickness = new(1) };
        shell.SizeChanged += (_, e) => {
            double width = e.NewSize.Width;
            preview.Width = width < 292 ? Math.Max(80, width - 132) : 160;
            info.Padding = width < 332 ? new(6, 12, 6, 12) : new(12);
        };
        bool hover = false;
        void Skin(bool dark)
        {
            shell.Background = Paint(dark ? hover ? 0x27272a : 0x18181b : 0xffffff);
            shell.BorderBrush = running ? Paint(0x60a5fa) : dark ? Paint(0xffffff, (byte)(hover ? 46 : 21)) : Paint(hover ? 0xd1d5db : 0xe5e7eb);
            shell.Translation = new(0, 0, hover ? 12 : 0);
        }
        Theme(shell, Skin);
        shell.PointerEntered += (_, _) => { hover = true; shell.Shadow ??= new ThemeShadow(); Skin(Dark(shell)); };
        shell.PointerExited += (_, _) => { hover = false; Skin(Dark(shell)); };
        WireTouch(hit, target);
        return new(target, shell, ring, box, image, blur, app.Prefs.Flag("showUsageCodeAliasOnTaskCard"), title, stamp, tags, commands, privacyButton, hit, preview, badge, placeholder);
    }
}
