using System.Reflection;
using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

/// <summary>
/// Settings, diagnostics, and informational screens for the Windows TUI:
/// Cloudflare bypass, Playwright browser status, supported sites,
/// translation engine configuration, logs viewer, and About.
/// </summary>
internal static class SettingsScreens
{
    private static readonly (string Site, string ExampleUrl, string Notes)[] SupportedSites =
    [
        ("52shuku.net",         "https://www.52shuku.net/bl/09_b/bkd7d.html",           ""),
        ("biquge.tw",           "https://www.biquge.tw/book/9002.html",                 "[yellow]CF bypass[/]"),
        ("czbooks.net",         "https://czbooks.net/n/clgajm",                         "[yellow]CF bypass[/]"),
        ("danmei.com",          "https://m.danmei.com/book/3000001002",                 ""),
        ("dmxs.org",            "https://www.dmxs.org/GLBH/1840.html",                  ""),
        ("69shuba.com",         "https://www.69shuba.com/book/90488.htm",               "[yellow]CF bypass[/]"),
        ("quanben.io",          "https://www.quanben.io/n/aoshidanshen/list.html",      ""),
        ("situu.cc",            "https://www.situu.cc/5_5792/",                         "[red]Down[/]"),
        ("yamibo.com",          "https://www.yamibo.com/novel/267137",                  ""),
        ("zhenhunxiaoshuo.com", "https://www.zhenhunxiaoshuo.com/tadeshantadehai/",     ""),
        ("noveldex.io",         "https://noveldex.io/novel/some-novel",                 "[yellow]WebView (JS)[/]"),
        ("shubaow.net",         "https://www.shubaow.net/book/1669.html",               "[yellow]CF bypass[/]"),
        ("sto9.com",            "https://sto9.com/book/17758.html",                     ""),
        ("ishuku.net",          "https://ishuku.net/books/jE2atSUSMoWh",                ""),
        ("fushuw.org",          "https://m.fushuw.org/chuanyuechongsheng/41341.html",   ""),
        ("jpxs123.com",         "https://jpxs123.com/cyjk/11624.html",                  ""),
        ("uukanshu.cc",         "https://uukanshu.cc/book/27853/",                      ""),
        ("xbanxia.cc",          "https://www.xbanxia.cc/books/108684.html",             "[yellow]CF bypass[/]"),
        ("arcis.fun",           "https://arcis.fun/novel.html?id=3abcc237-5a28-45e9-9f87-87a3d3398e7a", "[grey]English[/]"),
        ("wtr-lab.com",         "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home?tab=about", "[yellow]WebView (JS)[/] [grey]English[/]"),
        ("mtlverse.com",        "https://mtlverse.com/story/taoru-star-cup/",          "[grey]English[/]"),
    ];

    // ── Fix Cloudflare ────────────────────────────────────────────────────────

    public static async Task RunSolveCfAsync(Downloader? downloader = null)
    {
        TuiUi.RenderScreenHeader("Fix Cloudflare");
        AnsiConsole.MarkupLine("[grey]Opens a visible browser window so you can solve the Cloudflare challenge.[/]");
        AnsiConsole.MarkupLine("[grey]After the page loads, come back here and press Enter.[/]\n");

        if (!TuiUi.PromptContinueOrBack("[grey]Ready to open the browser for Cloudflare bypass.[/]"))
            return;

        string rawUrl = AnsiConsole.Prompt(
            new TextPrompt<string>("[cyan]Site URL[/] [dim](e.g. https://www.69shuba.com, blank = cancel)[/]:")
                .AllowEmpty()).Trim();
        if (string.IsNullOrWhiteSpace(rawUrl)) return;

        if (!TryNormalizeHttpUrl(rawUrl, out string url))
        {
            AnsiConsole.MarkupLine("\n[red]✗ Invalid URL. Enter a valid http:// or https:// site address (e.g. https://www.69shuba.com).[/]");
            TuiUi.WaitForKey();
            return;
        }

        try
        {
            if (downloader != null)
                await downloader.Fetcher.ResetBrowserContextAsync();

            await PlaywrightFetcher.SolveCfInteractiveAsync(url);
            AnsiConsole.MarkupLine("\n[green]✓ Cloudflare cookies saved. Downloads should now work.[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n[red]✗ Failed to open or load page: {Markup.Escape(ex.Message)}[/]");
        }
        TuiUi.WaitForKey();
    }

