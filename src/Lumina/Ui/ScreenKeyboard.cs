using System.Windows;
using System.Windows.Controls;

namespace Lumina.Ui;

/// <summary>
/// A small keyboard drawn with the app's own theme, for an air mouse or a remote with no hardware keyboard.
/// It writes straight into a TextBox, so it needs no window of its own, no key injection and no extra process.
/// The keys are not focusable, so the text field keeps the caret and a click on a key does not close the keyboard.
/// </summary>
public sealed class ScreenKeyboard : Border
{
    // Lower-case is enough: the search ignores case. Ten keys a row keeps every key the same size.
    static readonly string[] KeyRows = { "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm" };

    readonly TextBox _target;

    /// <summary>Raised when the user presses the close key.</summary>
    public event Action? CloseRequested;

    public ScreenKeyboard(TextBox target)
    {
        _target = target;
        SetResourceReference(BackgroundProperty, "Lumina.Brush.SurfaceRaised");
        SetResourceReference(BorderBrushProperty, "Lumina.Brush.Border");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(14, 12, 14, 12);

        var panel = new StackPanel();
        foreach (var row in KeyRows) panel.Children.Add(KeyRow(row));

        var last = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        last.Children.Add(Key("Space", 236, () => Insert(" ")));
        last.Children.Add(Key("Del", 92, Backspace));   // the ⌫ sign is missing from some UI fonts
        last.Children.Add(Key("Clear", 92, ClearText));
        last.Children.Add(Key("\u2715", 56, () => CloseRequested?.Invoke()));   // ✕
        panel.Children.Add(last);

        Child = panel;
    }

    StackPanel KeyRow(string keys)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var key in keys) row.Children.Add(Key(key.ToString(), 56, () => Insert(key.ToString())));
        return row;
    }

    Button Key(string label, double width, Action press)
    {
        var key = new Button
        {
            Content = label,
            Width = width,
            Height = 46,
            Margin = new Thickness(3),
            FontSize = 17,
            Style = (Style)Application.Current.FindResource("Lumina.Key"),
        };
        key.Click += (_, _) => press();
        return key;
    }

    void Insert(string text)
    {
        var box = _target;
        var at = Math.Clamp(box.CaretIndex, 0, box.Text.Length);
        var current = box.Text;
        if (box.SelectionLength > 0) current = current.Remove(at, box.SelectionLength);
        box.Text = current.Insert(at, text);
        box.CaretIndex = at + text.Length;
        box.Focus();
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
        box.Focus();
    }

    void ClearText()
    {
        _target.Clear();
        _target.Focus();
    }
}
