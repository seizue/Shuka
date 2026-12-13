# Contributing to Shuka

Thanks for your interest in contributing! This document covers the basics for getting set up, building, testing, and making changes.

## Code of Conduct

This project follows the [Code of Conduct](CODE_OF_CONDUCT.md). By participating, you agree to uphold it.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [.NET MAUI workload](https://learn.microsoft.com/dotnet/maui/get-started/installation) (`dotnet workload restore`)
- For Android builds: Android SDK / Android Studio
- For the Windows installer: [Inno Setup](https://jrsoftware.org/isinfo.php)

## Project layout

```
Shuka.slnx              Solution file
Shuka.Core/             Shared library — models, services, site adapters, translation engines
Shuka.Test/             xUnit test suite (targets net10.0, references Shuka.Core)
Shuka.Windows/          Windows app — console UI (`download-epub.bat`)
Shuka.Android/          Android app — .NET MAUI
```

All platform-agnostic logic lives in `Shuka.Core`. Both apps are thin shells over it — put shared code there.

## Building

```bash
dotnet workload restore
dotnet build -c Release
```

To build/test a single project:

```bash
dotnet build Shuka.Core/Shuka.Core.csproj -c Release
dotnet build Shuka.Windows/Shuka.Windows.csproj -c Release
dotnet build Shuka.Android/Shuka.Android.csproj -c Release
```

## Testing

Tests live in `Shuka.Test` and use [xUnit](https://xunit.net). They run on plain `net10.0` — no emulator or device needed.

```bash
dotnet test Shuka.Test/Shuka.Test.csproj -c Release
```

Please add or update tests when you change `Shuka.Core` behavior. CI runs `dotnet test` on every push and PR.

## Making changes

1. Fork the repo and create a branch from `main`.
2. Keep changes focused — one logical change per PR.
3. Follow the existing code style (C# file-scoped namespaces, nullable reference types enabled, compact formatting).
4. Run `dotnet test` before submitting.
5. Open a PR against `main` with a clear description of what changed and why.

### Commit messages

We use [Conventional Commits](https://www.conventionalcommits.org). Scopes match the project layout:

```
feat(core): add support for foo.site adapter
fix(android): retry Cloudflare challenges once before prompting
test(core): cover checkpoint recovery on interrupted downloads
docs(readme): clarify BYOK setup steps
```

Common scopes: `core`, `android`, `windows`, `test`, `ci`, `docs`.

## Adding a new site adapter

Shuka discovers novels by routing URLs through `ISiteAdapter` implementations in `Shuka.Core/Adapters/`. See the [README](README.md#adding-a-new-site) for a step-by-step guide covering:

- **Download adapter** — implement `ISiteAdapter` and register it in `BookService.Adapters`.
- **Browse adapter (optional)** — implement `IBrowsableAdapter` and register it in `DiscoverService.Sources` for Android Discover tab support.

Site adapters parse third-party HTML that can change without notice — prefer defensive parsing, and add a test or manual verification for your target site.

## Reporting bugs

Open an issue with:

- Steps to reproduce
- The book URL (if site-specific)
- Platform and version (Windows CLI / Android app)
- Relevant logs — the Android app shows download logs; the Windows CLI writes to the console

For site breakage, note which URL failed and what the page currently returns.

## Translation & scraping notes

Shuka scrapes free novel sites and falls back between translation engines. Please don't:

- Add code that hammers a site or provider with unthrottled requests — reuse the existing pacing/backoff helpers.
- Add new anti-bot circumvention (CAPTCHA solving, fingerprint spoofing, proxy rotation, signed-request forgery). The existing Cloudflare challenge handling exists so supported sites keep working — if a site newly blocks us, report it rather than working around it. Changes to bypass behavior need maintainer sign-off first.
- Hardcode API keys or credentials. BYOK keys are user-supplied and stored locally — keep them that way.

## License

By contributing, you agree that your contributions are licensed under the project's [MIT License](LICENSE).
