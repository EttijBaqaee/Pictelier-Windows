namespace Pictelier;

internal sealed partial class DistributionPage
{
    private void ShowForm(string title, StackPanel form)
    {
        _codesPanel.Children.Clear();
        _codesPanel.Children.Add(Ui.Row(Ui.Button("返回列表", ShowCodes), Ui.Text(title, 20, true)));
        _codesPanel.Children.Add(Ui.Card(form));
        ScrollToStart();
    }

    private static string QuotaKey(bool video) => video ? "providerVideoQuotas" : "providerImageQuotas";
    private static string UsedKey(bool video) => video ? "providerUsedVideoCredits" : "providerUsedImageCredits";
    private static bool IsShared(JsonObject code, bool video) =>
        code[QuotaKey(video)] == null && code[video ? "videoQuota" : "imageQuota"] != null;

    private void EditCode(JsonObject? original)
    {
        bool creating = original == null;
        var code = original ?? new JsonObject();
        var name = new TextBox { Text = code.Str("name"), PlaceholderText = creating ? "留空自动命名" : "填写使用码名称" };
        var tier = Choice(code.Str("userTier", "free") == "free" ? 0 : 1, "免费", "付费");
        var allowed = (code["allowedProviderProfileIds"] as JsonArray)?.Select(n => n!.ToString()).ToHashSet();
        var scope = Choice(allowed == null ? 0 : allowed.Count == 0 ? 2 : 1, "全部节点（含以后新增）", "仅勾选的节点", "无节点权限");
        var form = Ui.Stack(Pair(Ui.Field("使用码名称", name, "最多 32 个中文字符，英文和数字按半个计算。"),
            Ui.Field("用户套餐", tier, "套餐只标记用户类型，额度在下方设置。")), Ui.Field("节点授权", scope),
            Ui.Text("额度填写累计上限，包含已用额度。0 表示没有额度。取消授权不会清空节点额度。", 13, muted: true));

        var checks = new Dictionary<string, CheckBox>();
        var captions = new Dictionary<string, TextBlock>();
        var inputs = new Dictionary<string, TextBox>();
        foreach (bool video in new[] { false, true })
        {
            string kind = video ? "视频" : "图片";
            string key = QuotaKey(video);
            var profiles = _profiles.Where(p => IsVideo(p) == video).ToList();
            form.Children.Add(Ui.Text($"{kind}额度", 16, true));
            if (IsShared(code, video))
            {
                int available = code.Num(video ? "remainingVideoCredits" : "remainingImageCredits");
                form.Children.Add(Ui.Text($"当前使用共享额度，剩余 {available}。留空保留原设置；填写后将改为按节点计量，替代共享额度。", 13, muted: true));
            }
            if (profiles.Count == 0) form.Children.Add(Ui.Text($"暂无{kind}节点。", 13, muted: true));
            foreach (var profile in profiles)
            {
                string id = profile.Str("id");
                string label = ProfileLabel(profile);
                var check = new CheckBox { Content = Ui.Text(label), IsChecked = allowed == null || allowed.Contains(id) };
                var caption = Ui.Text(label);
                var node = Ui.Stack(check, caption);
                node.Spacing = 0;
                var box = NumericInput(code.Obj(key)[id], IsShared(code, video) ? "保留共享额度" : "0");
                int used = code.Obj(UsedKey(video)).Num(id);
                form.Children.Add(Pair(node, Ui.Field($"{kind}上限 · 已用 {used}", box)));
                inputs[id] = box;
                checks[id] = check;
                captions[id] = caption;
            }
        }
        // Preserve unlisted profile IDs when changing an existing selection, but allow explicit removal.
        if (allowed != null)
        {
            foreach (var id in allowed.Where(id => !checks.ContainsKey(id)))
            {
                var check = new CheckBox { Content = Ui.Text("未列出的节点 · " + id), IsChecked = true };
                checks[id] = check;
                form.Children.Add(check);
            }
        }
        void UpdateAccess()
        {
            foreach (var (id, check) in checks)
            {
                check.Visibility = scope.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                if (captions.TryGetValue(id, out var caption))
                    caption.Visibility = scope.SelectedIndex == 1 ? Visibility.Collapsed : Visibility.Visible;
            }
        }
        scope.SelectionChanged += (_, _) => UpdateAccess();
        UpdateAccess();

        form.Children.Add(Ui.Row(ActionButton(creating ? "创建使用码" : "保存更改", async ct =>
        {
            var body = new JsonObject();
            string title = name.Text.Trim();
            if (!creating && title.Length == 0) throw new ArgumentException("请填写使用码名称。");
            if (title.Length > 0 && title != code.Str("name")) body["name"] = title;
            string userTier = tier.SelectedIndex == 0 ? "free" : "paid";
            if (creating || userTier != code.Str("userTier")) body["userTier"] = userTier;

            HashSet<string>? selected = scope.SelectedIndex switch
            {
                0 => null,
                1 => checks.Where(x => x.Value.IsChecked == true).Select(x => x.Key).ToHashSet(),
                _ => []
            };
            if (creating || (allowed == null ? selected != null : selected == null || !allowed.SetEquals(selected)))
            {
                JsonArray? ids = null;
                if (selected != null)
                {
                    ids = new JsonArray();
                    foreach (var id in selected) ids.Add(id);
                }
                body["allowedProviderProfileIds"] = ids;
            }

            var converting = new List<string>();
            foreach (bool video in new[] { false, true })
            {
                string key = QuotaKey(video);
                var before = code.Obj(key);
                var quotas = before.DeepClone().AsObject();
                foreach (var profile in _profiles.Where(p => IsVideo(p) == video))
                {
                    string id = profile.Str("id");
                    var box = inputs[id];
                    if (string.IsNullOrWhiteSpace(box.Text) && before[id] == null) continue;
                    int limit = Number(box, ProfileLabel(profile) + "额度");
                    if (before[id] == null || before.Num(id) != limit) quotas[id] = limit;
                }
                if (JsonNode.DeepEquals(before, quotas)) continue;
                if (IsShared(code, video)) converting.Add(video ? "视频" : "图片");
                body[key] = quotas;
            }
            if (converting.Count > 0 && !await _app.ConfirmAsync("替换共享额度", $"{string.Join("、", converting)}将改为按节点计量，原共享额度不再生效。未填写的节点将没有额度。", "替换")) return;
            if (scope.SelectedIndex == 1 && selected?.Count == 0 && !await _app.ConfirmAsync("未选择节点", "保存后此使用码将无节点权限。", "继续保存")) return;
            ct.ThrowIfCancellationRequested();
            if (body.Count == 0) { ShowCodes(); return; }
            if (creating)
            {
                var result = await _app.Api.PostAsync(CodesRoute, body, ct);
                ct.ThrowIfCancellationRequested();
                var item = result.Obj("item");
                if (item.Str("code").Length == 0) item["code"] = result.Str("code");
                ReplaceCode(null, item, "使用码已创建，可从列表首项复制。");
            }
            else
            {
                var item = await _app.Api.PatchAsync(CodeRoute(code), body, ct);
                ct.ThrowIfCancellationRequested();
                ReplaceCode(code, item.AsObject(), "使用码已更新。");
            }
            ScrollToStart();
        }, true), Ui.Button("取消", ShowCodes)));
        ShowForm(creating ? "新建使用码" : "编辑使用码", form);
    }

