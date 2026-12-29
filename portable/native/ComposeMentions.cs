using System.Text.RegularExpressions;
using Windows.System;

namespace Pictelier;

internal sealed partial class Composer
{
    private readonly StackPanel mentions = Ui.Row();
    private readonly List<int> matches = [];
    private int highlighted;

    private Match Query()
    {
        int caret = Math.Clamp(prompt.SelectionStart, 0, prompt.Text.Length);
        return Regex.Match(prompt.Text[..caret], @"@(?:图)?([0-9]{0,2})$");
    }

    private void UpdateMentions()
    {
        mentions.Children.Clear();
        matches.Clear(); highlighted = 0;
        var q = Query();
        if (q.Success && prompt.FocusState != FocusState.Unfocused && !busy)
        {
            for (int i = 0; i < references.Count; i++)
                if ((i + 1).ToString().Contains(q.Groups[1].Value)) matches.Add(i);
        }
        if (matches.Count == 0) { mentions.Visibility = Visibility.Collapsed; return; }
        PaintMentions();
    }

    private void PaintMentions()
    {
        mentions.Visibility = Visibility.Visible;
        mentions.Children.Clear();
        int count = Math.Clamp((int)(ActualWidth / 96), 2, 8);
        foreach (int index in matches.Skip(highlighted / count * count).Take(count))
        {
            var button = Ui.Button($"@图{index + 1}", () => InsertMention(index), index == matches[highlighted]);
            ToolTipService.SetToolTip(button, references[index].Name);
            mentions.Children.Add(button);
        }
    }

    private void InsertMention(int index)
    {
        if (index < 0 || index >= references.Count) return;
        var query = Query();
        if (query.Success) prompt.Select(query.Index, query.Length);
        int start = prompt.SelectionStart;
        string text = $"@图{index + 1} ";
        prompt.SelectedText = text;
        prompt.Select(start + text.Length, 0);
        prompt.Focus(FocusState.Programmatic);
        mentions.Visibility = Visibility.Collapsed;
    }

    private void HandleMentionKey(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (mentions.Visibility != Visibility.Visible || matches.Count == 0) return;
        switch (e.Key)
        {
            case VirtualKey.Up: case VirtualKey.Down:
                highlighted = (highlighted + (e.Key == VirtualKey.Down ? 1 : -1) + matches.Count) % matches.Count;
                PaintMentions(); break;
            case VirtualKey.Enter: InsertMention(matches[highlighted]); break;
            case VirtualKey.Escape: mentions.Visibility = Visibility.Collapsed; break;
            default: return;
        }
        e.Handled = true;
    }
}
