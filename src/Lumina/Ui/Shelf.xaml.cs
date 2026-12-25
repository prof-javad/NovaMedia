using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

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

    ScrollViewer? _sv;
    bool _hovered;

    public Shelf()
    {
        InitializeComponent();
        List.ItemTemplateSelector = new Selector(this);
        List.Loaded += (_, _) => AttachScrollViewer();
        SizeChanged += (_, _) => UpdateScrollUi();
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
        Dispatcher.BeginInvoke(UpdateScrollUi, DispatcherPriority.Loaded);
    }

    void AttachScrollViewer()
    {
        var sv = FindScrollViewer(List);
        if (sv == _sv) return;
        if (_sv != null) _sv.ScrollChanged -= OnScrollChanged;
        _sv = sv;
        if (_sv != null) _sv.ScrollChanged += OnScrollChanged;
        UpdateScrollUi();
    }

    void OnScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateScrollUi();

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    void OnShelfEnter(object sender, MouseEventArgs e)
    {
        _hovered = true;
        AttachScrollViewer();
        UpdateScrollUi();
    }

    void OnShelfLeave(object sender, MouseEventArgs e)
    {
        _hovered = false;
        Fade(PrevBtn, 0);
        Fade(NextBtn, 0);
        Fade(PageDots, 0);
    }

    void OnPrevClick(object sender, RoutedEventArgs e) { Page(-1); e.Handled = true; }
    void OnNextClick(object sender, RoutedEventArgs e) { Page(+1); e.Handled = true; }

    void Page(int dir)
    {
        AttachScrollViewer();
        if (_sv is not { } sv || sv.ScrollableWidth <= 4) return;
        double step = 200;
        if (List.Items.Count > 0 && List.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement first && first.ActualWidth > 0)
            step = first.ActualWidth + first.Margin.Left + first.Margin.Right;
        int perPage = Math.Max(1, (int)Math.Floor((sv.ViewportWidth - 40) / step));
        SmoothScroll.By(sv, dir * perPage * step, horizontal: true);
    }

    void UpdateScrollUi()
    {
        if (_sv is not { } sv || sv.ViewportWidth <= 0)
        {
            PrevBtn.Visibility = Visibility.Collapsed;
            NextBtn.Visibility = Visibility.Collapsed;
            PageDots.Visibility = Visibility.Collapsed;
            return;
        }

        double max = sv.ScrollableWidth;
        bool canPrev = max > 4 && sv.HorizontalOffset > 4;
        bool canNext = max > 4 && sv.HorizontalOffset < max - 4;

        PrevBtn.Visibility = canPrev ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = canNext ? Visibility.Visible : Visibility.Collapsed;

        int count = max > 4 ? (int)Math.Ceiling(sv.ExtentWidth / sv.ViewportWidth) : 0;
        PageDots.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (count > 1)
        {
            if (PageDots.Children.Count != count)
            {
                PageDots.Children.Clear();
                for (int i = 0; i < count; i++)
                {
                    var bar = new Border { Width = 14, Height = 2.5, CornerRadius = new CornerRadius(1.25), Margin = new Thickness(3, 0, 0, 0) };
                    bar.SetResourceReference(Border.BackgroundProperty, "Lumina.Brush.Text");
                    PageDots.Children.Add(bar);
                }
            }
            int active = (int)Math.Round((sv.HorizontalOffset / max) * (count - 1));
            for (int i = 0; i < count; i++)
            {
                if (PageDots.Children[i] is Border b) b.Opacity = i == active ? 0.9 : 0.25;
            }
        }

        double target = _hovered ? 1 : 0;
        Fade(PrevBtn, canPrev ? target : 0);
        Fade(NextBtn, canNext ? target : 0);
        Fade(PageDots, count > 1 ? target : 0);
    }

    static void Fade(FrameworkElement el, double to)
    {
        if (el.Tag is double prev && Math.Abs(prev - to) < 0.01) return;
        el.Tag = to;
        if (!SystemParameters.ClientAreaAnimation) { el.Opacity = to; return; }
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(200)));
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
