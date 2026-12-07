using Shuka.Android.Services;

namespace Shuka.Android.Pages;

/// <summary>
/// A card showing a completed novel download with cover thumbnail,
/// title, author, chapter count, and action buttons.
/// </summary>
public class HistoryCard : ContentView
{
    public event Action<HistoryEntry>? OpenRequested;
    public event Action<HistoryEntry>? OptionsRequested;
    public event Action<HistoryEntry>? LongPressRequested;

    private readonly HistoryEntry _entry;

    public HistoryCard(HistoryEntry entry, bool isCompact, bool isSelected = false)
    {
        _entry = entry;
        bool fileExists = entry.IsFileAvailable;
        bool hasCover = entry.IsCoverAvailable &&
                        !string.IsNullOrWhiteSpace(entry.CoverLocalPath) &&
                        File.Exists(entry.CoverLocalPath);

        if (isCompact)
        {
            // ── Grid view (Compact Grid style like Tachiyomi) ────────────────
            View coverView;
            if (hasCover)
            {
                coverView = new Image
                {
                    Source = HistoryService.GetCoverImageSource(entry.CoverLocalPath),
                    Aspect = Aspect.AspectFill,
                };
            }
            else
            {
                var lilyImg = new Image
                {
                    Source            = HistoryService.GetCoverImageSource(null),
                    Aspect            = Aspect.AspectFit,
                    WidthRequest      = 28,
                    HeightRequest     = 28,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions   = LayoutOptions.Center,
                    Opacity           = 0.45,
                };
                var fallbackGrid = new Grid();
                fallbackGrid.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
                fallbackGrid.Add(lilyImg);
                coverView = fallbackGrid;
            }

            var titleLabel = new Label
            {
                Text          = entry.Title,
                FontSize      = 10.5,
                FontAttributes = FontAttributes.Bold,
                TextColor     = Colors.White,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines      = 2,
                Margin        = new Thickness(6, 4),
                VerticalOptions = LayoutOptions.Center,
            };

            var titleOverlay = new Border
            {
                StrokeThickness = 0,
                BackgroundColor = Color.FromRgba(0, 0, 0, 160), // semi-transparent black
                StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle 
                { 
                    CornerRadius = new CornerRadius(0, 0, 12, 12) 
                },
                VerticalOptions = LayoutOptions.End,
                Content         = titleLabel,
            };

            // Options button overlayed on the top right
            var moreIcon = new Label
            {
                Text            = "\uE5D4", // more_vert
                FontFamily      = "MaterialSymbols",
                FontSize        = 16,
                TextColor       = Colors.White,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions   = LayoutOptions.Center,
            };

            var moreBtn = new Border
            {
                StrokeThickness = 0,
                BackgroundColor = Color.FromRgba(0, 0, 0, 120),
                StrokeShape     = new Microsoft.Maui.Controls.Shapes.Ellipse(),
                WidthRequest    = 24,
                HeightRequest   = 24,
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.Start,
                Margin          = new Thickness(4),
                Content         = moreIcon,
            };

            moreBtn.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    await moreBtn.ScaleToAsync(0.85, 70, Easing.CubicOut);
                    await moreBtn.ScaleToAsync(1.0,  70, Easing.SpringOut);
                    OptionsRequested?.Invoke(_entry);
                })
            });

            // Checkmark overlay (top-left, visible when selected)
            var checkLabel = new Label
            {
                Text              = "\uE876",
                FontFamily        = "MaterialSymbols",
                FontSize          = 14,
                TextColor         = Colors.White,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions   = LayoutOptions.Center,
            };

            var checkOverlay = new Border
            {
                StrokeThickness   = 0,
                BackgroundColor   = Color.FromRgba(0, 0, 0, 160),
                StrokeShape       = new Microsoft.Maui.Controls.Shapes.Ellipse(),
                WidthRequest      = 24,
                HeightRequest     = 24,
                HorizontalOptions = LayoutOptions.Start,
                VerticalOptions   = LayoutOptions.Start,
                Margin            = new Thickness(4),
                Content           = checkLabel,
                IsVisible         = isSelected,
            };

            var cardGrid = new Grid();
            cardGrid.Add(coverView);
            cardGrid.Add(titleOverlay);
            cardGrid.Add(moreBtn);
            cardGrid.Add(checkOverlay);

            var card = new Border
            {
                StrokeThickness = isSelected ? 3 : 1,
                StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Padding         = new Thickness(0),
                Content         = cardGrid,
            };
            card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
            if (isSelected)
                card.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            else if (fileExists)
                card.SetDynamicResource(Border.StrokeProperty, "Stroke");
            else
                card.SetDynamicResource(Border.StrokeProperty, "Warning");

            card.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    await card.ScaleToAsync(0.95, 60, Easing.CubicOut);
                    await card.ScaleToAsync(1.0,  60, Easing.SpringOut);
                    OpenRequested?.Invoke(_entry);
                })
            });

            // Long-press gesture recognizer
            CancellationTokenSource? lpCts = null;
            Point pressStartPoint = Point.Zero;
            var pointerGesture = new PointerGestureRecognizer();

            pointerGesture.PointerPressed += async (s, e) =>
            {
                try
                {
                    lpCts?.Cancel();
                    lpCts?.Dispose();
                    var pt = e.GetPosition(card);
                    pressStartPoint = pt ?? Point.Zero;

                    var cts = new CancellationTokenSource();
                    lpCts = cts;

                    try
                    {
                        await Task.Delay(600, cts.Token);

#if ANDROID
#pragma warning disable CA1416
                        try
                        {
                            if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.S)
                            {
                                var vm = global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.VibratorManagerService) as global::Android.OS.VibratorManager;
                                var vib = vm?.DefaultVibrator;
                                if (vib?.HasVibrator == true)
                                    vib.Vibrate(global::Android.OS.VibrationEffect.CreateOneShot(50, global::Android.OS.VibrationEffect.DefaultAmplitude));
                            }
                            else
                            {
#pragma warning disable CA1422
                                var vib = global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.VibratorService) as global::Android.OS.Vibrator;
                                if (vib?.HasVibrator == true)
                                    vib.Vibrate(global::Android.OS.VibrationEffect.CreateOneShot(50, global::Android.OS.VibrationEffect.DefaultAmplitude));
#pragma warning restore CA1422
                            }
                        }
                        catch { }
