using System.Net;
using System.Text.RegularExpressions;
using Shuka.Android.Behaviors;
using Shuka.Android.Pages;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Shared UI builder for novel cover thumbnails, search-result grid cards,
/// compact browse cards, list browse cards, and adaptive multi-column grids.
/// </summary>
public static class NovelCardBuilder
{
    public static string CleanDisplayTitle(string? rawTitle, string? translatedTitle = null)
    {
        if (!string.IsNullOrWhiteSpace(translatedTitle))
            return translatedTitle;

        string displayTitle = WebUtility.HtmlDecode(rawTitle ?? "");
        displayTitle = Regex.Replace(displayTitle, @"[【\[][^】\]]*[】\]]", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        displayTitle = Regex.Replace(displayTitle, @"\s*\(\d+\)\s*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        return string.IsNullOrWhiteSpace(displayTitle) ? (rawTitle ?? "") : displayTitle;
    }

    public static string GetChapterSummary(NovelEntry novel)
    {
        if (novel.ChapterCount is > 0)
            return $"{novel.ChapterCount.Value}";

        if (!string.IsNullOrWhiteSpace(novel.ChapterText))
            return novel.ChapterText!;

        foreach (var value in new[] { novel.Tags, novel.Description })
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var chapterCn = Regex.Match(value, @"第\s*([0-9零一二三四五六七八九十百千万两]+)\s*章", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (chapterCn.Success)
                return chapterCn.Value.Replace(" ", "");

            var chapterEn = Regex.Match(value, @"\b(?:chapter|ch)\.?\s*([0-9]{1,6})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (chapterEn.Success)
                return $"Chapter {chapterEn.Groups[1].Value}";
        }

        return "N/A";
    }

    public static List<View> BuildAdaptiveGridRows<T>(
        IReadOnlyList<T> items,
        int columns,
        double columnSpacing,
        Func<T, View> cardFactory,
        bool padLastRowWithFiller = true)
    {
        var rows = new List<View>();
        for (int i = 0; i < items.Count; i += columns)
        {
            var colDefs = new ColumnDefinitionCollection();
            for (int c = 0; c < columns; c++)
                colDefs.Add(new ColumnDefinition { Width = GridLength.Star });

            var rowGrid = new Grid
            {
                ColumnDefinitions = colDefs,
                ColumnSpacing = columnSpacing,
                RowSpacing = 0,
            };

            for (int c = 0; c < columns; c++)
            {
                int idx = i + c;
                if (idx < items.Count)
                    rowGrid.Add(cardFactory(items[idx]), c, 0);
                else if (padLastRowWithFiller)
                    rowGrid.Add(new BoxView { Color = Colors.Transparent }, c, 0);
            }

            rows.Add(rowGrid);
        }
        return rows;
    }

    /// <summary>
    /// Creates a cover thumbnail with <c>lily.png</c> placeholder/fallback and optional
    /// cached HTTP loading via <see cref="CoverImageCacheService"/>.
    /// </summary>
    public static View CreateCoverView(
        string? coverUrl,
        double? width,
        double height,
        CornerRadius cornerRadius,
        double placeholderSize,
        bool useCachedLoader,
        string? referrerUrl = null,
        CancellationToken coverLoadToken = default,
        Action<Border>? configureCoverBorder = null)
    {
        Uri? coverUri = null;
        bool hasValidCover = !string.IsNullOrWhiteSpace(coverUrl) &&
                             Uri.TryCreate(coverUrl, UriKind.Absolute, out coverUri);

        if (hasValidCover)
        {
            var placeholderLily = new Image
            {
                Source = ImageSource.FromFile("lily.png"),
                Aspect = Aspect.AspectFit,
                WidthRequest = placeholderSize,
                HeightRequest = placeholderSize,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Opacity = 0.35,
            };

            var img = new Image
            {
                Aspect = Aspect.AspectFill,
                HeightRequest = height,
                HorizontalOptions = width.HasValue ? LayoutOptions.Center : LayoutOptions.Fill,
                VerticalOptions = width.HasValue ? LayoutOptions.Center : LayoutOptions.Fill,
            };
            if (width.HasValue)
                img.WidthRequest = width.Value;

            View content;
            if (useCachedLoader)
            {
                var coverGrid = new Grid
                {
                    HeightRequest = height,
                    HorizontalOptions = width.HasValue ? LayoutOptions.Center : LayoutOptions.Fill,
                    VerticalOptions = width.HasValue ? LayoutOptions.Center : LayoutOptions.Fill,
                };
                if (width.HasValue)
                    coverGrid.WidthRequest = width.Value;
                coverGrid.Add(placeholderLily);
                coverGrid.Add(img);
                if (!width.HasValue)
                {
                    coverGrid.SizeChanged += (_, _) =>
                    {
                        if (coverGrid.Width > 0 && coverGrid.Height > 0)
                        {
                            img.WidthRequest = coverGrid.Width;
                            img.HeightRequest = coverGrid.Height;
                        }
                    };
                }
                content = coverGrid;
                CoverImageCacheService.LoadCoverAsync(img, coverUrl, referrerUrl, coverLoadToken);
            }
            else
            {
                img.Source = ImageSource.FromUri(coverUri!);
                content = img;
            }

            var border = new Border
            {
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = cornerRadius },
                HeightRequest = height,
                HorizontalOptions = width.HasValue ? LayoutOptions.Center : LayoutOptions.Fill,
                Content = content,
            };
            if (width.HasValue)
                border.WidthRequest = width.Value;
            border.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            configureCoverBorder?.Invoke(border);
            return border;
        }

        var fallbackLily = new Image
        {
            Source = ImageSource.FromFile("lily.png"),
            Aspect = Aspect.AspectFit,
            WidthRequest = placeholderSize,
            HeightRequest = placeholderSize,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Opacity = 0.45,
        };

        var fallback = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = cornerRadius },
            HeightRequest = height,
            HorizontalOptions = width.HasValue ? LayoutOptions.Center : LayoutOptions.Fill,
            Content = fallbackLily,
        };
        if (width.HasValue)
            fallback.WidthRequest = width.Value;
        fallback.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
        return fallback;
    }

