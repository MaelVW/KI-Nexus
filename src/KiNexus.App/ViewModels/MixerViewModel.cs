using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KiNexus.App.ViewModels;

/// <summary>Was der Mixer gerade zeigt.</summary>
public enum MixerMode
{
    Voices,
    Music,
    Protocol,
}

/// <summary>
/// Der Mixer-Tab (Wunsch von Mael): Stimmen und Musik zusammen, umschaltbar wie Video | Bild im Studio.
/// Symbol: Kopfhörer um ein Mikrofon.
/// </summary>
public sealed partial class MixerViewModel : TabViewModel, IAsyncDisposable
{
    /// <summary>Kopfhörer (Bügel und Muscheln) um ein Mikrofon mit Halter, 24×24.</summary>
    private static readonly Geometry HeadphonesWithMicrophone = Freeze(Geometry.Parse(
        "M2.5,13 A9.5,9.5 0 0 1 21.5,13 L19.8,13 A7.8,7.8 0 0 0 4.2,13 Z " +
        "M1.6,12.8 L5.6,12.8 L5.6,20 L1.6,20 Z M18.4,12.8 L22.4,12.8 L22.4,20 L18.4,20 Z " +
        "M10,7.8 A2,2 0 0 1 14,7.8 L14,13 A2,2 0 0 1 10,13 Z " +
        "M8.6,12.4 L9.5,12.4 A2.5,2.5 0 0 0 14.5,12.4 L15.4,12.4 A3.4,3.4 0 0 1 12.45,15.75 L12.45,17.9 L14.4,17.9 L14.4,18.9 " +
        "L9.6,18.9 L9.6,17.9 L11.55,17.9 L11.55,15.75 A3.4,3.4 0 0 1 8.6,12.4 Z"));

    public MixerViewModel(VoicesViewModel voices, MusicViewModel music, ProtocolViewModel protocol)
        : base("mixer", "Mixer", Glyphs.Microphone)
    {
        Voices = voices;
        Music = music;
        Protocol = protocol;
    }

    public override Geometry? IconGeometry => HeadphonesWithMicrophone;

    public VoicesViewModel Voices { get; }

    public MusicViewModel Music { get; }

    public ProtocolViewModel Protocol { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVoices), nameof(IsMusic), nameof(IsProtocol))]
    private MixerMode _mode = MixerMode.Voices;

    public bool IsVoices => Mode == MixerMode.Voices;

    public bool IsMusic => Mode == MixerMode.Music;

    public bool IsProtocol => Mode == MixerMode.Protocol;

    partial void OnModeChanged(MixerMode value)
    {
        if (value == MixerMode.Music)
        {
            Music.Refresh();
        }
        else if (value == MixerMode.Protocol)
        {
            Protocol.Refresh();
        }
        else
        {
            Voices.RefreshCommand.Execute(null);
        }
    }

    /// <summary>Die KI aus der Kopfleiste (für „Liedtext schreiben lassen“).</summary>
    public IChatShell? Shell
    {
        get => Music.Shell;
        set
        {
            Music.Shell = value;
            Protocol.Shell = value;
        }
    }

    public Task UnloadAsync() => Voices.UnloadAsync();

    public async ValueTask DisposeAsync()
    {
        await Voices.DisposeAsync();
        await Music.DisposeAsync();
        await Protocol.DisposeAsync();
    }

    private static Geometry Freeze(Geometry geometry)
    {
        geometry.Freeze();
        return geometry;
    }
}
