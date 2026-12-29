namespace Artas.Core.Models;

public sealed record GgufMetadata(
    string? Architecture,
    string? ModelName,
    long? ParameterCount,
    double? ParamsB,
    string? Quant,
    int? FileType,
    int? ContextLength,
    int? BlockCount,
    int? ExpertCount = null,
    int? ExpertUsedCount = null);
