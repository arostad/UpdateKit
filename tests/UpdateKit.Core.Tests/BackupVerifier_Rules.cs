namespace UpdateKit.Tests;

public class BackupVerifier_Rules
{
    [Fact]
    public void MatchingVersion_IsAccepted()
    {
        var version = AppVersion.Parse("1.2.3");
        var beta = AppVersion.Parse("1.2.3b");
        var check = BackupVerifier.CheckVersion(beta, version, version, version);
        Assert.True(check.Accepted);
        Assert.Null(check.Reason);
    }

    [Fact]
    public void NewerThanRunning_IsRejected()
    {
        var check = BackupVerifier.CheckVersion(
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("1.0.0"),
            AppVersion.Parse("1.0.0"));
        Assert.False(check.Accepted);
        Assert.Equal("newer-than-running", check.Reason);
    }

    [Fact]
    public void OlderThanReplaced_IsRejected()
    {
        var check = BackupVerifier.CheckVersion(
            AppVersion.Parse("1.0.0"),
            AppVersion.Parse("1.5.0"),
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("1.5.0"));
        Assert.False(check.Accepted);
        Assert.Equal("older-than-replaced", check.Reason);
    }

    [Fact]
    public void WrongRecordedVersion_IsRejected()
    {
        var check = BackupVerifier.CheckVersion(
            AppVersion.Parse("1.5.0"),
            AppVersion.Parse("1.0.0"),
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("1.0.0"));
        Assert.False(check.Accepted);
        Assert.Equal("wrong-version", check.Reason);
    }

    [Fact]
    public void UnsignedFile_IsRejected()
    {
        var path = Path.Combine(TestPaths.NewDirectory(), "backup.exe");
        File.WriteAllText(path, "this is not a signed program");
        var version = AppVersion.Parse("1.0.0");
        var check = BackupVerifier.Verify(path, version, version, version);
        Assert.False(check.Accepted);
        Assert.Equal("unsigned", check.Reason);
    }

    [Fact]
    public void ReparseBackup_IsRejectedWithoutFollowingTheLink()
    {
        var directory = TestPaths.NewDirectory();
        var real = Path.Combine(directory, "real.exe");
        File.WriteAllText(real, "unsigned target");
        var link = Path.Combine(directory, "backup.exe");
        File.CreateSymbolicLink(link, real);
        var version = AppVersion.Parse("1.0.0");

        var check = BackupVerifier.Verify(link, version, version, version);
        Assert.False(check.Accepted);
        Assert.Equal("reparse", check.Reason);
        Assert.Equal("unsigned target", File.ReadAllText(real));
    }
}
