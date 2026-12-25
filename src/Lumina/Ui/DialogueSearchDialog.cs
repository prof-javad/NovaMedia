using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Lumina.Player;
using Lumina.Subtitles;

namespace Lumina;

/// <summary>
/// Search-the-dialogue sheet shown over playback (Ctrl+F): type a phrase from the current external
/// subtitle, pick a line, and playback jumps to it. Built on ConfirmDialog so it inherits the theme,
/// keyboard/air-mouse navigation and fullscreen behaviour of the other player dialogs.
/// </summary>
public static class DialogueSearchDialog
{
    /// <summary>Returns the cue to jump to, or null when cancelled.</summary>
    public static DialogueSearch.Cue? Show(Window? owner, IReadOnlyList<DialogueSearch.Cue> cues, string subtitleName)
    {
        var box = new TextBox { Style = (Style)Application.Current.FindResource("Lumina.Input"), Tag = "Type a line from the film" };
        System.Windows.Automation.AutomationProperties.SetName(box, "Search dialogue");
        var status = new TextBlock
        {
            Text = $"{cues.Count} lines in {subtitleName}. Enter jumps to the first match.",
            Style = (Style)Application.Current.FindResource("Lumina.Text.Caption"),
            Margin = new Thickness(2, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        var list = new ListBox
        {
            MaxHeight = 320,
            Margin = new Thickness(0, 10, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        System.Windows.Automation.AutomationProperties.SetName(list, "Matching lines");

        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(status);
        panel.Children.Add(list);

        var hits = new List<DialogueSearch.Cue>();
        var dialog = ConfirmDialog.Form(owner, "Search dialogue", "Jump to line", panel, width: 680);
        dialog.OkBtn.IsEnabled = false;

        void Refresh()
        {
            hits = DialogueSearch.Search(cues, box.Text);
            list.Items.Clear();
            foreach (var cue in hits) list.Items.Add(Row(cue));
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            dialog.OkBtn.IsEnabled = hits.Count > 0;
            status.Text = box.Text.Trim().Length == 0
                ? $"{cues.Count} lines in {subtitleName}. Enter jumps to the first match."
                : hits.Count == 0
                    ? "No line matches that."
                    : hits.Count == 1 ? "1 matching line." : $"{hits.Count} matching lines.";
        }

        box.TextChanged += (_, _) =>
        {
            // Persian/Arabic/Hebrew queries read right-to-left, so the field flips with the text.
            bool rtl = box.Text.Any(c => c >= '\u0590' && c <= '\u08FF');
            box.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            box.TextAlignment = rtl ? TextAlignment.Right : TextAlignment.Left;
            Refresh();
        };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) dialog.OnOk(null!, null!); };
        dialog.Loaded += (_, _) => box.Focus();

        if (dialog.ShowDialog() != true || hits.Count == 0) return null;
        return hits[Math.Clamp(list.SelectedIndex, 0, hits.Count - 1)];
    }

    static ListBoxItem Row(DialogueSearch.Cue cue)
    {
        var time = new TextBlock
        {
            Text = Timecode.Format(cue.Start),
            Style = (Style)Application.Current.FindResource("Lumina.Text.Caption"),
            Width = 64,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var text = new TextBlock
        {
            Text = cue.Text,
            Style = (Style)Application.Current.FindResource("Lumina.Text.Muted"),
            TextWrapping = TextWrapping.Wrap,
            FlowDirection = cue.Text.Any(c => c >= '\u0590' && c <= '\u08FF') ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(time);
        grid.Children.Add(text);
        return new ListBoxItem { Content = grid, Padding = new Thickness(8, 6, 8, 6) };
    }
}
