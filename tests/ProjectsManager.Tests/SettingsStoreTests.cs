using ProjectsManager.Core;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void Round_trips_and_keeps_overrides_case_insensitive()
    {
        using var t = new TempDir();
        var store = new SettingsStore(Path.Combine(t.Path, "sub", "settings.json"));
        var s = new AppSettings { RootFolders = [@"D:\Projects"], NotesRoot = @"D:\Notes", CloseAction = CloseAction.Quit };
        s.GetOverride(@"D:\Projects\Acme\Webshop").Favorite = true;
        store.Save(s);

        var loaded = store.Load();
        Assert.Equal([@"D:\Projects"], loaded.RootFolders);
        Assert.Equal(CloseAction.Quit, loaded.CloseAction);
        Assert.True(loaded.GetOverride(@"d:\projects\acme\webshop").Favorite);
        Assert.Contains("\"Quit\"", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults_and_is_kept()
    {
        using var t = new TempDir();
        var path = t.File("settings.json", "{ not json");
        var loaded = new SettingsStore(path).Load();
        Assert.Equal("{Customer}.{Project}", loaded.NotesFolderPattern);
        Assert.True(File.Exists(path + ".broken"));
    }
}
