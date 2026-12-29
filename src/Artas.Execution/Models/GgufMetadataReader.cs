using System.Buffers.Binary;
using System.Text;
using Artas.Core.Models;

namespace Artas.Execution.Models;

public static class GgufMetadataReader
{
    private const int MaxKv = 512;
    private const long MaxHeaderBytes = 2 * 1024 * 1024;
    private const int MaxKeyChars = 4096;
    private const int MaxScalarStringBytes = 1024 * 1024;
    private const int MaxArrayItems = 1_000_000;
    private const int MaxArrayStringBytes = 16 * 1024 * 1024;

    private static readonly Dictionary<int, int> FixedSize = new()
    {
        [0] = 1,
        [1] = 1,
        [2] = 2,
        [3] = 2,
        [4] = 4,
        [5] = 4,
        [6] = 4,
        [7] = 1,
        [10] = 8,
        [11] = 8,
        [12] = 8,
    };

    private static readonly Dictionary<int, string> FileTypeNames = new()
    {
        [0] = "F32", [1] = "F16", [2] = "Q4_0", [3] = "Q4_1", [6] = "Q5_0", [7] = "Q5_1",
        [8] = "Q8_0", [10] = "Q2_K", [11] = "Q3_K_S", [12] = "Q3_K_M", [13] = "Q3_K_L",
        [14] = "Q4_K_S", [15] = "Q4_K_M", [16] = "Q5_K_S", [17] = "Q5_K_M", [18] = "Q6_K",
        [19] = "IQ4_NL", [20] = "IQ2_XXS", [21] = "IQ2_XS", [22] = "Q2_K_S", [23] = "IQ3_XXS",
        [24] = "IQ1_S", [25] = "IQ4_XS", [26] = "IQ3_S", [27] = "IQ3_M", [28] = "IQ2_S", [29] = "IQ2_M",
        [30] = "IQ1_M", [31] = "BF16",
    };

    private static readonly HashSet<string> WantedScalars = new(StringComparer.Ordinal)
    {
        "general.parameter_count", "general.architecture", "general.name", "general.file_type",
    };

