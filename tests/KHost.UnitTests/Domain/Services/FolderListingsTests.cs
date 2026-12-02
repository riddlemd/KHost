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
}
