namespace UpdateKit.Tests;

internal static class TestPaths
{
    public static string NewDirectory()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "work", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
