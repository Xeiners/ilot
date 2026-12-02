using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Ilot.Composition;
using Ilot.Controls;
using Ilot.Localization;
using Ilot.Notch;
using Ilot.Settings;

namespace Ilot.Modules.Media.Radio;

/// <summary>
/// The lofi radio, under the player: its bar (the radio, its quality in three segments, its rate, its volume) and, on
/// demand, its stations: the season's (Noël in December…) and the ambiances, three stations each, with their covers.
/// Choosing one plays it and folds the stations away.
/// </summary>
/// <remarks>
/// Everything moves on the compositor: the stations fade in as the notch grows down to show them (the notch's own
/// spring), the chevron turns, the quality's light slides. Expressions see this panel's state as <c>r</c>. The covers are
/// fetched once (see <see cref="RadioCovers"/>), then decoded small, once each.
/// </remarks>
public sealed partial class RadioPanel : UserControl
{
    /// <summary>The bar's height: what the player's tab always has more than the usual open notch.</summary>
    public const double BarHeight = 50;

    /// <summary>The stations' height, under the bar, while they show.</summary>
    public const double PickerHeight = 128;

    private const double SegmentWidth = 56;
    private const int CardCover = 52;
    private const double DefaultVolume = 0.8;

    private static readonly RadioQuality[] Qualities = [RadioQuality.Low, RadioQuality.Medium, RadioQuality.High];

    private readonly RadioPlayer _radio;
    private readonly RadioCovers _covers;
    private readonly AppSettings _settings;
    private readonly NotchContext _context;
    private readonly CompositionPropertySet _state;
    private readonly SpringChannel _open;
    private readonly SpringChannel _quality;
    private readonly MotionButton[] _qualityButtons;
    private readonly Dictionary<string, BitmapImage> _coverImages = [];
    private readonly List<(RadioMood Mood, MotionButton Button)> _moodButtons = [];
    private RadioMood _mood;
    private IDisposable? _volumeHold;
    private double _volumeBeforeMute = DefaultVolume;

