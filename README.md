<img src="docs/icon.svg" width="96" height="96" alt="">

# Workbench

[![build](https://github.com/avialmog/workbench/actions/workflows/build.yml/badge.svg)](https://github.com/avialmog/workbench/actions/workflows/build.yml)

A desktop window onto your work: the items assigned to you, the pull requests waiting on your
review, the pipeline runs going past, and the state of the repositories on your own machine. Work
items come from **Azure DevOps or Jira**, whichever you pick; pull requests and pipelines come
from Azure DevOps, since Jira has neither; the local repositories come from running git.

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

![work items, dark, with one opened in place](docs/work-items-dark.png)

![pull requests, dark](docs/pull-requests-dark.png)

![a local repository, dark](docs/local-dark.png)

![pipeline runs, dark, with a failed run opened](docs/pipelines-dark.png)

The window follows the system between light and dark unless another theme is chosen; these four
are dark. The names, numbers and history in them are invented: the rows were put into the real
window by hand, and the repository is a throwaway one, so nothing anyone works on is in them.

![the connection page, light](docs/settings.png)

## What it does

**Work items.** Filters by whose they are (assigned to you, opened by you, everyone), whether
they are open, how recently they changed, their sprint, their state, their type, and a title search. Every filter changes
the query sent to the server rather than filtering a local copy, so the count under the list is
the project's count and not a page's. The query it sends is printed under the filters, because
when a list comes back empty the first useful question is what was actually asked.

**Sprint** offers every sprint, active ones first, then those to come, then the finished ones. In
Azure DevOps they are the project's whole iteration tree, and choosing one takes everything
*under* its path, so a release takes its sprints; a sprint is active when today falls within its
dates. In Jira they are the sprints of the project's scrum boards, asked for by number because two
boards can each have a "Sprint 12", with only the latest 20 finished ones offered. *Active* there
means what the board says: a sprint stays active until someone completes it, so a board where
nobody does can have many, and they still hold the work. **Active sprints** takes every one of them,
and is offered only when there is one.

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

Click an item's ID to open it in the tracker. The sprint of a
Jira issue is in a custom field whose id differs between sites, so it is found by its type; a site
that will not list its fields leaves that column empty.

**Editing.** Double-click a row, or press Enter, and it opens in place with all of its fields. Any
number of rows can be open at once, each with its own unsaved changes; a refresh leaves them alone,
and a dot marks what has not been saved. Only the fields you changed are sent. Nothing is saved if
someone else has changed the item since you opened it: Azure DevOps checks that itself, and for Jira
the item is read again just before writing.

The fields are the ones the tracker says can be edited. Kinds with no box here, such as a Jira team,
are shown but cannot be changed. In a Jira description, what a plain box cannot show appears as
`⟦1: @Dana⟧` and is put back untouched when you save. In Azure DevOps a description with formatting in it is
read-only here, because the formatting would be lost. Jira takes the status separately from the
other fields, so if only the first goes through, the message says so.

**New work item…** makes one. Choose a type and the form shows the fields the tracker asks for, with its
own defaults filled in; changing the type keeps what you have typed. A Jira sub-task needs its
parent's key, such as `FAB-412`. The request is never repeated on its own. The new item is put at
the top of the list even if the filters would not find it, until the next refresh.

**People.** The project's people are offered wherever one is chosen: the assignee and any other
person field, **Whose** beside the work items, and **Requested for** beside the pipelines. From Jira they are
everyone who can be assigned an issue in the project; from Azure DevOps, the members of the
project's teams. A name that is not in the list can still be typed into a field.

**A query of your own.** **Write a query…** opens the query the filters were sending, to change and
run as it stands: WIQL or JQL, whichever tracker is behind the list. The rows keep the order it
asks for. A mistake comes back in the server's own words. WIQL that returns links between items,
rather than items, is refused with an explanation, because the list has no way to show a tree.

Give it a name and **Save query** keeps it in the sidebar, to run with one click next time. Saving
under the same name replaces it. Saved queries are kept per tracker, as plain text in
`%LOCALAPPDATA%\Workbench\queries.json`.

**Pull requests.** Every pull request in the project, across all of its repositories, filterable
by whose they are — waiting for your review, opened by you, everyone's — by state, and by
repository. The tab carries a badge with the number waiting for *your* vote, which is the figure
worth keeping an eye on without switching to the tab.

Three things about that badge are decisions rather than details:

- Azure DevOps puts a pull request's **author in its own reviewers list**, with no vote. So
  "waiting for my vote" counts every pull request you opened yourself unless the author is
  excluded by id — and the badge then reads as a queue of other people's work when it is your own.
- A **draft** is not asking for anything yet, so it is not waiting for anybody.
- It is counted from the rows already loaded rather than by asking the server a second question.
  So with the scope set to everyone's pull requests it is the number among *those*, not a
  project-wide total. That is the honest reading of a badge computed from a list, and a second
  request on every refresh — with its own paging and its own way to fail — buys a number nobody
  asked for.

The filters are all `searchCriteria` on the one request, which is also why there is **no title
search and no "hide drafts"**: the API offers neither, and doing them to the rows after they
arrive would turn the count under the list from the project's count into a count of a page.

Identity is the part worth knowing about. Two of the three scopes ask about a person, and the API
identifies a person by id rather than by name — so the program asks `connectionData` who the
token belongs to and sends that id. If the server answers without one, the scope is **not sent**:
a request with the identity criterion silently dropped comes back with the whole project's pull
requests, which looks entirely plausible and is the wrong answer. The request as it goes on the
wire is printed under the filters, identity id included, because that id is the one part of it
nobody can check by eye — the API documents these criteria as taking "this identity" without
saying which of an identity's several ids it means.

One column folds several facts into one word, and the order is a priority rather than a set: a
pull request can be a draft with a conflict and two approvals at once. Closed states come first,
because nothing else matters about a completed pull request; then draft, because a draft's
conflicts are its author's business; then a rejection, a conflict, a request for changes, and
only then the count of approvals. The reviewers and their individual votes are in the tooltip.

**Pipelines.** The most recent runs, newest first, filterable by pipeline and by who they were
requested for: anyone, you, anyone in the project's teams, or anyone else the runs were for, such
as a schedule or a service account, since those are in no team. Each is sent to the server by
identity, so the count is the project's. Double-click
a run to open it in place: its version, its parameters, and every stage, job and step with the
errors it reported. The elapsed time of a
running build ticks without going back to the server — a run's duration is computable from its
start — and the tab itself carries a badge with the number of runs still in flight, which is the
one figure worth seeing without switching to the tab.

**Run a pipeline…** starts one. It offers the parameters its YAML file declares on the branch you
name, and the variables marked *Settable at queue time*, which is what a classic pipeline has. Only
the ones you change are sent, and the request is never repeated on its own: twice would be two runs.

**Local repositories.** The repositories on this machine: the branch you are on and how far it
has drifted from its upstream, what is staged, what is changed, what is untracked, the recent
history, and every branch — the ones here and the ones that are only on the server. From it you
can stage and unstage, commit, fetch, pull, push, and start, switch to, rename or delete a
branch. The tab carries a badge with the number of uncommitted paths.

Nothing here reimplements git. Every one of those is the git executable, run on this machine with
your config, your hooks and your credential helper, so nothing this tab shows can disagree with
what the same repository shows in a shell — and no token is involved, because nothing goes
through Azure DevOps. Which repositories it offers is a list you keep in Settings; a path is put
through `git rev-parse --show-toplevel` before it joins the list, so pointing at any folder inside
a repository adds the repository, and the same one cannot arrive twice under two spellings.

Four decisions are worth stating, because each one is a thing the tab deliberately will not do:

- **It does not discard anything.** It stages, commits, fetches, fast-forwards, pushes, and moves
  between branches. There is no reset, no discard, no force-push, no amend. Every one of those is
  either recoverable or refused.
- **Pull is `--ff-only`.** A plain pull on diverged history starts a merge or a rebase, and if
  that stops on a conflict the person is left mid-operation by a button they pressed to catch up.
  Fast-forward only either moves the branch or refuses and explains, and refusing is a state
  anyone can get out of.
- **The push asks first**, and the question names the branch, the destination and the number of
  commits — "push?" is a question nobody can answer. A branch with no upstream is pushed with
  `--set-upstream origin <branch>` rather than a bare `git push`, whose meaning depends on a
  `push.default` this program does not own.
- **Deleting a branch asks twice, and only when git does.** `git branch -d` refuses a branch whose
  commits are merged nowhere else; that refusal is the protection, so it is never bypassed by
  default. When it happens, git's own sentence stays on screen and a second, differently worded
  question offers the force — which is the one irreversible thing this program can be asked to do.

Branch names are not validated against a pattern written here. They go through
`git check-ref-format --branch`, because the rules are longer than they look — no `..`, no
trailing `.lock`, no control characters, and a handful more — and a pattern written from memory
would reject names git accepts.

Auto-refresh re-reads the pipeline runs and the pull requests on an interval. It deliberately
does not re-read work items, and the line between them is the cost of asking. A pull request list
is one request with the filtering done server-side, and a review queue that only updates when you
remember to press a button is a review queue you hear about late. A work item query is two round
trips plus a WIQL evaluation against a shared server, for rows that change on human time scales —
not something to do every thirty seconds unasked. The local repository is left out for a
different reason: reading it means starting processes on this machine, and a tab that runs git
every thirty seconds whether or not anyone is looking at it is a tab that fights your own shell
for the index lock.

**Searching and sorting a list.** The box above each list narrows the rows as you type, matching
every word against every column. Clicking a heading sorts by it, and clicking again reverses it.
Both work on the rows already loaded and ask the server nothing, which is the difference from the
filters in the sidebar: with the list capped at 400 items, a search here can miss an item that
**Title contains** would find.

## Themes

**Appearance** in Settings offers six themes: Follow the system, Light, Dark, Midnight, Forest and
Sand, and six accent colours. A choice applies at once and is remembered. The coloured themes are
small palettes laid over Light or Dark, in [`Themes.cs`](Workbench.App/Themes.cs), and bring
their own accent, so the accent choice applies to the other three; a test holds each to a readable
contrast. The settings file stores a theme by number, so a new one goes on the end of
`ThemeChoice`.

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
**Read** access to **Work Items**, to **Build** and to **Code**. Code is the one the pull requests
need: a token made before that tab existed will not carry it, and then that tab alone fails — in
Azure DevOps' own words, while everything else keeps working. Give Work Items **Read & write**
instead to create and edit items from here, and Build **Read & execute** to start pipelines;
nothing else writes. The list of people also needs **Project and Team: Read**. Fill in the
organization and project, paste the token, and press **Test and save**.

**For Jira**, create an API token at [id.atlassian.com](https://id.atlassian.com) under
**Security → API tokens**. Jira Cloud authenticates on the pair, so the token only works beside
the e-mail address of the account it was made for — which is why the address is asked for, and
why a token with the wrong address beside it gives a 401 that looks exactly like a wrong token.
The project key is the short prefix on the issues themselves: `FAB` in `FAB-412`. For the site you
can paste the address of any page in Jira Cloud; it is cut down to `https://you.atlassian.net`.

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
| `Workbench.Core` | Both tracker clients, the query builders, the models, the token store, the git runner. No UI. |
| `Workbench.Core.Tests` | 318 tests. No network and no token; the git ones build throwaway repositories in the temp folder. |
| `Workbench.App.Tests` | 71 tests over the two string tables and the XAML that reads them, the themes, editing, searching and sorting, the sprint and person filters, and the branch list's selection. |
| `Workbench.App` | The Avalonia window. |
| `Directory.Build.props` | The target framework and language version for all four, and why they are what they are. |

### On the tests

Most of them run the client's whole parse path against a stub transport, so the chunking, the
ordering, the field flattening and the error handling are all exercised for real. The git tests
are the exception and run the real thing: they build a repository in a new temporary folder,
commit to it, branch it and delete those branches, and throw it away afterwards. They touch no
repository anyone owns and run no command that reaches a network. That half cannot be stubbed and
be worth anything — the encoding of the pipes, the handling of a non-zero exit, whether a path
with a space or a Hebrew name survives the round trip, are exactly the things that work on one
machine and fail on the next. What they cannot prove is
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
- A flag Azure DevOps leaves **out** of a payload is not a flag set to false, and `isDraft` and
  `isRequired` are both left out rather than sent as false. Read the other way round, every pull
  request from a server that omits the field is a draft, and every reviewer is a required one.
- The pull request list arrives in **two shapes**. Every other list in this API is wrapped as
  `{"value": [...], "count": n}`, and the documentation for this one declares its 200 as a bare
  array while its own sample shows the envelope. Rather than bet on which half of the page is
  right, the client reads both — and the array half is the one no other resource would have
  covered.
- `git status --porcelain=v2` spends **two NUL-terminated fields on one file** when that file was
  renamed. Read as one, the original path becomes a phantom entry in the list — a file that does
  not exist, offered for staging — and consuming it without advancing past it makes the next
  rename disappear instead.
- `git restore --staged` **fails in a repository with no commits**: `--staged` restores the index
  from HEAD, and there is not one yet. It is the newer spelling and this was written with it
  first; plain `reset` given a path has no source to resolve and simply works. The test that runs
  real git is what said so — reading both manual pages did not.
- In JQL, the backslash in a search term has to be escaped **before** the quote, not after.
  Doing it the other way produces `\\"` for a trailing backslash, where the backslash's own
  escape then swallows the quote's. Nothing throws; the search just quietly matches the wrong
  thing.

```
dotnet test
```
