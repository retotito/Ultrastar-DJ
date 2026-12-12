using UltrastarDJ.Core.Songs;

namespace UltrastarDJ.Core.Tests.Songs;

// The quick check: only files that are new or whose size / change time differ are read again; files gone are removed.
public class FolderSyncTests
{
    private static Dictionary<string, FileStamp> Files(params (string Path, long Size, long Ticks)[] files)
        => files.ToDictionary(f => f.Path, f => new FileStamp(f.Size, f.Ticks));

    [Fact]
    public void NothingChanged_NothingToRead()
    {
        FolderSync.Plan plan = FolderSync.Compare(Files(("/a.txt", 10, 1), ("/b.txt", 20, 2)), Files(("/a.txt", 10, 1), ("/b.txt", 20, 2)));
        Assert.Empty(plan.ToRead);
        Assert.Empty(plan.Removed);
    }

    [Fact]
    public void NewFile_IsRead() => Assert.Equal(["/new.txt"], FolderSync.Compare(Files(("/a.txt", 10, 1), ("/new.txt", 5, 9)), Files(("/a.txt", 10, 1))).ToRead);

    [Fact]
    public void ChangedTime_IsRead() => Assert.Equal(["/a.txt"], FolderSync.Compare(Files(("/a.txt", 10, 2)), Files(("/a.txt", 10, 1))).ToRead);

    [Fact]
    public void ChangedSize_IsRead() => Assert.Equal(["/a.txt"], FolderSync.Compare(Files(("/a.txt", 11, 1)), Files(("/a.txt", 10, 1))).ToRead);

    [Fact]
    public void GoneFile_IsRemoved()
    {
        FolderSync.Plan plan = FolderSync.Compare(Files(("/a.txt", 10, 1)), Files(("/a.txt", 10, 1), ("/gone.txt", 3, 3)));
        Assert.Empty(plan.ToRead);
        Assert.Equal(["/gone.txt"], plan.Removed);
    }

    [Fact]
    public void NothingKnownYet_EverythingIsRead()
        => Assert.Equal(["/a.txt", "/b.txt"], FolderSync.Compare(Files(("/b.txt", 1, 1), ("/a.txt", 1, 1)), Files()).ToRead);

    // "Updated" column: when a song came into the library or was corrected.
    private const long Now = 1_800_000_000;
    private static readonly FileStamp OnDisk = new(10, FolderSync.Ticks(1_700_000_000));

    [Fact]
    public void Updated_NewFileInAKnownFolder_IsNow() => Assert.Equal(Now, FolderSync.UpdatedUnixSec(OnDisk, null, folderKnown: true, Now));

    [Fact]
    public void Updated_ChangedFile_IsNow() => Assert.Equal(Now, FolderSync.UpdatedUnixSec(OnDisk, new FileStamp(9, 1), folderKnown: true, Now));

    [Fact]
    public void Updated_FirstCheckOfAFolder_IsTheFilesOwnTime() => Assert.Equal(1_700_000_000, FolderSync.UpdatedUnixSec(OnDisk, null, folderKnown: false, Now));

    [Fact]
    public void Updated_FileNeverStamped_IsTheFilesOwnTime() => Assert.Equal(1_700_000_000, FolderSync.UpdatedUnixSec(OnDisk, new FileStamp(-1, -1), folderKnown: true, Now));

    [Fact]
    public void Updated_FileTimeInTheFuture_IsNow() => Assert.Equal(Now, FolderSync.UpdatedUnixSec(new FileStamp(1, FolderSync.Ticks(Now + 999)), null, folderKnown: false, Now));

    [Fact]
    public void FolderKnown_OnlyWithRealStamps()
    {
        Assert.False(FolderSync.IsKnown(Files()));
        Assert.False(FolderSync.IsKnown(Files(("/a.txt", -1, -1))));
        Assert.True(FolderSync.IsKnown(Files(("/a.txt", -1, -1), ("/b.txt", 3, 4))));
    }
}
