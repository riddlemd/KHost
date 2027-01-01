using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.DataAccess.Repositories;
using Microsoft.AspNetCore.Components;
using KHost.Common.Media;
using KHost.UserInterface.Services;
using Riftway;

namespace KHost.UserInterface.Components.Dialogs;

/// <summary>A single file, added deliberately, since the folder importer stays karaoke-only.</summary>
public partial class AddMediaFileDialog
{
    [Inject] private IMediaFileParsingService Parser { get; set; } = default!;
    [Inject] private IMediaService Media { get; set; } = default!;
    [Inject] private IMediaRepository MediaRepository { get; set; } = default!;
    [Inject] private INativeFilePicker FilePicker { get; set; } = default!;

    [Parameter] public bool IsOpen { get; set; }
    [Parameter] public EventCallback OnAdded { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }

    private string _path = "";
    private ImageScaling _scaling = ImageScaling.Fit;

    /// <summary>Driven off the path as it is typed, so the option appears only for a still.</summary>
    private bool _isImage => MediaFormats.IsImage(Path.GetExtension(_path.Trim().Trim('"')));

    private MediaType _type = MediaType.Audio;
    private string? _error;
    private bool _busy;
    private bool _browsing;
    private bool _prevIsOpen;

    private const string BrowseTitle = "Browse for the file";

    // Only the console window runs on the host's own screen; a browser tab types the path.
    private bool CanBrowse => RendererInfo.Name == INativeFilePicker.ConsoleWindowRenderer;

    protected override void OnParametersSet()
    {
        if (IsOpen && !_prevIsOpen)
        {
            _path = "";
            _type = MediaType.Audio;
            _scaling = ImageScaling.Fit;
            _error = null;
            _busy = false;
            _browsing = false;
        }

        _prevIsOpen = IsOpen;
    }

    // A file picked for one type must not ride along into another: an .mp3 chosen as Audio became a karaoke
    // song with no words when the type changed after it.
    private void OnTypeChanged()
    {
        _path = "";
        _error = null;
    }

    private async Task BrowseAsync()
    {
        _browsing = true;

        try
        {
            if (await FilePicker.PickFileAsync(BrowseOptions(_type, _path)) is { } picked)
            {
                _path = picked;
                _error = null;
            }
        }
        catch (Exception ex)
        {
            _error = ex.Message;
        }
        finally
        {
            _browsing = false;
        }
    }

    /// <summary>An example path in the form of the computer KHost runs on, where the file must be.</summary>
    internal static string PathExample(bool windows, bool macOS)
        => windows ? @"C:\Users\you\Music\house-bed.mp3"
            : macOS ? "/Users/you/Music/house-bed.mp3"
            : "/home/you/Music/house-bed.mp3";

    /// <summary>The dialog Browse opens: the chosen type's files first, any file as the fallback, starting where
    /// the typed path points.</summary>
    internal static OpenDialogOptions BrowseOptions(MediaType type, string typedPath)
    {
        var (name, extensions) = FilesOf(type);

        return new OpenDialogOptions
        {
            Title = "Add a File",
            DefaultPath = StartIn(typedPath),
            Filters = [new FileFilter(name, [.. extensions.Select(e => e.TrimStart('.'))]), new FileFilter("All Files", "*")],
        };
    }

    // Karaoke is what the folder importer takes as a song: the .cdg half of a pair, a zipped pair, or a video.
    private static (string Name, IReadOnlyList<string> Extensions) FilesOf(MediaType type) => type switch
    {
        MediaType.Audio => ("Audio", MediaFormats.AudioExtensions),
        MediaType.Video => ("Video", MediaFormats.VideoExtensions),
        MediaType.Image => ("Images", MediaFormats.ImageExtensions),
        _ => ("Karaoke", [MediaFormats.KaraokeGraphicsExtension, MediaFormats.KaraokeArchiveExtension, .. MediaFormats.VideoExtensions]),
    };

    /// <summary>The typed file or folder when it is there, else the folder it names when that is; null leaves the
    /// start to the OS.</summary>
    internal static string? StartIn(string typedPath)
    {
        var path = typedPath.Trim().Trim('"');
        if (File.Exists(path) || Directory.Exists(path)) return path;

        var folder = Path.GetDirectoryName(path);
        return Directory.Exists(folder) ? folder : null;
    }

    private async Task AddAsync()
    {
        _error = null;

        var path = _path.Trim().Trim('"');

        if (path.Length == 0)
        {
            _error = "Enter the full path to a file.";
            return;
        }

        if (!File.Exists(path))
        {
            _error = "No file at that path.";
            return;
        }

        // FilePath is unique across every type, so this catches a file already in the library as a
        // song rather than letting the insert die on the index.
        if (await MediaRepository.FindByFilePathAsync(path) is not null)
        {
            _error = "That file is already in the library.";
            return;
        }

        // A backing track has no singer on it and is often not the original recording, so it is a
        // song to queue and nothing else. The .cdg beside it is what gives it away.
        if (_type != MediaType.Karaoke && MediaFormats.IsKaraokeTrack(path))
        {
            _error = "That is a karaoke backing track, so it can only be added as karaoke.";
            return;
        }

        // The sound alone has no words to show, so as karaoke it plays over a black screen; its .cdg is the song.
        if (_type == MediaType.Karaoke && MediaFormats.IsAudioFile(path))
        {
            _error = "An audio file has no words to show. For a CD+G song, add its .cdg (the audio beside it plays with it) or the .zip.";
            return;
        }

        _busy = true;

        try
        {
            var media = await Parser.LoadAndParseAsync(path, _type);
            media.ImageScaling = _scaling;

            await Media.CreateAsync(media);

            await OnAdded.InvokeAsync();
            await OnClose.InvokeAsync();
        }
        catch (Exception ex)
        {
            _error = ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }
}
