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
       src=<img width="1366" height="736" alt="Shuka" src="https://github.com/user-attachments/assets/9ad583cc-1875-4872-8ece-2311140860c4" />

## Features

- **Multiple translation engines** — free scrapers, BYOK (your own API key), or a fully offline local AI model. See [Translation Engine](#translation-engine).
- **Automatic failover** — if an engine hits rate limits mid-download, Shuka silently switches to a backup so large novels never stall.
- **13+ novel sites** — paste a URL and Shuka handles the rest; resume interrupted downloads chapter-by-chapter.

## Supported Sites

These are the sources currently supported by Shuka.

| Site | Example URL |
|------|------------|
| [52shuku.net](https://www.52shuku.net) | `https://www.52shuku.net/bl/09_b/bkd7d.html` |
| [69shuba.com](https://www.69shuba.com/) | `https://www.69shuba.com/book/90417.htm` |
| [biquge.tw](https://www.biquge.tw/) | `https://www.biquge.tw/book/9002.html` |
| [czbooks.net](https://czbooks.net) | `https://czbooks.net/n/clgajm` |
| [danmei.com](https://m.danmei.com) | `https://m.danmei.com/book/3000001002` |
| [dmxs.org](https://www.dmxs.org) | `https://www.dmxs.org/gdjk/22982.html` |
| [ishuku.net](https://ishuku.net) | `https://ishuku.net/books/jE2atSUSMoWh` |
| [jpxs123.com](https://jpxs123.com) | `https://jpxs123.com/cyjk/11624.html` |
| [m.fushuw.org](https://m.fushuw.org) | `https://m.fushuw.org/xiandaidushi/32144.html` |
| [quanben.io](https://www.quanben.io) | `https://www.quanben.io/n/aoshidanshen/list.html` |
| [shubaow.net](https://www.shubaow.net/) | `https://www.shubaow.net/book/1669.html` |
| [sto9.com](https://sto9.com) | `https://sto9.com/book/12058.html` |
| [uukanshu.cc](https://uukanshu.cc) | `https://uukanshu.cc/book/27853/` |
| [xbanxia.cc](https://www.xbanxia.cc/) | `https://www.xbanxia.cc/books/108684.html` |
| [yamibo.com](https://www.yamibo.com/novel/list) | `https://www.yamibo.com/novel/267137` |
| [Zhenhun Xiaoshuo](https://www.zhenhunxiaoshuo.com/) | `https://www.zhenhunxiaoshuo.com/linshilanggu/` |

> [!TIP]
>**Tip for Large Novels (400–1000+ Chapters):** The Android app is throttled by mobile network conditions and background processing limits. For novels with 400 or more chapters, the **Windows PowerShell CLI** is significantly faster — it runs uncapped in the background, uses Local AI as an unlimited fallback engine, and writes each chapter to disk as it completes so progress is never lost on interruption. 

> [!NOTE]
> **Note on Rate Limits (200+ Chapters):** Free translation providers enforce request quotas. Shuka paces downloads gently and saves progress chapter-by-chapter so a rate limit never loses work.



## Translation Engine

All translation flows through a shared pipeline in [`Shuka.Core`](Shuka.Core) behind the `ITextTranslator` interface, so Windows and Android behave identically.

- **BYOK** — bring your own API key (DeepL, Azure Translator, OpenAI/ChatGPT, Claude, Gemini) and Shuka uses it instead of the free scrapers. Keys are stored locally, encrypted at rest.
- **Local AI (Windows CLI)** — translate fully offline with on-device Qwen models via LLamaSharp. No API key needed.
- **Browser Translate (Windows CLI)** — Playwright-driven `translate.google.com`.

Whatever engine you pick, Shuka fails over automatically so downloads never stall.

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

## Adding a new site
<details>
<summary>Show instructions for adding a new site adapter</summary>

### 1. Download adapter (required)

Implement [`ISiteAdapter`](Shuka.Core/Models.cs) in `Shuka.Core/Adapters/` and register it in [`BookService.Adapters`](Shuka.Core/BookService.cs):

```csharp
// Shuka.Core/Adapters/MySiteAdapter.cs
public class MySiteAdapter : ISiteAdapter
{
    public string SiteName => "mysite.com";

    // Return true if the URL belongs to this site
    public bool Matches(string url) =>
        url.Contains("mysite.com", StringComparison.OrdinalIgnoreCase);

    // Normalize an arbitrary page URL to the novel's index/chapter-list URL
    public string NormalizeUrl(string url) => /* strip chapter suffix, etc. */;

    // Parse the index page HTML — return title, author, cover URL, and ordered chapter list
    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        // IndexInfo(title, author, List<ChapterRef>, coverUrl, coverHintUrl?)
        // ChapterRef(url, displayTitle)
        var chapters = new List<ChapterRef> { new("https://mysite.com/ch1", "Chapter 1") };
        return new IndexInfo("Title", "Author", chapters, coverUrl: null);
    }

    // Extract paragraph text from a chapter page
    public List<string> ExtractChapterText(string html) => /* return one string per paragraph */;

    // Set to true if the site needs a headless browser (Windows) or hidden WebView (Android)
    public bool RequiresCfBypass => false;

    // Optional: stop at the first locked/empty chapter instead of waiting for 3 in a row
    public bool StopOnFirstLockedChapter => false;
}
```

Then register it in the [`Adapters`](Shuka.Core/BookService.cs#L16) array:

```csharp
// Shuka.Core/BookService.cs
public static readonly ISiteAdapter[] Adapters =
    [new ShukuAdapter(), new CzBooksAdapter(), new DmxsAdapter(), new ShubaAdapter(),
     new QuanbenAdapter(), new SituuAdapter(), new YamiboAdapter(), new ZhenhunAdapter(),
     new NoveldexAdapter(), new ShubaowAdapter(),
     new MySiteAdapter()]; // ← add here
```

That's all for downloads — `BookService` will automatically detect and route URLs to your adapter.

### 2. Browse adapter (optional — Android Discover tab)

To show the site in the Android app's **Discover** tab (recent, popular, search), add a separate `*Browse.cs` file implementing [`IBrowsableAdapter`](Shuka.Core/DiscoverModels.cs) and register it in [`DiscoverService.Sources`](Shuka.Core/DiscoverService.cs):

```csharp
// Shuka.Core/Adapters/MySiteBrowse.cs
public class MySiteBrowse : IBrowsableAdapter
{
    public string SiteName => "mysite.com";
    public string Description => "Short description shown in the app";
    public string IconGlyph => "\uE894"; // Material Symbols codepoint
    public bool RequiresCfBypass => false;

    public string GetRecentUrl(int page = 1) => /* listing URL */;
    public string GetPopularUrl(int page = 1) => /* listing URL */;
    public string GetSearchUrl(string query, int page = 1) => /* search URL */;

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>
        {
            new("Novel Title", "Author", "https://mysite.com/book/1", coverUrl: null,
                description: null, tags: null)
        };
        return new ListingPage(novels, hasNextPage: false, currentPage: 1);
    }

    // Optional: POST-based search (e.g. GBK-encoded forms)
    // public (string postBody, string charset)? GetSearchPostBody(string query, int page = 1) => ...;

    // Optional: category/ranking filters instead of Recent/Popular pills
    // public IReadOnlyList<SourceFilter>? Filters => ...;
}
```

```csharp
// Shuka.Core/DiscoverService.cs
public static readonly IReadOnlyList<IBrowsableAdapter> Sources =
[
    // ...existing sources...
    new MySiteBrowse(), // ← add here
];
```

Browse support is optional — a download-only adapter still works from pasted URLs on both Windows and Android.

</details>

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

Thanks for your interest in contributing! 
This project follows the [Code of Conduct](CODE_OF_CONDUCT.md) — by participating, you agree to uphold it.

## License

See [LICENSE](LICENSE).

