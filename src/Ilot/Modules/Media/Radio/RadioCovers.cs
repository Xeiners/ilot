using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Ilot.Modules.Media.Radio;

/// <summary>
/// The stations' covers: each station's own artwork, fetched the first time it is shown, made a 256 px square JPEG (a few
/// dozen KB) and kept in <c>%LOCALAPPDATA%\Ilot\Radio</c>: never fetched again. The track's cover, when a station gives one
/// (Nightwave Plaza), is fetched as it starts, and only kept in memory.
/// </summary>
public sealed class RadioCovers : IDisposable
{
    private const uint Size = 256;

    // Kept as long as Ilot runs: a cover asked for twice is fetched (or read) once.
    private readonly Dictionary<string, Task<string?>> _files = [];
    private readonly Dictionary<string, Task<MediaArtwork?>> _artworks = [];
    private HttpClient? _http;

    public static string Folder { get; } = Path.Combine(AppData.Folder, "Radio");

    /// <summary>The station's cover on disk, if it was fetched already (else null: <see cref="FetchAsync"/>).</summary>
    public static string? CachedPath(RadioStation station)
    {
        string path = PathOf(station);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The station's cover on disk: fetched and kept if it is not yet. Null if it cannot be had (offline…).</summary>
    public Task<string?> FetchAsync(RadioStation station)
    {
        if (CachedPath(station) is { } path)
        {
            return Task.FromResult<string?>(path);
        }

        if (!_files.TryGetValue(station.Id, out var task) || (task.IsCompleted && task.Result is null))
        {
            task = _files[station.Id] = DownloadAsync(station);
        }

        return task;
    }

    /// <summary>The station's cover as the player shows it (its bytes, its colour for the glow).</summary>
    public Task<MediaArtwork?> ArtworkAsync(RadioStation station)
    {
        if (!_artworks.TryGetValue(station.Id, out var task) || (task.IsCompleted && task.Result is null))
        {
            task = _artworks[station.Id] = ReadArtworkAsync(station);
        }

        return task;
    }

    /// <summary>A track's cover, from its address (not kept on disk): null if it cannot be had.</summary>
    public async Task<MediaArtwork?> TrackArtworkAsync(string url)
    {
        try
        {
            var bytes = await SquareAsync(await Http.GetByteArrayAsync(url));
            return new MediaArtwork(bytes, "radio-track:" + url, await ArtworkPalette.ExtractAccentAsync(bytes));
        }
        catch (Exception ex) // Offline, a broken image: the station without its cover, nothing worse.
        {
            Debug.WriteLine($"[Radio] Track cover not had: {ex.Message}");
            return null;
        }
    }

    public void Dispose() => _http?.Dispose();

    private HttpClient Http => _http ??= CreateHttp();

    private static string PathOf(RadioStation station) => Path.Combine(Folder, station.Id + ".jpg");

    private async Task<MediaArtwork?> ReadArtworkAsync(RadioStation station)
    {
        if (await FetchAsync(station) is not { } path)
        {
            return null;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            return new MediaArtwork(bytes, "radio:" + station.Id, await ArtworkPalette.ExtractAccentAsync(bytes));
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"[Radio] Cover not read: {ex.Message}");
            return null;
        }
    }

    private async Task<string?> DownloadAsync(RadioStation station)
    {
        try
        {
            var bytes = await SquareAsync(await Http.GetByteArrayAsync(station.CoverUrl));
            Directory.CreateDirectory(Folder);
            string path = PathOf(station);
            string part = path + ".part";
            await File.WriteAllBytesAsync(part, bytes);
            File.Move(part, path, overwrite: true);
            return path;
        }
        catch (Exception ex) // Offline, a broken image, a full disk: the station without its cover, nothing worse.
        {
            Debug.WriteLine($"[Radio] Cover of {station.Id} not had: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Any image made a <see cref="Size"/> px square JPEG: scaled so its short side fits, the middle kept. Transparent parts
    /// turn black, as the notch.
    /// </summary>
    private static async Task<byte[]> SquareAsync(byte[] image)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(image.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        double scale = (double)Size / Math.Min(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
        uint width = Math.Max(Size, (uint)Math.Round(decoder.OrientedPixelWidth * scale));
        uint height = Math.Max(Size, (uint)Math.Round(decoder.OrientedPixelHeight * scale));
        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant,
            Bounds = new BitmapBounds { X = (width - Size) / 2, Y = (height - Size) / 2, Width = Size, Height = Size },
        };
        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.9f, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, Size, Size, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();

        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Ilot/1.0");
        return http;
    }
}