    public static View BuildSearchResultCard(
        IBrowsableAdapter source,
        NovelEntry novel,
        Func<Task> onQueuedAsync,
        Action<string> onUrlFetched)
    {
        const double coverHeight = 95;
        bool suppressCardTap = false;

        View coverView = CreateCoverView(
            novel.CoverUrl,
            width: null,
            height: coverHeight,
            cornerRadius: new CornerRadius(12, 12, 0, 0),
            placeholderSize: 36,
            useCachedLoader: true,
            referrerUrl: source.HomeUrl);

        if (BookmarkService.Instance.IsBookmarked(novel.Url, source.SiteName))
        {
            var savedIcon = new Label
            {
                Text = "\uE866",
                FontFamily = "MaterialSymbols",
                FontSize = 9,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            };
            savedIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");

            var savedBadge = new Border
            {
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 },
                Padding = new Thickness(4, 2),
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.Start,
                Margin = new Thickness(0, 4, 4, 0),
                Content = savedIcon
            };
            savedBadge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

            var coverGrid = new Grid();
            coverGrid.Add(coverView);
            coverGrid.Add(savedBadge);
            coverView = coverGrid;
        }

        var sourceBadgeLbl = new Label
        {
            Text = source.SiteName,
            FontSize = 8,
            FontAttributes = FontAttributes.Bold
        };
        sourceBadgeLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");
        var sourceBadge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 },
            Padding = new Thickness(5, 2),
            HorizontalOptions = LayoutOptions.Start,
            Content = sourceBadgeLbl
        };
        sourceBadge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        var titleLbl = new Label
        {
            Text = novel.Title,
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2
        };
        titleLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var authorLbl = new Label
        {
            Text = string.IsNullOrWhiteSpace(novel.Author) ? "Unknown" : novel.Author,
            FontSize = 9,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
        authorLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        string chapterText = GetChapterSummary(novel);
        var chapterLbl = new Label
        {
            Text = string.IsNullOrWhiteSpace(chapterText) ? "" : $"Ch. {chapterText}",
            FontSize = 9,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
        chapterLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var dlIcon = new Label
        {
            Text = "\uF090",
            FontFamily = "MaterialSymbols",
            FontSize = 11,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center
        };
        dlIcon.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        var dlBtn = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
            WidthRequest = 26,
            HeightRequest = 26,
            Padding = new Thickness(0),
            Content = dlIcon,
        };
        dlBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        dlBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                suppressCardTap = true;
                await dlBtn.ScaleToAsync(0.93, 70, Easing.CubicOut);
                await dlBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);
                bool translate = Preferences.Default.Get("translate_to_english_enabled", true);

                var existing = DownloadManager.Instance.FindExisting(novel.Url);
                if (existing != null &&
                    existing.Status is DownloadStatus.Downloading
                                    or DownloadStatus.Pending
                                    or DownloadStatus.Resuming
                                    or DownloadStatus.Paused)
                {
                    await onQueuedAsync();
                    await Task.Delay(80);
                    suppressCardTap = false;
                    return;
                }

                DownloadManager.Instance.Enqueue(novel.Url, 0,
                    string.IsNullOrWhiteSpace(novel.CoverUrl) ? null : novel.CoverUrl, 0, translate);

                await onQueuedAsync();
                await Task.Delay(80);
                suppressCardTap = false;
            })
        });

        var infoRows = new VerticalStackLayout { Spacing = 0 };
        infoRows.Children.Add(sourceBadge);
        infoRows.Children.Add(titleLbl);
        infoRows.Children.Add(authorLbl);
        if (!string.IsNullOrWhiteSpace(chapterLbl.Text))
            infoRows.Children.Add(chapterLbl);

        var bottomSection = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Padding = new Thickness(8, 6),
            ColumnSpacing = 4,
        };
        bottomSection.Add(infoRows, 0, 0);
        bottomSection.Add(new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.End,
            Children = { dlBtn }
        }, 1, 0);

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(0),
            HorizontalOptions = LayoutOptions.Fill,
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { coverView, bottomSection }
            },
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");
        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (suppressCardTap) return;

                var scaleTask = card.ScaleToAsync(0.95, 50, Easing.CubicOut);
                await scaleTask;
                await card.ScaleToAsync(1.0, 100, Easing.SpringOut);

                var nav = Shell.Current?.Navigation;
                if (nav != null && !(nav.NavigationStack?.LastOrDefault() is WebBrowsePage))
                {
                    var webPage = new WebBrowsePage(novel.Url) { OnUrlFetched = onUrlFetched };
                    await nav.PushAsync(webPage);
                }
            })
        });
        return card;
    }

    public static View BuildCompactBrowseCard(
        NovelEntry novel,
        string? translatedTitle,
        string? referrerUrl,
        CancellationToken coverLoadToken,
        Func<NovelEntry, Task> onTapAsync,
        Action<NovelEntry> onLongPress,
        double? cardWidth = null)
    {
        const double cardH = 135;
        const double innerH = cardH - 2; // inside 1dp StrokeThickness card border
        double? coverW = cardWidth.HasValue ? Math.Max(40, cardWidth.Value - 2) : null;

        bool hasValidCover = !string.IsNullOrWhiteSpace(novel.CoverUrl) &&
                             Uri.TryCreate(novel.CoverUrl, UriKind.Absolute, out _);

        View coverContent;
        if (hasValidCover)
        {
            var placeholderLily = new Image
            {
                Source = ImageSource.FromFile("lily.png"),
                Aspect = Aspect.AspectFit,
                WidthRequest = 28,
                HeightRequest = 28,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Opacity = 0.35,
            };

            var img = new Image
            {
                Aspect = Aspect.AspectFill,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
            };
            if (coverW.HasValue)
            {
                img.WidthRequest = coverW.Value;
                img.HeightRequest = innerH;
            }

            var coverGrid = new Grid
            {
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
            };
            coverGrid.SetDynamicResource(Grid.BackgroundColorProperty, "BgInput");
            coverGrid.Add(placeholderLily);
            coverGrid.Add(img);
            coverGrid.SizeChanged += (_, _) =>
            {
                if (coverGrid.Width > 0 && coverGrid.Height > 0)
                {
                    img.WidthRequest = coverGrid.Width;
                    img.HeightRequest = coverGrid.Height;
                }
            };
            CoverImageCacheService.LoadCoverAsync(img, novel.CoverUrl, referrerUrl, coverLoadToken);
            coverContent = coverGrid;
        }
        else
        {
            var fallbackLily = new Image
            {
                Source = ImageSource.FromFile("lily.png"),
                Aspect = Aspect.AspectFit,
                WidthRequest = 28,
                HeightRequest = 28,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Opacity = 0.45,
            };

            var fallbackGrid = new Grid
            {
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
            };
            fallbackGrid.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
            fallbackGrid.Add(fallbackLily);
            coverContent = fallbackGrid;
        }

        string displayTitle = CleanDisplayTitle(novel.Title, translatedTitle);

        var titleLbl = new Label
        {
            Text = displayTitle,
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
            Margin = new Thickness(4, 2),
        };

        var titleOverlay = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Color.FromRgba(0, 0, 0, 170),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle
            {
                CornerRadius = new CornerRadius(0, 0, 9, 9)
            },
            VerticalOptions = LayoutOptions.End,
            HorizontalOptions = LayoutOptions.Fill,
            Content = titleLbl,
        };

        var cardGrid = new Grid
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
        };
        cardGrid.Add(coverContent);
        cardGrid.Add(titleOverlay);

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(0),
            HeightRequest = cardH,
            HorizontalOptions = LayoutOptions.Fill,
            Content = cardGrid,
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");

        var longPress = card.AttachLongPress(() => onLongPress(novel), delayMs: 500);

        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (longPress.ConsumeLongPress()) return;
                await card.ScaleToAsync(0.95, 55, Easing.CubicOut);
                await card.ScaleToAsync(1.0, 55, Easing.SpringOut);
                await onTapAsync(novel);
            })
        });

        return card;
    }

    public static View BuildListBrowseCard(
        NovelEntry novel,
        string? referrerUrl,
        CancellationToken coverLoadToken,
        Func<NovelEntry, Task> onTapAsync,
        Action<NovelEntry> onDownloadTapped,
        Action<NovelEntry> onLongPress,
        Action<string> onCoverLongPress)
    {
        View coverView = CreateCoverView(
            novel.CoverUrl,
            width: 64,
            height: 92,
            cornerRadius: 8,
            placeholderSize: 22,
            useCachedLoader: true,
            referrerUrl: referrerUrl,
            coverLoadToken: coverLoadToken,
            configureCoverBorder: border =>
            {
                if (!string.IsNullOrWhiteSpace(novel.CoverUrl) &&
                    Uri.TryCreate(novel.CoverUrl.Trim(), UriKind.Absolute, out var u) &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    border.AttachLongPress(() => onCoverLongPress(novel.CoverUrl.Trim()), delayMs: 500);
                }
            });

        var titleLbl = new Label
        {
            Text = novel.Title,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        titleLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var authorLbl = new Label
        {
            Text = novel.Author ?? "",
            FontSize = 12,
            IsVisible = !string.IsNullOrWhiteSpace(novel.Author),
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1,
        };
        authorLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        string chapterText = novel.ChapterText
            ?? (novel.ChapterCount.HasValue ? $"{novel.ChapterCount} ch" : "");
        var chapterLbl = new Label
        {
            Text = chapterText,
            FontSize = 10,
            IsVisible = !string.IsNullOrWhiteSpace(chapterText),
            LineBreakMode = LineBreakMode.NoWrap,
        };
        chapterLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var descLbl = new Label
        {
            Text = novel.Description ?? "",
            FontSize = 11,
            IsVisible = !string.IsNullOrWhiteSpace(novel.Description),
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        descLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var dlIcon = new Label
        {
            Text = "\uF090",
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        dlIcon.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        var dlText = new Label
        {
            Text = "Download",
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        dlText.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        var dlBtn = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            HeightRequest = 32,
            Padding = new Thickness(10, 0),
            HorizontalOptions = LayoutOptions.Start,
            Content = new HorizontalStackLayout
            {
                Spacing = 0,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Children = { dlIcon, dlText }
            },
        };
        dlBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        dlBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await dlBtn.ScaleToAsync(0.93, 70, Easing.CubicOut);
                await dlBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);
                onDownloadTapped(novel);
            })
        });

        var textStack = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                titleLbl,
                authorLbl,
                chapterLbl,
                descLbl,
                new HorizontalStackLayout
                {
                    Spacing = 4,
                    VerticalOptions = LayoutOptions.Center,
                    Children = { dlBtn },
                }
            }
        };

        var contentGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
            },
            ColumnSpacing = 12,
            Padding = new Thickness(14),
        };
        contentGrid.Add(coverView, 0, 0);
        contentGrid.Add(textStack, 1, 0);

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(0),
            Content = contentGrid,
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");

        var longPress = card.AttachLongPress(() => onLongPress(novel), delayMs: 500);

        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (longPress.ConsumeLongPress()) return;
                await card.ScaleToAsync(0.97, 60, Easing.CubicOut);
                await card.ScaleToAsync(1.0, 60, Easing.SpringOut);
                await onTapAsync(novel);
            })
        });

        return card;
    }
}
