using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IptvPlayer.App.Services;

namespace IptvPlayer.App.Controls;

/// <summary>
/// <c>controls:Poster.Url="{Binding PosterUrl}"</c> loads a movie or series picture through
/// <see cref="LogoCache.Posters"/>. On a Border it fills the background (so the picture follows the
/// border's round corners), on an Image it sets the source. Rows are recycled while scrolling, so a
/// late picture is only shown if the element still wants that same URL.
/// </summary>
public static class Poster
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url", typeof(string), typeof(Poster), new PropertyMetadata(null, OnUrlChanged));

    /// <summary>True once a picture is showing; lets a placeholder hide itself.</summary>
    public static readonly DependencyProperty HasImageProperty = DependencyProperty.RegisterAttached(
        "HasImage", typeof(bool), typeof(Poster), new PropertyMetadata(false));

    public static string? GetUrl(DependencyObject element) => (string?)element.GetValue(UrlProperty);

    public static void SetUrl(DependencyObject element, string? value) => element.SetValue(UrlProperty, value);

    public static bool GetHasImage(DependencyObject element) => (bool)element.GetValue(HasImageProperty);

    public static void SetHasImage(DependencyObject element, bool value) => element.SetValue(HasImageProperty, value);

    private static async void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var url = e.NewValue as string;
        var cache = LogoCache.Posters;
        Show(d, null);
        if (string.IsNullOrWhiteSpace(url) || cache is null) return;

        if (cache.TryGet(url) is { } ready)
        {
            Show(d, ready);
            return;
        }
        var loaded = await cache.GetAsync(url);
        if (GetUrl(d) == url) Show(d, loaded);
    }

    private static void Show(DependencyObject d, ImageSource? image)
    {
        switch (d)
        {
            case Border border:
                border.Background = image is null
                    ? null
                    : new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
                break;
            case Image img:
                img.Source = image;
                break;
        }
        SetHasImage(d, image is not null);
    }
}
