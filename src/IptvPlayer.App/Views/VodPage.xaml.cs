using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IptvPlayer.App.ViewModels;

namespace IptvPlayer.App.Views;

/// <summary>
/// Movies and series: categories, the poster grid and the page of each title. The grid is a list of
/// rows (as many posters per row as fit), so even tens of thousands of movies only build what is on screen.
/// </summary>
public partial class VodPage : UserControl
{
    private const double PosterSlot = 182; // poster width plus the gap after it

    private BrowserViewModel? _vm;
    private int _columns;

    public VodPage()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
            _vm = e.NewValue as BrowserViewModel;
            if (_vm is null) return;
            _vm.PropertyChanged += OnViewModelChanged;
            Rebuild(scrollToTop: true);
        };
    }

    /// <summary>Posters per row right now (self-test).</summary>
    public int Columns => _columns;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowserViewModel.VodItems):
                Rebuild(scrollToTop: true);
                break;
            case nameof(BrowserViewModel.Details):
                DetailsScroll.ScrollToTop();
                break;
        }
    }

    private void OnPosterListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) Rebuild(scrollToTop: false);
    }

    // A right click on a category: the same menu as on the live list ("Esconder esta categoria").
    private void OnCategoryRightButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnCategoryRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? parent = this;
        while (parent is not null and not BrowserView) parent = VisualTreeHelper.GetParent(parent);
        (parent as BrowserView)?.ShowCategoryMenu(sender, e);
    }

    private void Rebuild(bool scrollToTop)
    {
        if (_vm is null) return;
        var width = PosterList.ActualWidth - PosterList.Padding.Left - PosterList.Padding.Right - SystemParameters.VerticalScrollBarWidth;
        var columns = Math.Max(1, (int)(width / PosterSlot));
        if (!scrollToTop && columns == _columns) return;
        _columns = columns;

        var items = _vm.VodItems;
        var rows = new List<PosterRow>((items.Count + columns - 1) / columns);
        for (var i = 0; i < items.Count; i += columns)
        {
            var row = new List<PosterItem>(columns);
            for (var j = i; j < Math.Min(i + columns, items.Count); j++) row.Add(items[j]);
            rows.Add(new PosterRow(row));
        }
        PosterList.ItemsSource = rows;
        if (scrollToTop && rows.Count > 0) PosterList.ScrollIntoView(rows[0]);
    }
}
