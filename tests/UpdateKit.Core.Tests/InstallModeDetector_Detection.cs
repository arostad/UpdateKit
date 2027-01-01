using Microsoft.Win32;

namespace UpdateKit.Tests;

public class InstallModeDetector_Detection
{
    [Fact]
    public void HkcuInstallLocation_MatchesCanonicalPath()
    {
        var folder = TestPaths.NewDirectory();
        var exe = Path.Combine(folder, "App.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        var appId = "UpdateKitTest-" + Guid.NewGuid().ToString("N");
        var keyPath = InstallModeDetector.UninstallKeyRoot + "\\" + appId + "_is1";
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
            {
                key.SetValue("InstallLocation", folder.TrimEnd('\\') + "\\");
            }

            Assert.Equal(InstallMode.Installed, InstallModeDetector.Detect(exe, appId));
            Assert.Equal(InstallMode.Installed, InstallModeDetector.Detect(exe, appId, folder.ToUpperInvariant()));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void UninstallerBesideExe_IsInstalled()
    {
        var folder = TestPaths.NewDirectory();
        var exe = Path.Combine(folder, "App.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(folder, InstallModeDetector.UninstallerFileName), [0x4D, 0x5A]);
        var elsewhere = TestPaths.NewDirectory();

        Assert.Equal(InstallMode.Installed, InstallModeDetector.Detect(exe, "UpdateKitTest-missing-" + Guid.NewGuid().ToString("N"), elsewhere));
    }

    [Fact]
    public void NoRegistryAndNoUninstaller_IsPortable()
    {
        var folder = TestPaths.NewDirectory();
        var exe = Path.Combine(folder, "App.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        var elsewhere = TestPaths.NewDirectory();

        Assert.Equal(InstallMode.Portable, InstallModeDetector.Detect(exe, "UpdateKitTest-missing-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(InstallMode.Portable, InstallModeDetector.Detect(exe, "UpdateKitTest-missing-" + Guid.NewGuid().ToString("N"), elsewhere));
    }

    [Fact]
    public void UninstallerSymlink_DoesNotCount()
    {
        var folder = TestPaths.NewDirectory();
        var exe = Path.Combine(folder, "App.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        var real = Path.Combine(TestPaths.NewDirectory(), "real-unins.exe");
        File.WriteAllBytes(real, [0x4D, 0x5A]);
        File.CreateSymbolicLink(Path.Combine(folder, InstallModeDetector.UninstallerFileName), real);

        Assert.Equal(InstallMode.Portable, InstallModeDetector.Detect(exe, "UpdateKitTest-missing-" + Guid.NewGuid().ToString("N"), null));
    }

    [Fact]
    public void OverrideMatch_DoesNotNeedTheRegistry()
    {
        var folder = TestPaths.NewDirectory();
        var exe = Path.Combine(folder, "App.exe");
        File.WriteAllBytes(exe, [0x4D, 0x5A]);

        Assert.Equal(InstallMode.Installed, InstallModeDetector.Detect(exe, "not-a-key", folder + "\\"));
        Assert.Equal(InstallMode.Portable, InstallModeDetector.Detect(exe, "not-a-key", TestPaths.NewDirectory()));
    }
}