    public RadioPanel(RadioPlayer radio, RadioCovers covers, AppSettings settings, NotchContext context, string tabBloom)
    {
        _radio = radio;
        _covers = covers;
        _settings = settings;
        _context = context;
        InitializeComponent();
        Loc.Apply(this);
        BarRow.Height = new GridLength(BarHeight);
        PickerRow.Height = new GridLength(PickerHeight);

        var compositor = context.Motion.Compositor;
        _state = compositor.CreatePropertySet();
        _open = new SpringChannel(_state, "Open", 0);
        _quality = new SpringChannel(_state, "Q", Array.IndexOf(Qualities, radio.Quality));
        _mood = RadioCatalog.FindMood(settings.RadioMood, DateTime.Now) ?? RadioCatalog.SeasonAt(DateTime.Now);

        _qualityButtons = [.. Qualities.Select(CreateQualityButton)];
        foreach (var button in _qualityButtons)
        {
            QualityButtons.Children.Add(button);
        }

        // The bar blooms in with the player's controls; the stations a little after, and only while open.
        var bar = VisualOf(Bar);
        Bind($"Clamp((n.Expansion - 0.55) * 2.6, 0, 1) * {tabBloom}").Start(bar, "Opacity");
        Bind("Vector3(0, (1 - n.Progress) * -8, 0)").Start(bar, "Translation");
        var picker = VisualOf(Picker);
        Bind($"Clamp((n.Expansion - 0.6) * 2.6, 0, 1) * {tabBloom} * Clamp(r.Open, 0, 1)").Start(picker, "Opacity");
        Bind("Vector3(0, (1 - Clamp(r.Open, 0, 1)) * -12, 0)").Start(picker, "Translation");
        var chevron = VisualOf(Chevron);
        Chevron.SizeChanged += (_, _) => chevron.CenterPoint = new Vector3((float)Chevron.ActualWidth / 2, (float)Chevron.ActualHeight / 2, 0);
        Bind("r.Open * 180").Start(chevron, "RotationAngleInDegrees");
        Bind("Vector3(r.Q * sw, 0, 0)").With("sw", SegmentWidth).Start(VisualOf(QualityLight), "Translation");
        QualityLight.Width = SegmentWidth;

        RadioButton.Click += (_, _) => SetOpen(!IsOpen);
        StopButton.Click += (_, _) =>
        {
            _radio.Stop();
            SetOpen(false);
        };

        MuteButton.Click += (_, _) => ToggleMute();
        VolumeScrubber.Scrubbing += (_, fraction) =>
        {
            // Dragging may wander outside of the notch: it stays open until let go.
            _volumeHold ??= _context.HoldOpen();
            _settings.RadioVolume = fraction;
        };
        VolumeScrubber.SeekRequested += (_, fraction) =>
        {
            _volumeHold?.Dispose();
            _volumeHold = null;
            _settings.RadioVolume = fraction;
        };

        _radio.Changed += (_, _) => Refresh();
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.RadioQuality))
            {
                _quality.AnimateTo(Array.IndexOf(Qualities, _radio.Quality), Motion.Select);
                Refresh();
            }
            else if (e.PropertyName == nameof(AppSettings.RadioVolume))
            {
                ShowVolume();
            }
        };

        // Closed, or another tab: the stations fold away, the next opening is the usual one.
        context.ExpandedChanged += (_, _) => FoldIfHidden();
        context.SelectionChanged += (_, _) => FoldIfHidden();
        Refresh();
        ShowVolume();
    }

    /// <summary>The stations show (the notch is taller: see MediaView.OpenShape).</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The stations shown or folded: the notch's shape follows.</summary>
    public event EventHandler? OpenChanged;

    public void SetOpen(bool open)
    {
        if (open == IsOpen)
        {
            return;
        }

        IsOpen = open;
        if (open)
        {
            ShowMoods();
        }

        _open.AnimateTo(open ? 1 : 0, open ? Motion.Reflow : Motion.Fade);
        OpenChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FoldIfHidden()
    {
        if (!_context.IsVisible)
        {
            SetOpen(false);
        }
    }

    // ── The bar ─────────────────────────────────────────────────────────────────────────────────────────────

    private void Refresh()
    {
        var station = _radio.Station;
        RadioLabel.Text = station?.Name ?? Loc.T("Radio lofi");
        ButtonCover.Visibility = station is null ? Visibility.Collapsed : Visibility.Visible;
        RadioButton.Padding = new Thickness(station is null ? 14 : 5, 0, 12, 0);
        if (station is not null)
        {
            ShowCover(ButtonCoverImage, station);
        }

        StopButton.Visibility = VolumePanel.Visibility = station is null ? Visibility.Collapsed : Visibility.Visible;
        RateText.Text = RateOf(station ?? RadioCatalog.Find(_settings.RadioStation), _radio.Quality);

        for (int i = 0; i < Qualities.Length; i++)
        {
            _qualityButtons[i].Foreground = Qualities[i] == _radio.Quality ? Primary : Secondary;
        }

        if (IsOpen)
        {
            ShowStations();
        }
    }

    /// <summary>« 64 kbps · 29 Mo/h » (an estimate: a stream's hour, at its rate); without a station, what the quality spans across them.</summary>
    private static string RateOf(RadioStation? station, RadioQuality quality)
    {
        string perHour = Loc.T("Mo/h");
        if (station is not null)
        {
            int kbps = station.StreamFor(quality).Kbps;
            return $"{kbps} kbps · {RadioCatalog.MegabytesPerHour(kbps)} {perHour}";
        }

        var rates = RadioCatalog.Stations.Select(each => each.StreamFor(quality).Kbps).ToList();
        int low = rates.Min(), high = rates.Max();
        return $"{low}–{high} kbps · {RadioCatalog.MegabytesPerHour(low)}–{RadioCatalog.MegabytesPerHour(high)} {perHour}";
    }

    private MotionButton CreateQualityButton(RadioQuality quality)
    {
        string name = quality switch
        {
            RadioQuality.Low => Loc.T("Basse"),
            RadioQuality.High => Loc.T("Haute"),
            _ => Loc.IsEnglish ? "Medium" : "Moyenne", // « Moyenne » alone is « Average » elsewhere (the grades).
        };
        var button = new MotionButton
        {
            Style = (Style)Application.Current.Resources["NotchPillButtonStyle"],
            Width = SegmentWidth,
            Height = 26,
            MinWidth = 0,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            FontSize = 12,
            Content = name,
        };
        SetName(button, Loc.T("Qualité") + " " + name);
        ToolTipService.SetToolTip(button, RateOf(null, quality));
        button.Click += (_, _) => _settings.RadioQuality = quality switch
        {
            RadioQuality.Low => AppSettings.RadioLow,
            RadioQuality.High => AppSettings.RadioHigh,
            _ => AppSettings.RadioMedium,
        };
        return button;
    }

    // ── Volume ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The radio's volume on its bar, and its speaker: crossed out at 0.</summary>
    private void ShowVolume()
    {
        double volume = _settings.RadioVolume;
        if (!VolumeScrubber.IsScrubbing)
        {
            VolumeScrubber.ShowProgress(volume, TimeSpan.Zero, isPlaying: false);
        }

        MuteGlyph.Glyph = volume <= 0 ? "" : volume < 0.34 ? "" : volume < 0.67 ? "" : "";
    }

    /// <summary>The speaker: silence, then back to where it was.</summary>
    private void ToggleMute()
    {
        if (_settings.RadioVolume > 0)
        {
            _volumeBeforeMute = _settings.RadioVolume;
            _settings.RadioVolume = 0;
        }
        else
        {
            _settings.RadioVolume = _volumeBeforeMute > 0 ? _volumeBeforeMute : DefaultVolume;
        }
    }

    // ── The stations ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The moods of the day (the season's first: it changes with the date), the one shown: the mood of the station heard if
    /// it has it, else the one last looked at, else the season's.
    /// </summary>
    private void ShowMoods()
    {
        var now = DateTime.Now;
        var moods = RadioCatalog.MoodsAt(now);
        _mood = RadioCatalog.FindMood(_settings.RadioMood, now) ?? moods[0];
        if (_radio.Station is { } station && !_mood.StationIds.Contains(station.Id))
        {
            _mood = moods.FirstOrDefault(mood => mood.StationIds.Contains(station.Id)) ?? _mood;
        }

        Moods.Children.Clear();
        _moodButtons.Clear();
        foreach (var mood in moods)
        {
            var button = new MotionButton
            {
                Style = (Style)Application.Current.Resources["NotchPillButtonStyle"],
                Height = 28,
                MinWidth = 0,
                Padding = new Thickness(14, 0, 14, 0),
                Content = Loc.T(mood.Name),
            };
            SetName(button, Loc.T(mood.Name));
            button.Click += (_, _) =>
            {
                _mood = mood;
                _settings.RadioMood = mood.Id;
                ShowStations();
            };
            _moodButtons.Add((mood, button));
            Moods.Children.Add(button);
        }

        ShowStations();
    }

    /// <summary>The moods (the chosen one lit, like the notch's tabs) and the chosen mood's stations, the one heard marked.</summary>
    private void ShowStations()
    {
        foreach (var (mood, button) in _moodButtons)
        {
            bool chosen = mood == _mood;
            button.Background = chosen ? (Brush)Application.Current.Resources["NotchPillBrush"] : new SolidColorBrush(Colors.Transparent);
            button.Foreground = chosen ? Primary : Secondary;
        }

        Stations.Children.Clear();
        int column = 0;
        foreach (var station in RadioCatalog.StationsOf(_mood).Take(Stations.ColumnDefinitions.Count))
        {
            var card = CreateStationCard(station);
            Grid.SetColumn(card, column++);
            Stations.Children.Add(card);
        }
    }

    private MotionButton CreateStationCard(RadioStation station)
    {
        bool heard = station == _radio.Station && _radio.WantsSound;

        var image = new Image { Stretch = Stretch.UniformToFill };
        var cover = new Border
        {
            Width = CardCover,
            Height = CardCover,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["NotchPlaceholderBrush"],
            Child = image,
        };
        ShowCover(image, station);

        // The station heard: a small red dot before its name, as « EN DIRECT » in the player.
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (heard)
        {
            name.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 77, 79)),
            });
        }

        name.Children.Add(new TextBlock
        {
            Text = station.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Primary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(name);
        text.Children.Add(new TextBlock
        {
            Text = Loc.T(station.Tagline),
            FontSize = 11.5,
            Foreground = Secondary,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var layout = new Grid { Margin = new Thickness(6), ColumnSpacing = 10 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(cover);
        Grid.SetColumn(text, 1);
        layout.Children.Add(text);

        var card = new MotionButton
        {
            Style = (Style)Application.Current.Resources["NotchCardButtonStyle"],
            Background = new SolidColorBrush(Colors.Transparent),
            Content = layout,
            HoverScale = 0.03,
            PressScale = 0.05,
        };
        SetName(card, $"{station.Name}, {Loc.T(station.Tagline)}");
        ToolTipService.SetToolTip(card, RateOf(station, _radio.Quality));
        card.Click += (_, _) =>
        {
            _radio.Play(station);
            SetOpen(false);
        };
        return card;
    }

    /// <summary>
    /// The station's cover in <paramref name="image"/>: decoded once (small), fetched first if it is not on disk yet; the
    /// placeholder's grey meanwhile, or for good when offline.
    /// </summary>
    private async void ShowCover(Image image, RadioStation station)
    {
        if (_coverImages.TryGetValue(station.Id, out var known))
        {
            image.Source = known;
            return;
        }

        if ((RadioCovers.CachedPath(station) ?? await _covers.FetchAsync(station)) is not { } path)
        {
            return;
        }

        if (!_coverImages.TryGetValue(station.Id, out var bitmap))
        {
            bitmap = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = CardCover };
            try
            {
                using var stream = File.OpenRead(path);
                await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            }
            catch (Exception)
            {
                return; // A damaged file: the grey square.
            }

            _coverImages[station.Id] = bitmap;
        }

        image.Source = bitmap;
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────────

    private static Brush Primary => (Brush)Application.Current.Resources["NotchPrimaryTextBrush"];

    private static Brush Secondary => (Brush)Application.Current.Resources["NotchSecondaryTextBrush"];

    private static void SetName(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);

    private CompositionExpression Bind(string expression) => _context.Bind(expression).With("r", _state);

    private static Visual VisualOf(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        return ElementCompositionPreview.GetElementVisual(element);
    }
}
