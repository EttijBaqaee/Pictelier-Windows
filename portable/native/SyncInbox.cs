namespace Pictelier;

internal sealed partial class SyncPage
{
    private JsonArray? messages;
    private bool inboxWriting;

    private void BuildInbox() => inbox.Children.Add(Ui.Card(Hint("正在读取管理员站内信…")));

    private void SetUnread(int count) => tabs[2].Content = count > 0 ? $"站内信 ({count})" : "站内信";

    private void SetInbox(JsonArray next)
    {
        if (JsonNode.DeepEquals(messages, next)) return;
        messages = next;
        var unreadIds = next.OfType<JsonObject>().Where(item => !item.Flag("read"))
            .Select(item => item.Str("id")).Where(id => id.Length > 0).ToArray();
        SetUnread(unreadIds.Length);
        inbox.Children.Clear();
        var header = Ui.Stack(Ui.Text("管理员站内信", 15, true));
        var readIds = next.OfType<JsonObject>().Where(item => item.Flag("read"))
            .Select(item => item.Str("id")).Where(id => id.Length > 0).ToArray();
        var mark = Command("全部标为已读", token => ChangeInboxAsync(unreadIds, token), true);
        var remove = Command("删除全部已读", token => ChangeInboxAsync(readIds, token, true));
        mark.IsEnabled = unreadIds.Length > 0;
        remove.IsEnabled = readIds.Length > 0;
        header.Children.Add(new ViewerWrap(mark, remove));
        if (next.Count == 0) header.Children.Add(Hint("暂无站内信。"));
        inbox.Children.Add(Ui.Card(header));
        foreach (var message in next.OfType<JsonObject>())
        {
            bool unread = !message.Flag("read");
            var kind = message.Str("reason");
            var title = Localize.T("跨实例同步") + "  ·  " + SlotLabel(message.Num("slot"), kind == "channel-source") + (unread ? Localize.T("  ·  未读") : "");
            string reason = kind switch
            {
                "channel-source" => "接收端已通过主页验证，但未能连接本机同步服务。请检查网络、同步路径和反向代理。",
                "channel-receiver" => ChannelWarning,
                "policy" => "来源端已修改同步策略，请查看该槽位的允许时段和自动同步权限。",
                "grant" => "来源端已停用或撤销此配对授权，已暂停此槽位。请核对来源端配置，重新发码并配对。",
                "source-disabled" => "来源端已关闭同步功能。授权和定时计划保留，重新启用后可重试。",
                "paused" => "来源端已暂停被同步。授权保留，恢复后可手动重试或等待下次定时同步。",
                _ => "无法连接来源端。请核对来源端开关、地址、版本和网络。定时计划保留。"
            };
            var id = message.Str("id");
            var trash = ViewerUi.Icon(Localize.T("删除站内信"), "\uE74D", () => {
                if (lifetime != null) _ = app.Run(() => ChangeInboxAsync([id], lifetime.Token, false));
            });
            var item = Ui.Stack(ViewerUi.Columns((Ui.Text(title, 14, unread), true), (trash, false)), Ui.Text(reason),
                Hint(LocalStamp(Long(message, "createdAt")) + (message.Flag("resolved") ? Localize.T("  ·  已处理") : "")));
            if (unread) item.Children.Add(Command("标为已读", token => ChangeInboxAsync([id], token)));
            inbox.Children.Add(Ui.Card(item));
        }
    }

    private async Task ChangeInboxAsync(string[] ids, CancellationToken token, bool? deleteReadOnly = null)
    {
        if (inboxWriting || ids.Length == 0 || Active) return;
        inboxWriting = true;
        mailFeed.Refresh();
        UpdateEnabled();
        try
        {
            if (deleteReadOnly is bool readOnly)
            {
                string prompt = readOnly ? (Localize.English ? $"Delete the {ids.Length} read messages shown here? Unread messages will be kept." : $"删除当前已读的 {ids.Length} 封站内信？未读消息将保留。") : "确定删除这封站内信？";
                if (!await app.ConfirmAsync(readOnly ? "删除全部已读" : "删除站内信", prompt, "确认删除") || token.IsCancellationRequested || Active) return;
            }
            foreach (var batch in ids.Chunk(50))
            {
                var result = deleteReadOnly.HasValue
                    ? await app.Api.PostAsync(SyncApi + "inbox/delete", new { ids = batch, readOnly = deleteReadOnly.Value }, token)
                    : await app.Api.PostAsync(SyncApi + "inbox/read", new { ids = batch }, token);
                token.ThrowIfCancellationRequested();
                SetInbox(result.AsArray());
            }
            await app.RefreshAuthAsync();
        }
        finally
        {
            inboxWriting = false;
            if (!token.IsCancellationRequested) { UpdateEnabled(); mailFeed.Refresh(); Tick(); }
        }
    }
}
