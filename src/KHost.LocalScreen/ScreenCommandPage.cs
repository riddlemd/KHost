using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace KHost.LocalScreen;

/// <summary>Turns a host command into the page messages the screen page takes, through the same
/// <see cref="StreamMediaPlayer"/> the screen app drives its window with, so every page built on
/// <see cref="ScreenPage"/> reads the one wire.</summary>
internal static class ScreenCommandPage
{
    /// <summary>Hands <paramref name="command"/> to the page through <paramref name="player"/>.</summary>
    /// <returns>False for a command the page has no message for (closing the window, the computer's
    /// sound): the screen app acts on those itself.</returns>
    public static bool Send(StreamMediaPlayer player, IScreenCommand command)
    {
        switch (command)
        {
            case LoadMediaCommand cmd:
                player.LoadStream(cmd.StreamUrl, cmd.StreamStartOffset, cmd.Tempo, cmd.Stems, cmd.IsGraphicsOnly, cmd.ShortPieces, cmd.Reload, cmd.SongVolume, cmd.Graphics);
                return true;
            case SetStemVolumeCommand cmd:
                player.SetStemVolume(cmd.Role, cmd.Voice, cmd.Volume);
                return true;
            case SetSongVolumeCommand cmd:
                player.SetSongVolume(cmd.Volume);
                return true;
            case SetShortPiecesCommand cmd:
                player.SetShortPieces(cmd.Pieces);
                return true;
            case PlayCommand:
                player.Play();
                return true;
            case PauseCommand:
                player.Pause();
                return true;
            case StopCommand cmd:
                player.Stop(cmd.FadeDuration);
                return true;
            case SeekCommand cmd:
                player.Seek(cmd.Position);
                return true;
            case SetVolumeCommand cmd:
                player.SetVolume(cmd.Volume);
                return true;
            case LoadBackgroundCommand cmd:
                player.LoadBackground(cmd.StreamUrl, cmd.AutoPlay, cmd.FadeIn);
                return true;
            case PlayBackgroundCommand:
                player.PlayBackground();
                return true;
            case PauseBackgroundCommand:
                player.PauseBackground();
                return true;
            case StopBackgroundCommand cmd:
                player.StopBackground(cmd.FadeDuration);
                return true;
            case MuteBackgroundCommand cmd:
                player.MuteBackground(cmd.Muted, cmd.Fade);
                return true;
            case SetBackgroundVolumeCommand cmd:
                player.SetBackgroundVolume(cmd.Volume);
                return true;
            case ShowImageCommand cmd:
                player.ShowImage(cmd.Url, cmd.Scaling, cmd.IsAd, cmd.Blank);
                return true;
            case HideImageCommand cmd:
                player.HideImage(cmd.ForSong, cmd.Blank);
                return true;
            case SetScreenThemeCommand cmd:
                player.SetScreenTheme(cmd);
                return true;
            case HideNextSingerCommand:
                player.HideNextSinger();
                return true;
            case ShowNextSingerCommand cmd:
                player.ShowNextSinger(cmd);
                return true;
            case SetTimedLyricsCommand cmd:
                player.SetTimedLyrics(cmd);
                return true;
            case SetVisualizerCommand cmd:
                player.SetVisualizer(cmd);
                return true;
            case SetScreenLayoutCommand cmd:
                player.SetScreenLayout(cmd);
                return true;
            case SetScreenComponentCommand cmd:
                player.SetScreenComponent(cmd);
                return true;
            case SetScreenStateCommand cmd:
                player.SetScreenState(cmd);
                return true;
            default:
                return false;
        }
    }
}

/// <summary>A copy of the room screen's page messages for another page built on <see cref="ScreenPage"/>
/// (the host display): each host command becomes exactly the message the screen app would hand its
/// own window, with the same per-song state (a seek is turned into the stream's time by the last load).</summary>
/// <remarks>Logs nothing: the screen app already logs every command the room's page is given.</remarks>
public sealed class ScreenPageFeed
{
    private readonly StreamMediaPlayer _player = new(NullLogger<StreamMediaPlayer>.Instance);

    /// <param name="send">Takes each page message, as the JSON the page reads.</param>
    public ScreenPageFeed(Action<string> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        _player.SendToBrowser = send;
    }

    /// <summary>Hands <paramref name="command"/> on as its page message.</summary>
    /// <returns>False for a command the page has no message for.</returns>
    public bool Send(IScreenCommand command) => ScreenCommandPage.Send(_player, command);
}
