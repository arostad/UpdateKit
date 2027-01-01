using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace UpdateKit;

public readonly record struct AuthenticodeResult(bool Trusted, string? SignerSimpleName)
{
    public bool Accepted =>
#if UPDATEKIT_TEST
        AuthenticodeVerifier.AllowUnsignedForTests ||
#endif
        Trusted && AuthenticodeVerifier.SignerNameMatches(SignerSimpleName);
}

/// <summary>
/// WinVerifyTrust with dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL (0x1000) so verification does not use the network.
/// 0x4 (WTD_NO_POLICY_USAGE_FLAG) is never set. The signer simple name must be exactly "Andrew Rostad".
/// </summary>
public static class AuthenticodeVerifier
{
    public const string ExpectedSigner = "Andrew Rostad";

    /// <summary>WTD_CACHE_ONLY_URL_RETRIEVAL. Allowed only to avoid network retrieval.</summary>
    public const uint ProviderFlags = 0x1000;

    public static bool UnsignedTestEscapeCompiled =>
#if UPDATEKIT_TEST
        true;
#else
        false;
#endif

#if UPDATEKIT_TEST
    public static bool AllowUnsignedForTests { get; set; }
#endif

    public static bool SignerNameMatches(string? simpleName) =>
        string.Equals(simpleName, ExpectedSigner, StringComparison.Ordinal);

    public static AuthenticodeResult Verify(Stream file, string path)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        // Name comes from the open stream. Trust then uses the same handle.
        var signer = TryReadSignerSimpleName(file);
        var trusted = false;
        try
        {
            trusted = WinVerifyTrust(file, path);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            trusted = false;
        }

