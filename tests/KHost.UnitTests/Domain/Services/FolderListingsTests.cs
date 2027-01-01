using KHost.Domain.Services;

namespace KHost.UnitTests.Domain.Services;

// An import of a folder of thousands of pairs used to list that folder again for every file.
public class FolderListingsTests
{
    [Fact]
    public void FindKaraokeAudio_DuringAnImport_ListsEachFolderOnce()
    {
        var folder = Directory.CreateTempSubdirectory("khost-listings");

        try
        {
            var first = Path.Combine(folder.FullName, "first.cdg");
            File.WriteAllBytes(first, [1]);
            File.WriteAllBytes(Path.Combine(folder.FullName, "first.mp3"), [1]);

            using (FolderListings.Share())
            {
                Assert.NotNull(FolderListings.FindKaraokeAudio(first));

                // Arrives after the folder was read, so a second listing is the only way to see it.
                var second = Path.Combine(folder.FullName, "second.cdg");
                File.WriteAllBytes(second, [1]);
                File.WriteAllBytes(Path.Combine(folder.FullName, "second.mp3"), [1]);

                Assert.Null(FolderListings.FindKaraokeAudio(second));
            }

            // Once the import is over, every ask reads the disk again.
            Assert.NotNull(FolderListings.FindKaraokeAudio(Path.Combine(folder.FullName, "second.cdg")));
        }
        finally { folder.Delete(recursive: true); }
    }

    /// <summary>The walk has already read the folder; asking of it reads nothing more.</summary>
    [Fact]
    public void For_AFolderItWasHanded_IsNotReadAgain()
    {
        var folder = Path.Combine(Path.GetTempPath(), "khost-handed");
        var reads = 0;
        var listings = new FolderListings(_ =>
        {
            reads++;
            return new FolderEntries([], []);
        });

        listings.Keep([[Path.Combine(folder, "song.cdg"), Path.Combine(folder, "song.mp3")]]);

        Assert.Single(listings.For(Path.Combine(folder, "song.cdg")).WithStemOf("song.mp3"), Path.Combine(folder, "song.cdg"));
        Assert.Equal(0, reads);
    }

    /// <summary>A folder that is not there has no files, rather than failing the ask.</summary>
    [Fact]
    public void For_AFolderThatIsNotThere_IsEmpty()
    {
        var listings = new FolderListings(folder => throw new DirectoryNotFoundException(folder));

        Assert.Empty(listings.For(Path.Combine(Path.GetTempPath(), "khost-gone", "song.cdg")).WithStemOf("song.cdg"));
    }
}
