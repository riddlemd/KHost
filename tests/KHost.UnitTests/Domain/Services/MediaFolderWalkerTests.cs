using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

public class MediaFolderWalkerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "khost-walker-" + Guid.NewGuid());
    private readonly HashSet<string> _extensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".cdg" };
    private readonly MediaFolderWalker _walker = new();

    public MediaFolderWalkerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public async Task WalkAsync_FindsSupportedFilesAtEveryDepth_AndTellsTheRunningTotal()
    {
        Touch("a/one.mp3", "a/one.cdg", "a/notes.txt", "a/b/two.mp3", "top.cdg");
        var totals = new List<int>();

        var walk = await _walker.WalkAsync([_root], _extensions, totals.Add, CancellationToken.None);

        Assert.Equal(4, walk.Files.Count);
        Assert.DoesNotContain(walk.Files, file => file.EndsWith("notes.txt"));
        Assert.Equal(0, walk.UnreadableFolders);
        Assert.Equal(4, totals[^1]);
        Assert.Equal(totals.Order(), totals);
    }

    [Fact]
    public async Task WalkAsync_AFolderThatCannotBeListed_IsCountedAndTheWalkCarriesOn()
    {
        Touch("here.mp3");
        var gone = Path.Combine(_root, "dropped-share");

        var walk = await _walker.WalkAsync([gone, _root], _extensions, _ => { }, CancellationToken.None);

        Assert.Equal(1, walk.UnreadableFolders);
        Assert.Single(walk.Files);
    }

    [Fact]
    public async Task WalkAsync_Canceled_Stops()
    {
        Touch("a/one.mp3");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _walker.WalkAsync([_root], _extensions, _ => { }, cts.Token));
    }

    /// <summary>A link back up the tree would be a loop: it is not followed, so the walk ends and finds
    /// each file once.</summary>
    [Fact]
    public async Task WalkAsync_ALinkToAFolderAbove_IsNotFollowed()
    {
        Touch("a/one.mp3", "top.cdg");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "a", "loop"), _root);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows makes a link only in Developer Mode or as an administrator.
        }

        var walk = await _walker.WalkAsync([_root], _extensions, _ => { }, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, walk.Files.Count);
        Assert.Equal(0, walk.UnreadableFolders);
    }

    /// <summary>A hidden file or folder is part of the library like any other, as it always was.</summary>
    [Fact]
    public async Task WalkAsync_FindsHiddenFilesAndWalksIntoHiddenFolders()
    {
        Touch(".hidden.mp3", ".tucked/away.cdg");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(Path.Combine(_root, ".hidden.mp3"), FileAttributes.Hidden | FileAttributes.System);
            File.SetAttributes(Path.Combine(_root, ".tucked"), FileAttributes.Directory | FileAttributes.Hidden);
        }

        var walk = await _walker.WalkAsync([_root], _extensions, _ => { }, CancellationToken.None);

        Assert.Equal(2, walk.Files.Count);
    }

    /// <summary>One read of each folder gives both its files and its subfolders.</summary>
    [Fact]
    public async Task WalkAsync_ReadsEachFolderOnce()
    {
        Touch("a/one.mp3", "a/b/two.mp3", "top.cdg");
        var reads = new List<string>();
        var walker = new MediaFolderWalker(folder =>
        {
            reads.Add(folder);
            return FolderEntries.Read(folder);
        });

        await walker.WalkAsync([_root], _extensions, _ => { }, CancellationToken.None);

        Assert.Equal(3, reads.Count);
        Assert.Equal(reads.Distinct().Count(), reads.Count);
    }

    /// <summary>The run pairs audio with graphics against what the walk read, so the walk hands back
    /// every file of each folder, not just the ones it imports.</summary>
    [Fact]
    public async Task WalkAsync_HandsBackEveryFileOfEachFolderItRead()
    {
        Touch("a/one.mp3", "a/notes.txt", "top.cdg");

        var walk = await _walker.WalkAsync([_root], _extensions, _ => { }, CancellationToken.None);

        var listed = walk.Listings!.SelectMany(files => files).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["notes.txt", "one.mp3", "top.cdg"], listed);
    }

    private void Touch(params string[] relative)
    {
        foreach (var path in relative)
        {
            var full = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "");
        }
    }
}