    private void AdjustCode(JsonObject code)
    {
        var form = Ui.Stack(Ui.Text(code.Str("name"), 18, true));
        var targets = new List<(string? Id, bool Video, string Label, int Limit, int Used)>();
        if (IsShared(code, false)) targets.Add((null, false, "图片 · 共享额度", code.Num("imageQuota"), code.Num("usedImageCredits")));
        if (IsShared(code, true)) form.Children.Add(Ui.Text("旧版视频共享额度无法直接增减，请在编辑中改为节点额度。", 13, muted: true));
        foreach (var profile in _profiles)
        {
            string id = profile.Str("id");
            bool video = IsVideo(profile);
            if (IsShared(code, video)) continue;
            int used = code.Obj(UsedKey(video)).Num(id);
            var map = code.Obj(QuotaKey(video));
            targets.Add((id, video, ProfileLabel(profile), map.Num(id, used), used));
        }
        if (targets.Count == 0)
        {
            form.Children.Add(Ui.Text("没有可直接调整的额度。"));
            form.Children.Add(Ui.Button("编辑使用码", () => EditCode(code)));
            ShowForm("增减额度", form);
            return;
        }
        var target = Choice(0, targets.Select(x => x.Label).ToArray());
        var direction = Choice(0, "增加", "扣减");
        var amount = NumericInput(null, "正整数");
        var summary = Ui.Text("", 13, muted: true);
        void Describe()
        {
            var t = targets[target.SelectedIndex];
            summary.Text = $"当前上限 {t.Limit}  ·  已用 {t.Used}  ·  最多可扣减 {Math.Max(0, t.Limit - t.Used)}。调整额度不会变更授权。";
        }
        target.SelectionChanged += (_, _) => Describe();
        Describe();
        form.Children.Add(Ui.Field("调整对象", target));
        form.Children.Add(summary);
        form.Children.Add(Pair(Ui.Field("调整方式", direction), Ui.Field("调整数量", amount)));
        form.Children.Add(Ui.Row(ActionButton("确认调整", async ct =>
        {
            var t = targets[target.SelectedIndex];
            bool increase = direction.SelectedIndex == 0;
            int credits = Number(amount, "调整数量", 1);
            if (!increase && credits > t.Limit - t.Used) throw new ArgumentException("扣减数量超过可用额度。");
            if (increase && credits > int.MaxValue - t.Limit) throw new ArgumentException("调整后额度过大。");
            int next = increase ? t.Limit + credits : t.Limit - credits;
            if (!await _app.ConfirmAsync("确认调整额度", $"「{code.Str("name")}」的 {t.Label} 上限将从 {t.Limit} 调整至 {next}。", "确认调整")) return;
            ct.ThrowIfCancellationRequested();
            JsonNode result;
            if (t.Video)
            {
                // The delta endpoint only updates images. PATCH replaces the entire video map.
                var quotas = code.Obj("providerVideoQuotas").DeepClone().AsObject();
                quotas[t.Id!] = next;
                result = await _app.Api.PatchAsync(CodeRoute(code), new { providerVideoQuotas = quotas }, ct);
            }
            else
            {
                result = await _app.Api.PostAsync(CodeRoute(code) + "/adjust-quota", new
                {
                    action = increase ? "increase" : "decrease", credits, providerProfileId = t.Id
                }, ct);
            }
            ct.ThrowIfCancellationRequested();
            ReplaceCode(code, result.AsObject(), "额度已调整。");
        }, true), Ui.Button("取消", ShowCodes)));
        ShowForm("增减额度", form);
    }
}
