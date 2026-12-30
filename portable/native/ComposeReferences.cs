using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Pictelier;

internal sealed partial class Composer
{
    private readonly SemaphoreSlim imports = new(1, 1);
    private const string OrderFormat = "Pictelier.ReferenceOrder";
    private static bool HasImage(DataPackageView data) => data.Contains(StandardDataFormats.StorageItems) || data.Contains(StandardDataFormats.Bitmap);
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".avif", ".heic"];

    private async Task PickAsync()
    {
        string[] files = await app.PickFilesAsync(true, Extensions);
        if (files.Length != 0) await ImportFilesAsync(files);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (busy || !HasImage(e.DataView)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "添加参考图";
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (busy || !HasImage(e.DataView)) return;
        var deferral = e.GetDeferral();
        e.Handled = true;
        try { await app.Run(() => PasteAsync(e.DataView)); }
        finally { deferral.Complete(); }
    }

    private async Task PasteAsync(DataPackageView data)
    {
        if (busy) return;
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            var files = (await data.GetStorageItemsAsync()).OfType<StorageFile>().Where(f => Extensions.Contains(f.FileType, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (files.Length == 0) throw new InvalidDataException("请选择图片文件。");
            await ImportFilesAsync(files.Select(f => f.Path).ToArray());
        }
        else if (data.Contains(StandardDataFormats.Bitmap))
        {
            var bitmap = await data.GetBitmapAsync();
            using var stream = await bitmap.OpenReadAsync();
            if (stream.Size is 0 or > 134217728) throw new InvalidDataException("剪贴板图片为空或过大。");
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            var bytes = new byte[(int)stream.Size];
            if (await reader.LoadAsync((uint)bytes.Length) != bytes.Length) throw new InvalidDataException("剪贴板图片不完整。");
            reader.ReadBytes(bytes);
            await AddReferenceAsync(bytes, "剪贴板图片");
        }
        else if (data.Contains(StandardDataFormats.Text)) { prompt.SelectedText = await data.GetTextAsync(); prompt.Focus(FocusState.Programmatic); }
        else app.Notify("剪贴板中没有图片或文字。", true);
    }

    private async Task ImportFilesAsync(string[] files)
    {
        foreach (var path in files)
        {
            if (references.Count >= Rules.Limit) { app.Notify($"当前节点最多支持 {Rules.Limit} 张参考图。", true); break; }
            if (new FileInfo(path).Length > 134217728) throw new InvalidDataException("参考图超过 128 MB。");
            await AddReferenceAsync(await File.ReadAllBytesAsync(path, page?.Token ?? default), Path.GetFileName(path));
        }
    }

    public Task AddReferenceAsync(byte[] bytes, string name) => AddEditedReferenceAsync(new EditResult(bytes, null, "edit"), name);

    // Unlike reuse, editing outputs appends to the current draft. Stage the
    // entire import before dropping a mask or changing any reference indices.
    internal async Task<int> EditOutputsAsync(JsonObject task)
    {
        var files = ViewerMedia.Assets(task).Where(a => a.Output && !a.Video).ToArray();
        if (files.Length == 0) return 0;
        await EnsureReadyAsync();
        if (busy || !SameAccount || page is not { IsCancellationRequested: false }) return 0;
        var ct = page.Token;
        await imports.WaitAsync(ct);
        try
        {
            if (busy || !SameAccount) return 0;
            SetBusy("正在处理参考图…");
            try
            {
                var additions = new List<Reference>();
                var seen = references.Select(r => Digest(r.Data)).ToHashSet();
                int limit = Rules.Limit;
                foreach (var file in files)
                {
                    if (references.Count + additions.Count >= limit) break;
                    var bytes = await app.Api.BytesAsync(ViewerMedia.Required(file), ct);
                    var item = await ReadReferenceAsync(bytes, file.Name);
                    if (seen.Add(Digest(item.Data))) additions.Add(item);
                    ct.ThrowIfCancellationRequested();
                }
                var clean = additions.Count != 0 && Layer != "" ? await WithoutLayerAsync(references[0]) : null;
                ct.ThrowIfCancellationRequested();
                if (!SameAccount) return 0;
                if (clean != null) references[0] = clean;
                references.AddRange(additions);
                RefreshOptions();
                DispatcherQueue.TryEnqueue(() => { if (SameAccount) strip.ChangeView(strip.ScrollableWidth, null, null); });
                var count = additions.Count;
                string note = count == files.Length ? "" : CardStyle.L("（已跳过重复或超出节点上限的图片）", " (duplicates or excess images skipped)");
                app.Notify(CardStyle.L($"已添加 {count} 张输出图到输入", $"Added {count} output image(s) to references") + note);
                return count;
            }
            finally { SetBusy(null); }
        }
        finally { imports.Release(); }
    }

    public async Task AddEditedReferenceAsync(EditResult edit, string name)
    {
        await EnsureReadyAsync();
        await imports.WaitAsync();
        try
        {
            if (!SameAccount || busy) throw new InvalidOperationException("创作区正忙，请稍后再添加参考图。");
            if (references.Count >= Rules.Limit) throw new InvalidOperationException($"当前节点最多支持 {Rules.Limit} 张参考图。");
            SetBusy("正在处理参考图…");
            try
            {
                var item = await ReadReferenceAsync(edit.Image, name, edit.Mode, edit.Overlay);
                if (!SameAccount) return;
                if (item.Overlay != null && Layer != "")
                {
                    if (!await app.ConfirmAsync("替换当前图层？", "一个任务只能使用一个蒙版或标注。原参考图将保留。", "替换")) return;
                    references[0] = await WithoutLayerAsync(references[0]);
                }
                var before = references.ToArray();
                references.Insert(item.Overlay == null ? references.Count : 0, item);
                Remap(before);
                RefreshOptions();
                if (item.Overlay == null) strip.ChangeView(strip.ScrollableWidth, null, null);
            }
            finally { SetBusy(null); }
        }
        finally { imports.Release(); }
    }

    private static Task<Reference> WithoutLayerAsync(Reference r) => ReadReferenceAsync(r.Data, r.Name, preserve: true);
    private void RenderReferences()
    {
        thumbs.Children.Clear();
        strip.Visibility = Visible(references.Count > 0);
        if (references.Count == 0) { UpdateMentions(); return; }
        int limit = Rules.Limit;
        foreach (var item in references)
        {
            int index = references.IndexOf(item);
            string caption = $"图{index + 1}" + (item.Layer switch { "mask" => " · 蒙版", "markup" => " · 标注", _ => "" });
            var preview = new Image { Source = item.Preview, Stretch = Stretch.UniformToFill, Width = 44, Height = 44 };
            var button = new Button
            {
                Content = Ui.Row(new Border { Child = preview, CornerRadius = new CornerRadius(6) }, Ui.Text(caption, 12, true)),
                Padding = new Thickness(3, 3, 8, 3), CornerRadius = new CornerRadius(8), Opacity = index >= limit ? .45 : 1,
                CanDrag = item.Overlay == null, AllowDrop = item.Overlay == null
            };
            ToolTipService.SetToolTip(button, $"{item.Name}  ·  {item.Width}×{item.Height}\n点击编辑或引用，拖动排序");
            button.Click += (_, _) => OpenReference(button, item);
            button.DragStarting += (_, args) => { args.Data.SetData(OrderFormat, item.Id); args.Data.RequestedOperation = DataPackageOperation.Move; };
            button.DragOver += (_, args) =>
            {
                if (!args.DataView.Contains(OrderFormat)) return;
                args.AcceptedOperation = DataPackageOperation.Move;
                args.Handled = true;
            };
            button.Drop += async (_, args) =>
            {
                if (!args.DataView.Contains(OrderFormat)) return;
                args.Handled = true;
                var hold = args.GetDeferral();
                try
                {
                    await app.Run(async () =>
                    {
                        string? id = await args.DataView.GetDataAsync(OrderFormat) as string;
                        if (references.Find(r => r.Id == id) is { } source) MoveReference(source, references.IndexOf(item));
                    });
                }
                finally { hold.Complete(); }
            };
            thumbs.Children.Add(button);
        }
        thumbs.Children.Add(IconButton("\uE74D", "清空全部参考图", () => _ = app.Run(() => ClearAsync(false))));
        UpdateMentions();
    }

    private void OpenReference(Button target, Reference item)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        int index = references.IndexOf(item);
        void Add(string text, Action action, bool enabled = true)
        {
            var option = new MenuFlyoutItem { Text = Localize.T(text), IsEnabled = enabled };
            option.Click += (_, _) => action();
            menu.Items.Add(option);
        }
        Add($"引用 @图{index + 1}", () => InsertMention(index));
        Add("编辑图片", () => _ = app.Run(() => EditReferenceAsync(item, "edit")));
        if (Rules.Mask) Add(item.Layer == "mask" ? "修改蒙版" : "绘制蒙版", () => _ = app.Run(() => EditReferenceAsync(item, "mask")));
        if (Rules.Caps.Flag("markup")) Add(item.Layer == "markup" ? "修改标注" : "绘制标注", () => _ = app.Run(() => EditReferenceAsync(item, "markup")));
        if (item.Overlay != null) Add("移除图层，保留原图", () => _ = app.Run(async () =>
        {
            var clean = await WithoutLayerAsync(item);
            if (references.FirstOrDefault() == item && !busy) { references[0] = clean; RefreshOptions(); }
        }));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("向前移", () => MoveReference(item, index - 1), index > (Layer.Length > 0 ? 1 : 0));
        Add("向后移", () => MoveReference(item, index + 1), item.Overlay == null && index < references.Count - 1);
        Add("移除参考图", () =>
        {
            var before = references.ToArray();
            references.Remove(item);
            Remap(before);
            RefreshOptions();
        });
        menu.ShowAt(target);
    }

    private async Task EditReferenceAsync(Reference item, string action)
    {
        if (busy || !references.Contains(item)) return;
        if (Layer != "" && (item.Overlay != null || action != "edit") && item.Layer != action &&
            !await app.ConfirmAsync("替换图层？", "确认编辑后，现有的蒙版或标注将移除。取消编辑不会改变草稿。", "继续")) return;
        SetBusy("正在编辑参考图…");
        try
        {
            var result = await ImageEditor.EditAsync(app, item.Data, action, item.Layer == action ? item.Overlay : null);
            if (result == null || !SameAccount || !references.Contains(item)) return;
            var changed = await ReadReferenceAsync(result.Image, item.Name, result.Mode, result.Overlay);
            if (changed.Overlay != null && item != references[0] && Layer != "") references[0] = await WithoutLayerAsync(references[0]);
            references[references.IndexOf(item)] = changed;
            if (changed.Overlay != null)
            {
                var before = references.ToArray();
                references.Remove(changed); references.Insert(0, changed); Remap(before);
            }
            RefreshOptions();
        }
        finally { SetBusy(null); }
    }

    private void MoveReference(Reference item, int to)
    {
        if (busy || item.Overlay != null || to < (Layer == "" ? 0 : 1) || to >= references.Count || !references.Contains(item)) return;
        var before = references.ToArray();
        references.Remove(item); references.Insert(to, item);
        Remap(before); RefreshOptions();
    }

    private void Remap(Reference[] before)
    {
        string next = Regex.Replace(prompt.Text, @"@图([0-9]+)", m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out int n) || n < 1 || n > before.Length) return m.Value;
            int i = references.IndexOf(before[n - 1]);
            return i < 0 ? "@已移除图片" : $"@图{i + 1}";
        });
        if (next != prompt.Text) prompt.Text = next;
    }

    private async Task ClearAsync(bool all)
    {
        if (busy || !await app.ConfirmAsync(all ? "清空草稿？" : "清空参考图？", all ? "提示词、参考图及图层将清空。保留创作参数。" : "将移除所有参考图、蒙版和标注。", "清空")) return;
        var before = references.ToArray();
        references.Clear();
        if (all) { prompt.Text = ""; temporaryId = ""; } else Remap(before);
        RefreshOptions();
        await FlushDraftAsync();
    }
}
