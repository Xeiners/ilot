using Microsoft.UI.Xaml;
using Ilot.Modules.Media.Audio;
using Ilot.Modules.Media.Lyrics;
using Ilot.Modules.Media.Radio;
using Ilot.Notch;
using Ilot.Settings;
using Ilot.Localization;

namespace Ilot.Modules.Media;

/// <summary>Mini player for whatever is playing on the system (or the lofi radio): live audio visualizer and synced lyrics.</summary>
public sealed class MediaModule(
    MediaViewModel viewModel,
    LyricsViewModel lyrics,
    IAudioSpectrumService spectrum,
    IAudioService audio,
    AudioDeviceMonitor devices,
    VolumeWatcher volume,
    AppSettings settings,
    RadioPlayer radio,
    RadioCovers covers) : INotchModule
{
    private MediaView? _view;

    public string Title => Loc.T("Média");

    public string Glyph => "";

    /// <summary>Taller than the usual open notch: the radio's bar under the player, and its stations while shown.</summary>
    public NotchShape? OpenShape => _view?.OpenShape;

    public FrameworkElement CreateView(NotchContext context) =>
        _view = new MediaView(viewModel, lyrics, spectrum, audio, devices, volume, settings, radio, covers, context);
}
