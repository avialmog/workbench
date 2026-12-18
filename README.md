# Workbench

[![build](https://github.com/avialmog/workbench/actions/workflows/build.yml/badge.svg)](https://github.com/avialmog/workbench/actions/workflows/build.yml)

A desktop window onto your work: the items assigned to you and the pipeline runs going past, in
two lists that refresh themselves. Work items come from **Azure DevOps or Jira**, whichever you
pick; pipelines come from Azure DevOps, since Jira has none.

Built with .NET 8 and [Avalonia](https://avaloniaui.net) — a native window, no browser engine
bundled, cross-platform except for the token store, which is Windows DPAPI.

> **On the target framework.** This targets **net8.0**, which left Microsoft's support on
> 10 November 2026 and gets no further security patches. It is pinned there deliberately. What
> makes it defensible is that the shipped artifact is self-contained: `Workbench.exe` carries its
> own runtime, so no machine needs .NET installed and the runtime that ships is the one this
> repository pins rather than whatever a user happens to have. Both the framework and the
> language version live in [`Directory.Build.props`](Directory.Build.props), with the reasoning;
> moving back to `net10.0` is a one-line change there.
>
> One consequence worth knowing before you edit a view model: `LangVersion` is `preview`, not a
> number. `[ObservableProperty]` on a partial property is C# 13, and CommunityToolkit.Mvvm's
> generator gates that support on the language being *preview* rather than on a version — with
> `13.0` the code parses and the generator then emits nothing, so every property fails CS9248.
> The props file spells this out and names the way off it.

![work items, dark](docs/work-items-dark.png)

![pipeline runs, dark](docs/pipelines-dark.png)

The window follows the system between light and dark; those two are dark. The names and numbers
in them are invented — the screenshots were taken against a local stub server rather than a real
organization, so nothing anyone works on is in them.

![the connection page](docs/settings.png)

## What it does

**Work items.** Filters by whose they are (assigned to you, opened by you, everyone), whether
they are open, how recently they changed, their type, and a title search. Every filter changes
the query sent to the server rather than filtering a local copy, so the count under the list is
the project's count and not a page's. The query it sends is printed under the filters, because
when a list comes back empty the first useful question is what was actually asked.

The same filters drive both trackers: one `WorkItemQuery`, rendered as WIQL for Azure DevOps and
as JQL for Jira. The two renderings are not as similar as they look, and the differences are
where the bugs live:

| | Azure DevOps | Jira |
| --- | --- | --- |
| Escaping a quote | doubled: `'won''t'` | backslash: `"won\"t"` |
| "Still open" | by state name — `NOT IN ('Closed', 'Done', 'Removed', 'Resolved')` | by status *category* — `statusCategory != Done` |
| Who am I | `@me` | `currentUser()` |
| Recency | `@today - 14` | `updated >= -14d` |
| Round trips | two: WIQL returns ids, then a batch call fetches fields | one: the search returns the issues |
| Paging | ids in chunks of 200 | an opaque `nextPageToken` |

The status category is the one worth dwelling on. Any Jira project can rename any status it has,
so matching on the name "Done" proves nothing — but every status sits in one of three fixed
categories, and the API says which. A project whose finished state is called "Shipped" is read
correctly, and no list of names could manage it. Azure DevOps has to be asked the other way round
because its API will not tell you which states are terminal, which is why those four names are
written out — and why a custom process with a fifth terminal state will show those items as open,
erring towards showing too much rather than hiding something.

**Pipelines.** The most recent runs, newest first, filterable by pipeline. The elapsed time of a
running build ticks without going back to the server — a run's duration is computable from its
start — and the tab itself carries a badge with the number of runs still in flight, which is the
one figure worth seeing without switching to the tab.

Auto-refresh re-reads the pipeline runs on an interval. It deliberately does not re-read work
items: those change on human time scales, and the query behind them is two round trips plus a
WIQL evaluation, which is not something to do to a shared server every thirty seconds unasked.

## Hebrew

The window speaks English or Hebrew, switched by the button in the top-left corner without a
restart. Switching also flips the whole window to right-to-left, because a Hebrew interface laid
out left-to-right is worse than an English one.

What is **not** translated is as deliberate as what is. Proper names stay in Latin script — Azure
DevOps, Jira, WIQL, JQL, DPAPI, URLs, and the work-item states and types the server sends back.
Translating a name is how someone loses the ability to find it in the tracker's own interface, or
to search the web for an error. What is translated is everything this program says in its own
voice.

Two things went wrong on the way here, both worth knowing if you touch this code:

- `Localization.Strings` is built in a **static constructor**, not a field initializer. Static
  field initializers run in the order they are written, and the dictionaries are written below the
  property — so `= new(English)` captured a null dictionary. Every lookup then threw inside the
  value converter, Avalonia swallowed it into a binding error, and the window came up with every
  label blank and no exception anywhere.
- Replacing a `ComboBox`'s `ItemsSource` **resets its selection to −1**, and the reset is written
  back through the binding. Re-reading the interval list in the new language therefore emptied the
  box and left the next array lookup out of range. Each such index is saved and clamped back across
  the switch.

A third was subtler. Dates reach the window through a binding's `StringFormat`, and a binding
formats with `CultureInfo.CurrentCulture` — so on a machine set to Hebrew the English window
printed English words and Hebrew month names in the same row. The culture now moves with the
language, and everything that goes on the wire asks for `InvariantCulture` explicitly.

All three are held down by tests: every English key has a Hebrew one, no key is left untranslated
except the three that are names on purpose, the `{0}` placeholders match between the two
languages, every `{app:Tr key}` written in the XAML actually exists, and switching the language
moves the culture with it.

## Getting started

Run the app. It opens on **Settings** when nothing is configured.

**For Azure DevOps**, go to **User settings → Personal access tokens** and create a token with
**Read** access to **Work Items** and to **Build**. Nothing here writes, so read scopes are all it
needs. Fill in the organization and project, paste the token, and press **Test and save**.

**For Jira**, create an API token at [id.atlassian.com](https://id.atlassian.com) under
**Security → API tokens**. Jira Cloud authenticates on the pair, so the token only works beside
the e-mail address of the account it was made for — which is why the address is asked for, and
why a token with the wrong address beside it gives a 401 that looks exactly like a wrong token.
The project key is the short prefix on the issues themselves: `FAB` in `FAB-412`.

Atlassian issues **two kinds of API token**, and the settings page asks which one you have
because the difference is an address rather than a permission:

| | API token | API token with scopes |
| --- | --- | --- |
| Made with | **Create API token** | **Create API token with scopes** |
| Calls go to | the site itself, `https://you.atlassian.net/rest/api/3/` | Atlassian's gateway, `https://api.atlassian.com/ex/jira/{cloudId}/rest/api/3/` |
| Carries | the account's own permissions | only the scopes granted, and they cannot be added later |
| Service accounts | cannot create one | this is the only kind they can create |

A scoped token is **refused outright on the site's own domain**, and the refusal is a 401 — which
reads exactly like a mistyped token. That one fact is the reason this is a visible setting rather
than something guessed at: both tokens are opaque strings and nothing about them says which is
which. Pick the wrong one and the error blames your credential when your credential is fine.

Nothing extra has to be looked up for the scoped kind. The gateway is addressed by a *cloud id*,
which the program reads from `https://you.atlassian.net/_edge/tenant_info` on the first call and
reuses thereafter — that endpoint needs no credential and answers a plain browser. The cloud id
is deliberately not written to the settings file, since it is derived and a stale copy is worse
than a lookup.

The browser address stays on the site for both kinds. The gateway is for the API only; sending a
person there opens a page that does not exist, so **Open in browser** does not follow the API
root.

You can configure both. Pipelines will use the Azure DevOps connection whichever tracker the work
items come from.

The connection is tested before it is saved. Saving first and testing afterwards would leave the
machine configured with a token that does not work, and the next start would then fail somewhere
less obvious than that page.

```
dotnet run --project Workbench.App
```

For an on-premises Azure DevOps Server, replace the server address with the collection's host and
path, such as `https://tfs.example.local/tfs`.

### On the API version

Calls go out at API version **7.1** — but that is not the whole story, and the sentence that used
to stand here ("the newest that both the hosted service and Server 2022 answer") was the
assumption that failed. The `-preview` flag belongs to each individual *resource*, not to the API
as a whole. A server can answer most of 7.1 plainly and still hold one resource back:

```
400: The requested version "7.1" of the resource is under preview. The -preview flag must
be supplied in the api-version for such requests. For example: "7.1-preview"
```

Because the first call the program makes is `connectionData`, one such resource was enough for
nothing to work at all. The client now sends at the released version and, on that one refusal —
recognised by the server's own wording — asks again for the same resource with `7.1-preview`,
then remembers it so later calls go straight there. Per resource rather than per connection,
because a preview version can itself be refused once its resource has reached general
availability.

There is nothing to configure and no version to choose: the client adapts to whatever the
organization or server in front of it will serve. Two things it does **not** do. It will not
retry anything else — one 400, matched on the server's own wording, one repeat — because
re-sending a request that failed for any other reason cannot mend it. And it cannot help a server
too old for 7.1 at any suffix, which announces itself with an *out of range* error rather than
this one; [Microsoft's version table](https://learn.microsoft.com/en-us/azure/devops/integrate/concepts/rest-api-versioning?view=azure-devops)
lists Server 2022 as topping out at 7.0, and moving `ApiVersion` in
[`Connection.cs`](Workbench.Core/Connection.cs) to `7.0` is the change such a server needs.

Azure DevOps errors end with the resource they came from, as in `(asking for connectionData)`.
"The requested version of the resource is under preview" is the same sentence whichever resource
refused, so without the name a report of one cannot be traced back to the call that caused it —
which is exactly how this bug arrived.

## One executable

```
dotnet publish Workbench.App -p:PublishProfile=SingleFile
```

leaves a single self-contained `artifacts/single-file/Workbench.exe`, about 63 MB, that runs on a
Windows machine with no .NET installed. Copy it anywhere and double-click it; it keeps its
settings in `%LOCALAPPDATA%\Workbench` rather than beside itself, so it leaves nothing behind in
the folder you put it in.

Three decisions behind that number are worth knowing before anyone tries to improve it:

- **Self-contained, not framework-dependent.** The framework-dependent build is a 5 MB
  executable that refuses to start without a matching .NET runtime, which defeats the point of
  asking for one file.
- **Not trimmed.** Avalonia finds each view from its view model by name through `Type.GetType` —
  `ViewLocator` carries a `RequiresUnreferencedCode` attribute saying exactly that — so a trimmer
  removes the views it cannot see. Publishing still succeeds; the window then comes up reading
  "Not Found: Workbench.App.Views.WorkItemsView" where the list should be, and only when someone
  clicks the tab.
- **The native `.pdb` files are dropped explicitly.** SkiaSharp and HarfBuzz ship debug symbols
  for their native libraries as package content, so no `DebugType` or `DebugSymbols` setting
  touches them; they arrive as 105 MB of loose files beside a 63 MB application. The csproj
  removes them from `ResolvedFileToPublish`, which is the one point late enough to work.

The assembly is named `Workbench` while the project is `Workbench.App`, so the file is
`Workbench.exe`. An assembly name is also the authority in an `avares://` URI, which is why
`App.axaml` includes its stylesheet from `avares://Workbench/Styles.axaml`. Renaming one without
the other compiles cleanly and throws on startup.

## Where the tokens live

Encrypted with Windows DPAPI under your own account, one file per tracker, in
`%LOCALAPPDATA%\Workbench\`. Bound to the account, so copying a file to another machine yields
nothing.

Neither is written to the settings file beside them, neither is logged, and neither is sent
anywhere but the server you configured. There is no code path in the program that displays either
again — the Settings page can only report a token's length and last four characters, which is
enough to tell two of your tokens apart and far too little to use. **forget it** deletes one.

The settings file itself is plain JSON and holds the organization, the project, the Jira site and
key — and the Jira account's e-mail address, which is half of that tracker's credential and a
personal detail besides. It is configuration rather than a secret, but it is not something to
paste into a bug report unread.

## Layout

| Project | What is in it |
| --- | --- |
| `Workbench.Core` | Both tracker clients, the query builder, the models, the token store. No UI. |
| `Workbench.Core.Tests` | 121 tests, no network and no token. |
| `Workbench.App.Tests` | 8 tests over the two string tables and the XAML that reads them. |
| `Workbench.App` | The Avalonia window. |
| `Directory.Build.props` | The target framework and language version for all four, and why they are what they are. |

### On the tests

They run the client's whole parse path against a stub transport, so the chunking, the ordering,
the field flattening and the error handling are all exercised for real. What they cannot prove is
that any particular server answers in exactly the shape they feed it: those payloads are written
from Microsoft's published schemas, not captured from a live organization. That is why the client
reports the server's own error text rather than replacing it with a message of its own — Azure
DevOps' errors are specific, and the first real connection is what settles the rest.

Three things the tests exist to hold down, all of which look like bugs and are not:

- `Uri.ToString()` returns the **unescaped** display form, while `AbsoluteUri` is what goes on the
  wire. A project name with a space reads as unescaped in the first and is correct in the second.
  Believing the first means escaping twice, and `%2520` is a 404 on every call.
- A rejected token does not reliably come back as a 401. Azure DevOps answers an unauthenticated
  browser-shaped request with 200 or 203 and the HTML of its sign-in page, so a client that checks
  only the status code gets as far as the JSON parser and reports an unexpected character at line
  1 — which tells you nothing about your expired token. The client checks the content type and
  says what actually happened.
- In JQL, the backslash in a search term has to be escaped **before** the quote, not after.
  Doing it the other way produces `\\"` for a trailing backslash, where the backslash's own
  escape then swallows the quote's. Nothing throws; the search just quietly matches the wrong
  thing.

```
dotnet test
```
