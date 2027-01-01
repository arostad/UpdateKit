namespace UpdateKit;

/// <summary>GNU sha256sum text: "&lt;hash&gt;  &lt;filename&gt;" with an optional trailing newline.</summary>
public static class Sha256Sidecar
{
    public static bool TryParse(string? text, string expectedAssetName, out string hash)
    {
        hash = "";
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(expectedAssetName))
        {
            return false;
        }

        var line = text.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (line.EndsWith('\n'))
        {
            line = line[..^1];
        }

        if (line.Contains('\n', StringComparison.Ordinal) || line.Length < 64)
        {
            return false;
        }

        var hex = line[..64];
        if (!UpdateManifest.IsSha256Hex(hex))
        {
            return false;
        }

        if (line.Length == 64)
        {
            hash = hex.ToLowerInvariant();
            return true;
        }

        if (line.Length < 66 || line[64] != ' ' || line[65] != ' ')
        {
            return false;
        }

        var name = line[66..].TrimEnd();
        if (name.Length == 0 || !string.Equals(name, expectedAssetName, StringComparison.Ordinal))
        {
            return false;
        }

        hash = hex.ToLowerInvariant();
        return true;
    }
}
