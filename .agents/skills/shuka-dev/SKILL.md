---
name: shuka-dev
description: Build, test, and modify the Shuka C#/.NET MAUI app for Android and Windows. Use for features, bug fixes, adapters, EPUB logic, or dotnet build and dotnet test. Do not use for other .NET projects.
---

# Shuka Development

Shuka is a C#/.NET novel downloader and translator with a shared core and two platform front ends.

## Layout

- `Shuka.Core` — platform-independent logic (`BookService`, `Translator`, `CheckpointService`, `HistoryService`, `ChapterRange`, `EpubPathHelpers`, adapters).
- `Shuka.Android` — .NET MAUI Android app (pages, services, `Platforms/Android`).
- `Shuka.Windows` — Windows TUI/CLI (`Playwright` for web fetch/translate, `LLamaSharp` for local LLM translation).
- `Shuka.Test` — xUnit tests.

Put testable, platform-independent logic in `Shuka.Core` and cover it in `Shuka.Test` rather than duplicating it in a platform project.

## Build and test

- Treat CLI output as the source of truth. IDE IntelliSense / C# Dev Kit can report false or stale diagnostics.
- Build from the repo root: `dotnet build Shuka.slnx`.
- Run the full test project: `dotnet test Shuka.Test/Shuka.Test.csproj`.
- To run one test class or method, filter it: `dotnet test Shuka.Test/Shuka.Test.csproj --filter "FullyQualifiedName~ChapterRangeTests"`.

## Testing and verification

Never claim a task is done without evidence. Every change must be built and tested, and any bug fix must be proven fixed.

- Build first to catch compile errors: `dotnet build Shuka.slnx`.
- Add or update an xUnit test in `Shuka.Test` for every behavior change. If the logic can't be reached from `Shuka.Test`, move the platform-independent part into `Shuka.Core` so it can be tested.
- For every bug fix, add a regression test that fails before the fix and passes after.
- After building, run the full test project — not only your new test — so nothing regresses.
- Report the exact commands you ran and their results (pass/fail counts). Never assert success from reading code alone.
- If a test cannot be written or run, say so explicitly and explain why instead of silently skipping verification.

README example-URL smoke tests
- README.md's "Supported Sites" table lists one example URL per site. `Shuka.Test/ReadmeExampleUrlsLiveTests.cs` covers all of them and must be kept in sync when the table changes.
- Routing is always checked offline (`ExampleUrl_RoutesToAnAdapter`). A site whose adapter is missing or mis-registered fails the normal `dotnet test` run.
- The real 1-chapter download (`ExampleUrl_DownloadsOneChapter`) is opt-in: it runs only when `SHUKA_LIVE_URL_TESTS=1`, so `dotnet test` stays offline and deterministic. Run it with:
  `$env:SHUKA_LIVE_URL_TESTS="1"; dotnet test Shuka.Test/Shuka.Test.csproj --filter "FullyQualifiedName~ReadmeExampleUrlsLiveTests"; Remove-Item Env:\SHUKA_LIVE_URL_TESTS`
  It calls the real `BookService` pipeline (HttpFetcher), builds a 1-chapter EPUB, and validates it with `EpubValidator`.
- Adapters with `RequiresCfBypass => true` (e.g. 69shuba, czbooks, shubaow, yamibo, uukanshu) cannot be fetched by `Shuka.Test` — the plain `HttpFetcher` has no bypass, so requests throw "Cloudflare blocked the request and no bypass is configured." Those cases no-op in the live download test and are instead asserted by `CfProtectedExampleUrl_RequiresBypass`, which verifies the adapter flags the site for the Windows Playwright / Android WebView bypass. Only the CLI/Android front ends supply the bypass.
- When a live run shows a plain-HTTP site failing with that Cloudflare message, the fix is to set `RequiresCfBypass => true` on the adapter (and its `IBrowsableAdapter` counterpart if present) — the site is now CF-fronted. Add the URL to the `CfProtectedExampleUrl_RequiresBypass` theory as the regression test.

## Conventions

Apply these when writing or modifying code in this repo.

Persistence and files
- Write persistent files (EPUBs, config, `downloads.json`, `web_recent_history.json`) to a `.tmp` path, then atomically move into place with `File.Move(..., overwrite: true)`.
- Serialize concurrent writes to shared files with a `SemaphoreSlim`.
- Defer deleting chapter checkpoints until the EPUB artifact has been saved successfully.

Concurrency
- Use `ConcurrentDictionary` for shared caches accessed from multiple threads.
- Snapshot UI-bound collections (`.ToList()`) on the main thread before enumerating them in background lookups.
- Scope WebView/Page callbacks (e.g. `OnUrlFetched`) to instance properties, never shared static delegates.
- Derive notification and pending-intent IDs from a stable identifier such as an item GUID. Never use `string.GetHashCode()` — it is not stable across runs.

Android
- Android 11+ writes to public folders must use a SAF tree URI with `DocumentsContract`; raw SD-card scanning additionally needs `MANAGE_EXTERNAL_STORAGE`.
- Never run synchronous external-storage I/O (scanning, ZIP opening, metadata extraction) on the UI thread.
- Long lists must use a virtualized `CollectionView`; batch updates via `ObservableCollectionEx<T>` with `Reset()`/`AddRange()`.
- Pages must unsubscribe from singleton service events in `OnDisappearing`.
- Clear static activity references (e.g. `MainActivity.Instance`) in `OnDestroy` behind an `if (Instance == this)` guard.
- Animation loops must include a `Parent != null` check so they stop when detached.
- Long-running background work needs a foreground service with a wake-lock.

Parsing
- Extract data from nested JSON with `JsonDocument`, not regex over literals. If regex is unavoidable, anchor it, use `RegexOptions.Compiled`, and set a match timeout.
