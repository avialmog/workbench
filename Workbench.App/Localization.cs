using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Media;

namespace Workbench.App;

public enum Language
{
    English,
    Hebrew,
}

/// <summary>
/// One language's strings, looked up by key.
///
/// A missing key returns the key itself rather than an empty string or a throw. An interface with
/// "settings.jira.site" written across it is obviously wrong and says exactly what is missing; a
/// blank label is a mystery and a crash on a dialog nobody opened in testing is worse.
/// </summary>
public sealed class Strings(IReadOnlyDictionary<string, string> map)
{
    public string this[string key] => map.TryGetValue(key, out var value) ? value : key;

    /// <summary>For the messages that have something substituted into them.</summary>
    public string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, this[key], arguments);
}

/// <summary>
/// Which language the window is in, and the one place that changes it.
///
/// Switching is live - nothing is rebuilt and no restart is asked for - because the view models
/// re-raise their text property when <see cref="Changed"/> fires, and every string in the XAML is
/// bound through that property rather than written into it.
/// </summary>
public static class Localization
{
    public static Language Current { get; private set; } = Language.English;

    public static Strings Strings { get; private set; }

    public static event EventHandler? Changed;

    /// <summary>
    /// Built here rather than in a field initializer, and the reason is worth keeping.
    ///
    /// Static field initializers run in the order they are written, and the dictionaries below
    /// are written after this property. `= new(English)` up here therefore captured a null
    /// dictionary, and every lookup threw a NullReferenceException inside the converter - which
    /// Avalonia swallows into a binding error, so the window came up with every label blank and
    /// no exception anywhere. A static constructor runs after all of the field initializers, so
    /// by the time this line executes the dictionary exists.
    /// </summary>
    static Localization() => Strings = new Strings(English);

    /// <summary>
    /// Hebrew is written right to left, and that is a property of the language rather than a
    /// preference, so it travels with it instead of being a separate switch.
    /// </summary>
    public static FlowDirection FlowDirection => Current == Language.Hebrew
        ? FlowDirection.RightToLeft
        : FlowDirection.LeftToRight;

    /// <summary>
    /// The culture that goes with the language, which is not the same thing as the strings.
    ///
    /// Dates are shown through a binding's StringFormat, and a binding formats with
    /// CultureInfo.CurrentCulture - so on a machine set to Hebrew the English window printed its
    /// dates in Hebrew, which looks like a bug because it is one. Setting the culture here keeps
    /// the window's months, numbers and day names in step with the words around them. Everything
    /// that goes on the wire uses InvariantCulture explicitly and is unaffected.
    /// </summary>
    public static CultureInfo Culture => Current == Language.Hebrew
        ? CultureInfo.GetCultureInfo("he-IL")
        : CultureInfo.GetCultureInfo("en-US");