    private static bool TryNormalizeHttpUrl(string input, out string normalizedUrl)
    {
        normalizedUrl = "";
        string trimmed = input.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return false;

        if (!trimmed.Contains("://", StringComparison.Ordinal))
            trimmed = "https://" + trimmed;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrWhiteSpace(uri.Host) || (!uri.Host.Contains('.') && !uri.IsLoopback)) return false;

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    // ── Browser status ────────────────────────────────────────────────────────

    public static async Task RunBrowserStatusAsync()
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Browser (Cloudflare Engine)");

            var status = PlaywrightFetcher.GetPlaywrightStatus();

            string browserStatus = status.BrowserFound
                ? "[bold green]✓ Installed[/]"
                : "[bold red]✗ Not found[/]";

            string versionStatus;
            if (!status.BrowserFound)
                versionStatus = "[red]—[/]";
            else if (string.IsNullOrEmpty(status.InstalledVersion))
                versionStatus = "[yellow]Unknown (no marker)[/]";
            else if (status.UpToDate)
                versionStatus = $"[green]{Markup.Escape(status.InstalledVersion)}[/] [dim](up to date)[/]";
            else
                versionStatus = $"[yellow]{Markup.Escape(status.InstalledVersion)}[/] [dim]→ update available: [/][white]{Markup.Escape(status.DllVersion)}[/]";

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Status   [/]  {browserStatus}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Installed[/]  {versionStatus}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Required [/]  [dim]{Markup.Escape(status.DllVersion)}[/]");
            AnsiConsole.WriteLine();

            if (!status.UpToDate)
            {
                string prompt = status.BrowserFound
                    ? $"[yellow]⚠  An update is available[/] [dim]({Markup.Escape(status.InstalledVersion)} → {Markup.Escape(status.DllVersion)})[/]. Update now for best Cloudflare bypass performance."
                    : "[red]✗  No browser found.[/] Install it so Cloudflare-protected sites work.";
                AnsiConsole.MarkupLine($"  {prompt}\n");
            }

