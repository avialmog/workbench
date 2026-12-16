using System;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace Workbench.App;

/// <summary>
/// Puts a translated string in the markup: <c>Content="{app:Tr headerRefreshBoth}"</c>.
///
/// It expands to an ordinary binding on the view model's <c>Text</c> property with the key as the
/// converter parameter, so a language change - which raises <c>Text</c> - re-reads every label in
/// the window.
///
/// Why not simply bind the indexer, <c>{Binding Text[headerRefreshBoth]}</c>, which is shorter
/// and was tried first: Avalonia's compiled bindings do not resolve a string indexer on a plain
/// class that way. They do not fail the build either - the binding silently produces nothing, so
/// every label comes up blank, and a key containing a dot is worse still, because the part after
/// the dot is read as a nested property path and the binding falls back to the view model itself.
/// That is how a tab header ended up rendering "Not Found: Workbench.App.Views.MainView". A
/// converter parameter is a string and stays a string.
/// </summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(ViewModels.ViewModelBase.Text))
        {
            Converter = TranslateConverter.Instance,
            ConverterParameter = Key,
        };
}

/// <summary>Looks the key up in whichever <see cref="Strings"/> the binding handed over.</summary>
public sealed class TranslateConverter : IValueConverter
{
    public static readonly TranslateConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Strings strings && parameter is string key ? strings[key] : parameter ?? "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
