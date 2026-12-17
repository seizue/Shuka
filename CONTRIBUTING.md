# Contributing to Shuka

Thanks for your interest in contributing! This document covers the basics for getting set up, building, testing, and making changes to Shuka.

## Code of Conduct

This project follows the [Code of Conduct](CODE_OF_CONDUCT.md). By participating, you agree to uphold it.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [.NET MAUI workload](https://learn.microsoft.com/dotnet/maui/get-started/installation) (`dotnet workload restore`)
- For Android builds: Android SDK / Android Studio
- For the Windows installer: [Inno Setup](https://jrsoftware.org/isinfo.php)

## Project Layout

```text
Shuka.slnx              Solution file
Shuka.Core/             Shared library — models, services, site adapters, translation engines
Shuka.Test/             xUnit test suite (targets net10.0, references Shuka.Core)
Shuka.Windows/          Windows app — console UI (download-epub.bat)
Shuka.Android/          Android app — .NET MAUI
```

All platform-independent logic belongs in `Shuka.Core`. Both platform applications are thin shells over the shared library. Avoid duplicating shared functionality across platform projects.

## Building

Restore workloads and build the solution from the repository root:

```bash
dotnet workload restore
dotnet build Shuka.slnx
```

For a Release build:

```bash
dotnet build Shuka.slnx -c Release
```

To build individual projects:

```bash
dotnet build Shuka.Core/Shuka.Core.csproj -c Release
dotnet build Shuka.Windows/Shuka.Windows.csproj -c Release
dotnet build Shuka.Android/Shuka.Android.csproj -c Release
```

## Testing

Tests live in `Shuka.Test` and use [xUnit](https://xunit.net). The test project targets plain `net10.0`, so most tests run without an Android emulator or physical device.

Run the complete test suite:

```bash
dotnet test Shuka.Test/Shuka.Test.csproj
```

For a Release test run:

```bash
dotnet test Shuka.Test/Shuka.Test.csproj -c Release
```

To run a specific test class:

```bash
dotnet test Shuka.Test/Shuka.Test.csproj --filter "FullyQualifiedName~ChapterRangeTests"
```

### Testing guidelines

- Add or update tests whenever you change `Shuka.Core` behavior.
- Bug fixes should include regression tests that reproduce the original problem.
- Run the complete test suite after making changes to catch regressions.
- Keep tests deterministic and independent of external websites whenever possible.
- If a behavior cannot be tested, explain why and document any manual verification performed.

### README example URL tests

The supported-site examples in `README.md` are covered by `Shuka.Test/ReadmeExampleUrlsLiveTests.cs`.

- Keep the test URLs synchronized with the README's Supported Sites table.
- URL-to-adapter routing tests run offline as part of the normal test suite.
- Actual download tests are opt-in because they access external websites.

To run the live download tests in PowerShell:

```powershell
$env:SHUKA_LIVE_URL_TESTS="1"
dotnet test Shuka.Test/Shuka.Test.csproj --filter "FullyQualifiedName~ReadmeExampleUrlsLiveTests"
Remove-Item Env:\SHUKA_LIVE_URL_TESTS
```

Please be aware that third-party websites may become unavailable, change their HTML, or introduce anti-bot protection.

## Making Changes

1. Fork the repository and create a branch from `main`.
2. Keep changes focused — one logical change per pull request.
3. Follow the existing code style (C# file-scoped namespaces, nullable reference types enabled, compact formatting).
4. Put shared, platform-independent functionality in `Shuka.Core`.
5. Add or update tests for behavioral changes.
6. Build and test your changes before submitting.
7. Open a pull request against `main` with a clear description of what changed and why.

### Commit Messages

We use [Conventional Commits](https://www.conventionalcommits.org). Scopes should match the project layout.

Examples:

```text
feat(core): add support for foo.site adapter
fix(android): retry Cloudflare challenges once before prompting
test(core): cover checkpoint recovery on interrupted downloads
docs(readme): clarify BYOK setup steps
```

Common scopes: `core`, `android`, `windows`, `test`, `ci`, `docs`.

## Adding a New Site Adapter

Shuka discovers novels by routing URLs through `ISiteAdapter` implementations in `Shuka.Core/Adapters/`.

See the [README](README.md#adding-a-new-site) for a step-by-step guide covering:

- **Download adapter** — Implement `ISiteAdapter` and register it in `BookService.Adapters`.
- **Browse adapter (optional)** — Implement `IBrowsableAdapter` and register it in `DiscoverService.Sources` for Android Discover tab support.

Site adapters parse third-party HTML that can change without notice. Prefer defensive parsing and add tests or manual verification for your target site.

## AI-Assisted Development

Shuka includes a development skill for AI coding agents:

[`.agents/skills/shuka-dev/SKILL.md`](.agents/skills/shuka-dev/SKILL.md)

This skill provides additional project-specific instructions covering:

- Project architecture and code organization.
- Build and test commands.
- Testing and verification requirements.
- Coding conventions and implementation guidelines.
- Platform-specific considerations for Android and Windows.

Contributors using AI coding agents are encouraged to use this skill to help maintain consistency with the project's architecture and development practices.

The skill supplements this contributing guide and does not replace the project's testing, review, or contribution requirements.

## Reporting Bugs

Open an issue with the following information:

- Steps to reproduce.
- The book URL (if site-specific).
- Platform and version (Windows CLI / Android app).
- Relevant logs — the Android app shows download logs; the Windows CLI writes to the console.

For site breakage, include the URL that failed and describe what the page currently returns.

## Translation & Scraping Notes

Shuka scrapes free novel sites and falls back between translation engines.

Please don't:

- Add code that hammers a site or provider with unthrottled requests. Reuse the existing pacing and backoff helpers.
- Hardcode API keys or credentials. BYOK keys are user-supplied and stored locally — keep them that way.

Changes that extend anti-bot / Cloudflare bypass behavior are welcome but reviewed case-by-case. These implementations add ongoing maintenance overhead as websites change their defenses, so explain the approach and limitations in your pull request.

## License

By contributing, you agree that your contributions are licensed under the project's [MIT License](LICENSE).