#pragma warning restore CA1416
#endif

                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            LongPressRequested?.Invoke(_entry);
                        });
                    }
                    catch (OperationCanceledException) { }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryCard] PointerPressed compact: {ex.Message}");
                }
            };

            void CancelLpCompact()
            {
                try { if (lpCts != null && !lpCts.IsCancellationRequested) lpCts.Cancel(); }
                catch { }
            }

            pointerGesture.PointerMoved += (s, e) =>
            {
                var cur = e.GetPosition(card);
                if (cur.HasValue)
                {
                    double dx = Math.Abs(cur.Value.X - pressStartPoint.X);
                    double dy = Math.Abs(cur.Value.Y - pressStartPoint.Y);
                    if (dx > 8 || dy > 8) CancelLpCompact();
                }
                else
                {
                    CancelLpCompact();
                }
            };

            pointerGesture.PointerExited   += (s, e) => CancelLpCompact();
            pointerGesture.PointerReleased += (s, e) => CancelLpCompact();

            card.GestureRecognizers.Add(pointerGesture);

            Content = card;
        }
        else
        {
            // ── List view (standard layout) ──────────────────────────────────
            View coverView;
            if (hasCover)
            {
                var img = new Image
                {
                    Source            = HistoryService.GetCoverImageSource(entry.CoverLocalPath),
                    Aspect            = Aspect.AspectFill,
                    WidthRequest      = 60,
                    HeightRequest     = 90,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions   = LayoutOptions.Center,
                };
                coverView = new Border
                {
                    StrokeThickness = 0,
                    StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
                    WidthRequest    = 60,
                    HeightRequest   = 90,
                    Content         = img,
                };
                ((Border)coverView).SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            }
            else
            {
                var lilyImg = new Image
                {
                    Source            = HistoryService.GetCoverImageSource(null),
                    Aspect            = Aspect.AspectFit,
                    WidthRequest      = 32,
                    HeightRequest     = 32,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions   = LayoutOptions.Center,
                    Opacity           = 0.45,
                };

                coverView = new Border
                {
                    StrokeThickness = 0,
                    StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
                    WidthRequest    = 60,
                    HeightRequest   = 90,
                    Content         = lilyImg,
                };
                ((Border)coverView).SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            }

            var titleLabel = new Label
            {
                Text          = entry.Title,
                FontSize      = 14,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines      = 2,
            };
            titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

            var authorLabel = new Label
            {
                Text          = string.IsNullOrWhiteSpace(entry.Author) ? "" : entry.Author,
                FontSize      = 12,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines      = 1,
                IsVisible     = !string.IsNullOrWhiteSpace(entry.Author),
            };
            authorLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

            var metaLabel = new Label
            {
                Text     = $"{entry.ChapterCount} chapters  ·  {entry.CompletedAt:MMM d, yyyy}",
                FontSize = 11,
            };
            metaLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

            string iconChar  = fileExists ? "\uE876" : "\uE5CD";
            string labelText = fileExists ? " File available" : " File missing / moved";
            string colorKey  = fileExists ? "Success" : "Warning";

            var fileLabel = new Label { FontSize = 11 };
            fileLabel.SetDynamicResource(Label.TextColorProperty, colorKey);
            fileLabel.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span
                    {
                        Text       = iconChar,
                        FontFamily = "MaterialSymbols",
                        FontSize   = 12,
                    },
                    new Span
                    {
                        Text     = labelText,
                        // No FontFamily → inherits app default font
                    },
                }
            };

            var textStack = new VerticalStackLayout
            {
                Spacing         = 4,
                VerticalOptions = LayoutOptions.Center,
                Children        = { titleLabel, authorLabel, metaLabel, fileLabel }
            };

            var moreIcon = new Label
            {
                Text            = "\uE5D4", // more_vert
                FontFamily      = "MaterialSymbols",
                FontSize        = 20,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions   = LayoutOptions.Center,
            };
            moreIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");

            var moreBtn = new Border
            {
                StrokeThickness = 0,
                BackgroundColor = Colors.Transparent,
                WidthRequest    = 40,
                HeightRequest   = 40,
                VerticalOptions = LayoutOptions.Center,
                Content         = moreIcon,
            };

            moreBtn.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    await moreBtn.ScaleToAsync(0.85, 70, Easing.CubicOut);
                    await moreBtn.ScaleToAsync(1.0,  70, Easing.SpringOut);
                    OptionsRequested?.Invoke(_entry);
                })
            });

            var contentGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition { Width = GridLength.Auto }, // coverView
                    new ColumnDefinition { Width = GridLength.Star }, // textStack
                    new ColumnDefinition { Width = GridLength.Auto }, // moreBtn
                },
                ColumnSpacing = 14,
                Padding       = new Thickness(12),
            };
            contentGrid.Add(coverView,   0, 0);
            contentGrid.Add(textStack,   1, 0);
            contentGrid.Add(moreBtn,     2, 0);

            var card = new Border
            {
                StrokeThickness = isSelected ? 3 : 1,
                StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
                Padding         = new Thickness(0),
                Content         = contentGrid,
            };
            card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
            if (isSelected)
                card.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            else if (fileExists)
                card.SetDynamicResource(Border.StrokeProperty, "Stroke");
            else
                card.SetDynamicResource(Border.StrokeProperty, "Warning");

            card.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    await card.ScaleToAsync(0.97, 60, Easing.CubicOut);
                    await card.ScaleToAsync(1.0,  60, Easing.SpringOut);
                    OpenRequested?.Invoke(_entry);
                })
            });

            // Long-press gesture recognizer
            CancellationTokenSource? lpCts = null;
            Point pressStartPoint = Point.Zero;
            var pointerGesture = new PointerGestureRecognizer();

            pointerGesture.PointerPressed += async (s, e) =>
            {
                try
                {
                    lpCts?.Cancel();
                    lpCts?.Dispose();
                    var pt = e.GetPosition(card);
                    pressStartPoint = pt ?? Point.Zero;

                    var cts = new CancellationTokenSource();
                    lpCts = cts;

                    try
                    {
                        await Task.Delay(600, cts.Token);

#if ANDROID
#pragma warning disable CA1416
                        try
                        {
                            if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.S)
                            {
                                var vm = global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.VibratorManagerService) as global::Android.OS.VibratorManager;
                                var vib = vm?.DefaultVibrator;
                                if (vib?.HasVibrator == true)
                                    vib.Vibrate(global::Android.OS.VibrationEffect.CreateOneShot(50, global::Android.OS.VibrationEffect.DefaultAmplitude));
                            }
                            else
                            {
#pragma warning disable CA1422
                                var vib = global::Android.App.Application.Context.GetSystemService(global::Android.Content.Context.VibratorService) as global::Android.OS.Vibrator;
                                if (vib?.HasVibrator == true)
                                    vib.Vibrate(global::Android.OS.VibrationEffect.CreateOneShot(50, global::Android.OS.VibrationEffect.DefaultAmplitude));
#pragma warning restore CA1422
                            }
                        }
                        catch { }
#pragma warning restore CA1416
#endif

                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            LongPressRequested?.Invoke(_entry);
                        });
                    }
                    catch (OperationCanceledException) { }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryCard] PointerPressed list: {ex.Message}");
                }
            };

            void CancelLpList()
            {
                try { if (lpCts != null && !lpCts.IsCancellationRequested) lpCts.Cancel(); }
                catch { }
            }

            pointerGesture.PointerMoved += (s, e) =>
            {
                var cur = e.GetPosition(card);
                if (cur.HasValue)
                {
                    double dx = Math.Abs(cur.Value.X - pressStartPoint.X);
                    double dy = Math.Abs(cur.Value.Y - pressStartPoint.Y);
                    if (dx > 8 || dy > 8) CancelLpList();
                }
                else
                {
                    CancelLpList();
                }
            };

            pointerGesture.PointerExited   += (s, e) => CancelLpList();
            pointerGesture.PointerReleased += (s, e) => CancelLpList();

            card.GestureRecognizers.Add(pointerGesture);

            Content = card;
        }
    }
}
