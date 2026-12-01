using System.Windows;
using System.Windows.Controls;
using IptvPlayer.App.Services;

namespace IptvPlayer.App.Controls;

/// <summary>
/// <c>controls:Logo.Url="{Binding LogoUrl}"</c> on an Image loads the channel logo through
/// <see cref="LogoCache"/>. List rows are recycled while scrolling, so a late picture is only shown
/// if the row still wants that same URL.
/// </summary>
public static class Logo
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url", typeof(string), typeof(Logo), new PropertyMetadata(null, OnUrlChanged));

    public static string? GetUrl(DependencyObject element) => (string?)element.GetValue(UrlProperty);

    public static void SetUrl(DependencyObject element, string? value) => element.SetValue(UrlProperty, value);

    private static async void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image) return;
        var url = e.NewValue as string;
        var cache = LogoCache.Current;
        if (string.IsNullOrWhiteSpace(url) || cache is null)
        {
            image.Source = null;
            return;
        }

        if (cache.TryGet(url) is { } ready)
        {
            image.Source = ready;
            return;
        }

        image.Source = null;
        var loaded = await cache.GetAsync(url);
        if (GetUrl(image) == url) image.Source = loaded;
    }
}
