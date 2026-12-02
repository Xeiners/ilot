namespace Ilot.Modules.Media.Radio;

/// <summary>How much of the connection the radio may take: what a station streams at each level, its real bit rate.</summary>
public enum RadioQuality
{
    /// <summary>The smallest stream (32 to 96 kbps, about 14 to 43 MB an hour): a phone's data, a slow network.</summary>
    Low,

    /// <summary>The usual (64 to 128 kbps, about 29 to 58 MB an hour): already clean on lofi, soft music.</summary>
    Medium,

    /// <summary>The best each station offers (128 to 256 kbps, about 58 to 115 MB an hour).</summary>
    High,
}

/// <summary>
/// A family of stations: an ambiance (Lofi, Chill…) or the season's (Noël, Été…), which changes with the date by itself.
/// A station may be in several.
/// </summary>
public sealed record RadioMood(string Id, string Name, IReadOnlyList<string> StationIds);

/// <summary>One stream of a station: its addresses (mirrors, tried in turn when one fails) and its bit rate.</summary>
public sealed record RadioStream(int Kbps, string Codec, params string[] Urls);

/// <summary>Where a station tells the track it plays, if it does (read now and then while it plays: a few KB).</summary>
public enum RadioNowPlaying
{
    None,
    SomaFm,
    NightwavePlaza,
}

/// <summary>A live station: its streams for each <see cref="RadioQuality"/>, and its cover (the station's own artwork).</summary>
public sealed record RadioStation(
    string Id,
    string Name,
    string Tagline,
    RadioStream Low,
    RadioStream Medium,
    RadioStream High,
    string CoverUrl,
    RadioNowPlaying NowPlaying = RadioNowPlaying.None,
    string? NowPlayingId = null)
{
    public RadioStream StreamFor(RadioQuality quality) => quality switch
    {
        RadioQuality.Low => Low,
        RadioQuality.High => High,
        _ => Medium,
    };
}

/// <summary>
/// The stations Ilot offers: few, chosen, free to listen to, without ads, each checked to open in Windows' own player (MP3
/// or AAC: no codec to install), each with its own cover. SomaFM (listener-supported, San Francisco) streams every channel at
/// 32, 64 and 128 kbps (and 256 for some) from several mirrors, and draws a cover for each; bigFM and Nightwave Plaza from
/// one address each.
/// </summary>
public static class RadioCatalog
{
    public static IReadOnlyList<RadioStation> Stations { get; } =
    [
        new("bigfm-lofifocus", "LoFi Focus", "Lofi hip-hop pour se concentrer",
            new(64, "AAC+", "https://stream.bigfm.de/lofifocus/aac-64/radiobrowser"),
            new(128, "MP3", "https://stream.bigfm.de/lofifocus/mp3-128/radiobrowser"),
            new(128, "MP3", "https://stream.bigfm.de/lofifocus/mp3-128/radiobrowser"),
            "https://image.atsw.de/atsw/production/2022-12/LoFi%20Focus_1600x1600Px.jpg"),
        Soma("fluid", "Fluid", "Hip-hop instrumental, future soul", "jpg"),
        Soma("beatblender", "Beat Blender", "Deep house et downtempo, tard le soir", "png"),
        Soma("groovesalad", "Groove Salad", "Downtempo et ambient groovy", "png", hifi: true),
        Soma("gsclassic", "Groove Salad Classic", "Le chill des années 2000", "jpg"),
        Soma("lush", "Lush", "Voix douces, touches électroniques", "png"),
        Soma("dronezone", "Drone Zone", "Nappes ambient, sans rythme", "png", hifi: true),
        Soma("deepspaceone", "Deep Space One", "Ambient spatial et profond", "png"),
        Soma("synphaera", "Synphaera", "Ambient électronique, en apesanteur", "jpg", hifi: true),
        new("plaza", "Nightwave Plaza", "Vaporwave et future funk",
            new(96, "MP3", "https://radio.plaza.one/mp3_low"),
            new(96, "MP3", "https://radio.plaza.one/mp3_low"),
            new(128, "MP3", "https://radio.plaza.one/mp3"),
            "https://plaza.one/icons/apple-touch-icon.png",
            RadioNowPlaying.NightwavePlaza),
        Soma("vaporwaves", "Vaporwaves", "Rétro, néons et cassettes", "png"),
        Soma("bossa", "Bossa Beyond", "Bossa nova et jazz brésilien", "jpg", hifi: true),
        Soma("sonicuniverse", "Sonic Universe", "Jazz moderne, doux et libre", "png", hifi: true),
        Soma("illstreet", "Illinois Street Lounge", "Lounge rétro et exotica", "jpg"),
        Soma("christmas", "Christmas Lounge", "Le chill de Noël, lounge d'hiver", "png", hifi: true),
        Soma("deptstore", "Department Store Christmas", "Le Noël des grands magasins d'antan", "png", hifi: true),
        Soma("jollysoul", "Jolly Ol' Soul", "Noël soul et vintage", "png"),
        Soma("tikitime", "Tiki Time", "Rythmes des îles, à l'heure du cocktail", "jpg", hifi: true),
        Soma("seventies", "Left Coast 70s", "Rock doux des années 70, côte Ouest", "jpg"),
        Soma("folkfwd", "Folk Forward", "Folk indé et acoustique", "png"),
    ];

