using System.Text;
using System.Text.Json;

namespace Pictelier;

internal sealed partial class SetupForm
{
    private readonly CheckBox recoverySaved = new(), protectSecret = new();
    private readonly ComboBox recoverySource = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly PasswordBox sourceCredential = new(), recoveryDisplay = new();
    private string newCode = "", backupText = "";
    private static string R(string zh, string en) => Localize.English ? en : zh;
    private bool Restoring => first && recoverySource.SelectedIndex is 1 or 2 or 3;
    private bool ImportingFile => first && recoverySource.SelectedIndex == 3;
    private string DirectoryMode => !first ? "" : recoverySource.SelectedIndex switch { 1 => "password", 2 => "code", _ => "" };

    private FrameworkElement SourceOptions(FrameworkElement manual)
    {
        recoverySource.ItemsSource = new[] {
            R("新建工作区 / 手动填写原应用密钥", "New workspace or original app secret"),
            R("从数据目录恢复 · 原管理员密码", "Data directory · original admin password"),
            R("从数据目录恢复 · 原恢复码", "Data directory · original recovery code"),
            R("导入加密密钥文件 · 独立恢复口令", "Encrypted key file · recovery passphrase") };
        recoverySource.SelectedIndex = 0;
        var description = Hint("");
        var selected = Hint(R("未选择文件", "No file selected"));
        var pick = Register("recoveryFile", Ui.Async(R("选择加密密钥文件…", "Choose key file…"), app, async () =>
        {
            try
            {
                string? path = (await app.PickFilesAsync(false, ".pictelier-key")).FirstOrDefault();
                if (lifetime.IsCancellationRequested || saving || !ImportingFile || string.IsNullOrEmpty(path)) return;
                backupText = ReadRecoveryFile(path);
                sourceCredential.Password = "";
                selected.Text = Path.GetFileName(path);
                Changed();
            }
            catch
            {
                if (lifetime.IsCancellationRequested || !ImportingFile || saving) return;
                backupText = sourceCredential.Password = "";
                selected.Text = R("未选择文件", "No file selected");
                Invalid("recoveryFile", R("请选择本地有效的 .pictelier-key 文件，最大 16 KiB。", "Select a valid local .pictelier-key file, up to 16 KiB."));
            }
        }, false, "\uE8B7"), R("选择加密密钥文件", "Choose key file"));
        var files = Ui.Stack(pick, selected);
        Register("sourceCredential", sourceCredential, R("原凭据", "Previous credential"));
        sourceCredential.MaxLength = 2048;
        sourceCredential.PasswordChanged += (_, _) => Changed();
        var restore = Ui.Stack(description, files, sourceCredential);
        void ChangeMode()
        {
            sourceCredential.Password = backupText = "";
            sourceCredential.PasswordRevealMode = PasswordRevealMode.Peek;
            selected.Text = R("未选择文件", "No file selected");
            manual.Visibility = Show(!Restoring);
            restore.Visibility = Show(Restoring);
            files.Visibility = Show(ImportingFile);
            description.Text = ImportingFile
                ? R("此文件仅恢复应用密钥，不含作品。下一步请选择对应的数据目录副本，或新建空工作区后从数据管理导入原备份。", "This file restores the app secret only. Select a matching copy of your data next, or start empty and import your backup later.")
                : R("下一步选择包含 app.db 和 Pictelier.recovery 的完整数据目录副本。无需原 Windows 系统或配置。", "Next, choose a complete copy containing app.db and Pictelier.recovery. The original Windows installation is not required.");
            sourceCredential.Header = recoverySource.SelectedIndex switch {
                1 => R("原管理员密码", "Original admin password"),
                2 => R("原恢复码", "Original recovery code"),
                _ => R("文件的独立恢复口令", "Recovery file passphrase") };
            Changed();
        }
        recoverySource.SelectionChanged += (_, _) => ChangeMode();
        ChangeMode();
        return Ui.Stack(Heading("\uE8B7", R("数据来源", "Data source")), recoverySource, manual, restore);
    }

