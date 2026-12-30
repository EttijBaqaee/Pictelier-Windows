using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Pictelier;

internal sealed partial class Studio
{
    // Keep the underlying controls mounted. In particular, Unloaded cancels
    // media reads, clears one-time codes and retires in-progress form edits.
    private readonly Grid sheets = new();
    private readonly ContentControl workspaceLayer = new() { IsTabStop = false,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private sealed record Sheet(string Route, string Parent, Grid Layer, Border Card, Border Host, Button Close, Control? Origin);
    private readonly List<Sheet> stack = [];
    private Border ActiveHost => stack.Count == 0 ? body : stack[^1].Host;
    private Control? editorOrigin;

    private Control? Focused() => shell.XamlRoot == null ? null : FocusManager.GetFocusedElement(shell.XamlRoot) as Control;
    private void RestoreFocus(Control? target)
    {
        var top = stack.LastOrDefault();
        DispatcherQueue.TryEnqueue(() => {
            if (done || top != stack.LastOrDefault() || overlay.Visibility == Visibility.Visible || dialogOpen) return;
            if (target is { IsLoaded: true, IsEnabled: true } && target.Focus(FocusState.Programmatic)) return;
            if (top != null) top.Close.Focus(FocusState.Programmatic);
            else actions.Children.OfType<Button>().FirstOrDefault()?.Focus(FocusState.Programmatic);
        });
    }

    private void MountSurfaces()
    {
        workspaceLayer.Content = main;
        desktopSurface.Content = new Grid { Children = { workspaceLayer, sheets } };
        shell.Children.Add(desktopSurface); shell.Children.Add(overlay); shell.Children.Add(toast);
        sheets.KeyDown += (_, e) => {
            if (e.Handled || stack.Count == 0 || dialogOpen || overlay.Visibility == Visibility.Visible) return;
            if (e.Key == VirtualKey.Escape) { e.Handled = true; Dismiss(); }
            else if (e.Key is VirtualKey.Left or VirtualKey.Right && ActiveHost.Child is DetailPage detail &&
                     Focused() is not (Slider or ComboBox or TextBox or PasswordBox))
                e.Handled = detail.Step(e.Key == VirtualKey.Left ? -1 : 1);
        };
    }

    private void Dismiss()
    {
        if (stack.Count == 0 || dialogOpen || transition || exitRequested || pendingExit != null || overlay.Visibility == Visibility.Visible) return;
        PopSheet();
    }

    internal void CloseDetails() { if (page == "detail") Dismiss(); }

    private void PopSheet(bool restore = true)
    {
        var item = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        sheets.Children.Remove(item.Layer);
        item.Host.Child = null;
        page = item.Parent;
        if (stack.Count > 0) stack[^1].Layer.Visibility = Visibility.Visible;
        else workspaceLayer.IsEnabled = workspaceLayer.IsHitTestVisible = true;
        if (!restore) return;
        if (item.Route is "providers" or "settings") composer?.RefreshProviders();
        if (item.Route is "detail" or "backup" or "settings" or "sync") gallery?.RefreshInPlace();
        RestoreFocus(item.Origin);
    }

    private void ClearSheets()
    {
        var destination = page;
        while (stack.Count > 0) PopSheet(false);
        page = destination;
    }

    private void ShowSheet(string route, FrameworkElement content)
    {
        if (dialogOpen || overlay.Visibility == Visibility.Visible || done || exitRequested) return;
        if (IsAdmin && connected && (work == null || body.Child != work)) {
            page = "home";
            SetPage(HomeView());
        }
        if (page == route && stack.Count > 0) PopSheet(false);
        var origin = Focused();
        var host = new Border { Child = content };
        var close = ViewerUi.Icon(Localize.T("关闭") + "  Esc", "\uE8BB", Dismiss);
        close.Width = close.Height = 34; close.CornerRadius = new(17);
        var parent = ViewerUi.Icon(Localize.T("返回"), "\uE72B", Dismiss);
        parent.Visibility = stack.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var heading = ViewerUi.Line(Localize.T(route switch {
            "detail" => "作品详情", "settings" => "设置", "announcements" => "最近公告", "sync" => "跨实例同步",
            "providers" => "API 配置", "distribution" => "分发管理", "backup" => "备份与维护", "account" => "管理员账户",
            "events" => "使用流水", "reminderAdmin" => "公告管理", "updates" => "应用更新", "portable" => "便携设置",
            "recovery" => "凭据恢复中心", "message" => "公告", _ => "绘坊 · Pictelier" }), 17);
        heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var bar = ViewerUi.Columns((parent, false), (heading, true), (close, false));
        if (route == "settings") {
            var help = Ui.Button(U("操作指南", "Help"), () => Navigate("help"));
            bar.Children.Clear();
            var icon = new Image { Width = 24, Height = 24, Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Icon.png")) };
            bar = ViewerUi.Columns((icon,false), (heading,true), (help,false), (Ui.Text(WindowsBuild.Display,11,false,true),false), (close,false));
        }
        bar.Margin = new Thickness(18, 9, 12, 9);
        var line = new Border { Height = 1, Background = ViewerUi.Tint(32, 128, 136, 153) };
        var panel = ViewerUi.Rows((bar, false), (line, false), (host, true));
        panel.Tag = heading;
        panel.TabFocusNavigation = KeyboardNavigationMode.Cycle;
        var card = new Border { Child = panel, CornerRadius = new(24), BorderThickness = new(1),
            Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 32),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var backdrop = new Border { Background = ViewerUi.Tint(143, 8, 12, 21) };
        var layer = new Grid { Children = { backdrop, card } };
        void PaintCard() {
            bool dark = shell.ActualTheme == ElementTheme.Dark;
            card.Background = CardStyle.Paint(dark ? 0x1c1c1f : 0xffffff, 249);
            card.BorderBrush = dark ? ViewerUi.Tint(35, 255, 255, 255) : ViewerUi.Tint(205, 255, 255, 255);
        }
        void Fit(double width, double height) {
            double cap = route switch { "detail" => 896, "settings" => 512, "account" or "message" or "help" => 710,
                "updates" or "announcements" or "recovery" => 848,
                "sync" or "backup" or "portable" => 968, _ => 1120 };
            card.Width = Math.Clamp(width - (route is "detail" or "settings" ? 32 : width < 700 ? 24 : 64), 0, cap);
            card.Height = route == "settings" ? height * .85 : Math.Min(height * (height < 540 ? .96 : .90), route switch {
                "account" or "message" or "help" => 610, "detail" => 808, _ => 880 });
        }
        layer.ActualThemeChanged += (_, _) => PaintCard(); PaintCard();
        layer.SizeChanged += (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
        Fit(shell.ActualWidth, shell.ActualHeight);
        backdrop.Tapped += (_, e) => { e.Handled = true; if (stack.LastOrDefault()?.Layer == layer) Dismiss(); };
        var sheet = new Sheet(route, page, layer, card, host, close, origin);
        if (stack.Count > 0) stack[^1].Layer.Visibility = Visibility.Collapsed;
        workspaceLayer.IsEnabled = workspaceLayer.IsHitTestVisible = false;
        page = route; stack.Add(sheet); sheets.Children.Add(layer);
        Localize.Apply(content);
        RestoreFocus(close);
    }
}
