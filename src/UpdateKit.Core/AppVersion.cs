using System.Globalization;

namespace UpdateKit;

/// <summary>
/// major.minor.patch with an optional beta flag. Ordering compares only the three numbers.
/// </summary>
public readonly record struct AppVersion(int Major, int Minor, int Patch, bool Beta) : IComparable<AppVersion>
{
    public int CompareTo(AppVersion other)
    {
        var major = Major.CompareTo(other.Major);
        if (major != 0)
        {
            return major;
        }

        var minor = Minor.CompareTo(other.Minor);
        if (minor != 0)
        {
            return minor;
        }

        return Patch.CompareTo(other.Patch);
    }

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    public bool IsNewerThan(AppVersion other) => CompareTo(other) > 0;

    public override string ToString() =>
        Beta
            ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}b")
            : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    /// <summary>Permanent release tag, v1.2.3 or v1.2.3b.</summary>
    public string PermanentTag => "v" + ToString();

    public static AppVersion Parse(string text)
    {
        if (!TryParse(text, out var version))
        {
            throw new FormatException("The version is not major.minor.patch with an optional trailing b.");
        }

        return version;
    }

    public static bool TryParse(string? text, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // BOM is not whitespace, and it may sit on either side of the surrounding spaces.
        var value = text.Trim().Trim('\uFEFF').Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (value[0] is 'v' or 'V')
        {
            value = value[1..];
            if (value.Length == 0)
            {
                return false;
            }
        }

        var beta = false;
        if (value[^1] == 'b')
        {
            beta = true;
            value = value[..^1];
            if (value.Length == 0)
            {
                return false;
            }
        }

        var parts = value.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        if (!TryPart(parts[0], out var major)
            || !TryPart(parts[1], out var minor)
            || !TryPart(parts[2], out var patch))
        {
            return false;
        }

        version = new AppVersion(major, minor, patch, beta);
        return true;
    }

    private static bool TryPart(string text, out int number)
    {
        number = 0;
        if (text.Length is 0 or > 9)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}
