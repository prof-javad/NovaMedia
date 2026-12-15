using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Lumina;

public sealed record ShelfSeeAll(string Title = "ALL");

/// <summary>A titled horizontal row of cards: Continue watching, Recently added, and so on.</summary>
public partial class Shelf : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(Shelf), new PropertyMetadata(""));

    public static readonly DependencyProperty ShowSeeAllProperty =
        DependencyProperty.Register(nameof(ShowSeeAll), typeof(bool), typeof(Shelf), new PropertyMetadata(true));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public bool ShowSeeAll { get => (bool)GetValue(ShowSeeAllProperty); set => SetValue(ShowSeeAllProperty, value); }

    DataTemplate? _cardTemplate;
    public DataTemplate? CardTemplate
    {
        get => _cardTemplate;
        set { _cardTemplate = value; List.ItemTemplate = null; List.ItemTemplateSelector = new Selector(this); }
    }

    /// <summary>Raised with the data item the user opened.</summary>
    public event Action<object>? ItemInvoked;
    public event Action? SeeAllClicked;

    public Shelf()
    {
        InitializeComponent();
        List.ItemTemplateSelector = new Selector(this);
    }

    sealed class Selector(Shelf owner) : DataTemplateSelector
    {
        public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
            item is ShelfSeeAll
                ? owner.TryFindResource("Lumina.SeeAllCard") as DataTemplate
                : owner._cardTemplate;
    }

    /// <summary>Sets the items; an empty list collapses the whole shelf so Home never shows a heading over nothing.</summary>
    public void SetItems(IEnumerable items)
    {
        var list = items.Cast<object>().ToList();
        if (list.Count > 0 && ShowSeeAll) list.Add(new ShelfSeeAll());
        List.ItemsSource = list;
        Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void Invoke(object item)
    {
        if (item is ShelfSeeAll) SeeAllClicked?.Invoke();
        else ItemInvoked?.Invoke(item);
    }

    void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(List, d) is ListBoxItem { DataContext: { } item } lbi)
        {
            lbi.IsSelected = true;
            Invoke(item);
        }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && List.SelectedItem is { } item) { Invoke(item); e.Handled = true; }
    }
}
