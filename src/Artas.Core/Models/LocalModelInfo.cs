namespace Artas.Core.Models;

public sealed record LocalModelInfo(
    string Path,
    string Name,
    long SizeMb,
    double ParamsB,
    string Quant,
    string? Architecture,
    string? ModelName,
    long? ParameterCount,
    int? ContextLength,
    int? BlockCount,
    int? FileType,
    bool MultiPart = false,
    bool Incomplete = false,
    int MissingParts = 0,
    bool Moe = false,
    double ActiveParamsB = 0,
    double MoeGpuWeightRatio = 0,
    string CatalogId = "",
    int? ExpertCount = null,
    int? ExpertUsedCount = null);
