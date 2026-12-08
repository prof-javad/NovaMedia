using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Lumina;

/// <summary>
/// Non-focus-stealing floating status toast shown when Nova Media is minimized or behind another app.
/// </summary>
public sealed class FloatingToast : Window
{
    static FloatingToast? _current;
    readonly TextBlock _text;
    readonly DispatcherTimer _timer;

    FloatingToast()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;

        _text = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 520,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _text.SetResourceReference(TextBlock.ForegroundProperty, "Lumina.Brush.Text");
        _text.SetResourceReference(TextBlock.FontFamilyProperty, "Lumina.Font.Text");

        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "Lumina.Brush.AccentGradient");

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(dot);
        row.Children.Add(_text);

        var pill = new Border
        {
            Margin = new Thickness(16),
            Padding = new Thickness(18, 10, 18, 10),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1.5),
            Child = row,
        };
        pill.SetResourceReference(Border.BackgroundProperty, "Lumina.Brush.SurfaceRaised");
        pill.SetResourceReference(Border.BorderBrushProperty, "Lumina.Brush.AuroraBorder");
        Content = pill;

        _timer = new DispatcherTimer();
        _timer.Tick += (_, _) => { _timer.Stop(); Hide(); };
    }

    public static void ShowMessage(string message, int ms = 3000)
    {
        if (Application.Current == null) return;
        _current ??= new FloatingToast();
        _current._text.Text = message;
        _current.Show();
        _current.UpdateLayout();
        var wa = SystemParameters.WorkArea;
        _current.Left = wa.Left + (wa.Width - _current.ActualWidth) / 2;
        _current.Top = wa.Bottom - _current.ActualHeight - 28;
        _current._timer.Stop();
        _current._timer.Interval = TimeSpan.FromMilliseconds(ms);
        _current._timer.Start();
    }

    public static void CloseCurrent()
    {
        if (_current == null) return;
        _current._timer.Stop();
        _current.Close();
        _current = null;
    }
}
