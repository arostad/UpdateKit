namespace UpdateKit.Tests;

public class HelperArguments_Validation
{
    [Fact]
    public void ValidSixArguments_Parse()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var name = PendingName("exe");
        var hash = new string('A', 64);
        var args = Six(HelperArguments.ApplyUpdateVerb, name, target, hash, "4242", "v1.2.3b");

        Assert.True(HelperArguments.TryParse(args, staging, out var invocation, out var error));
        Assert.Null(error);
        Assert.NotNull(invocation);
        Assert.Equal(InstallMode.Portable, invocation!.Mode);
        Assert.Equal(name, invocation.PendingFileName);
        Assert.Equal(hash.ToLowerInvariant(), invocation.Sha256Hex);
        Assert.Equal(4242, invocation.ParentProcessId);
        Assert.True(invocation.AdvertisedVersion.Beta);
        Assert.Equal(0, invocation.AdvertisedVersion.CompareTo(AppVersion.Parse("1.2.3")));
        Assert.Equal(Path.GetFullPath(Path.Combine(staging, name)), invocation.PendingPath);
        Assert.StartsWith(Path.GetFullPath(staging), invocation.PendingPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InstallerVerb_SelectsInstalledMode()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var args = Six(HelperArguments.ApplyInstallerUpdateVerb, PendingName("exe"), target, new string('b', 64), "7", "2.0.0");

        Assert.True(HelperArguments.TryParse(args, staging, out var invocation, out _));
        Assert.Equal(InstallMode.Installed, invocation!.Mode);
        Assert.Equal(HelperArguments.FirstStartArg, "--updatekit-first-start");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(7)]
    public void WrongCount_IsRejected(int count)
    {
        var args = Enumerable.Repeat("x", count).ToArray();
        Assert.False(HelperArguments.TryParse(args, @"C:\staging", out _, out var error));
        Assert.Equal("count", error);
    }

    [Fact]
    public void NullArgs_AreRejected()
    {
        Assert.False(HelperArguments.TryParse(null, @"C:\staging", out _, out var error));
        Assert.Equal("count", error);
    }

    [Fact]
    public void Quotes_AreRejected()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("exe"), target, new string('c', 64), "9", "1.0.0");
        args[3] = new string('c', 32) + "\"" + new string('d', 31);

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("argument", error);
    }

    [Theory]
    [InlineData("app..0123456789abcdef0123456789abcdef.exe")]
    [InlineData("..0123456789abcdef0123456789abcdef.exe")]
    [InlineData("app.0123456789abcdef0123456789abcdef.dll")]
    [InlineData("app.0123456789abcdef0123456789abcde.exe")]
    [InlineData("0123456789abcdef0123456789abcdef.exe")]
    [InlineData("app.exe")]
    public void BadPendingNames_AreRejected(string name)
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var args = Six(HelperArguments.ApplyUpdateVerb, name, target, new string('e', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("pending-name", error);
        Assert.False(HelperArguments.IsPendingFileName(name));
    }

    [Fact]
    public void PendingName_WithSeparator_CannotEscapeStaging()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var name = @"..\outside." + new string('a', 32) + ".exe";
        var args = Six(HelperArguments.ApplyUpdateVerb, name, target, new string('e', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("argument", error);
    }

    [Fact]
    public void PendingSymlink_IsReparseAndLeftInPlace()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var real = Path.Combine(staging, "payload.bin");
        File.WriteAllText(real, "payload");
        var name = PendingName("exe");
        var link = Path.Combine(staging, name);
        File.CreateSymbolicLink(link, real);
        var args = Six(HelperArguments.ApplyUpdateVerb, name, target, new string('f', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("reparse", error);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal("payload", File.ReadAllText(real));
    }

    [Fact]
    public void TargetJunction_IsRejected()
    {
        var staging = TestPaths.NewDirectory();
        var real = TestPaths.NewDirectory();
        var link = Path.Combine(TestPaths.NewDirectory(), "target-link");
        Directory.CreateSymbolicLink(link, real);
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("zip"), link, new string('1', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("target", error);
    }

    [Fact]
    public void TargetEqualToPending_IsRejected()
    {
        var folder = TestPaths.NewDirectory();
        var name = PendingName("exe");
        var args = Six(HelperArguments.ApplyUpdateVerb, name, folder, new string('2', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, folder, out _, out var error));
        Assert.Equal("target-equals-pending", error);
    }

    [Theory]
    [InlineData("abcd")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdefg")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void BadHash_IsRejected(string hash)
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("exe"), target, hash, "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("sha256", error);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("01")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    [InlineData("nope")]
    public void BadPid_IsRejected(string pid)
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("exe"), target, new string('a', 64), pid, "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("pid", error);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("")]
    public void BadVersion_IsRejected(string version)
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var versionArg = version.Length == 0 ? " " : version;
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("exe"), target, new string('a', 64), "9", versionArg);

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.True(error is "version" or "argument");
    }

    [Fact]
    public void TargetWithDotDot_IsRejected()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var dotted = target + @"\..\" + Path.GetFileName(target);
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("exe"), dotted, new string('a', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("target", error);
    }

    [Fact]
    public void MissingTarget_IsRejected()
    {
        var staging = TestPaths.NewDirectory();
        var missing = Path.Combine(TestPaths.NewDirectory(), "missing");
        var args = Six(HelperArguments.ApplyUpdateVerb, PendingName("exe"), missing, new string('a', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("target", error);
    }

    [Fact]
    public void UnknownVerb_IsRejected()
    {
        var staging = TestPaths.NewDirectory();
        var target = TestPaths.NewDirectory();
        var args = Six("--apply-update-now", PendingName("exe"), target, new string('a', 64), "9", "1.0.0");

        Assert.False(HelperArguments.TryParse(args, staging, out _, out var error));
        Assert.Equal("verb", error);
    }

    private static string PendingName(string extension) =>
        "App." + Guid.NewGuid().ToString("N") + "." + extension;

    private static string[] Six(string verb, string pending, string target, string hash, string pid, string version) =>
        [verb, pending, target, hash, pid, version];
}