        return new AuthenticodeResult(trusted, signer);
    }

    /// <summary>
    /// Opens <paramref name="path"/> and reads the signer from that stream.
    /// </summary>
    public static string? TryReadSignerSimpleName(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return TryReadSignerSimpleName(stream);
    }

    /// <summary>
    /// Signer simple name from the PE certificate table of an already-open file.
    /// </summary>
    public static string? TryReadSignerSimpleName(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!file.CanSeek || !file.CanRead)
        {
            return null;
        }

        var position = file.Position;
        try
        {
            using var certificate = ReadSignerCertificate(file);
            return certificate?.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        catch (Exception exception) when (exception is CryptographicException
            or IOException
            or EndOfStreamException
            or ArgumentException
            or InvalidDataException
            or NotSupportedException)
        {
            return null;
        }
        finally
        {
            try
            {
                file.Position = position;
            }
            catch (Exception exception) when (exception is IOException or NotSupportedException or ObjectDisposedException)
            {
            }
        }
    }

    private const ushort Pe32Magic = 0x10B;

    private const ushort Pe32PlusMagic = 0x20B;

    private const ushort CertTypeX509 = 0x0001;

    private const ushort CertTypePkcsSignedData = 0x0002;

    private const int SecurityDirectoryIndex = 4;

    private const int MaxCertificateEntryBytes = 1024 * 1024;

    private const int MaxCertificateEntries = 16;

    private static X509Certificate2? ReadSignerCertificate(Stream stream)
    {
        if (stream.Length < 64)
        {
            return null;
        }

        Span<byte> dos = stackalloc byte[64];
        stream.Position = 0;
        stream.ReadExactly(dos);
        if (dos[0] != (byte)'M' || dos[1] != (byte)'Z')
        {
            return null;
        }

        var peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        if (peOffset < 0x40 || peOffset > stream.Length - 24)
        {
            return null;
        }

        stream.Position = peOffset;
        Span<byte> pe = stackalloc byte[24];
        stream.ReadExactly(pe);
        if (pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0)
        {
            return null;
        }

        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(pe[20..]);
        stream.Position = peOffset + 24L;
        Span<byte> magicBytes = stackalloc byte[2];
        stream.ReadExactly(magicBytes);
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(magicBytes);
        if (!TryLocateSecurityEntry(magic, out var numberOffset, out var entryOffset) || optionalSize < entryOffset + 8)
        {
            return null;
        }

        var optionalStart = peOffset + 24L;
        if (optionalStart < 0 || optionalSize > stream.Length - optionalStart)
        {
            return null;
        }

        stream.Position = optionalStart + numberOffset;
        Span<byte> countBytes = stackalloc byte[4];
        stream.ReadExactly(countBytes);
        if (BinaryPrimitives.ReadUInt32LittleEndian(countBytes) <= SecurityDirectoryIndex)
        {
            return null;
        }

        stream.Position = optionalStart + entryOffset;
        Span<byte> entry = stackalloc byte[8];
        stream.ReadExactly(entry);
        var tableOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry);
        var tableSize = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
        return ReadFirstSigner(stream, tableOffset, tableSize);
    }

    private static bool TryLocateSecurityEntry(ushort magic, out int numberOffset, out int entryOffset)
    {
        if (magic == Pe32Magic)
        {
            numberOffset = 92;
            entryOffset = 96 + (SecurityDirectoryIndex * 8);
            return true;
        }

        if (magic == Pe32PlusMagic)
        {
            numberOffset = 108;
            entryOffset = 112 + (SecurityDirectoryIndex * 8);
            return true;
        }

        numberOffset = 0;
        entryOffset = 0;
        return false;
    }

    private static X509Certificate2? ReadFirstSigner(Stream stream, uint tableOffset, uint tableSize)
    {
        if (tableOffset == 0 || tableSize < 8)
        {
            return null;
        }

        var offset = (long)tableOffset;
        var remaining = (long)tableSize;
        if (offset > stream.Length || remaining > stream.Length - offset)
        {
            return null;
        }

        Span<byte> header = stackalloc byte[8];
        for (var index = 0; index < MaxCertificateEntries && remaining >= 8; index++)
        {
            stream.Position = offset;
            stream.ReadExactly(header);
            var length = (long)BinaryPrimitives.ReadUInt32LittleEndian(header);
            var type = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            if (length < 8 || length > remaining || length > MaxCertificateEntryBytes)
            {
                return null;
            }

            var bodyLength = (int)(length - 8);
            var body = new byte[bodyLength];
            stream.ReadExactly(body);
            var certificate = type switch
            {
                CertTypePkcsSignedData => TryDecodePkcs7Signer(body),
                CertTypeX509 => TryDecodeRawCertificate(body),
                _ => null,
            };
            if (certificate is not null)
            {
                return certificate;
            }

            var padded = (length + 7) & ~7L;
            if (padded < 8 || padded > remaining)
            {
                return null;
            }

            offset += padded;
            remaining -= padded;
        }

        return null;
    }

    private static X509Certificate2? TryDecodePkcs7Signer(ReadOnlySpan<byte> encoded)
    {
        if (!TryGetDerSize(encoded, out var size))
        {
            return null;
        }

        try
        {
            var cms = new SignedCms();
            cms.Decode(encoded[..size]);
            X509Certificate2? source = null;
            if (cms.SignerInfos.Count > 0)
            {
                source = cms.SignerInfos[0].Certificate;
            }

            if (source is null && cms.Certificates.Count > 0)
            {
                source = cms.Certificates[0];
            }

            return source is null ? null : X509CertificateLoader.LoadCertificate(source.RawData);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static X509Certificate2? TryDecodeRawCertificate(ReadOnlySpan<byte> encoded)
    {
        if (!TryGetDerSize(encoded, out var size))
        {
            return null;
        }

        try
        {
            return X509CertificateLoader.LoadCertificate(encoded[..size]);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static bool TryGetDerSize(ReadOnlySpan<byte> data, out int size)
    {
        size = 0;
        if (data.Length < 2 || data[0] != 0x30)
        {
            return false;
        }

        var lengthByte = data[1];
        int headerLength;
        int contentLength;
        if ((lengthByte & 0x80) == 0)
        {
            headerLength = 2;
            contentLength = lengthByte;
        }
        else
        {
            var byteCount = lengthByte & 0x7F;
            if (byteCount is < 1 or > 4 || data.Length < 2 + byteCount)
            {
                return false;
            }

            headerLength = 2 + byteCount;
            contentLength = 0;
            for (var i = 0; i < byteCount; i++)
            {
                contentLength = (contentLength << 8) | data[2 + i];
            }
        }

        if (contentLength < 0 || headerLength > data.Length || contentLength > data.Length - headerLength)
        {
            return false;
        }

        size = headerLength + contentLength;
        return size > 0;
    }

    private static bool WinVerifyTrust(Stream file, string path)
    {
        if (file is not FileStream fileStream)
        {
            return false;
        }

        var added = false;
        fileStream.SafeFileHandle.DangerousAddRef(ref added);
        try
        {
            return VerifyHandle(path, fileStream.SafeFileHandle.DangerousGetHandle());
        }
        finally
        {
            if (added)
            {
                fileStream.SafeFileHandle.DangerousRelease();
            }
        }
    }

    private static bool VerifyHandle(string path, IntPtr fileHandle)
    {
        var pathPointer = Marshal.StringToCoTaskMemUni(path);
        var filePointer = IntPtr.Zero;
        var dataPointer = IntPtr.Zero;
        try
        {
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = pathPointer,
                hFile = fileHandle,
                pgKnownSubject = IntPtr.Zero,
            };
            filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, filePointer, false);

            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0,
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = filePointer,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                dwProvFlags = ProviderFlags,
            };
            dataPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            Marshal.StructureToPtr(data, dataPointer, false);

            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var result = WinVerifyTrustNative(IntPtr.Zero, ref action, dataPointer);

            data = Marshal.PtrToStructure<WinTrustData>(dataPointer);
            data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            Marshal.StructureToPtr(data, dataPointer, false);
            WinVerifyTrustNative(IntPtr.Zero, ref action, dataPointer);
            return result == 0;
        }
        finally
        {
            if (dataPointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(dataPointer);
            }

            if (filePointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(filePointer);
            }

            if (pathPointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pathPointer);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", EntryPoint = "WinVerifyTrust", ExactSpelling = true)]
    private static extern int WinVerifyTrustNative(IntPtr hwnd, ref Guid action, IntPtr data);
}
