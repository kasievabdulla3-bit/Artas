using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Errors;

namespace Artas.AI.Usage;

public sealed class ProviderUsageTracker
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly object _sync = new();
    private string? _persistenceError;

    public ProviderUsageTracker(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Usage ledger path is empty.", nameof(filePath));
        }

        _filePath = Path.GetFullPath(filePath);
    }

    public static ProviderUsageTracker ForCurrentUser() =>
        new(Path.Combine(Artas.Core.Paths.ArtasPaths.DataDirectory, "provider_usage.json"));

    public ProviderUsageSnapshot MonthUsage(string provider)
    {
        lock (_sync)
        {
            EnsureUsable();
            var root = Load();
            if (!TryGetProviderBucket(root, provider, out var bucket))
            {
                return new ProviderUsageSnapshot(0, 0, 0, 0, 0m);
            }

            return new ProviderUsageSnapshot(
                ReadNonNegativeInt(bucket, "requests"),
                ReadNonNegativeInt(bucket, "prompt_tokens"),
                ReadNonNegativeInt(bucket, "completion_tokens"),
                ReadNonNegativeInt(bucket, "total_tokens"),
                ReadNonNegativeDecimal(bucket, "estimated_cost_usd"));
        }
    }

    public void Record(string provider, string model, int promptTokens, int completionTokens, int totalTokens, decimal inputCostPerMillion, decimal outputCostPerMillion)
    {
        lock (_sync)
        {
            EnsureUsable();
            var root = Load();
            var month = DateTimeOffset.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
            if (root[month] is not JsonObject monthBucket)
            {
                monthBucket = [];
                root[month] = monthBucket;
            }

            if (monthBucket[provider] is not JsonObject bucket)
            {
                bucket = new JsonObject
                {
                    ["requests"] = 0,
                    ["prompt_tokens"] = 0,
                    ["completion_tokens"] = 0,
                    ["total_tokens"] = 0,
                    ["estimated_cost_usd"] = 0m,
                    ["models"] = new JsonObject(),
                };
                monthBucket[provider] = bucket;
            }

            var cost = decimal.Round(
                promptTokens / 1_000_000m * inputCostPerMillion + completionTokens / 1_000_000m * outputCostPerMillion,
                6);
            bucket["requests"] = ReadNonNegativeInt(bucket, "requests") + 1;
            bucket["prompt_tokens"] = ReadNonNegativeInt(bucket, "prompt_tokens") + promptTokens;
            bucket["completion_tokens"] = ReadNonNegativeInt(bucket, "completion_tokens") + completionTokens;
            bucket["total_tokens"] = ReadNonNegativeInt(bucket, "total_tokens") + totalTokens;
            bucket["estimated_cost_usd"] = decimal.Round(ReadNonNegativeDecimal(bucket, "estimated_cost_usd") + cost, 6);

            if (bucket["models"] is not JsonObject models)
            {
                models = [];
                bucket["models"] = models;
            }

            if (models[model] is not JsonObject modelBucket)
            {
                modelBucket = new JsonObject { ["requests"] = 0, ["total_tokens"] = 0 };
                models[model] = modelBucket;
            }

            modelBucket["requests"] = ReadNonNegativeInt(modelBucket, "requests") + 1;
            modelBucket["total_tokens"] = ReadNonNegativeInt(modelBucket, "total_tokens") + totalTokens;
            Save(root);
        }
    }

    private void EnsureUsable()
    {
        if (_persistenceError is not null)
        {
            throw new ArtasException(ArtasErrorCode.Unknown, "Внешний API заблокирован: не удалось сохранить журнал использования. Проверьте provider_usage.json.", _persistenceError);
        }
    }

    private JsonObject Load()
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(_filePath)) is not JsonObject root)
            {
                throw new InvalidDataException("usage ledger root is not an object");
            }

            foreach (var month in root)
            {
                if (month.Value is not JsonObject providers)
                {
                    throw new InvalidDataException("usage ledger month structure is invalid");
                }

                foreach (var provider in providers)
                {
                    if (provider.Value is not JsonObject bucket)
                    {
                        throw new InvalidDataException("usage ledger provider structure is invalid");
                    }

                    _ = ReadNonNegativeInt(bucket, "requests");
                    _ = ReadNonNegativeInt(bucket, "prompt_tokens");
                    _ = ReadNonNegativeInt(bucket, "completion_tokens");
                    _ = ReadNonNegativeInt(bucket, "total_tokens");
                    _ = ReadNonNegativeDecimal(bucket, "estimated_cost_usd");
                    if (bucket["models"] is not JsonObject models)
                    {
                        throw new InvalidDataException("usage ledger model structure is invalid");
                    }

                    foreach (var model in models)
                    {
                        if (model.Value is not JsonObject modelBucket)
                        {
                            throw new InvalidDataException("usage ledger model bucket is invalid");
                        }

                        _ = ReadNonNegativeInt(modelBucket, "requests");
                        _ = ReadNonNegativeInt(modelBucket, "total_tokens");
                    }
                }
            }

            return root;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new ArtasException(
                ArtasErrorCode.Unknown,
                "Внешний API заблокирован: локальный журнал использования повреждён. Восстановите или удалите provider_usage.json после проверки.",
                _filePath,
                ex);
        }
    }

    private void Save(JsonObject root)
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, root.ToJsonString(SerializerOptions));
                File.Move(tempPath, _filePath, overwrite: true);
                _persistenceError = null;
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _persistenceError = ex.Message;
        }
    }

    private static bool TryGetProviderBucket(JsonObject root, string provider, out JsonObject bucket)
    {
        bucket = [];
        var month = DateTimeOffset.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        if (root[month] is not JsonObject monthBucket || monthBucket[provider] is not JsonObject found)
        {
            return false;
        }

        bucket = found;
        return true;
    }

    private static int ReadNonNegativeInt(JsonObject bucket, string key)
    {
        var node = bucket[key];
        if (node is null)
        {
            return 0;
        }

        if (node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<int>(out var value) || value < 0)
        {
            throw new InvalidDataException($"usage ledger numeric field {key} is invalid");
        }

        return value;
    }

    private static decimal ReadNonNegativeDecimal(JsonObject bucket, string key)
    {
        var node = bucket[key];
        if (node is null)
        {
            return 0m;
        }

        if (node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<decimal>(out var value) || value < 0m)
        {
            throw new InvalidDataException($"usage ledger numeric field {key} is invalid");
        }

        return value;
    }
}