    /// <summary>The ambiances, always there.</summary>
    public static IReadOnlyList<RadioMood> Ambiances { get; } =
    [
        new("lofi", "Lofi", ["bigfm-lofifocus", "soma-fluid", "soma-beatblender"]),
        new("chill", "Chill", ["soma-groovesalad", "soma-gsclassic", "soma-lush"]),
        new("focus", "Focus", ["soma-dronezone", "soma-deepspaceone", "soma-synphaera"]),
        new("night", "Nuit", ["plaza", "soma-vaporwaves", "soma-beatblender"]),
        new("cafe", "Café", ["soma-bossa", "soma-sonicuniverse", "soma-illstreet"]),
    ];

    /// <summary>The seasons: one at a time is offered, the one of the day (see <see cref="SeasonAt"/>).</summary>
    public static IReadOnlyList<RadioMood> Seasons { get; } =
    [
        new("noel", "Noël", ["soma-christmas", "soma-deptstore", "soma-jollysoul"]),
        new("winter", "Hiver", ["soma-dronezone", "soma-synphaera", "soma-sonicuniverse"]),
        new("spring", "Printemps", ["soma-lush", "soma-bossa", "soma-folkfwd"]),
        new("summer", "Été", ["soma-tikitime", "soma-seventies", "soma-illstreet"]),
        new("autumn", "Automne", ["soma-folkfwd", "soma-gsclassic", "soma-sonicuniverse"]),
    ];

    /// <summary>
    /// The season of <paramref name="date"/>: Noël from 1 December to Epiphany (6 January), then winter until 19 March,
    /// spring until 20 June, summer until 22 September, autumn until the end of November.
    /// </summary>
    public static RadioMood SeasonAt(DateTime date)
    {
        string id = (date.Month, date.Day) switch
        {
            (12, _) or (1, <= 6) => "noel",
            (1, _) or (2, _) or (3, < 20) => "winter",
            (3, _) or (4, _) or (5, _) or (6, < 21) => "spring",
            (6, _) or (7, _) or (8, _) or (9, < 23) => "summer",
            _ => "autumn",
        };
        return Seasons.First(season => season.Id == id);
    }

    /// <summary>What the stations' list offers on <paramref name="date"/>: the season's, then the ambiances.</summary>
    public static IReadOnlyList<RadioMood> MoodsAt(DateTime date) => [SeasonAt(date), .. Ambiances];

    /// <summary>A mood offered on <paramref name="date"/> (a past season is no longer: null).</summary>
    public static RadioMood? FindMood(string? id, DateTime date) => MoodsAt(date).FirstOrDefault(mood => mood.Id == id);

    public static RadioStation? Find(string? id) => Stations.FirstOrDefault(station => station.Id == id);

    public static IReadOnlyList<RadioStation> StationsOf(RadioMood mood) =>
        [.. mood.StationIds.Select(Find).OfType<RadioStation>()];

    /// <summary>About how much a stream of <paramref name="kbps"/> takes in an hour, in megabytes (kbps × 0.45).</summary>
    public static int MegabytesPerHour(int kbps) => (int)Math.Round(kbps * 0.45);

    /// <summary>
    /// A SomaFM channel: AAC+ at 32 and 64 kbps, then the best it has (256 kbps MP3 where offered, else 128 kbps AAC), from
    /// four mirrors; its cover is SomaFM's own, 256 px.
    /// </summary>
    private static RadioStation Soma(string id, string name, string tagline, string coverType, bool hifi = false) => new(
        "soma-" + id, name, tagline,
        new(32, "AAC+", Mirrors(id, "32-aac")),
        new(64, "AAC+", Mirrors(id, "64-aac")),
        hifi ? new(256, "MP3", Mirrors(id, "256-mp3")) : new(128, "AAC", Mirrors(id, "128-aac")),
        $"https://api.somafm.com/logos/256/{id}256.{coverType}",
        RadioNowPlaying.SomaFm, id);

    private static string[] Mirrors(string id, string stream) =>
        [.. new[] { 4, 6, 2, 5 }.Select(server => $"https://ice{server}.somafm.com/{id}-{stream}")];
}
