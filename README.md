# Workbench

A desktop window onto one Azure DevOps project: the work items assigned to you and the pipeline
runs going past, in two lists that refresh themselves.

Built with .NET 10 and [Avalonia](https://avaloniaui.net) — a native window, no browser engine
bundled, cross-platform except for the token store, which is Windows DPAPI.

![the connection page](docs/settings.png)

## What it does

**Work items.** Filters by whose they are (assigned to you, opened by you, everyone), whether
they are open, how recently they changed, their type, and a title search. Every filter changes
the WIQL query sent to the server rather than filtering a local copy, so the count under the list
is the project's count and not a page's. The query it sends is printed under the filters, because
when a list comes back empty the first useful question is what was actually asked.

**Pipelines.** The most recent runs, newest first, filterable by pipeline. The elapsed time of a
running build ticks without going back to the server — a run's duration is computable from its
start — and the tab itself carries a badge with the number of runs still in flight, which is the
one figure worth seeing without switching to the tab.

Auto-refresh re-reads the pipeline runs on an interval. It deliberately does not re-read work
items: those change on human time scales, and the query behind them is two round trips plus a
WIQL evaluation, which is not something to do to a shared server every thirty seconds unasked.

## Getting started

1. In Azure DevOps, go to **User settings → Personal access tokens** and create a token with
   **Read** access to **Work Items** and to **Build**. Nothing here writes, so read scopes are
   all it needs.
2. Run the app. It opens on **Settings** when nothing is configured.
3. Fill in the organization and project, paste the token, and press **Test and save**.

The connection is tested before it is saved. Saving first and testing afterwards would leave the
machine configured with a token that does not work, and the next start would then fail somewhere
less obvious than that page.

```
dotnet run --project Workbench.App
```

For an on-premises Azure DevOps Server, replace the server address with the collection's host and
path, such as `https://tfs.example.local/tfs`. The API version used, 7.1, is the newest that both
the hosted service and Server 2022 answer.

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

## Where the token lives

Encrypted with Windows DPAPI under your own account, in
`%LOCALAPPDATA%\Workbench\token.secret`. Bound to the account, so copying the file to another
machine yields nothing.

It is never written to the settings file beside it, never logged, and never sent anywhere but the
server you configured. There is no code path in the program that displays it again — the Settings
page can only report its length and last four characters, which is enough to tell two of your
tokens apart and far too little to use. **Forget the stored token** deletes it.

## Layout

| Project | What is in it |
| --- | --- |
| `Workbench.Core` | The Azure DevOps client, the query builder, the models, the token store. No UI. |
| `Workbench.Core.Tests` | 69 tests, no network and no token. |
| `Workbench.App` | The Avalonia window. |

### On the tests

They run the client's whole parse path against a stub transport, so the chunking, the ordering,
the field flattening and the error handling are all exercised for real. What they cannot prove is
that any particular server answers in exactly the shape they feed it: those payloads are written
from Microsoft's published schemas, not captured from a live organization. That is why the client
reports the server's own error text rather than replacing it with a message of its own — Azure
DevOps' errors are specific, and the first real connection is what settles the rest.

Two things the tests exist to hold down, both of which look like bugs and are not:

- `Uri.ToString()` returns the **unescaped** display form, while `AbsoluteUri` is what goes on the
  wire. A project name with a space reads as unescaped in the first and is correct in the second.
  Believing the first means escaping twice, and `%2520` is a 404 on every call.
- A rejected token does not reliably come back as a 401. Azure DevOps answers an unauthenticated
  browser-shaped request with 200 or 203 and the HTML of its sign-in page, so a client that checks
  only the status code gets as far as the JSON parser and reports an unexpected character at line
  1 — which tells you nothing about your expired token. The client checks the content type and
  says what actually happened.

```
dotnet test
```
