using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;

namespace Artas.Execution.Tools;

internal sealed record ZipExtractionEntry(string ZipName, string RelativePath, long Size, bool IsDirectory);

internal sealed record ZipExtractionPlan(IReadOnlyList<ZipExtractionEntry> Entries, long TotalBytes)
{
    public int FileCount => Entries.Count(static entry => !entry.IsDirectory);

    public int DirectoryCount => Entries.Count(static entry => entry.IsDirectory);
}

internal static class ZipExtractionPlanner
{
    private const int MaxMembers = 5000;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxCentralDirectoryBytes = 64 * 1024 * 1024;
    private static readonly Encoding Cp437 = CreateCp437();

    public static ZipExtractionPlan Plan(string archivePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(Path.GetExtension(archivePath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Only .zip archives are supported; other archive formats are blocked.", archivePath);
        }

        var central = ReadCentralDirectory(archivePath, cancellationToken);
        List<ZipExtractionEntry> entries = [];
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var directoryNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        try
        {
            using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            if (archive.Entries.Count != central.Count)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP central directory is inconsistent; extraction is blocked.", archivePath);
            }

            for (var index = 0; index < archive.Entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = archive.Entries[index];
                var metadata = central[index];
                if (!string.Equals(entry.FullName, metadata.Name, StringComparison.Ordinal))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP member metadata is inconsistent; extraction is blocked.", archivePath);
                }

                var isDirectory = metadata.IsDirectory || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                if (entry.Length != metadata.UncompressedSize)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP central-directory size metadata is inconsistent; extraction is blocked.", archivePath);
                }

                if ((metadata.Flags & ~0x081e) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive members use encryption or unsupported ZIP flags; autonomous extraction is blocked.", archivePath);
                }
                var parts = ValidateMemberParts(entry.FullName.TrimEnd('/', '\\'), archivePath);
                var relative = string.Join('/', parts);
                var key = relative;
                if (seen.TryGetValue(key, out var existingKind))
                {
                    if (!isDirectory || existingKind != "dir")
                    {
                        throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains conflicting or duplicate member names; extraction is blocked.", archivePath);
                    }

                    if (directoryNames.TryGetValue(key, out var originalDirectory) && !string.Equals(originalDirectory, key, StringComparison.Ordinal))
                    {
                        throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains directory names that differ only by case and would conflict on Windows or macOS.", archivePath);
                    }
                }

                seen[key] = isDirectory ? "dir" : "file";
                if (isDirectory)
                {
                    directoryNames[key] = key;
                }
                if (isDirectory)
                {
                    entries.Add(new ZipExtractionEntry(entry.FullName, relative, 0, true));
                    continue;
                }

                if ((metadata.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains a symlink member; autonomous extraction is blocked.", archivePath);
                }

                if (ExecutableNames.Contains(Path.GetExtension(parts[^1])))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains executable files or scripts; autonomous extraction is blocked.", archivePath);
                }

                if (entry.Length > 0 && HasExecutableMagic(entry))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains executable content hidden behind a non-executable name; autonomous extraction is blocked.", archivePath);
                }

