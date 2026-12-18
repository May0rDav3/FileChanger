using System.Text;
using Dv3.FileChanger.Core.Engine;
using Dv3.FileChanger.Core.IO;
using Dv3.FileChanger.Core.Models;
using Xunit;

namespace Dv3.FileChanger.Tests;

/// <summary>Behaviour that differs between Windows and Linux/macOS. Unix-only checks return early on Windows.</summary>
public class PortabilityTests
{
    private const UnixFileMode Rw_r_____ = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
    private const UnixFileMode Rwxr_xr_x = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                           UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                           UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    [Fact]
    public void Path_comparison_follows_the_platform()
    {
        var expectIgnoreCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        Assert.Equal(expectIgnoreCase, PathCompare.IgnoreCase);
        Assert.Equal(expectIgnoreCase, PathCompare.Equal("/srv/Web.config", "/srv/web.config"));
        Assert.True(PathCompare.Equal("/srv/web.config", "/srv/web.config"));
    }

    [Fact]
    public async Task In_place_edit_keeps_unix_permissions_backups_and_timestamps()
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var conf = dir.File("site/app.conf", Encoding.UTF8.GetBytes("host=old\n"));
        var script = dir.File("site/deploy.sh", Encoding.UTF8.GetBytes("#!/bin/sh\necho old\n"));
        File.SetUnixFileMode(conf, Rw_r_____);
        File.SetUnixFileMode(script, Rwxr_xr_x);
        var stamp = new DateTime(2022, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(conf, stamp);

        var report = await Rules.ReplaceAll(new JobSpec { TargetPath = dir.Combine("site") }, Rules.Of(ReplaceMode.Standard, ("old", "new")));

        Assert.Equal(2, report.Changed.Count);
        Assert.Equal("host=new\n", File.ReadAllText(conf));
        Assert.Equal(Rw_r_____, File.GetUnixFileMode(conf));
        Assert.Equal(Rwxr_xr_x, File.GetUnixFileMode(script));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(conf));

        var backupFile = new[] { dir.Combine("site_backup", "app.conf"), dir.Combine("site", "app_backup.conf") }.FirstOrDefault(File.Exists);
        Assert.NotNull(backupFile);
        Assert.Equal("host=old\n", File.ReadAllText(backupFile));
        Assert.Equal(Rw_r_____, File.GetUnixFileMode(backupFile));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(backupFile));
    }

    [Fact]
    public async Task Output_copies_get_the_original_permissions()
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var script = dir.File("in/run.sh", Encoding.UTF8.GetBytes("echo old\n"));
        File.SetUnixFileMode(script, Rwxr_xr_x);

        await Rules.ReplaceAll(new JobSpec { TargetPath = dir.Combine("in"), OutputPath = dir.Combine("out") },
            Rules.Of(ReplaceMode.Standard, ("old", "new")));

        var copy = dir.Combine("out", "run.sh");
        Assert.Equal("echo new\n", File.ReadAllText(copy));
        Assert.Equal(Rwxr_xr_x, File.GetUnixFileMode(copy));
        Assert.Equal("echo old\n", File.ReadAllText(script));
    }

    [Fact]
    public async Task Touch_sets_modified_to_now_on_every_platform()
    {
        using var dir = new TempDir();
        var file = dir.File("a.txt", Encoding.UTF8.GetBytes("old"));
        File.SetLastWriteTimeUtc(file, new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var outFile = dir.Combine("copy.txt");

        await Rules.ReplaceAll(new JobSpec { TargetPath = file, OutputPath = outFile, PreserveTimestamps = false },
            Rules.Of(ReplaceMode.Standard, ("old", "new")));

        Assert.True(File.GetLastWriteTimeUtc(outFile) > DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task Files_differing_only_in_case_are_separate_on_linux()
    {
        if (PathCompare.IgnoreCase) return;
        using var dir = new TempDir();
        var lower = dir.File("web.config", Encoding.UTF8.GetBytes("a=old"));
        var upper = dir.File("Web.config", Encoding.UTF8.GetBytes("b=old"));
        using var journal = new UndoJournal();

        var report = await new ChangeSession(new JobSpec { TargetPath = dir.Path, Backup = BackupMode.None },
            Rules.Of(ReplaceMode.Standard, ("old", "new")), journal).ReplaceAllAsync();

        Assert.Equal(2, report.Changed.Count);
        Assert.Equal("a=new", File.ReadAllText(lower));
        Assert.Equal("b=new", File.ReadAllText(upper));

        var undo = await journal.UndoAsync();
        Assert.Equal(2, undo!.Restored);
        Assert.Equal("a=old", File.ReadAllText(lower));
        Assert.Equal("b=old", File.ReadAllText(upper));
    }
}
