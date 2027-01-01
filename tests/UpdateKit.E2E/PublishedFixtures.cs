using System.Diagnostics;
using System.Security.Cryptography;

namespace UpdateKit.E2E;

public sealed class PublishedFixtures
{
    public PublishedFixtures()
    {
        var root = CanonicalPaths.Canonicalize(AppContext.BaseDirectory);
        var published = Path.Combine(root, "published");
        Directory.CreateDirectory(published);
        PadPath = Path.Combine(published, "size-pad.bin");
        if (!File.Exists(PadPath) || new FileInfo(PadPath).Length != 1_100_000)
        {
            File.WriteAllBytes(PadPath, RandomNumberGenerator.GetBytes(1_100_000));
        }

        var project = FindProject();
        V1 = Publish(project, "1.0.0", Path.Combine(published, "v1"));
        V2 = Publish(project, "2.0.0", Path.Combine(published, "v2"));
        AssertVersion(V1, "1.0.0");
        AssertVersion(V2, "2.0.0");
        if (new FileInfo(V1).Length < 1_000_000 || new FileInfo(V2).Length < 1_000_000)
        {
            throw new InvalidOperationException(
                "Published FixtureApp is under the 1 MB pending-file floor. v1="
                + new FileInfo(V1).Length
                + " v2="
                + new FileInfo(V2).Length);
        }
    }

    public string V1 { get; }

    public string V2 { get; }

    public string PadPath { get; }

    private static void AssertVersion(string path, string version)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        var actual = info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart;
        if (!string.Equals(actual, version, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Expected file version " + version + " but " + path + " is " + actual + ".");
        }
    }

    private string Publish(string project, string version, string output)
    {
        if (Directory.Exists(output))
        {
            Directory.Delete(output, recursive: true);
        }

        Directory.CreateDirectory(output);
        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(project)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("publish");
        start.ArgumentList.Add(project);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("--nologo");
        start.ArgumentList.Add("-r");
        start.ArgumentList.Add("win-x64");
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add(output);
        start.ArgumentList.Add("--no-restore");
        start.ArgumentList.Add("-p:FixtureVersion=" + version);
        start.ArgumentList.Add("-p:SelfContained=false");
        start.ArgumentList.Add("-p:PublishSingleFile=true");
        start.ArgumentList.Add("-p:IncludeNativeLibrariesForSelfExtract=true");
        start.ArgumentList.Add("-p:EnableCompressionInSingleFile=false");
        start.ArgumentList.Add("-p:DebugType=none");
        start.ArgumentList.Add("-p:DebugSymbols=false");
        start.ArgumentList.Add("-p:FixturePad=" + PadPath.Replace('\\', '/'));
        start.ArgumentList.Add("-p:UseAppHost=true");

        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet publish did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new TimeoutException("dotnet publish " + version + " timed out.");
        }

        var text = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException("dotnet publish " + version + " failed (" + process.ExitCode + ")." + Environment.NewLine + Trim(text));
        }

        var exe = Path.Combine(output, "FixtureApp.exe");
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("Publish did not produce FixtureApp.exe.", exe);
        }

        return exe;
    }

    private static string FindProject()
    {
        var dir = new DirectoryInfo(CanonicalPaths.Canonicalize(AppContext.BaseDirectory));
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "FixtureApp", "FixtureApp.csproj");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("FixtureApp.csproj was not found by walking up from the test directory.");
    }

    private static string Trim(string text)
    {
        if (text.Length <= 4000)
        {
            return text;
        }

        return text[^4000..];
    }
}
