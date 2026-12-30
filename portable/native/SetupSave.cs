namespace Pictelier;

internal sealed partial class SetupForm
{
    internal void ClearSecrets()
    {
        newCode = backupText = "";
        sourceCredential.Password = recoveryDisplay.Password = "";
        recoverySaved.IsChecked = false;
        password.Password = repeat.Password = secret.Password = current.Password = "";
        rotate.IsChecked = false;
    }

    private bool CheckCredentials()
    {
        if ((first || password.Password.Length > 0) && !SetupRules.ValidSecret(password.Password))
            return Invalid("ADMIN_PASSWORD", "管理员密码需为 8–1024 个字符，不能含空白或控制字符。");
        if (password.Password != repeat.Password) return Invalid("repeatPassword", "两次输入的管理员密码不一致。");
        if (!Restoring && (first || secret.Password.Length > 0) && !SetupRules.ValidSecret(secret.Password))
            return Invalid("APP_SECRET", "应用密钥需为 8–1024 个字符，不能含空白或控制字符。");
        if (first && !CheckRecovery()) return false;
        return true;
    }

    // Only public editors feed the object handed back to Studio. Never copy the
    // panel response, password controls or one-shot confirmations into that object.
    private bool ReadPublic(out JsonObject config)
    {
        config = new JsonObject();
        foreach (var (key, control) in inputs)
        {
            switch (control)
            {
                case TextBox box when SetupRules.Numbers.TryGetValue(key, out var range):
                    if (!range.Accepts(box.Text, out int number))
                        return Invalid(key, $"{range.Label}需填写整数，范围为 {range.Hint}。");
                    config[key] = number;
                    break;
                case TextBox box:
                    if (SetupRules.CheckText(key, box.Text) is string problem) return Invalid(key, problem);
                    if (key == "APP_DATA_DIR" && DirectoryChanged && confirm.IsChecked != true)
                        return Invalid("confirmDataChange", "请确认仅切换目录，不自动搬移数据。");
                    config[key] = box.Text;
                    break;
                case ComboBox host when key == "HOST":
                    if (host.SelectedIndex is not (0 or 1 or 2)) return Invalid(key, "请选择监听地址。");
                    config[key] = host.SelectedIndex switch { 0 => "127.0.0.1", 1 => "0.0.0.0", _ => "::" };
                    break;
                case ToggleSwitch toggle:
                    if (key == "ALLOW_SYNC_SOURCE") config[key] = toggle.IsOn ? "yes" : "no";
                    else config[key] = toggle.IsOn;
                    break;
            }
        }
        if (SetupRules.Overlap(config) is string overlap) return Invalid("APP_BASE_PATH", overlap);
        if (!first && current.Password.Length == 0) return Invalid("currentPassword", "保存前请输入当前管理员密码。");
        return true;
    }

    private void Busy(bool active)
    {
        saving = active;
        viewport.IsEnabled = previous.IsEnabled = next.IsEnabled = current.IsEnabled = !active;
        authentication.IsHitTestVisible = !active;
        Label(active ? "正在保存…" : first ? "保存并启动" : "保存并应用");
        progress.Visibility = Show(first || active);
        progress.IsIndeterminate = active;
    }

    private async Task SubmitAsync()
    {
        if (saving || lifetime.IsCancellationRequested) return;
        ClearError();
        if (!CheckCredentials()) return;
        if (choosingAccount) { Step(false); return; }
        if (!ReadPublic(out var config)) return;

        bool reset = rotate.IsChecked == true;
        if (reset && !await app.ConfirmAsync("作为新实例，重新生成同步指纹？",
            ResetWarning + "\n\n仅同机整套复制后独立运行时需要此操作。换机会自动更新指纹。", "重置并保存"))
        {
            if (!lifetime.IsCancellationRequested) Invalid("rotateIdentity", "已取消保存。如需保留当前指纹，请先取消勾选再保存。");
            return;
        }
        if (lifetime.IsCancellationRequested) return;
        Busy(true);
        Message(first ? "正在保存并启动绘坊，请稍候…" : "正在保存设置并重启服务，请稍候…");
        var submitted = (JsonObject)config.DeepClone();
        submitted["ADMIN_PASSWORD"] = password.Password;
        submitted["APP_SECRET"] = Restoring ? "" : secret.Password;
        JsonObject result;
        try
        {
            // The private RPC and restart finish even if this form unloads.
            result = await app.SaveConfigAsync(new
            {
                revision = state.Str("revision"), config = submitted,
                currentPassword = first ? "" : current.Password,
                newCode = first ? newCode : "", protect = first && protectSecret.IsChecked == true,
                dataMode = DirectoryMode, dataCredential = DirectoryMode != "" ? sourceCredential.Password : "",
                backup = ImportingFile ? backupText : "", passphrase = ImportingFile ? sourceCredential.Password : "",
                confirmDataChange = DirectoryChanged && confirm.IsChecked == true,
                rotateIdentity = reset
            });
            if (!result.Flag("ok")) throw new ApiError(400, result.Str("message", "设置未能保存。请重新打开设置。"));
        }
        catch (Exception ex)
        {
            if (lifetime.IsCancellationRequested) return;
            Busy(false);
            var message = ex is ApiError api
                ? PortablePage.SafeMessage(api.Message, current.Password, password.Password, repeat.Password, secret.Password, newCode, sourceCredential.Password, backupText)
                : "未收到保存结果。请从托盘重新打开设置，确认更改是否已生效。";
            string? key = Restoring && ex is ApiError { Status: 403 } ? "sourceCredential" : SetupRules.ErrorKey(message, inputs.Keys);
            if (Restoring && key == "APP_SECRET") key = "APP_DATA_DIR";
            Invalid(key, message);
            reopen.Visibility = Show(ex is not ApiError || message.Contains("失效") || message.Contains("已更新"));
            return;
        }
        finally
        {
            submitted.Remove("ADMIN_PASSWORD");
            submitted.Remove("APP_SECRET");
        }

        ClearSecrets();
        Label("已保存");
        progress.IsIndeterminate = false;
        string appUrl = result.Str("appUrl");
        if (!SetupRules.LocalApp(appUrl, config.Num("APP_PORT")))
        {
            Message("设置已保存，但未收到有效的本机地址。请从托盘重新打开绘坊。", true);
            reopen.Visibility = Visibility.Visible;
            return;
        }
        Message("设置已生效，正在进入绘坊…");
        await app.AppliedAsync(config, appUrl);
    }
}
