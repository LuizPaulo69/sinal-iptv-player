using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace IptvPlayer.App.ViewModels;

/// <summary>The pages of Configurações, in the order of the side list.</summary>
public enum SettingsPage
{
    Reproducao,
    Guia,
    Categorias,
    Conta,
    Dados,
    Atalhos,
    Sobre,
}

/// <summary>A line of the side list of Configurações.</summary>
public sealed record SettingsNavItem(SettingsPage Page, string Name, string Glyph);

/// <summary>
/// A setting with a few fixed answers, shown as a row of buttons (one lit). Clicking one applies it at
/// once; <see cref="Select"/> moves the light without applying (when the value changes elsewhere).
/// </summary>
public sealed class ChoiceGroup
{
    private readonly Action<object> _apply;
    private bool _quiet;

    public ChoiceGroup(string group, IEnumerable<(string Label, object Value)> choices, object current, Action<object> apply)
    {
        _apply = apply;
        Items = choices.Select(c => new ChoiceItem(this, group, c.Label, c.Value)).ToList();
        Select(current);
    }

    public IReadOnlyList<ChoiceItem> Items { get; }

    public object? Value => Items.FirstOrDefault(i => i.IsSelected)?.Value;

    public void Select(object value)
    {
        _quiet = true;
        foreach (var item in Items) item.IsSelected = Equals(item.Value, value);
        _quiet = false;
    }

    internal void Picked(ChoiceItem item)
    {
        if (_quiet) return;
        _apply(item.Value);
    }
}

public sealed partial class ChoiceItem(ChoiceGroup owner, string group, string label, object value) : ObservableObject
{
    /// <summary>The radio button group: one per setting, so the rows do not turn each other off.</summary>
    public string Group { get; } = group;
    public string Label { get; } = label;
    public object Value { get; } = value;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value)
    {
        if (value) owner.Picked(this);
    }
}

/// <summary>A category in the list of Configurações → Categorias: ticked shows it, unticked hides it.</summary>
public sealed partial class CategoryToggle(CategoryChoice choice, bool shown, string countText, Action<CategoryToggle> changed)
    : ObservableObject
{
    private bool _quiet;

    public string Id => choice.Id;
    public string Name => choice.Name;
    public string CountText { get; } = countText;

    [ObservableProperty]
    private bool _isShown = shown;

    /// <summary>Changes the tick without telling (the change is applied in bulk by the caller).</summary>
    public void SetQuietly(bool shown)
    {
        _quiet = true;
        IsShown = shown;
        _quiet = false;
    }

    partial void OnIsShownChanged(bool value)
    {
        if (!_quiet) changed(this);
    }
}

/// <summary>
/// A button for something that cannot be undone: the first click asks "de novo para confirmar" and only a
/// second click within 4 seconds does it.
/// </summary>
public sealed partial class TwoStepAction : ObservableObject
{
    private readonly string _label;
    private readonly string _confirm;
    private readonly Func<Task> _run;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(4) };

    public TwoStepAction(string label, string confirm, Func<Task> run)
    {
        _label = label;
        _confirm = confirm;
        _run = run;
        _text = label;
        _timer.Tick += (_, _) => Disarm();
    }

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private bool _isArmed;

    [ObservableProperty]
    private bool _isEnabled = true;

    [RelayCommand]
    private async Task ClickAsync()
    {
        if (!IsArmed)
        {
            IsArmed = true;
            Text = _confirm;
            _timer.Start();
            return;
        }
        Disarm();
        IsEnabled = false;
        try
        {
            await _run();
        }
        finally
        {
            IsEnabled = true;
        }
    }

    public void Disarm()
    {
        _timer.Stop();
        IsArmed = false;
        Text = _label;
    }
}

/// <summary>A line of Configurações → Atalhos: the keys (each drawn as a key) and what they do.</summary>
public sealed record ShortcutRow(IReadOnlyList<string> Keys, string What, string? Where = null);
