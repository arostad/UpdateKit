namespace UpdateKit;

/// <summary>version.txt: line 1 is the version, line 2 is optional whatsnew=1 and min= flags.</summary>
public sealed class VersionText
{
    public VersionText(AppVersion version, bool whatsNew, AppVersion? minimum)
    {
        Version = version;
        WhatsNew = whatsNew;
        Minimum = minimum;
    }

    public AppVersion Version { get; }

    public bool WhatsNew { get; }

    public AppVersion? Minimum { get; }

    public static bool TryParse(string? text, out VersionText? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.TrimStart('\uFEFF');
        var lines = normalized.Split('\n');
        if (lines.Length == 0 || !AppVersion.TryParse(lines[0].TrimEnd('\r').Trim(), out var version))
        {
            return false;
        }

        var whatsNew = false;
        AppVersion? minimum = null;
        if (lines.Length >= 2)
        {
            var line = lines[1].TrimEnd('\r').Trim();
            foreach (var token in line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                var split = token.IndexOf('=');
                if (split <= 0)
                {
                    continue;
                }

                var key = token[..split];
                var value = token[(split + 1)..];
                if (key == "whatsnew")
                {
                    if (value == "1")
                    {
                        whatsNew = true;
                    }
                }
                else if (key == "min" && AppVersion.TryParse(value, out var min))
                {
                    minimum = min;
                }
            }
        }

        parsed = new VersionText(version, whatsNew, minimum);
        return true;
    }
}
