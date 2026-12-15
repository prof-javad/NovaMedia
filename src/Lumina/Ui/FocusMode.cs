using System.Windows;

namespace Lumina;

/// <summary>
/// True while the user is driving with the keyboard. Focus rings read this so they show for Tab and arrow keys
/// but not as a leftover after a mouse click. Inherited, so setting it on the window reaches every template.
/// </summary>
public static class FocusMode
{
    public static readonly DependencyProperty KeyboardProperty = DependencyProperty.RegisterAttached(
        "Keyboard", typeof(bool), typeof(FocusMode),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetKeyboard(DependencyObject d) => (bool)d.GetValue(KeyboardProperty);
    public static void SetKeyboard(DependencyObject d, bool v) => d.SetValue(KeyboardProperty, v);
}

/// <summary>Moves the single header-tab indicator onto the hovered or focused tab and hides it on the checked tab temporarily.</summary>
public static class NavPreview
{
    public static readonly DependencyProperty HighlightedProperty = DependencyProperty.RegisterAttached(
        "Highlighted", typeof(bool), typeof(NavPreview), new PropertyMetadata(false));

    public static readonly DependencyProperty DimCheckedProperty = DependencyProperty.RegisterAttached(
        "DimChecked", typeof(bool), typeof(NavPreview), new PropertyMetadata(false));

    public static bool GetHighlighted(DependencyObject d) => (bool)d.GetValue(HighlightedProperty);
    public static void SetHighlighted(DependencyObject d, bool v) => d.SetValue(HighlightedProperty, v);

    public static bool GetDimChecked(DependencyObject d) => (bool)d.GetValue(DimCheckedProperty);
    public static void SetDimChecked(DependencyObject d, bool v) => d.SetValue(DimCheckedProperty, v);
}