    private static string ReadRecoveryFile(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException();
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.AsSpan(2).Contains(':') ||
            !Path.GetExtension(full).Equals(".pictelier-key", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable)) throw new InvalidDataException();
        for (var parent = Directory.GetParent(full); parent != null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
        if ((File.GetAttributes(full) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0) throw new InvalidDataException();
        using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 1 or > 16384) throw new InvalidDataException();
        byte[] bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        string text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.GetProperty("kind").GetString() != "pictelier-key" || root.GetProperty("version").GetInt32() != 1) throw new InvalidDataException();
        return text;
    }

    private FrameworkElement RecoveryOptions()
    {
        newCode = RecoveryCodes.Create();
        recoveryDisplay.Password = newCode;
        recoveryDisplay.PasswordRevealMode = PasswordRevealMode.Hidden;
        recoveryDisplay.PasswordChanged += (_, _) => { if (recoveryDisplay.Password != newCode) recoveryDisplay.Password = newCode; };
        var copy = Ui.Button(R("复制新恢复码", "Copy code"), () =>
        {
            if (newCode.Length == 0 || lifetime.IsCancellationRequested) return;
            app.Copy(newCode, true);
            Message(R("请在安全位置粘贴并核对新恢复码后再确认。", "Paste and verify the new code in a secure place before confirming."));
        }, false, "\uE8C8");
        var reveal = Ui.Button(R("显示 / 隐藏", "Show / hide"), () => recoveryDisplay.PasswordRevealMode =
            recoveryDisplay.PasswordRevealMode == PasswordRevealMode.Visible ? PasswordRevealMode.Hidden : PasswordRevealMode.Visible);
        return Ui.Stack(Heading("\uE72E", R("新恢复码 · 仅本次显示", "New recovery code · shown only here")),
            Hint(R("忘记管理员密码时，可用恢复码重置。请把它另存到安全位置，与程序和数据分开保管。保存成功后新码生效。", "This code can reset the admin password. Store it securely outside the app and data folders. It takes effect once setup succeeds.")),
            recoveryDisplay, new ViewerWrap(copy, reveal),
            Check("recoverySaved", recoverySaved, R("我已单独保存并核对新恢复码", "I have saved and verified my new code separately")),
            Check("protectSecret", protectSecret, R("使用 Windows 当前用户保护应用密钥（可选）", "Protect the app secret for this Windows user (optional)")),
            Hint(R("默认便携模式在配置中明文保存应用密钥。可选 DPAPI 保护仅加密本机副本。两种模式均会在数据目录生成 Pictelier.recovery；重装后用完整数据目录和原管理员密码或恢复码即可恢复。请另行备份整个数据目录。", "Portable mode stores the secret in plain text in the local configuration. Optional DPAPI encrypts the local copy. Both modes create Pictelier.recovery. Back up the entire data directory; use it with your original admin password or recovery code after reinstalling Windows.")));
    }

    private bool CheckRecovery()
    {
        if (ImportingFile && backupText.Length == 0) return Invalid("recoveryFile", R("请选择原加密密钥文件。", "Select the original key file."));
        if (Restoring && string.IsNullOrWhiteSpace(sourceCredential.Password)) return Invalid("sourceCredential", R("请填写所选恢复方式对应的原凭据。", "Enter the matching original credential."));
        if (newCode.Length == 0 || recoverySaved.IsChecked != true) return Invalid("recoverySaved", R("请先保存并确认新恢复码。", "Save and confirm your new recovery code first."));
        return true;
    }

    private FrameworkElement LockedSetup()
    {
        current.MaxLength = 2048;
        current.PasswordRevealMode = PasswordRevealMode.Peek;
        current.Header = R("原管理员密码", "Original admin password");
        feedback.TextWrapping = TextWrapping.Wrap;
        var code = Ui.Button(R("忘记密码？使用恢复码重置", "Forgot password? Use recovery code"), () =>
        {
            if (!saving) app.Navigate("recovery");
        });
        return Ui.Page(R("解锁原工作区", "Unlock your workspace"), R("Windows 当前用户无法打开本机密钥副本。原配置和数据尚未修改。", "Windows could not unlock the local copy. Your original data and settings have not been changed."),
            Ui.Card(Ui.Stack(Hint(R("重装系统或更换账户后，用原管理员密码重新绑定此 Windows 用户，或用原恢复码重置密码。解锁成功后服务会启动，仍需登录。", "After reinstalling Windows, use your original admin password to bind the key to this account or reset it with your recovery code. The service will start; sign in separately.")),
                current, feedback, Ui.Async(R("解锁并启动", "Unlock and start"), app, UnlockAsync, true), code,
                Hint(R("也可在全新目录首启时选择完整数据副本，或导入加密密钥文件及独立恢复口令。请先备份，勿覆盖原数据。", "Alternatively, use a fresh installation and a complete data copy or import a key file with its passphrase. Back up the original files first.")))), 640);
    }

    private async Task UnlockAsync()
    {
        if (saving || lifetime.IsCancellationRequested) return;
        if (!SetupRules.ValidSecret(current.Password)) { Message(R("请输入原管理员密码。", "Enter the original admin password."), true); return; }
        saving = true; current.IsEnabled = false;
        Message(R("正在解锁并检查数据…", "Unlocking and checking your data…"));
        try { await app.ApplyRecoveryAsync("unlock", new { revision = state.Str("revision"), currentPassword = current.Password }); }
        catch (Exception ex)
        {
            if (!lifetime.IsCancellationRequested) Message(ex is ApiError e ? PortablePage.SafeMessage(e.Message, current.Password) : R("未能解锁。请检查配置、原数据目录和本机服务。", "Unable to unlock. Check your configuration, data directory and local service."), true);
        }
        finally { current.Password = ""; current.IsEnabled = true; saving = false; }
    }
}