                totalBytes += Math.Max(0, entry.Length);
                if (totalBytes > MaxBytes)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive is too large for bounded autonomous extraction.", archivePath);
                }

                entries.Add(new ZipExtractionEntry(entry.FullName, relative, entry.Length, false));
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File is not a valid readable ZIP archive.", archivePath, ex);
        }
        catch (IOException ex)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Could not read the ZIP archive completely.", archivePath, ex);
        }

        EnsureNoFileDirectoryConflicts(seen, archivePath);
        return new ZipExtractionPlan(entries, totalBytes);
    }

    private static List<CentralMember> ReadCentralDirectory(string archivePath, CancellationToken cancellationToken)
    {
        var info = new FileInfo(archivePath);
        if (info.Length < 22)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File is not a valid ZIP archive.", archivePath);
        }

        using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var tailLength = (int)Math.Min(info.Length, 65557);
        var tail = new byte[tailLength];
        stream.Seek(info.Length - tailLength, SeekOrigin.Begin);
        stream.ReadExactly(tail);
        var eocdOffset = -1;
        for (var offset = tailLength - 22; offset >= 0; offset--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(offset, 4)) == 0x06054b50
                && offset + 22 + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(offset + 20, 2)) == tailLength)
            {
                eocdOffset = offset;
                break;
            }
        }

        if (eocdOffset < 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP end-of-central-directory record is missing or malformed.", archivePath);
        }

        var disk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdOffset + 4, 2));
        var centralDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdOffset + 6, 2));
        var entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdOffset + 8, 2));
        var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdOffset + 10, 2));
        var centralSize = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdOffset + 12, 4));
        var centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdOffset + 16, 4));
        if (disk != 0 || centralDisk != 0 || entriesOnDisk != entryCount)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Multi-disk ZIP archives are not supported for autonomous extraction.", archivePath);
        }

        if (entryCount == 0xffff || centralSize == 0xffffffff || centralOffset == 0xffffffff)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP64 archives are not accepted by the conservative extraction implementation.", archivePath);
        }

        if (entryCount > MaxMembers)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, $"Archive contains more than {MaxMembers} members; complete safe extraction cannot be proven.", archivePath);
        }

        if (centralSize > MaxCentralDirectoryBytes || centralOffset > info.Length || centralSize > info.Length - centralOffset)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP central directory bounds are invalid.", archivePath);
        }

        var centralBytes = new byte[centralSize];
        stream.Seek(centralOffset, SeekOrigin.Begin);
        stream.ReadExactly(centralBytes);
        List<CentralMember> result = new(entryCount);
        var position = 0;
        for (var index = 0; index < entryCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (position + 46 > centralBytes.Length || BinaryPrimitives.ReadUInt32LittleEndian(centralBytes.AsSpan(position, 4)) != 0x02014b50)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP central directory is truncated or malformed.", archivePath);
            }

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(centralBytes.AsSpan(position + 8, 2));
            var compression = BinaryPrimitives.ReadUInt16LittleEndian(centralBytes.AsSpan(position + 10, 2));
            var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(centralBytes.AsSpan(position + 24, 4));
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(centralBytes.AsSpan(position + 28, 2));
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(centralBytes.AsSpan(position + 30, 2));
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(centralBytes.AsSpan(position + 32, 2));
            var diskStart = BinaryPrimitives.ReadUInt16LittleEndian(centralBytes.AsSpan(position + 34, 2));
            var externalAttributes = BinaryPrimitives.ReadUInt32LittleEndian(centralBytes.AsSpan(position + 38, 4));
            var totalLength = 46 + nameLength + extraLength + commentLength;
            if (diskStart != 0 || position + totalLength > centralBytes.Length)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP central directory contains invalid member metadata.", archivePath);
            }

            if (compression is not 0 and not 8)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive uses a compression method unsupported by safe autonomous extraction.", archivePath);
            }

            var nameBytes = centralBytes.AsSpan(position + 46, nameLength);
            var name = (flags & 0x800) != 0 ? Encoding.UTF8.GetString(nameBytes) : Cp437.GetString(nameBytes);
            result.Add(new CentralMember(name, flags, externalAttributes, uncompressedSize, name.EndsWith('/') || name.EndsWith('\\')));
            position += totalLength;
        }

        if (position != centralBytes.Length)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP central directory has unexpected trailing data.", archivePath);
        }

        return result;
    }

    private static string[] ValidateMemberParts(string name, string archivePath)
    {
        var raw = name.Replace('\\', '/');
        var invalid = raw.Length == 0
            || raw[0] == '/'
            || raw.Length > 900
            || raw.Any(static c => c < 32)
            || raw.Length >= 2 && char.IsAsciiLetter(raw[0]) && raw[1] == ':';
        var parts = invalid ? [] : raw.Split('/');
        invalid = invalid || parts.Any(static part => part.Length == 0 || part is "." or ".." || part.Length > 200 || part.EndsWith(' ') || part.EndsWith('.') || part.Any(static c => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|') || IsWindowsDeviceName(part));
        if (!invalid && parts.Any(ArtasReservedPathNames.IsReservedComponent))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "Archive contains reserved Artas recovery-state paths; extraction is blocked.", archivePath);
        }

        if (invalid)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains an absolute, traversal, control-character or platform-unsafe member path; extraction is blocked.", archivePath);
        }

        return parts;
    }

    private static void EnsureNoFileDirectoryConflicts(Dictionary<string, string> seen, string archivePath)
    {
        var fileKeys = seen.Where(static pair => pair.Value == "file").Select(static pair => pair.Key).ToArray();
        var fileSet = new HashSet<string>(fileKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var fileKey in fileKeys)
        {
            var parts = fileKey.Split('/');
            for (var length = 1; length < parts.Length; length++)
            {
                if (fileSet.Contains(string.Join('/', parts.Take(length))))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive contains a file/folder path conflict; extraction is blocked.", archivePath);
                }
            }
        }
    }

    private static bool HasExecutableMagic(ZipArchiveEntry entry)
    {
        try
        {
            using var stream = entry.Open();
            Span<byte> head = stackalloc byte[4];
            var read = stream.Read(head);
            return (read >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z')
                || (read >= 4 && head[0] == 0x7f && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F')
                || (read >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!');
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Could not inspect archive member content completely; extraction is blocked.", entry.FullName, ex);
        }
    }

    private static bool IsWindowsDeviceName(string part)
    {
        var stem = part.Split('.', 2)[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '1' and <= '9');
    }

    private static Encoding CreateCp437()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(437);
    }

    private sealed record CentralMember(string Name, ushort Flags, uint ExternalAttributes, long UncompressedSize, bool IsDirectory);

    private static readonly HashSet<string> ExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".msi", ".com", ".scr", ".vbs", ".vbe",
        ".sh", ".py", ".pyw", ".js", ".pl", ".rb", ".php", ".lua", ".jar", ".lnk", ".url",
        ".hta", ".jse", ".wsf", ".wsh", ".reg", ".msc", ".cpl", ".rdp",
    };
}
