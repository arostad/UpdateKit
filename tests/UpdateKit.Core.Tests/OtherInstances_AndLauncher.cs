using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UpdateKit.Tests;

public class OtherInstances_AndLauncher
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;

    [Fact]
    public void Snapshot_DoesNotFlagTheCurrentProcess()
    {
        var path = Path.Combine(TestPaths.NewDirectory(), "App.exe");
        var current = Environment.ProcessId;
        var onlySelf = new[] { new ProcessImage(current, path) };
        Assert.False(OtherInstancesChecker.HasOtherCopies(path, current, onlySelf));

        var withOther = new[]
        {
            new ProcessImage(current, path),
            new ProcessImage(current + 1, path.ToUpperInvariant()),
        };
        Assert.True(OtherInstancesChecker.HasOtherCopies(path, current, withOther));

        var different = new[] { new ProcessImage(current + 1, Path.Combine(TestPaths.NewDirectory(), "Other.exe")) };
        Assert.False(OtherInstancesChecker.HasOtherCopies(path, current, different));
    }

    [Fact]
    public void LiveCheck_DoesNotFlagThisProcess()
    {
        var path = Environment.ProcessPath;
        Assert.False(string.IsNullOrWhiteSpace(path));
        Assert.False(OtherInstancesChecker.HasOtherCopies(path!, Environment.ProcessId));
    }

    [Fact]
    public void UpdaterLock_DoesNotCreateTheRunningMutex()
    {
        var id = "UpdateKitTest" + Guid.NewGuid().ToString("N");
        var running = id + ".Running";
        var expected = @"Local\" + id + ".UpdateKit.Lock";
        Assert.Equal(expected, UpdaterLock.MutexName(running));

        using var held = UpdaterLock.Acquire(running, TimeSpan.FromSeconds(5));
        Assert.NotNull(held);
        Assert.False(Mutex.TryOpenExisting(running, out _));
        Assert.False(Mutex.TryOpenExisting(@"Local\" + running, out _));
        Assert.True(Mutex.TryOpenExisting(expected, out var opened));
        opened.Dispose();

        UpdaterLock? blocked = null;
        var thread = new Thread(() => blocked = UpdaterLock.Acquire(running, TimeSpan.FromMilliseconds(200)));
        thread.Start();
        thread.Join();
        Assert.Null(blocked);
    }

    [Fact]
    public void StageHelperCopy_MatchesBytes_AndCleanupSkipsOtherNames()
    {
        var staging = TestPaths.NewDirectory();
        var source = Path.Combine(staging, "running.exe");
        var payload = new byte[] { 1, 2, 3, 4, 5, 9, 8, 7 };
        File.WriteAllBytes(source, payload);

        var helper = HelperLauncher.StageHelperCopy(source, staging);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(File.ReadAllBytes(helper)));
        Assert.True(HelperLauncher.IsHelperFileName(Path.GetFileName(helper)));

        var keep = Path.Combine(staging, "notes.exe");
        var almost = Path.Combine(staging, "UpdateKit-helper-abcd.exe");
        var decoy = Path.Combine(staging, "UpdateKit-helper-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllBytes(keep, payload);
        File.WriteAllBytes(almost, payload);
        File.WriteAllBytes(decoy, payload);
        var link = Path.Combine(staging, "UpdateKit-helper-" + Guid.NewGuid().ToString("N") + ".exe");
        File.CreateSymbolicLink(link, keep);

        var target = TestPaths.NewDirectory();
        var arguments = new[]
        {
            HelperArguments.ApplyUpdateVerb,
            "App." + Guid.NewGuid().ToString("N") + ".exe",
            target,
            Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(),
            "42",
            "1.2.3",
        };
        var start = HelperLauncher.CreateStartInfo(helper, arguments);
        Assert.False(start.UseShellExecute);
        Assert.Equal(arguments, start.ArgumentList);
        Assert.Equal(helper, start.FileName);

        HelperLauncher.CleanupOldHelpers(staging);
        Assert.False(File.Exists(helper));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(almost));
        Assert.True(File.Exists(decoy));
        Assert.True(File.Exists(source));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
    }

    [Fact]
    public void UpdatingNotice_IsTopmostToolWindowWithoutActivation()
    {
        using var notice = new UpdatingNotice();
        notice.Show("Updating UpdateKit…", new RgbColor(0, 120, 215));
        var hwnd = notice.WindowHandle;
        Assert.NotEqual(IntPtr.Zero, hwnd);
        Assert.True(IsWindow(hwnd));

        var style = GetWindowLongW(hwnd, GwlStyle);
        var exStyle = GetWindowLongW(hwnd, GwlExStyle);
        Assert.Equal(0x80000000, (uint)style & 0x80000000);
        Assert.Equal(0x00800000, style & 0x00800000);
        Assert.NotEqual(0, exStyle & 0x08000000);
        Assert.NotEqual(0, exStyle & 0x00000080);
        Assert.NotEqual(0, exStyle & 0x00000008);

        notice.Close();
        Assert.False(IsWindow(hwnd));
    }

    [Fact]
    public void ShowFor_RequiresADurationOrASignal()
    {
        Assert.Throws<ArgumentException>(() => UpdatingNotice.ShowFor("Updating UpdateKit…", null, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => UpdatingNotice.ShowFor("Updating UpdateKit…", null, TimeSpan.FromMilliseconds(-1)));
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(IntPtr hwnd, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindow(IntPtr hwnd);
}
