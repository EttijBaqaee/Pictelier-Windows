using System.Text;

namespace Pictelier;

internal sealed partial class Studio
{
    private FrameworkElement RecoveryView()
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = new ProgressRing { IsActive = true, Width = 36, Height = 36 } };
        bool left = false;
        host.Unloaded += (_, _) => left = true;
        bool Current() => !left && !done && page == "recovery" && ActiveHost.Child == host;
        async Task Load()
        {
            if (!Current()) return;
            try
            {
                var state = await ReadConfigAsync();
                if (Current()) host.Content = BuildRecoveryView(state);
            }
            catch
            {
                if (Current()) host.Content = Center(Ui.Stack(
                    Ui.Text(U("暂时无法读取本机安全设置。", "Could not load the local security settings.")),
                    Ui.Async(U("重试", "Retry"), this, Load, true), Ui.Button(U("返回", "Back"), LeaveRecovery)));
            }
        }
        DispatcherQueue.TryEnqueue(() => _ = Run(Load));
        return host;
    }

    private void LeaveRecovery()
    {
        if (stack.Count > 0 && page == "recovery") { Dismiss(); return; }
        if (connected) Navigate(IsAdmin ? "settings" : "login"); else Send("settings");
    }

    // This receives only public configuration flags, never a secret or an existing recovery code.
    private FrameworkElement BuildRecoveryView(JsonObject state, bool reset = false)
    {
        var frame = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        string revision = state.Str("revision");
        bool locked = state.Flag("locked"), enabled = state.Flag("hasRecovery"), local = state.Flag("protectedSecret");
        bool CanManage() => IsAdmin && connected && !locked && !state.Flag("first");
        static TextBlock Hint(string text) => Ui.Text(text, 13, false, true);
        static CheckBox Choice(string text, bool initial = false) => new() { Content = Ui.Text(text), IsChecked = initial,
            HorizontalAlignment = HorizontalAlignment.Stretch };

        void Render(bool forgot)
        {
            bool manage = !forgot && CanManage(), left = false, working = false;
            var panel = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch };
            var sections = Ui.Stack();
            var secrets = new List<PasswordBox>();
            string fresh = "";
            bool Active() => !left && !done && !exitRequested && page == "recovery" && ReferenceEquals(frame.Content,panel) && (!manage || CanManage());
            PasswordBox Input(string label, int max = 2048)
            {
                var box = new PasswordBox { Header = label, PasswordRevealMode = PasswordRevealMode.Peek, MaxLength = max };
                secrets.Add(box);
                return box;
            }
            void Clear()
            {
                left = true; fresh = "";
                foreach (var box in secrets) { box.PasswordRevealMode = PasswordRevealMode.Hidden; box.Password = ""; }
            }
            panel.Unloaded += (_, _) => Clear();
            void Switch(bool toReset) { if (Active() && !working) { Clear(); Render(toReset); } }
            Button ActionButton(string label, Func<Task> action, bool accent = true) => Ui.Async(label, this, async () =>
            {
                if (working || !Active()) return;
                working = true; panel.IsEnabled = false;
                try { await action(); }
                catch (ApiError e)
                {
                    if (Active()) Notify(PortablePage.SafeMessage(e.Message, secrets.Select(x => x.Password).ToArray()), true);
                }
                catch (Exception)
                {
                    if (Active()) Notify(U("操作未完成，请检查本机服务和保存位置后重试。", "Operation did not complete. Check the local service and destination."), true);
                }
                finally { working = false; if (!left) panel.IsEnabled = true; }
            }, accent);

            var status = Ui.Stack(Ui.Text(locked ? U("需要解锁应用密钥", "Unlock your app secret")
                : local ? U("Windows 当前用户保护", "Windows user protection") : U("便携模式", "Portable mode"), 18, true),
                Ui.Text(enabled ? U("恢复码已启用", "Recovery code enabled") : U("尚未启用恢复码", "No recovery code configured"), 14, true));
            if (locked && enabled) status.Children.Add(Ui.Text(U(
                "重装系统或更换账户后，无需回到原系统。请使用原恢复码并设置新管理员密码，解锁此配置中的密钥副本。",
                "After reinstalling Windows or changing accounts, enter the original recovery code and a new admin password to unlock the copy stored in this configuration. The original system is not required.")));
            else if (!enabled) status.Children.Add(Hint(manage
                ? U("旧版不会自动生成恢复码。请用当前管理员密码启用，并把恢复码保存到本机以外。", "Older installations have no recovery code. Enable one with your current admin password and keep it off this PC.")
                : U("此配置没有恢复码，不能直接重置。若还记得管理员密码且应用密钥可用，请登录后启用恢复码。", "This configuration has no recovery code. If the secret is available and you know the admin password, sign in to set one up.")));
            if (locked)
            {
                status.Children.Add(Hint(U("还记得原管理员密码？也可在便携设置中直接解锁，不必重置密码。",
                    "If you know your original admin password, unlock the secret in Portable settings without resetting your password.")));
                status.Children.Add(Ui.Button(U("打开便携设置", "Open portable settings"), () => Send("settings")));
            }
            if (manage) status.Children.Add(Ui.Button(U("忘记管理员密码？", "Forgot admin password?"), () => Switch(true)));
            else if (CanManage()) status.Children.Add(Ui.Button(U("返回安全设置", "Back to security settings"), () => Switch(false)));
            sections.Children.Add(Ui.Card(status));

            if (manage || enabled)
            {
                var form = Ui.Stack(Ui.Text(manage ? U("恢复码与密钥保护", "Recovery and key protection")
                    : U("重置管理员密码", "Reset admin password"), 18, true));
                var current = Input(manage ? U("当前管理员密码", "Current admin password") : U("原恢复码", "Original recovery code"));
                var password = Input(U("新管理员密码", "New admin password"));
                var repeat = Input(U("确认新管理员密码", "Confirm new admin password"));
                var protect = Choice(U("使用 Windows 当前用户保护应用密钥（DPAPI）", "Protect the app secret for this Windows user (DPAPI)"), local);
                var rotate = Choice(enabled ? U("生成新恢复码，使旧码失效", "Replace the recovery code and invalidate the old one")
                    : U("生成首个恢复码", "Generate a recovery code"), !enabled || !manage);
                if (manage)
                {
                    form.Children.Add(protect);
                    form.Children.Add(Hint(U("默认便携模式在配置中明文保存 APP_SECRET。开启本机保护后，除当前用户的加密密钥外，还会保留一份由恢复码加密的副本，供重装系统后解锁。",
                        "Portable mode stores APP_SECRET as plain text in the configuration. Optional Windows protection keeps a second copy encrypted with your recovery code for use after a reinstall.")));
                    rotate.IsEnabled = enabled;
                    form.Children.Add(rotate);
                }
                else
                {
                    form.Children.Add(current); form.Children.Add(password); form.Children.Add(repeat);
                    form.Children.Add(Hint(U("密码为 8–1024 个字符，不能包含空白。重置将注销原管理员会话，旧恢复码随即失效。",
                        "Use 8–1024 characters without spaces. Resetting signs out existing admin sessions and invalidates the old recovery code.")));
                }
                var generated = Input(U("新的恢复码 · 仅在这里显示", "New recovery code · shown only here"), 128);
                generated.PasswordRevealMode = PasswordRevealMode.Hidden;
                generated.PasswordChanged += (_, _) => { if (!left && generated.Password != fresh) generated.Password = fresh; };
                var saved = Choice(U("我已将新恢复码单独保存在安全的位置", "I have stored the new code separately in a safe place"));
                var existing = Choice(U("我仍持有当前有效的恢复码", "I still have the current recovery code"));
                var copy = Ui.Button(U("复制新恢复码", "Copy new code"), () => { if (Active() && fresh.Length > 0) Copy(fresh, true); }, false, "\uE8C8");
                var show = Ui.Button(U("显示 / 隐藏", "Show / hide"), () => generated.PasswordRevealMode =
                    generated.PasswordRevealMode == PasswordRevealMode.Visible ? PasswordRevealMode.Hidden : PasswordRevealMode.Visible);
                generated.LostFocus += (_, _) => generated.PasswordRevealMode = PasswordRevealMode.Hidden;
                var replacement = Ui.Stack(generated, new ViewerWrap(copy, show),
                    Hint(U("保存成功后才生效。请勿把恢复码和配置放在一起，或粘贴到聊天中。", "Active only after saving. Keep it away from the configuration and never paste it in chat.")), saved);
                void Options()
                {
                    bool issue = rotate.IsChecked == true;
                    replacement.Visibility = issue ? Visibility.Visible : Visibility.Collapsed;
                    existing.Visibility = !issue && !local && protect.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                    fresh = issue ? (fresh.Length == 0 ? RecoveryCodes.Create() : fresh) : "";
                    generated.Password = fresh; generated.PasswordRevealMode = PasswordRevealMode.Hidden;
                    saved.IsChecked = existing.IsChecked = false;
                }
                Options(); rotate.Click += (_, _) => Options(); protect.Click += (_, _) => Options();
                form.Children.Add(replacement); form.Children.Add(existing);
                if (manage) form.Children.Add(current);
                async Task Apply()
                {
                    generated.PasswordRevealMode = PasswordRevealMode.Hidden;
                    bool issue = rotate.IsChecked == true, selected = protect.IsChecked == true;
                    if (manage && !issue && selected == local) { Notify(U("请选择要更改的保护方式或生成新恢复码。", "Choose a different protection mode or replace the code.")); return; }
                    if (string.IsNullOrWhiteSpace(current.Password)) { Notify(manage ? U("请输入当前管理员密码。", "Enter the current admin password.") : U("请输入原恢复码。", "Enter your original code."), true); return; }
                    if (!manage && (!SetupRules.ValidSecret(password.Password) || password.Password != repeat.Password))
                    { Notify(U("请检查新密码的格式和两次输入是否一致。", "Check the new password format and confirmation."), true); return; }
                    if ((issue && (fresh.Length == 0 || saved.IsChecked != true)) || (existing.Visibility == Visibility.Visible && existing.IsChecked != true))
                    { Notify(U("请先确认已妥善保存恢复码。", "Confirm that you have saved the recovery code."), true); return; }
                    if (!await ConfirmAsync(manage ? U("保存保护设置？", "Save protection settings?") : U("重置管理员密码？", "Reset admin password?"),
                        U("此操作可能重启本实例。新恢复码生效后，原恢复码将不能用于当前配置。", "This may restart the instance. A new code replaces the old code for the current configuration."),
                        U("确认", "Confirm")) || !Active()) return;
                    try
                    {
                        if (manage) await ApplyRecoveryAsync("secure", new { revision, currentPassword = current.Password, protect = selected, newCode = issue ? fresh : "" });
                        else await ApplyRecoveryAsync("resetAdmin", new { revision, code = current.Password, password = password.Password, newCode = fresh });
                    }
                    finally { current.Password = password.Password = repeat.Password = ""; }
                }
                form.Children.Add(ActionButton(manage ? U("保存保护设置", "Save protection settings") : U("重置并重新登录", "Reset and sign in again"), Apply));
                sections.Children.Add(Ui.Card(form));
            }

            if (manage)
            {
                var admin = Input(U("当前管理员密码 · 仅用于验证", "Current admin password · for verification only"));
                var phrase = Input(U("独立恢复口令", "Separate recovery passphrase"));
                var confirm = Input(U("确认恢复口令", "Confirm recovery passphrase"));
                async Task Export()
                {
                    if (!SetupRules.ValidSecret(admin.Password) || phrase.Password.EnumerateRunes().Count() is < 12 or > 1024 ||
                        string.IsNullOrWhiteSpace(phrase.Password) || phrase.Password != confirm.Password || phrase.Password == admin.Password)
                    { Notify(U("请核对管理员密码、独立口令长度和两次输入。恢复口令不得与管理员密码相同。", "Check the admin password, passphrase length and confirmation. Use a different passphrase."), true); return; }
                    string encrypted;
                    try { encrypted = await ExportRecoveryAsync(new { revision, currentPassword = admin.Password, passphrase = phrase.Password }); }
                    finally { admin.Password = phrase.Password = confirm.Password = ""; }
                    if (!Active() || string.IsNullOrWhiteSpace(encrypted)) return;
                    string? path = await SaveAsAsync("Pictelier.pictelier-key");
                    if (!Active() || string.IsNullOrWhiteSpace(path)) return;
                    try { WriteRecoveryFile(path, encrypted); }
                    catch { Notify(U("保存失败。请在程序目录以外选择新的本地 .pictelier-key 文件，不要覆盖原备份。", "Save failed. Choose a new local .pictelier-key file outside the app directory. Do not overwrite an existing backup."), true); return; }
                    Notify(U("加密密钥文件已保存。请分开保管文件、口令与数据备份。", "Encrypted key file saved. Store the file, passphrase and data backup separately."));
                }
                sections.Children.Add(Ui.Card(Ui.Stack(Ui.Text(U("导出加密密钥文件", "Export encrypted key file"), 18, true),
                    Hint(U("文件只保护 APP_SECRET，不含账户、管理员密码、恢复码或作品。请另行备份数据。", "The file protects APP_SECRET only. It contains no account, admin password, recovery code or artwork. Back up your data separately.")),
                    admin, phrase, confirm, Hint(U("请使用 12–1024 个字符的独立长口令。遗忘后无法解密此文件。", "Use a separate long passphrase of 12–1024 characters. Without it the file cannot be opened.")),
                    ActionButton(U("验证并导出…", "Verify and export…"), Export, false))));
            }
            sections.Children.Add(Ui.Card(Ui.Stack(Ui.Text(U("重装系统或迁移", "Reinstalling or moving"), 17, true),
                Hint(U("停机后完整备份原数据目录，保留其中的 Pictelier.recovery 加密凭据包。它不绑定 Windows。新安装首启时选择该数据副本，输入原管理员密码或原恢复码即可恢复。",
                    "Back up the complete data directory while stopped, including the portable Pictelier.recovery file. On first launch after reinstalling, select that copy and use your original admin password or recovery code.")),
                Hint(U("也可在首次设置时导入 .pictelier-key 文件并输入独立恢复口令，配合对应的数据副本使用。请勿覆盖原目录。",
                    "Alternatively, import a .pictelier-key file with its separate passphrase during initial setup and select the matching data copy. Do not overwrite the original.")))));
            sections.Children.Add(Ui.Button(U("返回", "Back"), LeaveRecovery, false, "\uE72B"));
            panel.Content = Ui.Page(U("凭据恢复中心", "Credential recovery"), U("仅在此电脑的绘坊桌面端可用。", "Available only in this local desktop app."), sections, 740);
            frame.Content = panel;
        }
        Render(reset);
        return frame;
    }

    private static void WriteRecoveryFile(string path, string ciphertext)
    {
        if (string.IsNullOrWhiteSpace(ciphertext) || !Path.IsPathFullyQualified(path)) throw new InvalidDataException();
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.AsSpan(2).Contains(':') ||
            !Path.GetExtension(full).Equals(".pictelier-key", StringComparison.OrdinalIgnoreCase)) throw new IOException();
        string relative = Path.GetRelativePath(Service.Home, full);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith(@"..\", StringComparison.Ordinal)) throw new IOException();
        for (DirectoryInfo? dir = Directory.GetParent(full); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();
        if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) throw new IOException();
        var bytes = new UTF8Encoding(false, true).GetBytes(ciphertext);
        // FileSavePicker can reserve an empty file. Never truncate existing content.
        using var file = new FileStream(full, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (file.Length != 0) throw new IOException();
        file.Write(bytes); file.Flush(true);
    }
}
