using Microsoft.UI.Xaml.Media;
using static Pictelier.CardStyle;

namespace Pictelier;

internal sealed partial class DetailPage
{
    private readonly StackPanel parameterSection;
    private readonly Grid parameterGrid = new() { ColumnSpacing = 8, RowSpacing = 8,
        ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
    private readonly StackPanel referenceSection = new() { Spacing = 8 };
    private CancellationTokenSource? referenceLoad;
    private bool referencesHidden;

    // The API may return different sizes/quality per output. Count is task-wide.
    private void ShowParameters(JsonObject task)
    {
        parameterGrid.Children.Clear();
        parameterGrid.RowDefinitions.Clear();
        var p = task.Obj("params");
        var actual = task.Obj("actualParamsByImage")[selectedId] as JsonObject;
        void Cell(string key, string title, string value, string? response = null, bool mismatch = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var label = Ui.Text(title, 12);
            var text = Ui.Text(value, 12, true); text.IsTextSelectionEnabled = true;
            FrameworkElement line = text;
            if (response != null && value != response)
            {
                var badge = Tag(response, L("API 实际响应值", "Actual API response") + ": " + response, mismatch: mismatch);
                var returned = (TextBlock)badge.Child;
                returned.TextWrapping = TextWrapping.Wrap; returned.MaxLines = 0;
                badge.Padding = new(4, 2, 4, 2);
                line = new ViewerWrap(text, Ui.Text("|", 12, false, true), badge);
            }
            var stack = Ui.Stack(label, line); stack.Spacing = 2;
            var cell = new Border { Tag = key, Child = stack, Padding = new(12, 8, 12, 8), CornerRadius = new(8) };
            Theme(cell, dark => {
                cell.Background = dark ? Paint(0xffffff, 8) : Paint(0xf9fafb);
                label.Foreground = Paint(dark ? 0xa1a1aa : 0x6b7280);
                text.Foreground = Paint(dark ? 0xd1d5db : 0x374151);
            });
            int i = parameterGrid.Children.Count;
            if (i % 2 == 0) parameterGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(cell, i % 2); Grid.SetRow(cell, i / 2);
            parameterGrid.Children.Add(cell);
        }
        void ParameterCell(string key, string label)
        {
            var (requested, display, changed) = Parameter(task, key, actual);
            Cell(key, label, requested, display, changed);
        }
        if (task.Str("taskType") == "video")
        {
            Cell("type", "类型", Localize.T("视频")); Cell("aspect_ratio", "比例", p.Str("aspect_ratio", "auto"));
            Cell("resolution", "分辨率", p.Str("resolution", "480p")); Cell("duration", "时长", p.Str("duration", "6") + "s");
            return;
        }
        ParameterCell("size", "尺寸"); ParameterCell("quality", "质量");
        ParameterCell("output_format", "格式"); ParameterCell("moderation", "审核"); ParameterCell("n", "数量");
        Cell("complexity", "规划程度", p.Str("complexity")); Cell("frame_count", "帧数", p.Str("frame_count"));
        Cell("frame_duration_ms", "每帧毫秒", p.Str("frame_duration_ms"));
        Cell("profile", "API 配置", task.Str("providerProfileName"));
        Cell("bytes", "图片大小", ViewerMedia.FormatBytes(ViewerMedia.Number(task.Obj("imageBytesById")[selectedId])));
        if (app.IsAdmin) Cell("model", "模型", task.Str("providerProfileModel"));
        if (p["output_compression"] != null) ParameterCell("output_compression", "压缩率");
    }

    private void ClearReferences()
    {
        referenceLoad?.Cancel(); referenceLoad?.Dispose(); referenceLoad = null;
        referenceSection.Children.Clear();
        referenceSection.Visibility = Visibility.Collapsed;
    }

    private void ShowReferences(JsonObject task)
    {
        ClearReferences();
        referencesHidden = ViewerPrivacy.For(app).IsHidden(id);
        var assets = ViewerMedia.Assets(task);
        var layer = assets.FirstOrDefault(a => a.Id == task.Str("maskImageId"));
        var inputs = assets.Where(a => !a.Output && a != layer).ToArray();
        if (inputs.Length == 0 || life == null) return;
        referenceLoad = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        var ct = referenceLoad.Token;
        var copy = ViewerUi.Icon(Localize.T("复制参考图"), "\uE8C8", () => _ = app.Run(() => ViewerMedia.CopyAsync(app, inputs[0], ct)));
        copy.Height = copy.Width = 24; copy.Background = Paint(0, 0);
        referenceSection.Children.Add(Ui.Row(Ui.Text("参考图", 12, true, true), copy));
        var row = new ViewerWrap();
        referenceSection.Children.Add(row);
        referenceSection.Visibility = Visibility.Visible;
        foreach (var file in inputs)
        {
            bool target = layer != null && file.Id == task.Str("maskTargetImageId");
            bool markup = task.Obj("params").Str("annotation_mode") == "markup";
            var image = new Image { Stretch = Stretch.UniformToFill };
            var hint = new FontIcon { Glyph = referencesHidden ? "\uED1A" : "\uEB9F", FontSize = 20, Opacity = .55 };
            image.ImageOpened += (_, _) => hint.Visibility = Visibility.Collapsed;
            var tile = new Grid { CornerRadius = new(6), Children = { hint, image } };
            if (target)
            {
                var text = Ui.Text(markup ? "MARKUP" : "MASK", 8, true); text.Foreground = Paint(0xffffff);
                tile.Children.Add(new Border { Child = text, Background = Paint(0x3b82f6, 230), CornerRadius = new(4),
                    Padding = new(5, 1, 5, 1), Margin = new(3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
            }
            var button = Flat(file.Description, tile, () => {
                if (ct.IsCancellationRequested) return;
                Viewer.Open(app, task, file.Id, _ => {
                    if (current == null || referencesHidden == ViewerPrivacy.For(app).IsHidden(id)) return;
                    if (preview.Child is Viewer viewer) viewer.RefreshPrivacy(); else ShowReferences(current);
                }, outputs: false);
            }, 64);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.VerticalContentAlignment = VerticalAlignment.Stretch;
            button.BorderThickness = new(target ? 2 : 1);
            Theme(button, dark => button.BorderBrush = target ? Paint(0x3b82f6) : dark ? Paint(0xffffff, 22) : Paint(0xe5e7eb));
            row.Children.Add(button);
            if (!referencesHidden) _ = LoadReferenceAsync(image, file, target ? layer : null, markup, ct);
        }
    }

    private async Task LoadReferenceAsync(Image image, ViewerAsset file, ViewerAsset? layer, bool markup, CancellationToken ct)
    {
        try
        {
            ImageSource? photo = null;
            if (layer != null)
            {
                try { photo = await ViewerMedia.LayerPreviewAsync(app, file, layer, markup ? "markup" : "mask", ct); }
                catch (Exception) when (!ct.IsCancellationRequested) { /* Fall back to the base image. */ }
            }
            photo ??= await ViewerMedia.PictureAsync(app, file.Preview.Length > 0 ? file.Preview : file.Route, 144, ct);
            if (!ct.IsCancellationRequested && !ViewerPrivacy.For(app).IsHidden(id)) image.Source = photo;
        }
        catch (Exception) { /* Leave a clickable placeholder for an unavailable thumbnail. */ }
    }
}
