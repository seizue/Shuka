<div align="center">
<img src="https://github.com/user-attachments/assets/9163ff79-6f05-41aa-a52a-b296bf8ba088"
     width="140"
     height="140"
     alt="appicon" />

# Shuka
A cross-platform web novel downloader and machine translation (MTL) tool that converts Chinese web novels into English `.epub` for any e-reader. Available as a **PowerShell CLI for Windows** and an **Android app built with .NET MAUI.**

<p align="center">   
     
[![GitHub Downloads](https://img.shields.io/github/downloads/seizue/Shuka/total)](https://github.com/seizue/Shuka/releases)
[![GitHub Release](https://img.shields.io/github/v/tag/seizue/Shuka)](https://github.com/seizue/Shuka/releases)
[![GitHub License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
</div>


## Screenshot
  <img width="1366" alt="Shuka Screenshot"
       src="https://github.com/user-attachments/assets/9ad583cc-1875-4872-8ece-2311140860c4" />

## Features

- **Multiple translation engines** — free scrapers, BYOK (your own API key), or a fully offline local AI model; pick any engine and Shuka translates the novel straight into an `.epub`. See [Translation Engine](#translation-engine).
- **Automatic failover** — if an engine hits rate limits mid-download, Shuka silently switches to a backup so large novels never stall.
- **13+ novel sites** — paste a URL and Shuka handles the rest; resume interrupted downloads chapter-by-chapter.
- **Rebuild EPUB covers** — replace an existing `.epub`'s cover with an image from a URL, a local file, or Shuka's generated default, without re-downloading the novel.

## Supported Sites

See [Supported_Sites.md](Supported_Sites.md) for the full list of supported sites.


## Translation Engine

All translation flows through a shared pipeline in [`Shuka.Core`](Shuka.Core) behind the `ITextTranslator` interface, so Windows and Android behave identically.

- **BYOK** — bring your own API key (DeepL, Azure Translator, OpenAI/ChatGPT, Claude, Gemini) and Shuka uses it instead of the free scrapers. Keys are stored locally, encrypted at rest.
- **Local AI (Windows CLI)** — translate fully offline with on-device Qwen models via LLamaSharp. No API key needed.
- **Browser Translate (Windows CLI)** — Playwright-driven `translate.google.com`.

Whatever engine you pick, Shuka fails over automatically so downloads never stall.

> [!TIP]
>**Tip for Large Novels (300–1000+ Chapters):** The Android app is throttled by mobile network conditions and background processing limits. For novels with 400 or more chapters, the **Windows PowerShell CLI** is significantly faster — it runs uncapped in the background, uses Local AI as an unlimited fallback engine, and writes each chapter to disk as it completes so progress is never lost on interruption.

> [!NOTE]
> **Note on Rate Limits (200+ Chapters):** Free translation providers enforce request quotas. Shuka paces downloads gently and saves progress chapter-by-chapter so a rate limit never loses work.

## Building from source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```bash
dotnet build -c Release
```

**Windows installer** — publish first then compile with [Inno Setup](https://jrsoftware.org/isinfo.php):

```bash
dotnet publish Shuka.Windows/Shuka.Windows.csproj -c Release -r win-x64 --self-contained true -o Shuka.Windows/bin/publish
Shuka.Windows/bin/publish/Shuka.exe playwright install chromium
ISCC.exe Shuka.Windows/installer.iss
```

**Android APK:**

```bash
dotnet publish Shuka.Android/Shuka.Android.csproj -f net10.0-android -c Release
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

Thanks for your interest in contributing! 
This project follows the [Code of Conduct](CODE_OF_CONDUCT.md) — by participating, you agree to uphold it.

## License

See [LICENSE](LICENSE).

