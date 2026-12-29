using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace LibreSolvE.GUI.Views;

/// <summary>A field for the name of a variable, or for several with commas between them. It offers the variables of the model.</summary>
public sealed class NameBox : AutoCompleteBox
{
    public static readonly StyledProperty<Func<IReadOnlyList<string>>?> NamesProperty = AvaloniaProperty.Register<NameBox, Func<IReadOnlyList<string>>?>(nameof(Names));
    /// <summary>The variables there are at the moment.</summary>
    public Func<IReadOnlyList<string>>? Names { get => GetValue(NamesProperty); set => SetValue(NamesProperty, value); }
    /// <summary>Takes more than one name, each perhaps with a value: T=0.5, P=2%.</summary>
    public bool Several { get; set; }

    protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

    public NameBox()
    {
        MinimumPrefixLength = 0;
        MinimumPopulateDelay = TimeSpan.Zero;
        FilterMode = AutoCompleteFilterMode.Custom;
        MaxDropDownHeight = 260;
        ItemFilter = (typed, item) => item is string name && Fits(typed ?? "", name);
        ItemSelector = (typed, item) => Joined(typed ?? "", item as string ?? "");
    }

    private int StartOfName(string typed) => Several ? typed.LastIndexOf(',') + 1 : 0;

    private bool Fits(string typed, string name)
    {
        string part = typed[StartOfName(typed)..].Trim();
        if (part.Contains('=')) return false;
        // The name is there already: a list with only that name would stand in the way.
        return !part.Equals(name, StringComparison.OrdinalIgnoreCase) && name.Contains(part, StringComparison.OrdinalIgnoreCase);
    }

    private string Joined(string typed, string name) => StartOfName(typed) is > 0 and var at ? $"{typed[..at]} {name}" : name;

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        ItemsSource = Names?.Invoke() ?? Array.Empty<string>();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // The arrow opens the whole list, as in a field with a fixed one.
        if (e.Key == Key.Down && !IsDropDownOpen && e.KeyModifiers == KeyModifiers.None)
        {
            ItemsSource = Names?.Invoke() ?? Array.Empty<string>();
            SetCurrentValue(IsDropDownOpenProperty, true);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }
}
