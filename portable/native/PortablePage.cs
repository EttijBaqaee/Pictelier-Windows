using System.Text.RegularExpressions;

namespace Pictelier;

internal sealed partial class PortablePage : UserControl
{
    private readonly Studio app;
    private CancellationTokenSource? lifetime;
    private SetupForm? form;

    public PortablePage(Studio app)
    {
        this.app = app;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Loaded += (_, _) =>
        {
            if (lifetime != null) return;
            lifetime = new CancellationTokenSource();
            var token = lifetime.Token;
            _ = app.Run(() => LoadAsync(token));
        };
        Unloaded += (_, _) =>
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            form?.ClearSecrets();
            form = null;
        };
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        var card = Ui.Card(Ui.Stack(new ProgressRing { IsActive = true, Width = 32, Height = 32 },
            Ui.Text("正在读取绘坊本机设置…", 16, true)));
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        Content = card;
        try
        {
            var state = await app.ReadConfigAsync().WaitAsync(token);
            if (token.IsCancellationRequested) return;
            if (state["first"] is not JsonValue first || !first.TryGetValue<bool>(out _) ||
                state["revision"] is not JsonValue revision || !revision.TryGetValue<string>(out var id) ||
                string.IsNullOrEmpty(id) || state["config"] is not JsonObject) throw new InvalidDataException();
            form = new SetupForm(app, state, token);
            Content = form.Build();
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            form?.ClearSecrets();
            form = null;
            var fresh = ex is ApiError { Status: 403 } or InvalidDataException;
            string message = ex switch
            {
                ApiError api => SafeMessage(api.Message),
                InvalidDataException => "设置数据不完整。请从当前版本的绘坊或托盘重新打开设置。",
                _ => "无法连接绘坊本机服务。请确认绘坊仍在运行，再重试。"
            };
            var retry = fresh ? Ui.Button("重新打开设置", () => app.Send("settings"), true)
                : Ui.Async("重新连接", app, () => LoadAsync(token), true);
            card.Child = Ui.Stack(Ui.Text("暂时无法打开设置", 20, true), Ui.Text(message), retry);
            card.MaxWidth = 480;
        }
    }

    internal static string SafeMessage(string text, params string[] hidden)
    {
        foreach (string value in hidden.OrderByDescending(s => s.Length))
            if (value.Length > 0) text = text.Replace(value, "••••", StringComparison.Ordinal);
        return Regex.Replace(text, @"https?://[^\s]+", "[本机地址]", RegexOptions.IgnoreCase);
    }
}
