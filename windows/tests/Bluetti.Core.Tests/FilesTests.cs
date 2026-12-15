// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class FilesTests
{
    [Fact]
    public void CopiesOldFilesOnceAndKeepsTheOldFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "csm-files-" + Guid.NewGuid().ToString("N"));
        var oldFolder = Path.Combine(root, Files.OldFolderNames[^1]);
        var newFolder = Path.Combine(root, Files.FolderName);
        try
        {
            Assert.Empty(Files.CopyOldFiles(oldFolder, newFolder));
            Assert.False(Directory.Exists(newFolder));

            Directory.CreateDirectory(oldFolder);
            File.WriteAllText(Path.Combine(oldFolder, "settings.json"), "old settings");
            File.WriteAllText(Path.Combine(oldFolder, "history.json"), "old history");
            File.WriteAllText(Path.Combine(oldFolder, "other.txt"), "not ours");

            Assert.Equal(["settings.json", "history.json"], Files.CopyOldFiles(oldFolder, newFolder));
            Assert.Equal("old settings", File.ReadAllText(Path.Combine(newFolder, "settings.json")));
            Assert.Equal("old history", File.ReadAllText(Path.Combine(newFolder, "history.json")));
            Assert.False(File.Exists(Path.Combine(newFolder, "other.txt")));
            Assert.True(File.Exists(Path.Combine(oldFolder, "settings.json")));

            // The new folder's own files win from then on.
            File.WriteAllText(Path.Combine(newFolder, "history.json"), "new history");
            File.WriteAllText(Path.Combine(oldFolder, "history.json"), "newer old history");
            Assert.Empty(Files.CopyOldFiles(oldFolder, newFolder));
            Assert.Equal("new history", File.ReadAllText(Path.Combine(newFolder, "history.json")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CopiesOnlyWhatTheNewFolderLacks()
    {
        var root = Path.Combine(Path.GetTempPath(), "csm-files-" + Guid.NewGuid().ToString("N"));
        var oldFolder = Path.Combine(root, "old");
        var newFolder = Path.Combine(root, "new");
        try
        {
            Directory.CreateDirectory(oldFolder);
            Directory.CreateDirectory(newFolder);
            File.WriteAllText(Path.Combine(oldFolder, "settings.json"), "old settings");
            File.WriteAllText(Path.Combine(oldFolder, "history.json"), "old history");
            File.WriteAllText(Path.Combine(newFolder, "settings.json"), "new settings");

            Assert.Equal(["history.json"], Files.CopyOldFiles(oldFolder, newFolder));
            Assert.Equal("new settings", File.ReadAllText(Path.Combine(newFolder, "settings.json")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TheNewestOldFolderWins()
    {
        var root = Path.Combine(Path.GetTempPath(), "psm-files-" + Guid.NewGuid().ToString("N"));
        var newFolder = Path.Combine(root, Files.FolderName);
        try
        {
            foreach (var old in Files.OldFolderNames)
            {
                Directory.CreateDirectory(Path.Combine(root, old));
                File.WriteAllText(Path.Combine(root, old, "settings.json"), old);
            }
            foreach (var old in Files.OldFolderNames) Files.CopyOldFiles(Path.Combine(root, old), newFolder);
            Assert.Equal("ChargingStationMonitor", File.ReadAllText(Path.Combine(newFolder, "settings.json")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
