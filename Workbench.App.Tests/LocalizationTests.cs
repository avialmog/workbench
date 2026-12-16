using System.Globalization;
using System.Text.RegularExpressions;
using Workbench.App;

namespace Workbench.App.Tests;

/// <summary>
/// The two dictionaries and the markup, checked against each other.
///
/// None of this can be caught by the compiler: a key is a string on both sides. A missing
/// translation is invisible until someone switches language and finds "setErrorWrongKey" written
/// across a dialog - in the one language they switched *to*, which is the worst place for it.
/// </summary>
public class LocalizationTests
{
    [Fact]
    public void EveryEnglishKeyHasAHebrewTranslation()
    {
        var missing = Localization.EnglishStrings.Keys
            .Except(Localization.HebrewStrings.Keys)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(missing.Length == 0,
            "No Hebrew for: " + string.Join(", ", missing));
    }

    [Fact]
    public void AndNoHebrewKeyIsLeftOverFromAnEnglishOneThatWasRenamed()
    {
        var orphans = Localization.HebrewStrings.Keys
            .Except(Localization.EnglishStrings.Keys)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(orphans.Length == 0,
            "Hebrew with no English: " + string.Join(", ", orphans));
    }

    [Fact]
    public void NoTranslationIsBlankOrStillInEnglishByAccident()
    {
        // A key whose Hebrew is identical to its English is usually a copy-paste that never got
        // translated. The few that are legitimately the same - product names - are named here,
        // so adding another is a deliberate act rather than an oversight that passes quietly.
        string[] sameOnPurpose = ["appTitle", "setAzure", "setJira"];

        var suspicious = Localization.EnglishStrings
            .Where(pair => !sameOnPurpose.Contains(pair.Key))
            .Where(pair => Localization.HebrewStrings.TryGetValue(pair.Key, out var hebrew) &&
                           (string.IsNullOrWhiteSpace(hebrew) || hebrew == pair.Value))
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(suspicious.Length == 0,
            "Untranslated: " + string.Join(", ", suspicious));
    }

    [Fact]
    public void EveryPlaceholderInOneLanguageAppearsInTheOther()
    {
        // "{0} runs, {1} in flight, {2} failed" translated with only two of its three slots does
        // not fail at build time. It throws FormatException at the moment the status line is
        // written, which is while the window is refreshing, in front of a person.
        var mismatched = new List<string>();

        foreach (var (key, english) in Localization.EnglishStrings)
        {
            if (!Localization.HebrewStrings.TryGetValue(key, out var hebrew)) continue;

            var inEnglish = Placeholders(english);
            var inHebrew = Placeholders(hebrew);
            if (!inEnglish.SetEquals(inHebrew))
                mismatched.Add($"{key} (en: {Show(inEnglish)}, he: {Show(inHebrew)})");
        }

        Assert.True(mismatched.Count == 0, "Placeholders differ: " + string.Join("; ", mismatched));
    }

    [Fact]
    public void EveryKeyTheMarkupAsksForExists()
    {
        // The markup extension takes the key as a bare string, so a typo in the XAML is not a
        // build error - it renders the key itself, and the only way to find it is to look at
        // every screen. This looks instead.
        var views = Directory.GetFiles(ProjectRoot(), "*.axaml", SearchOption.AllDirectories);
        Assert.NotEmpty(views);

        var unknown = new List<string>();
        foreach (var view in views)
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(view), @"\{app:Tr\s+([A-Za-z0-9]+)\s*\}"))
            {
                var key = match.Groups[1].Value;
                if (!Localization.EnglishStrings.ContainsKey(key))
                    unknown.Add($"{Path.GetFileName(view)}: {key}");
            }
        }

        Assert.True(unknown.Count == 0, "Unknown keys in markup: " + string.Join(", ", unknown));
    }

    [Fact]
    public void SwitchingLanguageChangesTheStringsAndTheDirection()
    {
        var before = Localization.Current;
        try
        {
            Localization.Use(Language.Hebrew);
            Assert.Equal(Avalonia.Media.FlowDirection.RightToLeft, Localization.FlowDirection);
            Assert.NotEqual(Localization.EnglishStrings["tabSettings"], Localization.Strings["tabSettings"]);

            Localization.Use(Language.English);
            Assert.Equal(Avalonia.Media.FlowDirection.LeftToRight, Localization.FlowDirection);
            Assert.Equal("Settings", Localization.Strings["tabSettings"]);
        }
        finally
        {
            Localization.Use(before);
        }
    }

    [Fact]
    public void AMissingKeyRendersAsItselfRatherThanAsNothing()
    {
        // Deliberate: a label reading "someKeyNobodyAdded" says what is wrong and where. A blank
        // one is a mystery, and a throw takes down a window over a missing label.
        Assert.Equal("someKeyNobodyAdded", Localization.Strings["someKeyNobodyAdded"]);
    }

    [Fact]
    public void SwitchingLanguageAlsoSwitchesTheCultureThatFormatsDates()
    {
        // Dates reach the window through a binding's StringFormat, and a binding formats with
        // CultureInfo.CurrentCulture - not with anything this class owns. So on a machine set to
        // Hebrew, the English window printed "16 דצמ׳" in its Changed column: English words,
        // Hebrew months. The culture has to move with the language or the two disagree.
        var before = Localization.Current;
        try
        {
            Localization.Use(Language.Hebrew);
            Assert.Equal("he-IL", CultureInfo.CurrentCulture.Name);

            Localization.Use(Language.English);
            Assert.Equal("en-US", CultureInfo.CurrentCulture.Name);

            // The point of the whole exercise, stated as the thing a reader would check.
            Assert.Equal("16 Dec",
                new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero).ToString("dd MMM",
                    CultureInfo.CurrentCulture));
        }
        finally
        {
            Localization.Use(before);
            Localization.ApplyCulture();
        }
    }

    private static HashSet<string> Placeholders(string text) =>
        [.. Regex.Matches(text, @"\{(\d+)[^}]*\}").Select(m => m.Groups[1].Value)];

    private static string Show(HashSet<string> set) =>
        set.Count == 0 ? "none" : string.Join(",", set.Order(StringComparer.Ordinal));

    /// <summary>The app project's source directory, found from where the tests are running.</summary>
    private static string ProjectRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Workbench.App")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "Workbench.App");
    }
}
