namespace UpdateKit;

public enum InstallMode
{
    Portable,
    Installed,
}

/// <summary>Zip only when the app cannot ship a single-file executable.</summary>
public enum PortablePackage
{
    SingleExe,
    Zip,
}

public readonly record struct RgbColor(byte R, byte G, byte B);

/// <summary>A Win32 rectangle in physical pixels. Right and bottom are exclusive.</summary>
public readonly record struct NativeRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;

    public bool IsEmpty => Width <= 0 || Height <= 0;
}