    public static void Use(Language language)
    {
        if (language == Current) return;

        Current = language;
        Strings = new Strings(language == Language.Hebrew ? Hebrew : English);
        ApplyCulture();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Called once at startup as well as on every switch, because the window opens in English and
    /// the machine it runs on may well not be.
    /// </summary>
    public static void ApplyCulture()
    {
        CultureInfo.DefaultThreadCurrentCulture = Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        // ---- the window around everything --------------------------------------------------
        ["appTitle"] = "Workbench",
        ["headerNotConnected"] = "not connected",
        ["headerRefreshed"] = "refreshed",
        ["headerNever"] = "never",
        ["headerSecondsAgo"] = "{0}s ago",
        ["headerMinutesAgo"] = "{0}m ago",
        ["headerAuto"] = "Auto",
        ["headerAutoTip"] = "Re-reads the pipeline runs on the interval beside this box. Work items are only re-read when you ask.",
        ["headerRefreshBoth"] = "Refresh both",
        
        ["headerLanguage"] = "עברית",
        ["headerLanguageTip"] = "Switch the window to Hebrew",

        ["interval30s"] = "30 seconds",
        ["interval1m"] = "1 minute",
        ["interval5m"] = "5 minutes",
        ["interval15m"] = "15 minutes",

        ["tabWorkItems"] = "Work items",
        ["tabPipelines"] = "Pipelines",
        ["tabSettings"] = "Settings",

        // ---- work items ---------------------------------------------------------------------
        ["findHint"] = "Search this list",
        ["findTip"] = "Searches every column of the rows already loaded, as you type.",
        ["findShown"] = "Showing {0} of {1}",
        ["sortTip"] = "Click to sort the rows already loaded; click again to reverse.",

        ["newOpen"] = "New work item…",
        ["newHeading"] = "New work item",
        ["newCreate"] = "Create",
        ["newMade"] = "Created {0}.",
        ["workWriteQuery"] = "Write a query…",
        ["workWriteQueryTip"] = "Starts from what the filters are asking now. WIQL for Azure DevOps, JQL for Jira.",
        ["workRunQuery"] = "Run query",
        ["querySavedHeading"] = "Saved queries",
        ["queryNameHint"] = "name to save it under",
        ["querySave"] = "Save query",
        ["queryDelete"] = "Delete",
        ["querySaved"] = "Saved “{0}”.",
        ["queryDeleted"] = "Deleted “{0}”. Its text is still in the box.",
        ["queryNameNeeded"] = "Give the query a name, and some text, to save it.",
        ["workRunQueryTip"] = "Ctrl+Enter",
        ["workUseFilters"] = "Back to filters",
        ["workState"] = "State",
        ["workStatusCappedQuery"] = "First {0} matches, in the order the query asks for.",
        ["workWhose"] = "Whose",
        ["workOpenOnly"] = "Open items only",
        ["workChanged"] = "Changed",
        ["workTitleContains"] = "Title contains",
        ["workSearchHint"] = "press Enter to search",
        ["workType"] = "Type",
        ["workClearFilters"] = "Clear filters",
        ["workQuerySent"] = "Query sent",
        ["editSave"] = "Save",
        ["editCancel"] = "Cancel",
        ["editSaved"] = "Saved {0}.",
        ["fieldNone"] = "(none)",
        ["fieldPersonHint"] = "pick or type a name; empty for nobody",
        ["fieldTagsHint"] = "separated by spaces",
        ["fieldSecretHint"] = "unchanged",
        ["fieldRequired"] = "{0} cannot be empty.",
        ["fieldNotNumber"] = "{0} has to be a number.",
        ["fieldNotDate"] = "{0} has to be a date, written like 2026-12-31.",
        ["fieldKeptHint"] = "Parts written like ⟦1: …⟧ are formatting this box cannot show, such as a mention, a table or a picture. Leave them where they are and they are saved as they were; delete one and it is removed.",
        ["fieldFixedHeading"] = "Read only here",
        ["rowOpen"] = "Open in list",
        ["rowOpenTip"] = "Shows all the fields under the row. Double-clicking the row or pressing Enter does the same.",
        ["editDiscard"] = "Read again",
        ["editDiscardTip"] = "Reads the item as it is now. Changes not yet saved are lost.",
        ["workColReporter"] = "Reporter",
        ["pipeAnyone"] = "Anyone",
        ["runOpen"] = "Run a pipeline…",
        ["runHeading"] = "Run a pipeline",
        ["runThis"] = "Run this pipeline…",
        ["runStart"] = "Run",
        ["runRefresh"] = "Read again",
        ["runOpenTip"] = "Shows what the run did. Double-clicking the row or pressing Enter does the same.",
        ["runSteps"] = "Steps",
        ["runStarted"] = "Started {0}, run {1}.",
        ["runNoParameters"] = "This pipeline takes no parameters.",
        ["runParametersUnread"] = "Its parameters could not be read, so it would run with its defaults. {0}",
        ["runReadAgain"] = "The parameters were read again from this branch. Check them, then press Run.",
        ["runBranchTip"] = "Enter reads the parameters as they are on this branch.",
        ["runNeedsExecute"] = "Starting a pipeline needs a token with Build “Read & execute”.",
        ["factQueued"] = "Queued",
        ["factStarted"] = "Started",
        ["factFinished"] = "Finished",
        ["factReason"] = "Reason",
        ["factCommit"] = "Version",
        ["factMessage"] = "Commit message",
        ["factPool"] = "Agent pool",
        ["factValues"] = "Parameters",

        ["editNeedsWrite"] = "If reading works and saving does not, the token is read-only: editing needs one that may also write work items.",
        ["workOpenInBrowser"] = "Open in browser",
        ["workOpenTip"] = "Open in the browser.",

        ["workColTitle"] = "Title",
        ["workColId"] = "ID",
        ["workColType"] = "Type",
        ["workColSprint"] = "Sprint",
        ["workColState"] = "State",
        ["workColAssignedTo"] = "Assigned to",
        ["workColChanged"] = "Changed",

        ["scopeAssignedToMe"] = "Assigned to me",
        ["scopeOpenedByMe"] = "Opened by me",
        ["scopeEveryone"] = "Everyone",

        ["recencyAny"] = "Any time",
        ["recency7"] = "Last 7 days",
        ["recency30"] = "Last 30 days",
        ["recency90"] = "Last 90 days",

        ["workStatusNotConnected"] = "Not connected. Add an organization and a token in Settings.",
        ["workStatusJiraNotConfigured"] = "Jira is not configured. Add the site, your e-mail and an API token in Settings.",
        ["workStatusLoading"] = "Loading…",
        ["workStatusNone"] = "Nothing matches these filters.",
        ["workStatusCapped"] = "First {0} matches, newest first.",
        ["workStatusOne"] = "1 work item.",
        ["workStatusMany"] = "{0} work items.",
        ["workStatusFailed"] = "Could not load work items.",

        // ---- pipelines ----------------------------------------------------------------------
        ["pipeRunsToFetch"] = "Runs to fetch",
        ["pipePipeline"] = "Pipeline",
        ["pipeClearFilters"] = "Clear filters",
        ["pipeOpenInBrowser"] = "Open in browser",

        ["pipeColOutcome"] = "Outcome",
        ["pipeColPipeline"] = "Pipeline",
        ["pipeColRun"] = "Run",
        ["pipeColBranch"] = "Branch",
        ["pipeColTook"] = "Took",
        ["pipeColQueued"] = "Queued",
        ["pipeColFor"] = "For",

        ["outcomeSucceeded"] = "Succeeded",
        ["outcomePartly"] = "Partly succeeded",
        ["outcomeFailed"] = "Failed",
        ["outcomeCanceled"] = "Canceled",
        ["outcomeRunning"] = "Running",
        ["outcomeWaiting"] = "Waiting",
        ["outcomeUnknownStatus"] = "Status “{0}”",
        ["outcomeUnknownResult"] = "Result “{0}”",

        ["pipeStatusNotConnected"] = "Pipelines come from Azure DevOps. Add an organization and a token in Settings.",
        ["pipeStatusLoading"] = "Loading…",
        ["pipeStatusNone"] = "No runs match.",
        ["pipeStatusSummary"] = "{0} runs · {1} in flight · {2} failed",
        ["pipeStatusFailed"] = "Could not load runs.",

        ["pipeElapsedHours"] = "{0}h {1:00}m",
        ["pipeElapsedMinutes"] = "{0}m {1:00}s",
        ["pipeElapsedSeconds"] = "{0}s",

        // ---- settings -------------------------------------------------------------------------
        ["setThemeHeading"] = "Theme",
        ["setThemeHint"] = "Applies straight away and is remembered.",
        ["themeSystem"] = "Same as Windows",
        ["themeLight"] = "Light",
        ["themeDark"] = "Dark",
        ["themeMidnight"] = "Midnight",
        ["themeForest"] = "Forest",
        ["themeSand"] = "Sand",

        ["setSourceHeading"] = "Work items come from",
        ["setSourceHint"] = "Pipelines always come from Azure DevOps, since Jira has none. The two are configured separately, so reading issues from Jira with no Azure organization at all is fine — the Pipelines tab simply says it has nothing to show.",
        ["setAzure"] = "Azure DevOps",
        ["setJira"] = "Jira",
        ["setServer"] = "Server",
        ["setServerHint"] = "Leave as https://dev.azure.com for Azure DevOps Services. For an on-premises server, give the collection's host and path, such as https://tfs.example.local/tfs.",
        ["setOrganization"] = "Organization or collection",
        ["setProject"] = "Project",
        ["setPat"] = "Personal access token",
        ["setTokenPlaceholder"] = "paste the token here",
        ["setStored"] = "Stored:",
        ["setForgetIt"] = "forget it",
        ["setPatHint"] = "Create one under User settings → Personal access tokens, with Read access to Work Items and to Build. To edit work items from here, give Work Items Read & write instead.",
        ["setProjectsIn"] = "Projects in this organization",
        ["setSite"] = "Site",
        ["setYourEmail"] = "Your e-mail address",
        ["setProjectKey"] = "Project key",
        ["setApiToken"] = "API token",
        ["setJiraHint"] = "Create one at id.atlassian.com under Security → API tokens. Jira authenticates on the pair, so the token only works beside the e-mail address of the account it was made for — which is why the address is asked for here and is kept in the settings file rather than encrypted: one half of a pair is not a secret.",

        ["setJiraTokenKind"] = "Token kind",
        ["setJiraTokenPlain"] = "API token",
        ["setJiraTokenScoped"] = "API token with scopes",
        ["setJiraTokenKindHint"] = "Atlassian makes two kinds and they go to different addresses, so this is not a preference. A plain token is read from the site itself. A token with scopes is refused there and has to go through Atlassian’s gateway instead, which this program finds by asking the site for its cloud id — nothing extra to look up. Choosing the wrong one here produces a 401 that blames the token when the token is fine.",
        ["setJiraScopesHint"] = "A token with scopes carries only what it was granted, and scopes cannot be added to one afterwards. This program reads issues, the project’s statuses and the current user, so it needs the read scopes covering those, and write:jira-work to edit an issue — a missing one is a 403 on that call alone.",
        ["setTestAndSave"] = "Test and save",
        ["setTestHint"] = "Every connection filled in is checked before anything is saved. Saving first and testing afterwards would leave this machine configured with a credential that does not work, and the next start would fail somewhere less obvious than this page.",
        ["setTokensHint"] = "Both tokens are encrypted with Windows DPAPI under your account and written to %LOCALAPPDATA%\\Workbench. Neither is put in the settings file, neither is written to a log, and this program has no way to display either again — only its length and last four characters.",
        ["setNoneStored"] = "none stored",

        ["setErrorNoTrackers"] = "Fill in at least one tracker.",
        ["setErrorNoAzureToken"] = "An Azure DevOps personal access token is needed. Create one under User settings → Personal access tokens, with read access to Work Items and Build.",
        ["setErrorAzureIncomplete"] = "Fill in the Azure DevOps organization, project and server address.",
        ["setErrorWrongProject"] = "Signed in to Azure DevOps as {0}, but “{1}” is not a project in {2}. Pick one from the list below.",
        ["setErrorNoJiraToken"] = "A Jira API token is needed. Create one at id.atlassian.com under Security → API tokens, and use it with the e-mail address of the same account.",
        ["setErrorJiraIncomplete"] = "Fill in the Jira site, your e-mail address and the project key.",
        ["setErrorWrongKey"] = "Signed in to Jira as {0}, but project “{1}” has no issue types visible to this account. Check the key, which is the short prefix on the issues themselves, such as FAB in FAB-412.",
        ["setConnectedTo"] = "Connected to {0}.",
        ["setAsAzure"] = "Azure DevOps as {0}",
        ["setAsJira"] = "Jira as {0}",
        ["setForgotten"] = "The stored {0} token has been deleted from this machine.",
    };

    /// <summary>
    /// The Hebrew strings.
    ///
    /// Technical terms that name a thing in the product are left in Latin script on purpose -
    /// Azure DevOps, Jira, WIQL, JQL, DPAPI, a URL - because translating a name is how a person
    /// loses the ability to find it in the tracker's own interface. What is translated is
    /// everything this program says in its own voice.
    /// </summary>
    private static readonly Dictionary<string, string> Hebrew = new(StringComparer.Ordinal)
    {
        ["appTitle"] = "Workbench",
        ["headerNotConnected"] = "לא מחובר",
        ["headerRefreshed"] = "רועננו",
        ["headerNever"] = "מעולם לא",
        ["headerSecondsAgo"] = "לפני {0} שנ׳",
        ["headerMinutesAgo"] = "לפני {0} דק׳",
        ["headerAuto"] = "אוטומטי",
        ["headerAutoTip"] = "קורא מחדש את הריצות בתדירות שלצד תיבה זו. פריטי העבודה נקראים מחדש רק לבקשתך.",
        ["headerRefreshBoth"] = "רענן את שניהם",
        ["headerLanguage"] = "English",
        ["headerLanguageTip"] = "החלף את החלון לאנגלית",

        ["interval30s"] = "30 שניות",
        ["interval1m"] = "דקה",
        ["interval5m"] = "5 דקות",
        ["interval15m"] = "15 דקות",

        ["tabWorkItems"] = "פריטי עבודה",
        ["tabPipelines"] = "צינורות",
        ["tabSettings"] = "הגדרות",

        ["findHint"] = "חיפוש ברשימה",
        ["findTip"] = "מחפש בכל העמודות של השורות שכבר נטענו, תוך כדי הקלדה.",
        ["findShown"] = "מוצגים {0} מתוך {1}",
        ["sortTip"] = "לחיצה ממיינת את השורות שכבר נטענו; לחיצה נוספת הופכת את הסדר.",

        ["newOpen"] = "פריט עבודה חדש…",
        ["newHeading"] = "פריט עבודה חדש",
        ["newCreate"] = "צור",
        ["newMade"] = "{0} נוצר.",
        ["workWriteQuery"] = "כתיבת שאילתה…",
        ["workWriteQueryTip"] = "מתחיל ממה שהסינון מבקש כעת. WIQL עבור Azure DevOps, ו-JQL עבור Jira.",
        ["workRunQuery"] = "הרץ שאילתה",
        ["querySavedHeading"] = "שאילתות שמורות",
        ["queryNameHint"] = "שם לשמירה",
        ["querySave"] = "שמור שאילתה",
        ["queryDelete"] = "מחק",
        ["querySaved"] = "“{0}” נשמרה.",
        ["queryDeleted"] = "“{0}” נמחקה. הטקסט שלה עדיין בתיבה.",
        ["queryNameNeeded"] = "כדי לשמור שאילתה יש לתת לה שם ותוכן.",
        ["workRunQueryTip"] = "הקש Ctrl+Enter",
        ["workUseFilters"] = "חזרה לסינון",
        ["workState"] = "מצב",
        ["workStatusCappedQuery"] = "{0} ההתאמות הראשונות, בסדר שהשאילתה מבקשת.",
        ["workWhose"] = "של מי",
        ["workOpenOnly"] = "פריטים פתוחים בלבד",
        ["workChanged"] = "שונו",
        ["workTitleContains"] = "הכותרת מכילה",
        ["workSearchHint"] = "הקש Enter לחיפוש",
        ["workType"] = "סוג",
        ["workClearFilters"] = "נקה סינון",
        ["workQuerySent"] = "השאילתה שנשלחה",
        ["editSave"] = "שמור",
        ["editCancel"] = "ביטול",
        ["editSaved"] = "{0} נשמר.",
        ["fieldNone"] = "(ללא)",
        ["fieldPersonHint"] = "בחר או הקלד שם; ריק פירושו אף אחד",
        ["fieldTagsHint"] = "מופרדות ברווחים",
        ["fieldSecretHint"] = "ללא שינוי",
        ["fieldRequired"] = "{0}: השדה אינו יכול להיות ריק.",
        ["fieldNotNumber"] = "{0}: יש להזין מספר.",
        ["fieldNotDate"] = "{0}: יש להזין תאריך, בצורה 2026-12-31.",
        ["fieldKeptHint"] = "חלקים בצורה ⟦1: …⟧ הם עיצוב שתיבה זו אינה יכולה להציג, כגון אזכור, טבלה או תמונה. אם יישארו במקומם הם יישמרו כפי שהיו; מחיקת חלק כזה מסירה אותו.",
        ["fieldFixedHeading"] = "לקריאה בלבד כאן",
        ["rowOpen"] = "פתח ברשימה",
        ["rowOpenTip"] = "מציג את כל השדות מתחת לשורה. גם לחיצה כפולה על השורה או הקשה על Enter.",
        ["editDiscard"] = "קרא מחדש",
        ["editDiscardTip"] = "קורא את הפריט כפי שהוא עכשיו. שינויים שטרם נשמרו יאבדו.",
        ["workColReporter"] = "מדווח",
        ["pipeAnyone"] = "כולם",
        ["runOpen"] = "הפעל צינור…",
        ["runHeading"] = "הפעלת צינור",
        ["runThis"] = "הפעל צינור זה…",
        ["runStart"] = "הפעל",
        ["runRefresh"] = "קרא מחדש",
        ["runOpenTip"] = "מציג מה הריצה עשתה. גם לחיצה כפולה על השורה או הקשה על Enter.",
        ["runSteps"] = "שלבים",
        ["runStarted"] = "{0} הופעל, ריצה {1}.",
        ["runNoParameters"] = "לצינור זה אין פרמטרים.",
        ["runParametersUnread"] = "לא ניתן לקרוא את הפרמטרים, ולכן הוא ירוץ עם ברירות המחדל. {0}",
        ["runReadAgain"] = "הפרמטרים נקראו מחדש מענף זה. בדוק אותם ולחץ הפעל.",
        ["runBranchTip"] = "Enter קורא את הפרמטרים כפי שהם בענף זה.",
        ["runNeedsExecute"] = "להפעלת צינור דרוש אסימון עם הרשאת Build “Read & execute”.",
        ["factQueued"] = "נכנסה לתור",
        ["factStarted"] = "התחילה",
        ["factFinished"] = "הסתיימה",
        ["factReason"] = "סיבה",
        ["factCommit"] = "גרסה",
        ["factMessage"] = "הודעת commit",
        ["factPool"] = "מאגר סוכנים",
        ["factValues"] = "פרמטרים",

        ["editNeedsWrite"] = "אם הקריאה עובדת והשמירה לא, האסימון הוא לקריאה בלבד: לעריכה דרוש אסימון שמותר לו גם לכתוב פריטי עבודה.",
        ["workOpenInBrowser"] = "פתח בדפדפן",
        ["workOpenTip"] = "פתיחה בדפדפן.",

        ["workColTitle"] = "כותרת",
        ["workColId"] = "מזהה",
        ["workColType"] = "סוג",
        ["workColSprint"] = "ספרינט",
        ["workColState"] = "מצב",
        ["workColAssignedTo"] = "משויך ל",
        ["workColChanged"] = "שונה",

        ["scopeAssignedToMe"] = "משויך לי",
        ["scopeOpenedByMe"] = "נפתח על ידי",
        ["scopeEveryone"] = "של כולם",

        ["recencyAny"] = "בכל זמן",
        ["recency7"] = "7 הימים האחרונים",
        ["recency30"] = "30 הימים האחרונים",
        ["recency90"] = "90 הימים האחרונים",

        ["workStatusNotConnected"] = "לא מחובר. הוסף ארגון ואסימון בהגדרות.",
        ["workStatusJiraNotConfigured"] = "Jira אינו מוגדר. הוסף את האתר, את הדוא״ל שלך ואסימון API בהגדרות.",
        ["workStatusLoading"] = "טוען…",
        ["workStatusNone"] = "שום דבר אינו תואם את הסינון הזה.",
        ["workStatusCapped"] = "{0} ההתאמות הראשונות, החדשות תחילה.",
        ["workStatusOne"] = "פריט עבודה אחד.",
        ["workStatusMany"] = "{0} פריטי עבודה.",
        ["workStatusFailed"] = "לא ניתן לטעון את פריטי העבודה.",

        ["pipeRunsToFetch"] = "כמה ריצות להביא",
        ["pipePipeline"] = "צינור",
        ["pipeClearFilters"] = "נקה סינון",
        ["pipeOpenInBrowser"] = "פתח בדפדפן",

        ["pipeColOutcome"] = "תוצאה",
        ["pipeColPipeline"] = "צינור",
        ["pipeColRun"] = "ריצה",
        ["pipeColBranch"] = "ענף",
        ["pipeColTook"] = "משך",
        ["pipeColQueued"] = "נכנס לתור",
        ["pipeColFor"] = "עבור",

        ["outcomeSucceeded"] = "הצליח",
        ["outcomePartly"] = "הצליח חלקית",
        ["outcomeFailed"] = "נכשל",
        ["outcomeCanceled"] = "בוטל",
        ["outcomeRunning"] = "רץ",
        ["outcomeWaiting"] = "ממתין",
        ["outcomeUnknownStatus"] = "מצב “{0}”",
        ["outcomeUnknownResult"] = "תוצאה “{0}”",

        ["pipeStatusNotConnected"] = "הצינורות מגיעים מ-Azure DevOps. הוסף ארגון ואסימון בהגדרות.",
        ["pipeStatusLoading"] = "טוען…",
        ["pipeStatusNone"] = "אין ריצות תואמות.",
        ["pipeStatusSummary"] = "{0} ריצות · {1} באוויר · {2} נכשלו",
        ["pipeStatusFailed"] = "לא ניתן לטעון את הריצות.",

        ["pipeElapsedHours"] = "{0} ש׳ {1:00} ד׳",
        ["pipeElapsedMinutes"] = "{0} ד׳ {1:00} שנ׳",
        ["pipeElapsedSeconds"] = "{0} שנ׳",

        ["setThemeHeading"] = "ערכת צבעים",
        ["setThemeHint"] = "חלה מיד ונשמרת.",
        ["themeSystem"] = "כמו ב-Windows",
        ["themeLight"] = "בהיר",
        ["themeDark"] = "כהה",
        ["themeMidnight"] = "חצות",
        ["themeForest"] = "יער",
        ["themeSand"] = "חול",

        ["setSourceHeading"] = "מקור פריטי העבודה",
        ["setSourceHint"] = "הצינורות מגיעים תמיד מ-Azure DevOps, מפני של-Jira אין כאלה. השניים מוגדרים בנפרד, כך שקריאת נושאים מ-Jira בלי ארגון Azure כלל היא בסדר גמור — לשונית הצינורות פשוט תאמר שאין לה מה להציג.",
        ["setAzure"] = "Azure DevOps",
        ["setJira"] = "Jira",
        ["setServer"] = "שרת",
        ["setServerHint"] = "השאר https://dev.azure.com עבור Azure DevOps Services. עבור שרת מקומי, ציין את המארח והנתיב של האוסף, למשל https://tfs.example.local/tfs.",
        ["setOrganization"] = "ארגון או אוסף",
        ["setProject"] = "פרויקט",
        ["setPat"] = "אסימון גישה אישי",
        ["setTokenPlaceholder"] = "הדבק כאן את האסימון",
        ["setStored"] = "שמור:",
        ["setForgetIt"] = "שכח אותו",
        ["setPatHint"] = "צור אותו תחת User settings ← Personal access tokens, עם הרשאת קריאה ל-Work Items ול-Build. כדי לערוך פריטי עבודה מכאן, יש לתת ל-Work Items הרשאת Read & write.",
        ["setProjectsIn"] = "הפרויקטים בארגון הזה",
        ["setSite"] = "אתר",
        ["setYourEmail"] = "כתובת הדוא״ל שלך",
        ["setProjectKey"] = "מפתח הפרויקט",
        ["setApiToken"] = "אסימון API",
        ["setJiraHint"] = "צור אותו ב-id.atlassian.com תחת Security ← API tokens. ‏Jira מאמת את הצמד, ולכן האסימון עובד רק לצד כתובת הדוא״ל של החשבון שעבורו נוצר — ומשום כך הכתובת נדרשת כאן ונשמרת בקובץ ההגדרות ולא מוצפנת: חצי מצמד אינו סוד.",

        ["setJiraTokenKind"] = "סוג האסימון",
        ["setJiraTokenPlain"] = "אסימון API",
        ["setJiraTokenScoped"] = "אסימון API עם הרשאות",
        ["setJiraTokenKindHint"] = "אטלסיאן מנפיקה שני סוגים, והם פונים לכתובות שונות — ולכן זו אינה העדפה. אסימון רגיל נקרא מהאתר עצמו. אסימון עם הרשאות נדחה שם וחייב לעבור דרך שער של אטלסיאן, והתוכנה מוצאת אותו בכך שהיא שואלת את האתר מהו cloud id שלו — אין מה לחפש. בחירה שגויה כאן מולידה שגיאת 401 שמאשימה את האסימון כשהאסימון תקין לחלוטין.",
        ["setJiraScopesHint"] = "אסימון עם הרשאות נושא רק את מה שהוענק לו, ואי אפשר להוסיף לו הרשאות בדיעבד. התוכנה קוראת נושאים, את מצבי הפרויקט ואת המשתמש הנוכחי, ולכן דרושות לה הרשאות קריאה לאלה, ו-write:jira-work כדי לערוך נושא — הרשאה חסרה היא שגיאת 403 באותה קריאה בלבד.",
        ["setTestAndSave"] = "בדוק ושמור",
        ["setTestHint"] = "כל חיבור שמולא נבדק לפני שנשמר דבר. שמירה תחילה ובדיקה אחר כך הייתה מותירה את המחשב הזה מוגדר עם אישור שאינו עובד, וההפעלה הבאה הייתה נכשלת במקום פחות ברור מהדף הזה.",
        ["setTokensHint"] = "שני האסימונים מוצפנים באמצעות Windows DPAPI תחת החשבון שלך ונכתבים אל ‎%LOCALAPPDATA%\\Workbench. אף אחד מהם אינו נכנס לקובץ ההגדרות, אף אחד אינו נכתב ליומן, ולתוכנית הזו אין כל דרך להציג אותם שוב — רק את אורכם וארבעת התווים האחרונים.",
        ["setNoneStored"] = "לא שמור",

        ["setErrorNoTrackers"] = "מלא לפחות מערכת אחת.",
        ["setErrorNoAzureToken"] = "דרוש אסימון גישה אישי של Azure DevOps. צור אותו תחת User settings ← Personal access tokens, עם הרשאת קריאה ל-Work Items ול-Build.",
        ["setErrorAzureIncomplete"] = "מלא את הארגון, הפרויקט וכתובת השרת של Azure DevOps.",
        ["setErrorWrongProject"] = "התחברת ל-Azure DevOps בתור {0}, אבל “{1}” אינו פרויקט ב-{2}. בחר אחד מהרשימה שלהלן.",
        ["setErrorNoJiraToken"] = "דרוש אסימון API של Jira. צור אותו ב-id.atlassian.com תחת Security ← API tokens, והשתמש בו עם כתובת הדוא״ל של אותו חשבון.",
        ["setErrorJiraIncomplete"] = "מלא את אתר ה-Jira, את כתובת הדוא״ל שלך ואת מפתח הפרויקט.",
        ["setErrorWrongKey"] = "התחברת ל-Jira בתור {0}, אבל לפרויקט “{1}” אין סוגי נושאים הגלויים לחשבון הזה. בדוק את המפתח, שהוא הקידומת הקצרה שעל הנושאים עצמם, כמו FAB ב-FAB-412.",
        ["setConnectedTo"] = "מחובר אל {0}.",
        ["setAsAzure"] = "Azure DevOps בתור {0}",
        ["setAsJira"] = "Jira בתור {0}",
        ["setForgotten"] = "האסימון השמור של {0} נמחק מהמחשב הזה.",
    };

    /// <summary>
    /// Every key in one language exists in the other. Checked by a test rather than trusted,
    /// because a missing key is invisible until someone switches language and finds
    /// "set.error.wrongKey" written across a dialog.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> EnglishStrings => English;

    internal static IReadOnlyDictionary<string, string> HebrewStrings => Hebrew;
}