            var choices = new List<string>();
            if (!status.UpToDate)
                choices.Add(status.BrowserFound ? "Update browser" : "Install browser");
            choices.Add("Back to menu");

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                    .AddChoices(choices));

            if (action == "Back to menu") return;

            AnsiConsole.WriteLine();
            bool success = false;
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("indianred1"))
                .StartAsync("[grey]Installing Chromium browser...[/]", async ctx =>
                {
                    await Task.Run(() =>
                    {
                        success = PlaywrightFetcher.InstallOrUpdateChromium(msg =>
                        {
                            ctx.Status($"[grey]{Markup.Escape(msg)}[/]");
                        });
                    });
                    ctx.Status(success ? "[green]Done.[/]" : "[red]Failed.[/]");
                });

            AnsiConsole.WriteLine();
            if (success)
            {
                AnsiConsole.MarkupLine("[bold green]✓ Browser installed/updated successfully.[/]");
                AnsiConsole.MarkupLine("[dim]  Refreshing status...[/]");
                await Task.Delay(1000);
                continue;
            }

            AnsiConsole.MarkupLine("[bold red]✗ Installation failed.[/]");
            AnsiConsole.MarkupLine("[dim]  Check your internet connection and try again, or run:[/]");
            AnsiConsole.MarkupLine("[dim]  Shuka.exe playwright install chromium[/]");
            TuiUi.WaitForKey();
            return;
        }
    }

    // ── View supported sites ──────────────────────────────────────────────────

    public static void RunViewSites()
    {
        TuiUi.RenderScreenHeader("Supported Sites");

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[grey]Site[/]"))
            .AddColumn(new TableColumn("[grey]Example URL[/]"))
            .AddColumn(new TableColumn("[grey]Notes[/]").Centered());

        foreach (var (site, exampleUrl, notes) in SupportedSites)
            table.AddRow($"[cyan]{site}[/]", $"[dim]{exampleUrl}[/]", notes);

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[grey]Sites marked [/][yellow]CF bypass[/][grey] require running [/][indianred1]Fix Cloudflare[/][grey] once before downloading.[/]");
        TuiUi.WaitForKey();
    }

    // ── Translation Engine ────────────────────────────────────────────────────

    private const string EngineLabelAuto   = "Use Auto (prefer my API key, else free scrapers)";
    private const string EngineLabelByok   = "Use BYOK API key (DeepL / Azure / OpenAI / Claude / Gemini)";
    private const string EngineLabelDeepL  = "DeepL";
    private const string EngineLabelAzure  = "Azure Translator";
    private const string EngineLabelOpenAI = "OpenAI / ChatGPT";
    private const string EngineLabelClaude = "Claude";
    private const string EngineLabelGemini = "Gemini";
    private const string EngineLabelKeys   = "Manage API keys";
    private const string EngineLabelPw     = "Use Browser Translate (Playwright — immune to rate limits)";
    private const string EngineLabelLlama  = "Use Local AI (on-device translation, no API key)";

    /// <summary>Optional callback invoked before deleting a local model file so any
    /// loaded native LLamaWeights/context holding the GGUF file handle can be disposed first.</summary>
    internal static Func<Task>? UnloadLocalModelAsync { get; set; }

    public static async Task RunTranslationEngineAsync(TranslatorSettings settings)
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Translation Engine");

            var currentModel = LocalModelCatalog.Resolve(settings.LocalModelId);
            bool modelReady;
            using (var probe = new LocalLlamaTranslator(currentModel))
                modelReady = probe.IsModelDownloaded();

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Active engine  [/]  {DescribeEngine(settings.Engine)}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Local AI model [/]  {Markup.Escape(currentModel.DisplayName)} {(modelReady ? "[green]✓ Downloaded[/]" : "[yellow]✗ Not downloaded[/]")}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]API keys       [/]  {DescribeKeys(settings)}");
            AnsiConsole.WriteLine();

            var choice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select an action:[/]")
                    .AddChoices(
                        EngineLabelAuto,
                        EngineLabelPw,
                        EngineLabelLlama,
                        EngineLabelByok,
                        "Back"));

            if (choice == "Back") return;

            if (choice == EngineLabelAuto)
            {
                settings.Engine = TranslatorEngine.Auto;
                settings.Save();
                AnsiConsole.MarkupLine("\n[green]✓ Auto set as active engine.[/]");
                if (TranslatorSettings.KeyedProviders.Any(settings.HasKey))
                    AnsiConsole.MarkupLine("[dim]  Your configured API key is used first; the free scrapers are the fallback.[/]");
                else
                    AnsiConsole.MarkupLine("[dim]  No API key configured yet — the free scrapers are used. Add a key under 'Use BYOK API key'.[/]");
                await Task.Delay(1500);
                continue;
            }

            if (choice == EngineLabelByok)
            {
                await RunByokEngineAsync(settings);
                continue;
            }

            if (choice == EngineLabelPw)
            {
                settings.Engine = TranslatorEngine.PlaywrightTranslate;
                settings.Save();
                AnsiConsole.MarkupLine("\n[green]✓ Browser Translate set as active engine.[/]");
                AnsiConsole.MarkupLine("[dim]  Uses bundled Chromium — no 429 rate limits.[/]");
                AnsiConsole.MarkupLine("[dim]  First translation per session takes a few extra seconds to spin up.[/]");
                await Task.Delay(1500);
                continue;
            }

            if (choice == EngineLabelLlama)
            {
                await RunLocalAiEngineAsync(settings);
            }
        }
    }

    /// <summary>Sub-menu to pick and download one of the offline GGUF models, then make
    /// Local AI the active engine.</summary>
    private static async Task RunLocalAiEngineAsync(TranslatorSettings settings)
    {
        const string Back = "__back__";
        const string Manage = "__manage__";

        while (true)
        {
            TuiUi.RenderScreenHeader("Local AI · Offline Model");

            var current = LocalModelCatalog.Resolve(settings.LocalModelId);

            // Precompute download status once per render so the converter stays cheap.
            var downloaded = new Dictionary<string, bool>();
            foreach (var p in LocalModelCatalog.All)
            {
                using var probe = new LocalLlamaTranslator(p);
                downloaded[p.Id] = probe.IsModelDownloaded();
            }

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Selected model[/]  {Markup.Escape(current.DisplayName)}");
            AnsiConsole.MarkupLine("[grey]Runs 100% offline on CPU. Larger models translate better but are slower; all are downloaded once to %LocalAppData%\\Shuka\\models\\. Your selection is used by Translate, and as the offline fallback for the other engines.[/]");
            AnsiConsole.WriteLine();

            var ids = LocalModelCatalog.All.Select(p => p.Id).Append(Manage).Append(Back).ToList();

            string Render(string id)
            {
                if (id == Back) return "[grey]Back[/]";
                if (id == Manage) return "[grey]Manage downloaded models (free disk space)[/]";
                var p = LocalModelCatalog.Resolve(id);
                string mark = downloaded[p.Id] ? "[green](downloaded)[/]" : "[yellow](not downloaded)[/]";
                string sel  = p.Id == current.Id ? "[cyan]• [/]" : "  ";
                return $"{sel}{Markup.Escape(p.DisplayName)} {mark}";
            }

            var choice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select a model:[/]")
                    .UseConverter(Render)
                    .AddChoices(ids));

            if (choice == Back) return;

            if (choice == Manage)
            {
                await RunLocalModelDiskMenuAsync();
                continue;
            }

            var preset = LocalModelCatalog.Resolve(choice);

            using (var translator = new LocalLlamaTranslator(preset))
            {
                if (!translator.IsModelDownloaded() && !await EnsureLocalModelDownloadedAsync(translator))
                    continue;
            }

            settings.LocalModelId = preset.Id;
            settings.Engine = TranslatorEngine.LocalLlama;
            settings.Save();
            AnsiConsole.MarkupLine($"\n[green]✓ Local AI set to {Markup.Escape(preset.DisplayName)}.[/]");
            AnsiConsole.MarkupLine("[dim]  Runs 100% offline on CPU. First load takes a moment.[/]");
            await Task.Delay(1200);
        }
    }

    /// <summary>Lists the offline models already on disk and lets the user delete one to reclaim space.</summary>
    private static async Task RunLocalModelDiskMenuAsync()
    {
        const string Back = "__back__";

        while (true)
        {
            TuiUi.RenderScreenHeader("Local AI · Manage Storage");

            var downloaded = new List<(LocalModelPreset Preset, long Bytes)>();
            foreach (var p in LocalModelCatalog.All)
            {
                string path = Path.Combine(LocalLlamaTranslator.ModelDir, p.FileName);
                if (!File.Exists(path)) continue;
                long bytes = 0;
                try { bytes = new FileInfo(path).Length; } catch { }
                downloaded.Add((p, bytes));
            }

            if (downloaded.Count == 0)
            {
                AnsiConsole.MarkupLine("[grey]No models are downloaded yet — nothing to manage.[/]");
                TuiUi.WaitForKey("Press any key to continue...");
                return;
            }

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]On disk[/]  {downloaded.Count} model(s), {FormatSize(downloaded.Sum(d => d.Bytes))}");
            AnsiConsole.MarkupLine($"[dim]  Location: {Markup.Escape(LocalLlamaTranslator.ModelDir)}[/]");
            AnsiConsole.MarkupLine("[grey]Deleting a model frees disk space; you can re-download it any time from the previous menu.[/]");
            AnsiConsole.WriteLine();

            var ids = downloaded.Select(d => d.Preset.Id).Append(Back).ToList();

            string Render(string id)
            {
                if (id == Back) return "[grey]Back[/]";
                var d = downloaded.First(x => x.Preset.Id == id);
                return $"{Markup.Escape(d.Preset.DisplayName)} [dim]({FormatSize(d.Bytes)})[/]";
            }

            var choice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select a model to delete:[/]")
                    .UseConverter(Render)
                    .AddChoices(ids));

            if (choice == Back) return;

            var target = downloaded.First(x => x.Preset.Id == choice).Preset;
            string label = Markup.Escape(target.DisplayName);

            var confirm = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>($"[grey]Delete '{label}' to free disk space?[/]")
                    .AddChoices("Delete", "Cancel"));

            if (confirm != "Delete") continue;

            try
            {
                if (UnloadLocalModelAsync != null)
                    await UnloadLocalModelAsync();

                string path = Path.Combine(LocalLlamaTranslator.ModelDir, target.FileName);
                if (File.Exists(path)) File.Delete(path);
                AnsiConsole.MarkupLine($"\n[green]✓ Deleted {label}.[/]");
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"\n[red]✗ Could not delete: {Markup.Escape(ex.Message)}[/]");
            }
            Thread.Sleep(900);
        }
    }

    /// <summary>Formats a byte count as KB / MB / GB for display.</summary>
    private static string FormatSize(long bytes)
    {
        const double KB = 1024, MB = KB * 1024, GB = MB * 1024;
        if (bytes >= GB) return $"{bytes / GB:0.00} GB";
        if (bytes >= MB) return $"{bytes / MB:0} MB";
        if (bytes >= KB) return $"{bytes / KB:0} KB";
        return $"{bytes} B";
    }

    /// <summary>Sub-menu for the BYOK providers so the top-level engine menu stays short.</summary>
    private static async Task RunByokEngineAsync(TranslatorSettings settings)
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("BYOK API Key");

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Active engine[/]  {DescribeEngine(settings.Engine)}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]API keys     [/]  {DescribeKeys(settings)}");
            AnsiConsole.MarkupLine("[grey]Your key is used first; the free scrapers are the automatic fallback when it is rate-limited.[/]");
            AnsiConsole.WriteLine();

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select a provider:[/]")
                    .AddChoices(
                        EngineLabelDeepL,
                        EngineLabelAzure,
                        EngineLabelOpenAI,
                        EngineLabelClaude,
                        EngineLabelGemini,
                        EngineLabelKeys,
                        "Back"));

            if (action == "Back") return;

            if (action == EngineLabelKeys)
            {
                ManageApiKeys(settings);
                continue;
            }

            var provider = ProviderFromChoice(action);

            // Ask for the key inline the first time this provider is selected.
            if (!settings.HasKey(provider) && !PromptForKey(settings, provider))
                continue;

            settings.Engine = EngineFromProvider(provider);
            settings.Save();
            AnsiConsole.MarkupLine($"\n[green]✓ {ProviderName(provider)} set as active engine.[/]");
            AnsiConsole.MarkupLine("[dim]  Your API key is used first; the free scrapers are the fallback if it is rate-limited.[/]");
            if (provider == TranslationEngine.Azure && string.IsNullOrWhiteSpace(settings.AzureRegion))
                AnsiConsole.MarkupLine("[yellow]  Tip: Azure resources usually need a region — set it under 'Manage API keys'.[/]");
            await Task.Delay(1500);
        }
    }

    private static string DescribeEngine(TranslatorEngine engine) => engine switch
    {
        TranslatorEngine.Google              => "[green]Google (scraper)[/]",
        TranslatorEngine.LocalLlama          => "[magenta1]Local AI (offline GGUF)[/]",
        TranslatorEngine.PlaywrightTranslate => "[yellow]Browser Translate (Playwright)[/]",
        TranslatorEngine.Auto                => "[cyan]Auto (prefer your API key)[/]",
        TranslatorEngine.DeepL               => "[cyan]DeepL (BYOK)[/]",
        TranslatorEngine.Azure               => "[cyan]Azure Translator (BYOK)[/]",
        TranslatorEngine.OpenAI              => "[cyan]OpenAI / ChatGPT (BYOK)[/]",
        TranslatorEngine.Claude              => "[cyan]Claude (BYOK)[/]",
        TranslatorEngine.Gemini              => "[cyan]Gemini (BYOK)[/]",
        _                                    => engine.ToString()
    };

    private static string DescribeKeys(TranslatorSettings settings)
    {
        var configured = TranslatorSettings.KeyedProviders.Where(settings.HasKey).ToList();
        return configured.Count == 0
            ? "[yellow]none configured (free scrapers)[/]"
            : string.Join(", ", configured.Select(p => $"[green]{ProviderName(p)}[/]"));
    }

    private static string ProviderName(TranslationEngine provider) => provider switch
    {
        TranslationEngine.DeepL  => "DeepL",
        TranslationEngine.Azure  => "Azure Translator",
        TranslationEngine.OpenAI => "OpenAI / ChatGPT",
        TranslationEngine.Claude => "Claude",
        TranslationEngine.Gemini => "Gemini",
        _                        => provider.ToString()
    };

    private static TranslationEngine ProviderFromChoice(string choice) => choice switch
    {
        EngineLabelDeepL  => TranslationEngine.DeepL,
        EngineLabelAzure  => TranslationEngine.Azure,
        EngineLabelOpenAI => TranslationEngine.OpenAI,
        EngineLabelClaude => TranslationEngine.Claude,
        EngineLabelGemini => TranslationEngine.Gemini,
        _                 => TranslationEngine.Free
    };

    private static TranslatorEngine EngineFromProvider(TranslationEngine provider) => provider switch
    {
        TranslationEngine.DeepL  => TranslatorEngine.DeepL,
        TranslationEngine.Azure  => TranslatorEngine.Azure,
        TranslationEngine.OpenAI => TranslatorEngine.OpenAI,
        TranslationEngine.Claude => TranslatorEngine.Claude,
        TranslationEngine.Gemini => TranslatorEngine.Gemini,
        _                        => TranslatorEngine.Auto
    };

    private static string MaskKey(string key)
    {
        string k = key.Trim();
        return k.Length <= 4 ? new string('•', 6) : "••••" + k[^4..];
    }

    // ── API key management (BYOK) ─────────────────────────────────────────────

    private static void ManageApiKeys(TranslatorSettings settings)
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("API Keys (BYOK)");

            AnsiConsole.MarkupLine("[grey]Keys are stored locally and sent only to the matching provider.[/]");
            AnsiConsole.MarkupLine("[grey]When a key is rate-limited the free scrapers take over automatically.[/]\n");

            var table = new Table()
                .Border(TableBorder.Rounded)
                .BorderColor(Color.Grey)
                .AddColumn(new TableColumn("[grey]Provider[/]"))
                .AddColumn(new TableColumn("[grey]Status[/]"));

            foreach (var provider in TranslatorSettings.KeyedProviders)
            {
                string status = settings.HasKey(provider)
                    ? $"[green]{MaskKey(settings.Keys[provider])}[/]"
                    : "[yellow]not set[/]";

                if (TranslatorSettings.LlmProviders.Contains(provider))
                {
                    string model = settings.Models.GetValueOrDefault(provider) ?? "";
                    status += $"  [dim]model: {(model.Length > 0 ? Markup.Escape(model) : "(default)")}[/]";
                }

                table.AddRow($"[cyan]{ProviderName(provider)}[/]", status);
            }

            table.AddRow("[cyan]Azure region[/]",
                string.IsNullOrWhiteSpace(settings.AzureRegion)
                    ? "[yellow]not set[/]"
                    : $"[green]{Markup.Escape(settings.AzureRegion)}[/]");

            AnsiConsole.Write(table);
            AnsiConsole.WriteLine();

            var options = new List<string>();
            foreach (var provider in TranslatorSettings.KeyedProviders)
                options.Add(KeyOptionLabel(provider, settings));
            options.Add("Set Azure region");
            options.Add("Model overrides (OpenAI / Claude / Gemini)");
            options.Add("Back");

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select an action:[/]")
                    .AddChoices(options));

            if (action == "Back") return;

            if (action == "Set Azure region")
            {
                string region = AnsiConsole.Prompt(
                    new TextPrompt<string>("[cyan]Azure region[/] [dim](e.g. eastus; blank = clear)[/]:")
                        .AllowEmpty()).Trim();
                settings.AzureRegion = region;
                settings.Save();
                AnsiConsole.MarkupLine("[green]✓ Azure region updated.[/]");
                Thread.Sleep(700);
                continue;
            }

            if (action == "Model overrides (OpenAI / Claude / Gemini)")
            {
                ManageModels(settings);
                continue;
            }

            foreach (var provider in TranslatorSettings.KeyedProviders)
            {
                if (action == KeyOptionLabel(provider, settings))
                {
                    PromptForKey(settings, provider);
                    break;
                }
            }
        }
    }

    private static string KeyOptionLabel(TranslationEngine provider, TranslatorSettings settings) =>
        $"{(settings.HasKey(provider) ? "Update" : "Set")} {ProviderName(provider)} key";

    /// <summary>Prompts for a provider's API key. Returns true when a key is stored after the
    /// prompt; a blank entry clears any existing key.</summary>
    private static bool PromptForKey(TranslatorSettings settings, TranslationEngine provider)
    {
        string current = settings.Keys.GetValueOrDefault(provider) ?? "";
        string hint = current.Length > 0
            ? $"[dim](current: {MaskKey(current)}; blank = clear)[/]"
            : "[dim](blank = cancel)[/]";

        string entered = AnsiConsole.Prompt(
            new TextPrompt<string>($"[cyan]{ProviderName(provider)} API key[/] {hint}:")
                .AllowEmpty()
                .Secret()).Trim();

        if (entered.Length == 0)
        {
            if (current.Length > 0)
            {
                settings.Keys[provider] = "";
                settings.Save();
                AnsiConsole.MarkupLine($"\n[green]✓ {ProviderName(provider)} key cleared.[/]");
            }
            else
            {
                AnsiConsole.MarkupLine("\n[grey]No key entered.[/]");
            }
            Thread.Sleep(700);
            return false;
        }

        settings.Keys[provider] = entered;
        settings.Save();
        AnsiConsole.MarkupLine($"\n[green]✓ {ProviderName(provider)} key saved.[/]");
        AnsiConsole.MarkupLine("[dim]  Select this provider (or Auto) as the active engine to use it.[/]");
        Thread.Sleep(900);
        return true;
    }

    private static void ManageModels(TranslatorSettings settings)
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Model Overrides");

            AnsiConsole.MarkupLine("[grey]Blank keeps the built-in default model for each provider.[/]\n");

            var options = new List<string>();
            foreach (var provider in TranslatorSettings.LlmProviders)
            {
                string current = settings.Models.GetValueOrDefault(provider) ?? "";
                string shown   = current.Length > 0 ? current : "(default)";
                options.Add($"{ProviderName(provider)} — {Markup.Escape(shown)}");
            }
            options.Add("Back");

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select a provider to override its model:[/]")
                    .AddChoices(options));

            if (action == "Back") return;

            var target = TranslatorSettings.LlmProviders
                .FirstOrDefault(p => action.StartsWith(ProviderName(p) + " "));

            string currentModel = settings.Models.GetValueOrDefault(target) ?? "";
            string entered = AnsiConsole.Prompt(
                new TextPrompt<string>($"[cyan]{ProviderName(target)} model[/] [dim](blank = default)[/]:")
                    .AllowEmpty()
                    .DefaultValue(currentModel)).Trim();

            settings.Models[target] = entered;
            settings.Save();
            AnsiConsole.MarkupLine("[green]✓ Model override updated.[/]");
            Thread.Sleep(700);
        }
    }

    private static async Task<bool> EnsureLocalModelDownloadedAsync(LocalLlamaTranslator localLlama)
    {
        string name = Markup.Escape(localLlama.Preset.DisplayName);
        AnsiConsole.MarkupLine($"\n[yellow]⚠  Local AI model '{name}' is not downloaded yet.[/]");
        AnsiConsole.MarkupLine("[dim]  Stored in %LocalAppData%\\Shuka\\models\\[/]");
        AnsiConsole.WriteLine();

        var dlChoice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>($"[grey]Download '{name}' now?[/]")
                .AddChoices("Download now", "Cancel"));

        if (dlChoice == "Cancel") return false;

        bool dlOk = false;
        Exception? dlErr = null;

        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("indianred1"))
            .StartAsync($"[grey]Downloading {name}...[/]", async ctx =>
            {
                try
                {
                    await localLlama.DownloadModelAsync(
                        msg => ctx.Status($"[grey]{Markup.Escape(msg)}[/]"),
                        CancellationToken.None);
                    dlOk = true;
                }
                catch (Exception ex) { dlErr = ex; }
            });

        if (!dlOk)
        {
            AnsiConsole.MarkupLine($"\n[red]✗ Download failed: {Markup.Escape(dlErr?.Message ?? "unknown")}[/]");
            TuiUi.WaitForKey("Press any key to continue...");
            return false;
        }

        AnsiConsole.MarkupLine($"\n[green]✓ {name} downloaded.[/]");
        return true;
    }

    // ── Logs ──────────────────────────────────────────────────────────────────

    public static async Task RunViewLogsAsync()
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Logs");

            string logDir = ShukaPaths.AppDataDir;

            if (!Directory.Exists(logDir))
                Directory.CreateDirectory(logDir);

            var logFiles = Directory.GetFiles(logDir, "*.log", SearchOption.TopDirectoryOnly)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTime)
                .ToList();

            if (logFiles.Count == 0)
            {
                AnsiConsole.MarkupLine("  [green]✓ No log files found.[/]");
                AnsiConsole.MarkupLine($"  [dim]Log directory: {Markup.Escape(logDir)}[/]\n");

                var emptyChoice = AnsiConsole.Prompt(
                    TuiUi.CreateSelectionPrompt<string>("[grey]Options:[/]")
                        .AddChoices(
                            "Open logs folder in Explorer",
                            "Back to menu"));

                if (emptyChoice == "Open logs folder in Explorer")
                {
                    TuiUi.TryOpenPath(logDir);
                    continue;
                }
                return;
            }

            var choices = new List<string>(logFiles.Count + 2);
            foreach (var file in logFiles)
                choices.Add($"{Markup.Escape(file.Name)} ({FormatFileSize(file.Length)}, {file.LastWriteTime:yyyy-MM-dd HH:mm})");

            const string openFolderChoice = "Open logs folder in Explorer";
            const string backChoice       = "Back to menu";
            choices.Add(openFolderChoice);
            choices.Add(backChoice);

            var picked = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select a log file to view:[/]")
                    .AddChoices(choices));

            if (picked == backChoice) return;

            if (picked == openFolderChoice)
            {
                TuiUi.TryOpenPath(logDir);
                continue;
            }

            int selectedIndex = choices.IndexOf(picked);
            if (selectedIndex < 0 || selectedIndex >= logFiles.Count) continue;

            await DisplayLogFileAsync(logFiles[selectedIndex]);
        }
    }

    private static string FormatFileSize(long bytes) => bytes switch
    {
        < 1024        => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _             => $"{bytes / (1024.0 * 1024):F1} MB"
    };

    private static async Task DisplayLogFileAsync(FileInfo file)
    {
        while (true)
        {
            AnsiConsole.Clear();
            TuiUi.RenderHeader();
            AnsiConsole.MarkupLine($"[bold yellow]  Log:[/] [cyan]{Markup.Escape(file.Name)}[/]");
            AnsiConsole.MarkupLine($"  [dim]Path: {Markup.Escape(file.FullName)}[/]\n");

            file.Refresh();
            if (!file.Exists)
            {
                AnsiConsole.MarkupLine("  [yellow]Log file no longer exists.[/]");
                TuiUi.WaitForKey("  Press any key to return...");
                return;
            }

            string[] allLines;
            try
            {
                allLines = await File.ReadAllLinesAsync(file.FullName);
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"  [red]Error reading file: {Markup.Escape(ex.Message)}[/]");
                TuiUi.WaitForKey("  Press any key to return...");
                return;
            }

            if (allLines.Length == 0)
            {
                AnsiConsole.MarkupLine("  [grey](Log file is empty)[/]\n");
            }
            else
            {
                int take = Math.Min(30, allLines.Length);
                var displayLines = allLines.TakeLast(take).ToArray();
                string preview = string.Join("\n", displayLines.Select(Markup.Escape));

                var panel = new Panel(preview)
                    .Header(allLines.Length > take
                        ? $"[grey]Showing last {take} of {allLines.Length} lines[/]"
                        : $"[grey]{allLines.Length} line(s)[/]")
                    .BorderColor(Color.Grey)
                    .RoundedBorder();

                AnsiConsole.Write(panel);
                AnsiConsole.WriteLine();
            }

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Actions:[/]")
                    .AddChoices(
                        "Open file in default editor",
                        "Clear / delete this log",
                        "Back to logs list"));

            if (action == "Back to logs list") return;

            if (action == "Open file in default editor")
            {
                TuiUi.TryOpenPath(file.FullName);
                continue;
            }

            if (action == "Clear / delete this log")
            {
                bool confirm = AnsiConsole.Confirm("  [yellow]Are you sure you want to delete this log file?[/]", false);
                if (confirm)
                {
                    try
                    {
                        File.Delete(file.FullName);
                        AnsiConsole.MarkupLine("\n  [green]✓ Log file deleted.[/]");
                        await Task.Delay(800);
                        return;
                    }
                    catch (Exception ex)
                    {
                        AnsiConsole.MarkupLine($"\n  [red]Failed to delete log: {Markup.Escape(ex.Message)}[/]");
                        await Task.Delay(1500);
                    }
                }
            }
        }
    }

    // ── About ─────────────────────────────────────────────────────────────────

    public static void RunAbout()
    {
        AnsiConsole.Clear();
        TuiUi.RenderHeader();

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        string versionStr = version is not null
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "unknown";

        AnsiConsole.MarkupLine($"[bold yellow]  About Shuka[/]  [dim]v{versionStr}[/]\n");

        AnsiConsole.MarkupLine(
            "  A cross-platform web novel downloader and machine translation (MTL) tool\n" +
            "  that converts Chinese web novels into English [bold].epub[/] for any e-reader.\n");

        AnsiConsole.MarkupLine(
            "  Available as a [indianred1]PowerShell CLI[/] for Windows and an [indianred1]Android app[/]\n" +
            "  built with [bold].NET MAUI[/].\n");

        AnsiConsole.MarkupLine(
            "  [grey]This is an open-source hobby project — built for fun and personal use.[/]\n");

        var infoTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .HideHeaders()
            .AddColumn(new TableColumn("").PadLeft(1))
            .AddColumn(new TableColumn(""));

        infoTable.AddRow(
            "[grey]Open Source[/]",
            "[link=https://github.com/seizue/Shuka][indianred1]github.com/seizue/Shuka[/][/]");
        infoTable.AddRow(
            "[grey]Releases (Windows CLI and Android)[/]",
            "[link=https://github.com/seizue/Shuka/releases][indianred1]github.com/seizue/Shuka/releases[/][/]");
        if (ReleaseUpdateService.PendingNotice is { } update)
        {
            infoTable.AddRow(
                "[yellow]Update Available[/]",
                $"[bold yellow]{Markup.Escape(update.Tag)}[/] — {TuiUi.BuildHyperlink(update.ReleasePageUrl)}");
        }

        AnsiConsole.Write(infoTable);
        AnsiConsole.WriteLine();
        TuiUi.WaitForKey();
    }
}