    public static GgufMetadata? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 8192, FileOptions.SequentialScan);
            if (ReadExact(stream, 4) is not [71, 71, 85, 70])
            {
                return null;
            }

            var version = ReadUInt32(stream);
            if (version is not 2 and not 3)
            {
                return null;
            }

            _ = ReadUInt64(stream);
            var kvCount = ReadUInt64(stream);
            if (kvCount > (ulong)MaxKv)
            {
                return null;
            }

            var scalarValues = new Dictionary<string, object>(StringComparer.Ordinal);
            var contextLengths = new List<long>();
            var blockCounts = new List<long>();
            var expertCounts = new Dictionary<string, long>(StringComparer.Ordinal);
            var expertUsedCounts = new Dictionary<string, long>(StringComparer.Ordinal);
            for (ulong index = 0; index < kvCount; index++)
            {
                if (stream.Position > MaxHeaderBytes)
                {
                    break;
                }

                var key = ReadString(stream, MaxKeyChars);
                var valueType = ReadUInt32(stream);
                if (valueType > 12)
                {
                    return null;
                }

                var wanted = WantedScalars.Contains(key)
                    || key.EndsWith(".context_length", StringComparison.Ordinal)
                    || key.EndsWith(".block_count", StringComparison.Ordinal)
                    || TryArchitectureScopedKey(key, "expert_count", out _)
                    || TryArchitectureScopedKey(key, "expert_used_count", out _);
                var value = ReadOrSkipValue(stream, key, (int)valueType, wanted);
                if (value is not null)
                {
                    if (key.EndsWith(".context_length", StringComparison.Ordinal) && TryPositiveInt(value, out var contextLength))
                    {
                        contextLengths.Add(contextLength);
                    }
                    else if (key.EndsWith(".block_count", StringComparison.Ordinal) && TryPositiveInt(value, out var blockCount))
                    {
                        blockCounts.Add(blockCount);
                    }
                    else if (TryArchitectureScopedKey(key, "expert_count", out var expertPrefix) && TryPositiveInt(value, out var expertCount))
                    {
                        expertCounts[expertPrefix] = Math.Max(expertCount, expertCounts.GetValueOrDefault(expertPrefix));
                    }
                    else if (TryArchitectureScopedKey(key, "expert_used_count", out var expertUsedPrefix) && TryPositiveInt(value, out var expertUsedCount))
                    {
                        expertUsedCounts[expertUsedPrefix] = Math.Max(expertUsedCount, expertUsedCounts.GetValueOrDefault(expertUsedPrefix));
                    }
                    else if (WantedScalars.Contains(key))
                    {
                        scalarValues[key] = value;
                    }
                }

                if (scalarValues.ContainsKey("general.parameter_count") && scalarValues.ContainsKey("general.architecture") && scalarValues.ContainsKey("general.file_type") && contextLengths.Count != 0 && blockCounts.Count != 0)
                {
                    break;
                }

                if (scalarValues.TryGetValue("general.architecture", out var currentArchitectureValue)
                    && currentArchitectureValue is string currentArchitecture
                    && contextLengths.Count != 0
                    && blockCounts.Count != 0
                    && expertCounts.ContainsKey(currentArchitecture)
                    && expertUsedCounts.ContainsKey(currentArchitecture))
                {
                    break;
                }
            }

            var architectureKey = scalarValues.TryGetValue("general.architecture", out var architectureValue) && architectureValue is string architectureText && architectureText.Length != 0
                ? architectureText
                : null;
            string? architecture = architectureKey?[..Math.Min(80, architectureKey.Length)];
            string? modelName = scalarValues.TryGetValue("general.name", out var nameValue) && nameValue is string nameText && nameText.Length != 0
                ? nameText[..Math.Min(120, nameText.Length)]
                : null;
            long? parameterCount = scalarValues.TryGetValue("general.parameter_count", out var parameterValue) && TryPositiveLong(parameterValue, out var parameters)
                ? parameters
                : null;
            int? fileType = scalarValues.TryGetValue("general.file_type", out var fileTypeValue) && TryPositiveInt(fileTypeValue, out var fileTypeNumber)
                ? fileTypeNumber
                : null;
            var contextLengthValue = contextLengths.Count == 0 ? null : (int?)contextLengths.Max();
            var blockCountValue = blockCounts.Count == 0 ? null : (int?)blockCounts.Max();
            var expertCountValue = architectureKey is not null && expertCounts.TryGetValue(architectureKey, out var architectureExpertCount) ? (int?)architectureExpertCount : null;
            var expertUsedCountValue = architectureKey is not null && expertUsedCounts.TryGetValue(architectureKey, out var architectureExpertUsedCount) ? (int?)architectureExpertUsedCount : null;
            return new GgufMetadata(
                architecture,
                modelName,
                parameterCount,
                parameterCount is null ? null : Math.Round(parameterCount.Value / 1_000_000_000.0, 3),
                fileType is null ? null : FileTypeNames.GetValueOrDefault(fileType.Value, "FT" + fileType.Value),
                fileType,
                contextLengthValue,
                blockCountValue,
                expertCountValue,
                expertUsedCountValue);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    private static object? ReadOrSkipValue(FileStream stream, string key, int valueType, bool wanted)
    {
        if (FixedSize.TryGetValue(valueType, out var fixedSize))
        {
            var raw = ReadExact(stream, fixedSize);
            if (!wanted)
            {
                return null;
            }

            return valueType switch
            {
                0 => raw[0],
                1 => (sbyte)raw[0],
                2 => BinaryPrimitives.ReadUInt16LittleEndian(raw),
                3 => BinaryPrimitives.ReadInt16LittleEndian(raw),
                4 => BinaryPrimitives.ReadUInt32LittleEndian(raw),
                5 => BinaryPrimitives.ReadInt32LittleEndian(raw),
                6 => BinaryPrimitives.ReadSingleLittleEndian(raw),
                7 => raw[0] != 0,
                10 => BinaryPrimitives.ReadUInt64LittleEndian(raw),
                11 => BinaryPrimitives.ReadInt64LittleEndian(raw),
                12 => BinaryPrimitives.ReadDoubleLittleEndian(raw),
                _ => null,
            };
        }

        if (valueType == 8)
        {
            var size = ReadUInt64(stream);
            if (size > (ulong)MaxScalarStringBytes)
            {
                throw new InvalidDataException("oversized GGUF scalar string");
            }

            if (!wanted)
            {
                Skip(stream, checked((long)size));
                return null;
            }

            return Encoding.UTF8.GetString(ReadExact(stream, checked((int)size)));
        }

        if (valueType != 9)
        {
            throw new InvalidDataException("unknown GGUF value type");
        }

        var subtype = ReadUInt32(stream);
        var count = ReadUInt64(stream);
        SkipArray(stream, (int)subtype, count);
        return null;
    }

    private static void SkipArray(FileStream stream, int subtype, ulong count)
    {
        if (count > (ulong)MaxArrayItems)
        {
            throw new InvalidDataException("oversized GGUF array");
        }

        if (FixedSize.TryGetValue(subtype, out var fixedSize))
        {
            Skip(stream, checked((long)(count * (ulong)fixedSize)));
            return;
        }

        if (subtype == 8)
        {
            for (ulong index = 0; index < count; index++)
            {
                var size = ReadUInt64(stream);
                if (size > (ulong)MaxArrayStringBytes)
                {
                    throw new InvalidDataException("oversized GGUF string array item");
                }

                Skip(stream, checked((long)size));
                if (stream.Position > MaxHeaderBytes)
                {
                    return;
                }
            }

            return;
        }

        throw new InvalidDataException("unsupported GGUF array type");
    }

    private static string ReadString(FileStream stream, int maxBytes)
    {
        var size = ReadUInt64(stream);
        if (size > (ulong)maxBytes)
        {
            throw new InvalidDataException("oversized GGUF string");
        }

        return Encoding.UTF8.GetString(ReadExact(stream, checked((int)size)));
    }

    private static byte[] ReadExact(FileStream stream, int size)
    {
        var data = new byte[size];
        var offset = 0;
        while (offset < size)
        {
            var read = stream.Read(data, offset, size - offset);
            if (read == 0)
            {
                throw new InvalidDataException("truncated GGUF");
            }

            offset += read;
        }

        return data;
    }

    private static uint ReadUInt32(FileStream stream) => BinaryPrimitives.ReadUInt32LittleEndian(ReadExact(stream, 4));

    private static ulong ReadUInt64(FileStream stream) => BinaryPrimitives.ReadUInt64LittleEndian(ReadExact(stream, 8));

    private static void Skip(FileStream stream, long size)
    {
        if (size < 0 || stream.Position + size > stream.Length)
        {
            throw new InvalidDataException("truncated GGUF");
        }

        stream.Seek(size, SeekOrigin.Current);
    }

    private static bool TryArchitectureScopedKey(string key, string leaf, out string prefix)
    {
        prefix = string.Empty;
        var suffix = "." + leaf;
        if (!key.EndsWith(suffix, StringComparison.Ordinal) || key.Length <= suffix.Length)
        {
            return false;
        }

        var prefixLength = key.Length - suffix.Length;
        if (key.IndexOf('.', StringComparison.Ordinal) != prefixLength || key.StartsWith("general.", StringComparison.Ordinal) || key.StartsWith("tokenizer.", StringComparison.Ordinal))
        {
            return false;
        }

        prefix = key[..prefixLength];
        return prefix.Length != 0;
    }

    private static bool TryPositiveLong(object value, out long result)
    {
        result = value switch
        {
            byte number => number,
            sbyte number => number,
            ushort number => number,
            short number => number,
            uint number => number,
            int number => number,
            ulong number when number <= long.MaxValue => (long)number,
            long number => number,
            float number when number > 0 && number <= long.MaxValue => (long)number,
            double number when number > 0 && number <= long.MaxValue => (long)number,
            _ => 0,
        };
        return result > 0;
    }

    private static bool TryPositiveInt(object value, out int result)
    {
        result = 0;
        return TryPositiveLong(value, out var longValue) && longValue <= int.MaxValue && (result = (int)longValue) > 0;
    }
}
