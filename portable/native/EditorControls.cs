using System.Numerics;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Pictelier;

internal sealed partial class ImageEditor
{
    private readonly Canvas _stage = new() { Background = Paint(20, 91, 123, 164) };
    private readonly ScrollViewer _controls = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly TextBlock _status = Ui.Text("", 13, false, true);
    private readonly TextBlock _size = Ui.Text("", 13, true);
    private readonly TextBlock _hint = Ui.Text("", 13, false, true);
    private readonly TextBlock _zoomLabel = Ui.Text("100%", 13, true);
    private readonly TextBlock _cropLabel = Ui.Text("", 13, true);
    private readonly ProgressRing _progress = new() { Width = 20, Height = 20 };
    private readonly Dictionary<EditorTool, ToggleButton> _tools = [];
    private readonly ComboBox _aspect = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Slider _width = new() { Minimum = 1, Maximum = 256, Value = 12, StepFrequency = 1 };
    private readonly Slider _alpha = new() { Minimum = 5, Maximum = 100, Value = 100, StepFrequency = 1 };
    private readonly Slider _fontSize = new() { Minimum = 8, Maximum = 256, Value = 48, StepFrequency = 1 };
    private readonly CheckBox _fill = new() { Content = "填充图形" };
    private readonly CheckBox _bold = new() { Content = "粗体", IsChecked = true, MinWidth = 70 };
    private readonly CheckBox _italic = new() { Content = "斜体", MinWidth = 70 };
    private readonly TextBox _text = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, PlaceholderText = "输入要添加的文字",
        MinHeight = 70, MaxHeight = 160, MaxLength = 1024
    };
    private readonly ColorPicker _color = new() { Color = Color.FromArgb(255, 239, 68, 68), IsAlphaEnabled = false };
    private readonly CheckBox _hideInk = new() { Content = "暂时隐藏图层" };
    private Button _save = null!, _undoBtn = null!, _redoBtn = null!, _clear = null!;
    private FrameworkElement _paintTools = null!, _colorTools = null!, _widthField = null!, _cropTools = null!,
        _textTools = null!, _selectionTools = null!, _applyStyle = null!;

    private static SolidColorBrush Paint(byte a, byte r, byte g, byte b) => new(Color.FromArgb(a, r, g, b));
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Button ActionButton(string title, Action action, bool primary = false) => Ui.Button(title, () => Guard(action), primary);

    private static Grid Tiles(int columns, params FrameworkElement[] items)
    {
        var g = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < columns; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < items.Length; i++)
        {
            if (i % columns == 0) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var item = items[i];
            item.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (item is ButtonBase b) { b.Padding = new Thickness(4, 5, 4, 5); b.FontSize = 13; }
            Grid.SetRow(item, i / columns); Grid.SetColumn(item, i % columns);
            g.Children.Add(item);
        }
        return g;
    }

    private static StackPanel Range(string name, Slider slider, string suffix = " px")
    {
        var label = Ui.Text("", 13, true);
        void Set() => label.Text = $"{name}   {slider.Value:0}{suffix}";
        slider.ValueChanged += (_, _) => Set();
        AutomationProperties.SetName(slider, name);
        Set();
        var row = Ui.Stack(label, slider);
        row.Spacing = 0;
        return row;
    }

    private Grid BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(14), RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var title = Ui.Text(IsEdit ? "编辑参考图" : IsMask ? "绘制遮罩" : "标注编辑", 20, true);
        _save = Ui.Button(IsEdit ? "保存修改" : IsMask ? "保存遮罩" : "保存标注", () => _ = SaveAsync(false), true);
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var actions = Ui.Row(_progress, Ui.Button("取消", () => Finish(null)), _save);
        Grid.SetColumn(actions, 1);
        header.Children.Add(Ui.Row(title, _status)); header.Children.Add(actions);
        root.Children.Add(header);

        var body = new Grid { RowSpacing = 10, ColumnSpacing = 10 };
        Grid.SetRow(body, 1); root.Children.Add(body);
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(304) });
        var board = new Grid { RowSpacing = 8 };
        board.RowDefinitions.Add(new RowDefinition());
        board.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var zoomOut = ActionButton("－", () => ZoomAt(ViewCenter, _scale / 1.25f));
        var zoomIn = ActionButton("＋", () => ZoomAt(ViewCenter, _scale * 1.25f));
        ToolTipService.SetToolTip(zoomOut, "缩小"); ToolTipService.SetToolTip(zoomIn, "放大");
        var zoom = Ui.Row(zoomOut, _zoomLabel, zoomIn, ActionButton("1:1", () => ZoomAt(ViewCenter, 1)), ActionButton("适应", Fit));
        zoom.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(zoom, 1);
        board.Children.Add(_stage); board.Children.Add(zoom);
        var paper = Ui.Card(board); paper.Padding = new Thickness(8);
        body.Children.Add(paper);
        _controls.Content = BuildControls();
        body.Children.Add(_controls);
        void Reflow(double w)
        {
            bool narrow = w < 740;
            Grid.SetColumn(_controls, narrow ? 0 : 1);
            Grid.SetRow(_controls, narrow ? 1 : 0);
            body.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 304);
            body.RowDefinitions[1].Height = narrow ? new GridLength(.65, GridUnitType.Star) : new GridLength(0);
            _status.MaxWidth = w < 520 ? 0 : 220;
        }
        root.SizeChanged += (_, e) => Reflow(e.NewSize.Width);
        Reflow(_app.Root.ActualWidth);
        return root;
    }

    private FrameworkElement BuildControls()
    {
        _undoBtn = ActionButton("撤销", () => History(false));
        _redoBtn = ActionButton("重做", () => History(true));
        _clear = ActionButton("清空图层", () => Commit(_doc with { Draft = null, Marks = [] }));
        ToolTipService.SetToolTip(_undoBtn, "撤销 · Ctrl+Z");
        ToolTipService.SetToolTip(_redoBtn, "重做 · Ctrl+Y");
        var pane = Ui.Stack(_size, Tiles(3, _undoBtn, _redoBtn, _clear));
        pane.Spacing = 10;
        var options = new List<FrameworkElement>();
        void Tool(EditorTool tool, string title)
        {
            var toggle = new ToggleButton { Content = title, CornerRadius = new CornerRadius(8), MinHeight = 34 };
            toggle.Click += (_, _) => Guard(() => Choose(tool));
            _tools[tool] = toggle;
            options.Add(toggle);
        }
        if (!IsMask) Tool(EditorTool.Select, "选择");
        Tool(EditorTool.Pan, "平移");
        if (IsEdit) Tool(EditorTool.Crop, "裁剪");
        Tool(EditorTool.Pen, "画笔"); Tool(EditorTool.Erase, "橡皮擦");
        if (!IsMask)
        {
            Tool(EditorTool.Text, "文字"); Tool(EditorTool.Line, "直线"); Tool(EditorTool.Arrow, "箭头");
            Tool(EditorTool.Box, "矩形"); Tool(EditorTool.Oval, "椭圆"); Tool(EditorTool.Triangle, "三角形");
        }
        pane.Children.Add(Tiles(3, options.ToArray()));
        pane.Children.Add(_hint);
        _aspect.ItemsSource = new[] { "自由裁剪", "原图比例", "1:1", "4:3", "3:4", "3:2", "2:3", "16:9", "9:16", "21:9" };
        _aspect.SelectedIndex = 0;
        _aspect.SelectionChanged += (_, _) => Guard(ResetCrop);
        _cropTools = Ui.Stack(Ui.Field("裁剪比例", _aspect), _cropLabel,
            Tiles(2, ActionButton("取消裁剪", () => Choose(EditorTool.Select)), ActionButton("应用裁剪", ApplyCrop, true)));
        pane.Children.Add(_cropTools);
        _selectionTools = Ui.Stack(Ui.Text("已选对象", 13, true),
            Tiles(2, ActionButton("水平翻转", () => ModifySelected(flipX: true)), ActionButton("垂直翻转", () => ModifySelected(flipY: true)),
                ActionButton("左转 15°", () => ModifySelected(degrees: -15)), ActionButton("右转 15°", () => ModifySelected(degrees: 15)),
                ActionButton("缩小对象", () => ModifySelected(.9f)), ActionButton("放大对象", () => ModifySelected(1.1f)),
                ActionButton("移至顶层", RaiseSelected), ActionButton("删除对象", DeleteSelected)));
        pane.Children.Add(_selectionTools);
        _textTools = Ui.Stack(Ui.Field("文字内容", _text), Range("字号", _fontSize), Ui.Row(_bold, _italic));
        _width.Value = IsMask ? 64 : IsEdit ? 34 : 12;
        _widthField = Range("笔刷大小", _width);
        _colorTools = Ui.Stack(BuildColors(), Range("不透明度", _alpha, "%"));
        _applyStyle = ActionButton("应用到所选对象", ApplyStyle, true);
        _applyStyle.HorizontalAlignment = HorizontalAlignment.Stretch;
        _paintTools = Ui.Stack(_textTools, _widthField, _fill, _colorTools, _applyStyle);
        pane.Children.Add(_paintTools);
        if (IsMask)
        {
            var opacity = new Slider { Minimum = 10, Maximum = 100, Value = 58, StepFrequency = 1 };
            opacity.ValueChanged += (_, _) => _ink.Opacity = opacity.Value / 100;
            _ink.Opacity = .58;
            pane.Children.Add(Range("蓝色预览浓度", opacity, "%"));
            pane.Children.Add(Ui.Text("蓝色区域将重绘。预览浓度不会改变遮罩 PNG 的透明度。", 13, false, true));
        }
        else if (IsEdit)
        {
            pane.Children.Add(Ui.Text("画布变换", 13, true));
            pane.Children.Add(Tiles(2,
                ActionButton("左转 90°", () => Commit(_doc.Rotate(false))), ActionButton("右转 90°", () => Commit(_doc.Rotate(true))),
                ActionButton("水平翻转", () => Commit(_doc.Flip(true))), ActionButton("垂直翻转", () => Commit(_doc.Flip(false)))));
            pane.Children.Add(Tiles(2, ActionButton("文件贴图", () => _ = StickerAsync(false)), ActionButton("粘贴图片", () => _ = StickerAsync(true))));
        }
        else pane.Children.Add(Ui.Text("保存时原图与透明 PNG 标注层会分别保留。", 13, false, true));
        _hideInk.Click += (_, _) => _ink.Visibility = Visible(_hideInk.IsChecked != true);
        pane.Children.Add(_hideInk);
        var export = Ui.Button(IsEdit ? "导出 PNG" : IsMask ? "导出遮罩 PNG" : "导出标注层 PNG", () => _ = SaveAsync(true));
        export.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (IsEdit)
            pane.Children.Add(Tiles(2, ActionButton("恢复原图", () => Commit(new(_source.Width, _source.Height, Matrix3x2.Identity, null, []))), export));
        else pane.Children.Add(export);
        pane.Children.Add(Ui.Text("滚轮或双指缩放 · 中键拖动画布\nCtrl+Z 撤销 · Ctrl+Y 重做 · Ctrl+S 保存", 12, false, true));
        var card = Ui.Card(pane); card.Padding = new Thickness(13);
        return card;
    }

    private UIElement BuildColors()
    {
        var row = Ui.Row(); row.Spacing = 5;
        foreach (var rgb in new[] { 0xef4444, 0xf59e0b, 0x22c55e, 0x3b82f6, 0x8854e8, 0xffffff, 0x171b23 })
        {
            var c = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            var swatch = new Button { Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(2),
                Content = new Border { Background = new SolidColorBrush(c), Width = 18, Height = 18, CornerRadius = new CornerRadius(5) } };
            swatch.Click += (_, _) => _color.Color = c;
            AutomationProperties.SetName(swatch, $"颜色 #{rgb:X6}");
            row.Children.Add(swatch);
        }
        var sample = new Border { Background = new SolidColorBrush(_color.Color), Width = 18, Height = 18, CornerRadius = new CornerRadius(4) };
        _color.ColorChanged += (_, e) => sample.Background = new SolidColorBrush(e.NewColor);
        var custom = new Button { Content = Ui.Row(sample, Ui.Text("自定义颜色", 13)), Flyout = new Flyout { Content = _color } };
        return Ui.Stack(row, custom);
    }

    private void Choose(EditorTool tool)
    {
        if (_drag != Drag.None) { UpdateTools(); return; }
        _tool = tool;
        _selected = -1;
        _crop = null;
        if (tool == EditorTool.Crop) ResetCrop();
        if (tool != EditorTool.Pan) ShowInk();
        UpdateTools();
    }

    private void ShowInk()
    {
        _hideInk.IsChecked = false;
        _ink.Visibility = Visibility.Visible;
    }

    private void UpdateTools()
    {
        foreach (var (tool, button) in _tools) button.IsChecked = tool == _tool;
        _undoBtn.IsEnabled = _undo.Count > 0;
        _redoBtn.IsEnabled = _redo.Count > 0;
        _clear.IsEnabled = _doc.Draft != null || _doc.Marks.Length > 0;
        _size.Text = $"{_doc.Width} × {_doc.Height} px";
        var selected = Selected;
        var t = selected?.Tool ?? _tool;
        _cropTools.Visibility = Visible(_tool == EditorTool.Crop);
        _selectionTools.Visibility = Visible(selected != null);
        _paintTools.Visibility = Visible(t is not (EditorTool.Select or EditorTool.Pan or EditorTool.Crop or EditorTool.Sticker));
        _textTools.Visibility = Visible(t == EditorTool.Text);
        _widthField.Visibility = Visible(t != EditorTool.Text);
        _fill.Visibility = Visible(t is EditorTool.Box or EditorTool.Oval or EditorTool.Triangle);
        _colorTools.Visibility = Visible(!IsMask && t != EditorTool.Erase);
        _applyStyle.Visibility = Visible(selected != null);
        _hint.Text = _tool switch
        {
            EditorTool.Select when selected != null => "拖动对象可移动，拖动角点可缩放。修改样式后请点应用。",
            EditorTool.Select => "单击选中已添加的文字、贴图或图形。",
            EditorTool.Crop => "拖动角点或框外重选范围。框内可平移。",
            EditorTool.Pan => "按住并拖动查看放大的图片。",
            EditorTool.Text => "输入文字后，点按图片放置。",
            EditorTool.Erase => IsMask ? "擦去不需要重绘的蓝色区域。" : "只擦除绘制内容，不改变底图。",
            EditorTool.Pen => IsMask ? "涂抹要重绘的区域，按住 Alt 可临时擦除。" : "在图片上拖动绘制，按住 Alt 可临时擦除。",
            _ => "在图片上按住并拖动绘制。"
        };
        DrawGuides();
    }

    private void ReadStyle(EditorMark m)
    {
        if (m.Tool is EditorTool.Erase or EditorTool.Sticker) return;
        _color.Color = Color.FromArgb(255, (byte)(m.Color >> 16), (byte)(m.Color >> 8), (byte)m.Color);
        _alpha.Value = Math.Round((m.Color >> 24) * 100d / 255);
        if (m.Tool != EditorTool.Text) _width.Value = m.Width;
        _fill.IsChecked = m.Filled;
        if (m.Tool == EditorTool.Text)
        {
            _text.Text = m.Text; _bold.IsChecked = m.Bold; _italic.IsChecked = m.Italic; _fontSize.Value = m.FontSize;
        }
    }

    private EditorMark StyleMark(EditorMark m)
    {
        var c = _color.Color;
        uint argb = IsMask ? 0xff3b82f6u : (uint)Math.Round(_alpha.Value * 255 / 100) << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
        m = m with { Width = (float)_width.Value, Color = argb,
            Filled = (m.Tool is EditorTool.Box or EditorTool.Oval or EditorTool.Triangle) && _fill.IsChecked == true };
        if (m.Tool != EditorTool.Text) return m;
        if (string.IsNullOrWhiteSpace(_text.Text)) throw new InvalidOperationException("请先填写文字内容，再点击图片放置。");
        return EditorRenderer.Measure(m with { Text = _text.Text, Width = 1, FontSize = (float)_fontSize.Value,
            Bold = _bold.IsChecked == true, Italic = _italic.IsChecked == true });
    }

    private void ApplyStyle()
    {
        if (Selected is { } item) { ShowInk(); Replace(StyleMark(item)); }
    }
}
