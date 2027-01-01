using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace UpdateKit.Tests;

public sealed class SignedPeFixture : IDisposable
{
    public const string ExpectedFileVersion = "2.3.4";

    private readonly List<string> _notes = [];

    public SignedPeFixture()
    {
        Root = Path.Combine(AppContext.BaseDirectory, "signed-fixtures");
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }

        Directory.CreateDirectory(Root);
        try
        {
            Build();
        }
        catch (Exception exception)
        {
            _notes.Add("fixture build failed: " + exception.Message);
        }
    }

    public string Root { get; }

    public string? UnsignedPath { get; private set; }

    public string? AndrewPath { get; private set; }

    public string? WrongPublisherPath { get; private set; }

    public string? CommaInsideCommonNamePath { get; private set; }

    public string? LeadingEvilCommonNamePath { get; private set; }

    public string? NonCodeSigningPath { get; private set; }

    public string? AndrewSimpleName { get; private set; }

    public string? CommaSimpleName { get; private set; }

    public string? EvilSimpleName { get; private set; }

    public IReadOnlyList<string> Notes => _notes;

    public void Dispose()
    {
        File.WriteAllLines(Path.Combine(Root, "notes.txt"), _notes.Count == 0 ? ["all signed fixtures created"] : _notes);
    }

    private void Build()
    {
        var project = Path.Combine(Root, "FixtureApp");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "nuget.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
              </packageSources>
            </configuration>
            """);
        File.WriteAllText(Path.Combine(project, "FixtureApp.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <FileVersion>2.3.4.0</FileVersion>
                <AssemblyVersion>2.3.4.0</AssemblyVersion>
                <Version>2.3.4</Version>
                <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(project, "Program.cs"), "Console.WriteLine(\"fixture\");\n");

        var build = Run(
            "dotnet",
            ["build", "FixtureApp.csproj", "-c", "Release", "--nologo", "-p:UseAppHost=true"],
            project);
        if (build.Code != 0)
        {
            throw new InvalidOperationException(Trim(build.Text));
        }

        var output = Path.Combine(project, "bin", "Release", "net10.0");
        var exe = Path.Combine(output, "FixtureApp.exe");
        var dll = Path.Combine(output, "FixtureApp.dll");
        var versioned = File.Exists(exe) && FileVersionMatches(exe) ? exe : dll;
        if (!File.Exists(versioned))
        {
            throw new FileNotFoundException("The fixture build did not produce a binary.", versioned);
        }

        UnsignedPath = Path.Combine(Root, "unsigned" + Path.GetExtension(versioned));
        File.Copy(versioned, UnsignedPath, overwrite: true);

        AndrewPath = SignCopy(versioned, "andrew", "Andrew Rostad", codeSigning: true, out var andrewName);
        AndrewSimpleName = andrewName;
        WrongPublisherPath = SignCopy(versioned, "wrong", "Contoso Publishing", codeSigning: true, out _);
        CommaInsideCommonNamePath = SignCopy(versioned, "comma", "Andrew Rostad, O=Evil", codeSigning: true, out var commaName);
        CommaSimpleName = commaName;
        LeadingEvilCommonNamePath = SignCopy(versioned, "evil", "Evil, Andrew Rostad", codeSigning: true, out var evilName);
        EvilSimpleName = evilName;
        NonCodeSigningPath = SignWithoutCodeSigningEku(versioned);
    }

    /// <summary>
    /// signtool refuses a certificate whose EKU is not code signing. Sign with a code-signing
    /// certificate, then replace that certificate in the signature with one that has the same
    /// key, issuer, serial and subject but a client-authentication EKU.
    /// </summary>
    private string? SignWithoutCodeSigningEku(string source)
    {
        var destination = Path.Combine(Root, "noeku" + Path.GetExtension(source));
        File.Copy(source, destination, overwrite: true);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var pfx = Path.Combine(Root, "noeku.pfx");
        try
        {
            using var key = RSA.Create(2048);
            using var caKey = RSA.Create(2048);
            var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
            var notAfter = notBefore.AddYears(2);
            var serial = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };
            var subject = new X500DistinguishedNameBuilder();
            subject.AddCommonName("Andrew Rostad");
            var subjectName = subject.Build();

            var caName = new X500DistinguishedName("CN=UpdateKit Test CA");
            var caRequest = new CertificateRequest(caName, caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            using var ca = caRequest.CreateSelfSigned(notBefore, notAfter);

            using var codeSigning = Issue(ca, key, subjectName, notBefore, notAfter, serial, "1.3.6.1.5.5.7.3.3");
            using var clientAuth = Issue(ca, key, subjectName, notBefore, notAfter, serial, "1.3.6.1.5.5.7.3.2");
            if (codeSigning.RawData.Length != clientAuth.RawData.Length)
            {
                _notes.Add("noeku certificates differed in length, so the signature certificate could not be swapped.");
                return null;
            }

            File.WriteAllBytes(pfx, codeSigning.Export(X509ContentType.Pfx, password));
            var sign = Run(
                @"C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe",
                ["sign", "/fd", "SHA256", "/f", pfx, "/p", password, destination],
                Root);
            if (sign.Code != 0)
            {
                _notes.Add("noeku was not signed: " + Trim(sign.Text).Replace(password, "***", StringComparison.Ordinal));
                return null;
            }

            var signed = File.ReadAllBytes(destination);
            var index = IndexOf(signed, codeSigning.RawData);
            if (index < 0 || IndexOf(signed, codeSigning.RawData, index + 1) >= 0)
            {
                _notes.Add("noeku signature did not contain exactly one copy of the code-signing certificate.");
                return null;
            }

            Buffer.BlockCopy(clientAuth.RawData, 0, signed, index, clientAuth.RawData.Length);
            File.WriteAllBytes(destination, signed);
            return destination;
        }
        catch (Exception exception)
        {
            _notes.Add("noeku (Andrew Rostad) was not signed: " + exception.Message.Replace(password, "***", StringComparison.Ordinal));
            return null;
        }
        finally
        {
            try
            {
                File.Delete(pfx);
            }
            catch (IOException)
            {
                // The private key file is removed when the process can.
            }
        }
    }

    private static X509Certificate2 Issue(
        X509Certificate2 issuer,
        RSA key,
        X500DistinguishedName subject,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        byte[] serial,
        string ekuOid)
    {
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var usages = new OidCollection { new Oid(ekuOid) };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical: true));
        using var issued = request.Create(issuer, notBefore, notAfter, serial);
        return issued.CopyWithPrivateKey(key);
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int start = 0)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return -1;
        }

        for (var i = start; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack[i] != needle[0])
            {
                continue;
            }

            var match = true;
            for (var j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }

    private string? SignCopy(string source, string label, string commonName, bool codeSigning, out string? simpleName)
    {
        simpleName = null;
        var extension = Path.GetExtension(source);
        var destination = Path.Combine(Root, label + extension);
        File.Copy(source, destination, overwrite: true);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var pfx = Path.Combine(Root, label + ".pfx");
        try
        {
            using var rsa = RSA.Create(2048);
            var distinguished = new X500DistinguishedNameBuilder();
            distinguished.AddCommonName(commonName);
            var request = new CertificateRequest(distinguished.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            var oid = new Oid(codeSigning ? "1.3.6.1.5.5.7.3.3" : "1.3.6.1.5.5.7.3.2");
            var usages = new OidCollection { oid };
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical: true));
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            simpleName = created.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            File.WriteAllBytes(pfx, created.Export(X509ContentType.Pfx, password));

            var sign = Run(
                @"C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe",
                ["sign", "/fd", "SHA256", "/f", pfx, "/p", password, destination],
                Root);
            if (sign.Code != 0)
            {
                _notes.Add(label + " (" + commonName + ", codeSigning=" + codeSigning + ") was not signed: " + Trim(sign.Text).Replace(password, "***", StringComparison.Ordinal));
                return null;
            }

            return destination;
        }
        catch (Exception exception)
        {
            _notes.Add(label + " (" + commonName + ") was not signed: " + exception.Message.Replace(password, "***", StringComparison.Ordinal));
            return null;
        }
        finally
        {
            try
            {
                File.Delete(pfx);
            }
            catch (IOException)
            {
                // The private key file is removed when the process can.
            }
        }
    }

    private static bool FileVersionMatches(string path)
    {
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        return info.FileMajorPart == 2 && info.FileMinorPart == 3 && info.FileBuildPart == 4;
    }

    private static (int Code, string Text) Run(string fileName, IReadOnlyList<string> args, string workingDirectory)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + fileName);
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            return (-1, "timed out\n" + stdout + stderr);
        }

        return (process.ExitCode, stdout + "\n" + stderr);
    }

    private static string Trim(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" | ", lines.TakeLast(8));
    }
}

public class Security_Fixtures_Authenticode : IClassFixture<SignedPeFixture>
{
    private readonly SignedPeFixture _fixture;

    public Security_Fixtures_Authenticode(SignedPeFixture fixture) => _fixture = fixture;

    [Fact]
    public void FileVersion_MatchesAdvertisedThreePartsAndMustBeNewer()
    {
        Assert.NotNull(_fixture.UnsignedPath);
        Assert.True(
            FileVersionCheck.MatchesAdvertised(_fixture.UnsignedPath!, AppVersion.Parse("2.3.4"), AppVersion.Parse("2.0.0")),
            DescribeVersion(_fixture.UnsignedPath!));
        Assert.True(FileVersionCheck.MatchesAdvertised(_fixture.UnsignedPath!, AppVersion.Parse("2.3.4b"), AppVersion.Parse("2.3.3")));
        Assert.False(FileVersionCheck.MatchesAdvertised(_fixture.UnsignedPath!, AppVersion.Parse("2.3.4"), AppVersion.Parse("2.3.4")));
        Assert.False(FileVersionCheck.MatchesAdvertised(_fixture.UnsignedPath!, AppVersion.Parse("9.9.9"), AppVersion.Parse("1.0.0")));
        Assert.True(FileVersionCheck.Matches(2, 3, 4, AppVersion.Parse("2.3.4b"), AppVersion.Parse("1.0.0")));
        Assert.False(FileVersionCheck.Matches(2, 3, 4, AppVersion.Parse("2.3.5"), AppVersion.Parse("1.0.0")));
    }

    [Fact]
    public void UnsignedFile_IsRefused()
    {
        Assert.NotNull(_fixture.UnsignedPath);
        Assert.Null(AuthenticodeVerifier.TryReadSignerSimpleName(_fixture.UnsignedPath!));
        using (var stream = Open(_fixture.UnsignedPath!))
        {
            Assert.Null(AuthenticodeVerifier.TryReadSignerSimpleName(stream));
        }

        AssertRefused(_fixture.UnsignedPath!);
    }

    [Fact]
    public void SelfSignedAndrewRostad_IsRefused_AndSimpleNameIsExtracted()
    {
        Require(_fixture.AndrewPath, "Andrew Rostad signed file");
        Assert.Equal("Andrew Rostad", _fixture.AndrewSimpleName);
        Assert.Equal("Andrew Rostad", AuthenticodeVerifier.TryReadSignerSimpleName(_fixture.AndrewPath!));
        Assert.True(AuthenticodeVerifier.SignerNameMatches("Andrew Rostad"));
        using var stream = Open(_fixture.AndrewPath!);
        stream.Position = 4;
        Assert.Equal("Andrew Rostad", AuthenticodeVerifier.TryReadSignerSimpleName(stream));
        Assert.Equal(4, stream.Position);
        var result = AuthenticodeVerifier.Verify(stream, _fixture.AndrewPath!);
        Assert.False(result.Trusted);
        Assert.Equal("Andrew Rostad", result.SignerSimpleName);
        Assert.NotNull(_fixture.UnsignedPath);
        var fromHandle = AuthenticodeVerifier.Verify(stream, _fixture.UnsignedPath!);
        Assert.Equal("Andrew Rostad", fromHandle.SignerSimpleName);
        Assert.False(result.Accepted);
        AssertRefused(_fixture.AndrewPath!);
    }

    [Fact]
    public void WrongPublisher_IsRefused()
    {
        Require(_fixture.WrongPublisherPath, "wrong publisher");
        var name = AuthenticodeVerifier.TryReadSignerSimpleName(_fixture.WrongPublisherPath!);
        Assert.Equal("Contoso Publishing", name);
        Assert.False(AuthenticodeVerifier.SignerNameMatches(name));
        AssertRefused(_fixture.WrongPublisherPath!);
    }

    [Fact]
    public void CommaSpoofedSubjects_DoNotMatchTheSimpleName()
    {
        Require(_fixture.CommaInsideCommonNamePath, "comma common name");
        Require(_fixture.LeadingEvilCommonNamePath, "evil common name");
        Assert.Equal("Andrew Rostad, O=Evil", _fixture.CommaSimpleName);
        Assert.Equal("Evil, Andrew Rostad", _fixture.EvilSimpleName);
        Assert.Equal("Andrew Rostad, O=Evil", AuthenticodeVerifier.TryReadSignerSimpleName(_fixture.CommaInsideCommonNamePath!));
        Assert.Equal("Evil, Andrew Rostad", AuthenticodeVerifier.TryReadSignerSimpleName(_fixture.LeadingEvilCommonNamePath!));
        Assert.False(AuthenticodeVerifier.SignerNameMatches("Andrew Rostad, O=Evil"));
        Assert.False(AuthenticodeVerifier.SignerNameMatches("Evil, Andrew Rostad"));
        AssertRefused(_fixture.CommaInsideCommonNamePath!);
        AssertRefused(_fixture.LeadingEvilCommonNamePath!);
    }

    [Fact]
    public void NonCodeSigningCertificate_IsRefused()
    {
        if (_fixture.NonCodeSigningPath is null)
        {
            Assert.Contains(_fixture.Notes, note => note.Contains("noeku", StringComparison.Ordinal));
            return;
        }

        Assert.Equal("Andrew Rostad", AuthenticodeVerifier.TryReadSignerSimpleName(_fixture.NonCodeSigningPath));
        AssertRefused(_fixture.NonCodeSigningPath);
    }

    [Fact]
    public void TamperedSignedFile_IsRefused()
    {
        Require(_fixture.AndrewPath, "Andrew Rostad signed file");
        var path = Path.Combine(TestPaths.NewDirectory(), "tampered.exe");
        File.Copy(_fixture.AndrewPath!, path);
        var bytes = File.ReadAllBytes(path);
        bytes[Math.Min(200, bytes.Length - 1)] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
        AssertRefused(path);
    }

    [Fact]
    public void OtherTrustedPublisher_IsNotUsable()
    {
        var path = FindOtherTrustedPublisher();
        using var stream = Open(path);
        var result = AuthenticodeVerifier.Verify(stream, path);
        Assert.False(result.Accepted);
        Assert.False(string.IsNullOrWhiteSpace(result.SignerSimpleName));
        Assert.NotEqual(AuthenticodeVerifier.ExpectedSigner, result.SignerSimpleName);
    }

    private static string FindOtherTrustedPublisher()
    {
        foreach (var candidate in OtherTrustedPublisherCandidates())
        {
            if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var name = AuthenticodeVerifier.TryReadSignerSimpleName(candidate);
                if (!string.IsNullOrWhiteSpace(name) && !AuthenticodeVerifier.SignerNameMatches(name))
                {
                    return candidate;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        Assert.Fail(
            "No readable signed file from another publisher was found. Expected dotnet.exe or a Windows system binary such as notepad.exe.");
        throw new InvalidOperationException("No other trusted publisher file was found.");
    }

    private static IEnumerable<string> OtherTrustedPublisherCandidates()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            yield return Path.Combine(programFilesX86, "dotnet", "dotnet.exe");
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return Path.Combine(directory.Trim(), "dotnet.exe");
            }
        }

        yield return Path.Combine(Environment.SystemDirectory, "notepad.exe");
        yield return Path.Combine(Environment.SystemDirectory, "cmd.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    }

    private static void AssertRefused(string path)
    {
        var body = File.ReadAllBytes(path);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body));
        var expectation = new ArtifactExpectation(
            Path.GetFileName(path),
            hash + "  " + Path.GetFileName(path) + "\n",
            hash,
            body.Length,
            AppVersion.Parse("2.3.4"),
            AppVersion.Parse("1.0.0"));
        using var pending = PendingFile.OpenAndVerify(path, Path.Combine(Path.GetDirectoryName(path)!, "private"), expectation);
        Assert.False(pending.IsUsable);
    }

    private void Require(string? path, string label)
    {
        if (path is null || !File.Exists(path))
        {
            Assert.Fail(label + " was not created. " + string.Join(" ", _fixture.Notes));
        }
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private static string DescribeVersion(string path)
    {
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        return info.FileVersion + " at " + path;
    }
}
