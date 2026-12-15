using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Lumina.Ui;

/// <summary>
/// A small keyboard drawn with the app's own theme, for an air mouse or a remote with no hardware keyboard.
/// It writes straight into a TextBox, so it needs no window of its own, no key injection and no extra process.
/// Opened by a click it leaves the caret in the field; opened by the arrow keys of a remote it takes the focus,
/// and then the arrow keys walk the keys and Enter (the OK button of the remote) types the key under the focus.
/// </summary>
public sealed class ScreenKeyboard : Border
{
    // Lower-case is enough: the search ignores case. Ten keys a row keeps every key the same size.
    static readonly string[] KeyRows = { "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm" };

    readonly TextBox _target;
    readonly List<List<Button>> _rows = new();
    Button? _lastKey;
    bool _keysHaveFocus;   // true while the remote moves in the keys instead of the pointer

    /// <summary>Raised when the user presses the close key.</summary>
    public event Action? CloseRequested;

    public ScreenKeyboard(TextBox target)
    {
        _target = target;
        SetResourceReference(BackgroundProperty, "Lumina.Brush.SurfaceRaised");
        SetResourceReference(BorderBrushProperty, "Lumina.Brush.Border");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(20);
        Padding = new Thickness(22, 18, 22, 18);

        var panel = new StackPanel();
        foreach (var row in KeyRows) panel.Children.Add(KeyRow(row));

        var last = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var lastRow = new List<Button>
        {
            MakeKey("Space", 440, () => Insert(" "), 24),
            MakeKey("Del", 160, Backspace, 24),                       // the ⌫ sign is missing from some UI fonts
            MakeKey("Clear", 160, ClearText, 24),
            MakeKey("\u2715", 96, () => CloseRequested?.Invoke(), 28),   // ✕
        };
        foreach (var key in lastRow) last.Children.Add(key);
        _rows.Add(lastRow);
        panel.Children.Add(last);

        Child = panel;

        // A pointer click hands the caret back to the field; the arrow keys of a remote stay in the keys.
        PreviewMouseDown += (_, _) => _keysHaveFocus = false;
        PreviewKeyDown += OnKeyDown;
        Unloaded += (_, _) => _keysHaveFocus = false;
    }

    /// <summary>Puts the focus on the keys, or hands it back to the field.</summary>
    public void FocusKeys(bool keys)
    {
        _keysHaveFocus = keys;
        if (!keys) return;
        var start = _lastKey is { IsVisible: true } ? _lastKey : _rows[1][0];   // the first letter row
        start.Focus();
    }

    StackPanel KeyRow(string keys)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        var buttons = new List<Button>();
        foreach (var key in keys)
        {
            var text = key.ToString();
            var button = MakeKey(text, 90, () => Insert(text), 30);
            buttons.Add(button);
            row.Children.Add(button);
        }
        _rows.Add(buttons);
        return row;
    }

    Button MakeKey(string label, double width, Action press, double fontSize = 30)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = fontSize,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "Lumina.Font.Display");
        text.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.Text");

        var key = new Button
        {
            Content = text,
            Width = width,
            Height = 70,
            Margin = new Thickness(4),
            Style = (Style)Application.Current.FindResource("Lumina.Key"),
        };
        System.Windows.Automation.AutomationProperties.SetName(key, label);
        key.Click += (_, _) => press();
        key.GotKeyboardFocus += (s, _) => _lastKey = (Button)s;   // remembered, so the next Enter starts there
        return key;
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: Step(-1, 0); e.Handled = true; break;
            case Key.Right: Step(1, 0); e.Handled = true; break;
            case Key.Up: Step(0, -1); e.Handled = true; break;
            case Key.Down: Step(0, 1); e.Handled = true; break;
            case Key.Escape or Key.BrowserBack:
                CloseRequested?.Invoke();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Moves the focus one key along a row, or to the nearest key of the row above or below.</summary>
    void Step(int dx, int dy)
    {
        if (Keyboard.FocusedElement is not Button current) { FocusKeys(true); return; }
        var (r, c) = Locate(current);
        if (r < 0) { FocusKeys(true); return; }
        if (dx != 0)
        {
            _rows[r][Math.Clamp(c + dx, 0, _rows[r].Count - 1)].Focus();
            return;
        }
        var next = Math.Clamp(r + dy, 0, _rows.Count - 1);
        if (next == r) return;
        var from = CenterX(current);
        _rows[next].OrderBy(k => Math.Abs(CenterX(k) - from)).First().Focus();
    }

    (int Row, int Col) Locate(Button key)
    {
        for (var r = 0; r < _rows.Count; r++)
        {
            var c = _rows[r].IndexOf(key);
            if (c >= 0) return (r, c);
        }
        return (-1, -1);
    }

    double CenterX(Button key) =>
        key.ActualWidth > 0 ? key.TranslatePoint(new Point(key.ActualWidth / 2, 0), this).X : key.Margin.Left;

    void Insert(string text)
    {
        var box = _target;
        var at = Math.Clamp(box.CaretIndex, 0, box.Text.Length);
        var current = box.Text;
        if (box.SelectionLength > 0) current = current.Remove(at, box.SelectionLength);
        box.Text = current.Insert(at, text);
        box.CaretIndex = at + text.Length;
        KeepFocus();
    }

    void Backspace()
    {
        var box = _target;
        if (box.Text.Length == 0) return;
        var at = Math.Clamp(box.CaretIndex, 0, box.Text.Length);
        if (box.SelectionLength > 0) box.Text = box.Text.Remove(at, box.SelectionLength);
        else if (at > 0)
        {
            box.Text = box.Text.Remove(at - 1, 1);
            at--;
        }
        box.CaretIndex = Math.Clamp(at, 0, box.Text.Length);
        KeepFocus();
    }

    void ClearText()
    {
        _target.Clear();
        KeepFocus();
    }

    // In the keys, the focus stays on the key under it so the arrow keys keep working; otherwise the caret returns to the field.
    void KeepFocus()
    {
        if (_keysHaveFocus) return;
        _target.Focus();
    }
}
