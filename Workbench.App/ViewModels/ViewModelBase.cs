using CommunityToolkit.Mvvm.ComponentModel;

namespace Workbench.App.ViewModels;

/// <summary>
/// Every view model exposes the current language's strings as <see cref="Text"/>, and the XAML
/// binds each label through it - <c>{Binding Text[tab.settings]}</c> - rather than writing the
/// words into the markup.
///
/// Switching language then needs nothing more than raising a change on this one property: the
/// binding re-resolves the indexer beneath it, and every label in the window follows. That is why
/// the strings are reached through a property on the view model and not through a static, which
/// no binding can be told has changed.
/// </summary>
public abstract class ViewModelBase : ObservableObject
{
    protected ViewModelBase()
    {
        // These view models live as long as the window does, so there is nothing to unhook from
        // this static event. A view model with a shorter life would leak through it.
        Localization.Changed += (_, _) => OnLanguageChanged();
    }

    public Strings Text => Localization.Strings;

    /// <summary>
    /// Re-raises <see cref="Text"/>, and whatever else a particular panel computed while in the
    /// old language - a status line that was built once and put in a field does not re-translate
    /// itself just because the bindings re-read.
    /// </summary>
    protected virtual void OnLanguageChanged() => OnPropertyChanged(nameof(Text));
}
