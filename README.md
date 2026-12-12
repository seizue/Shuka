<div align="center">
<img src="https://github.com/user-attachments/assets/92bec4c5-db17-4f5a-bbfa-c8bc658acb1f"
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
       src="https://github.com/user-attachments/assets/3bf719c9-ea3a-4be2-9d19-dd7108d57566" />

### Supported Sites

| Site | Example URL |
|------|------------|
| [52shuku.net](https://www.52shuku.net) | `https://www.52shuku.net/bl/09_b/bkd7d.html` |
| [69shuba.com](https://www.69shuba.com/) | `https://www.69shuba.com/book/90417.htm` |
| [czbooks.net](https://czbooks.net) | `https://czbooks.net/n/clgajm` |
| [dmxs.org](https://www.dmxs.org) | `https://www.dmxs.org/gdjk/22982.html` |
| [ishuku.net](https://ishuku.net) | `https://ishuku.net/books/jE2atSUSMoWh` |
| [jpxs123.com](https://jpxs123.com) | `https://jpxs123.com/cyjk/11624.html` |
| [m.fushuw.org](https://m.fushuw.org) | `https://m.fushuw.org/xiandaidushi/32144.html` |
| [quanben.io](https://www.quanben.io) | `https://www.quanben.io/n/aoshidanshen/list.html` |
| [shubaow.net](https://www.shubaow.net/) | `https://www.shubaow.net/book/1669.html` |
| [sto9.com](https://sto9.com) | `https://sto9.com/book/12058.html` |
| [uukanshu.cc](https://uukanshu.cc) | `https://uukanshu.cc/book/27853/` |
| [yamibo.com](https://www.yamibo.com/novel/list) | `https://www.yamibo.com/novel/267137` |
| [Zhenhun Xiaoshuo](https://www.zhenhunxiaoshuo.com/) | `https://www.zhenhunxiaoshuo.com/linshilanggu/` |


**Note on Rate Limits (200+ Chapters):** Free translation providers enforce request quotas. Shuka uses gentle download pacing, saves progress chapter-by-chapter, and automatically fails over to backup engines (Bing on Android; Browser Translate / Local AI on Windows) if limits are hit.

**Tip for Large Novels (400–1000+ Chapters):** The Android app is throttled by mobile network conditions and background processing limits. For novels with 400 or more chapters, the **Windows PowerShell CLI** is significantly faster — it runs uncapped in the background, uses Local AI or Browser Translate as unlimited fallback engines, and writes each chapter to disk as it completes so progress is never lost on interruption. 

## CLI Usage (Windows)

Launching `Shuka.exe` with no arguments opens the interactive TUI. It also accepts command-line arguments — run `Shuka.exe --help` (or `-h`) to print the syntax below at any time.

```text
Shuka                                              Launch the interactive TUI
Shuka <url> [range] [out.epub] [cover-url]         Download one novel to an EPUB
Shuka --batch <file>                               Download every novel listed in a batch file
Shuka --sample <url> [out.epub]                    Build a sample EPUB from saved checkpoints
```

**Options**

| Flag | Effect |
|------|--------|
| `--no-translate`, `--original` | Keep the source language (skip machine translation) |
| `--sample` | Sample-EPUB mode (build from saved checkpoints) |
| `--help`, `-h` | Show usage and exit |

**Chapter range** — the 2nd positional argument (`0` or omitted = all chapters):

| Value | Meaning |
|-------|---------|
| `N` | First N chapters (e.g. `200`) |
| `FROM-TO` | Chapters FROM through TO (e.g. `100-200`) |
| `FROM-end` | Chapter FROM to the end of the novel |

**Batch file** (`--batch`) — one novel per line, `<url> [range] [cover-url]`. Blank lines and lines starting with `#` are ignored. A `.json` file (or one whose contents start with `{` or `[`) is read as a JSON queue instead, with `url`, `chapterFrom`, `chapterLimit`, and `cover` fields.

**Maintenance / debug flags**

| Flag | Effect |
|------|--------|
| `--clear-cache`, `--clear-checkpoints` | Delete all saved download checkpoints |
| `--solve-cf <url>` | Open a browser to solve a Cloudflare challenge |
| `--solve-noveldex <url>` | Open a browser to load a noveldex chapter |
| `--dump-html <url>` | Fetch a URL with Playwright and save its HTML |
| `playwright install` | Install the Playwright browser (used by the installer) |

**Examples**

```bash
Shuka.exe https://www.69shuba.com/book/90488.htm
Shuka.exe https://czbooks.net/n/clgajm 100-200 "My Novel.epub"
Shuka.exe --sample https://czbooks.net/n/clgajm
Shuka.exe --batch novels.txt
```

## BYOK (Bring Your Own Key)

Shuka supports **BYOK** — supply your own API key and use your own translation engine instead of the free scrapers. Supported providers:

| Provider | Notes |
|----------|-------|
| **DeepL** | Free keys (`:fx` suffix) use `api-free.deepl.com` automatically |
| **Azure Translator** | Region can be configured alongside the key |
| **OpenAI (ChatGPT)** | Model override supported |
| **Anthropic Claude** | Model override supported |
| **Google Gemini** | Model override supported |

Your key is used first; if it is rate-limited or its quota is exhausted, Shuka automatically falls back to the free engines so downloads never stall. Keys are stored locally on your device and never leave it except for the translation calls themselves.

- **Windows:** open `Settings → Translation Engine → Use BYOK API key`, pick a provider, then `Manage API keys` to enter keys and model overrides.
- **Android:** `Settings → Translation → API keys` to enter keys, then pick the provider under engine selection.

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



## License

See [LICENSE](LICENSE).

