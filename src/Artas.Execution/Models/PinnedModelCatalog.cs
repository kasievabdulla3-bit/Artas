using Artas.Core.Hardware;

namespace Artas.Execution.Models;

public static class PinnedModelCatalog
{
    public static readonly PinnedModelArtifact LightweightQwen = new(
        "qwen35-08b-q4km",
        1,
        "Qwen3.5 0.8B Instruct Q4_K_M",
        "очень быстрые простые ответы и резерв",
        "Qwen3.5-0.8B-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/Qwen3.5-0.8B-GGUF/resolve/6ab461498e2023f6e3c1baea90a8f0fe38ab64d0/Qwen3.5-0.8B-Q4_K_M.gguf",
        532517120,
        "bd258782e35f7f458f8aced1adc053e6e92e89bc735ba3be89d38a06121dc517",
        0.8,
        true);

    public static readonly PinnedModelArtifact Qwen2B = new(
        "qwen35-2b-q4km",
        2,
        "Qwen3.5 2B Instruct Q4_K_M",
        "слабые CPU и ограниченная память",
        "Qwen3.5-2B-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/resolve/f6d5376be1edb4d416d56da11e5397a961aca8ae/Qwen3.5-2B-Q4_K_M.gguf",
        1280835840,
        "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223",
        2.0,
        false);

    public static readonly PinnedModelArtifact Qwen4B = new(
        "qwen35-4b-q4km",
        3,
        "Qwen3.5 4B Instruct Q4_K_M",
        "быстрый сбалансированный локальный интеллект",
        "Qwen3.5-4B-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/Qwen3.5-4B-Q4_K_M.gguf",
        2740937888,
        "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4",
        4.0,
        false);

    public static readonly PinnedModelArtifact Qwen35BQ2 = new(
        "qwen4-35b-a3b-q2k",
        4,
        "Qwen4 35B-A3B MoE Q2_K",
        "MoE: качество большой модели с активными ~3B на сильной hybrid-системе",
        "Qwen4-35B-A3B-Q2_K-00001-of-00003.gguf",
        "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q2_K-00001-of-00003.gguf",
        27864673920,
        "6461af7b5ba3b888925e85cfbd15834705e30e69234c528963170b1ee051efd1",
        35.0,
        false,
        ActiveParamsB: 3.0,
        MoeGpuWeightRatio: 0.22,
        InstallMinRamMb: 24576,
        InstallMinCombinedMb: 40960,
        Parts:
        [
            new PinnedModelPart(
                "Qwen4-35B-A3B-Q2_K-00001-of-00003.gguf",
                "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q2_K-00001-of-00003.gguf",
                10948256,
                "6461af7b5ba3b888925e85cfbd15834705e30e69234c528963170b1ee051efd1"),
            new PinnedModelPart(
                "Qwen4-35B-A3B-Q2_K-00002-of-00003.gguf",
                "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q2_K-00002-of-00003.gguf",
                23459811904,
                "71b83f6501e5356adffa7ae5c4dbb485018e2c47b9c1784b44d903cc31af174f"),
            new PinnedModelPart(
                "Qwen4-35B-A3B-Q2_K-00003-of-00003.gguf",
                "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q2_K-00003-of-00003.gguf",
                4393913760,
                "92caba995e51efe9f9ccca4752f14d4cf753d893e7ed57d5d171483f66a86f8f"),
        ]);

    public static readonly PinnedModelArtifact Qwen9B = new(
        "qwen35-9b-q4km",
        4,
        "Qwen3.5 9B Instruct Q4_K_M",
        "dense fallback для систем, где MoE ещё не помещается",
        "Qwen3.5-9B-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/3885219b6810b007914f3a7950a8d1b469d598a5/Qwen3.5-9B-Q4_K_M.gguf",
        5680522464,
        "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8",
        9.0,
        false);

    public static readonly PinnedModelArtifact Qwen35BQ4 = new(
        "qwen4-35b-a3b-q4km",
        5,
        "Qwen4 35B-A3B MoE Q4_K_M",
        "максимальное локальное качество; MoE активирует только нужные эксперты",
        "Qwen4-35B-A3B-Q4_K_M-00001-of-00003.gguf",
        "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q4_K_M-00001-of-00003.gguf",
        32897838496,
        "3541f3a49fa532033534566924d059f408365636fb0bb7e43743e3a1868e972c",
        35.0,
        false,
        ActiveParamsB: 3.0,
        MoeGpuWeightRatio: 0.22,
        InstallMinRamMb: 28672,
        InstallMinCombinedMb: 40960,
        Parts:
        [
            new PinnedModelPart(
                "Qwen4-35B-A3B-Q4_K_M-00001-of-00003.gguf",
                "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q4_K_M-00001-of-00003.gguf",
                10948032,
                "3541f3a49fa532033534566924d059f408365636fb0bb7e43743e3a1868e972c"),
            new PinnedModelPart(
                "Qwen4-35B-A3B-Q4_K_M-00002-of-00003.gguf",
                "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q4_K_M-00002-of-00003.gguf",
                27989660224,
                "5adee87dac6970b651dae0221d822f8ffbe99f3dbd49b9f654c750ae091a0634"),
            new PinnedModelPart(
                "Qwen4-35B-A3B-Q4_K_M-00003-of-00003.gguf",
                "https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF/resolve/3491e7cd686ae33d406931faf76db98fc6cb9c06/Qwen4-35B-A3B-Q4_K_M-00003-of-00003.gguf",
                4897230240,
                "70d8ede707bb6c36bdd91c3d728b76378e61a991177cdcc7b65bee70dde5f5e7"),
        ]);


    public static readonly PinnedModelArtifact Coder7B = new(
        "qwen25-coder-7b",
        4,
        "Qwen2.5 Coder 7B Instruct Q4_K_M",
        "специализированная модель для кода и рефакторинга",
        "qwen2.5-coder-7b-instruct-q4_k_m.gguf",
        "https://huggingface.co/Qwen/Qwen2.5-Coder-7B-Instruct-GGUF/resolve/13fb94bfda8c8cf22497dc57b78f391a9acb426a/qwen2.5-coder-7b-instruct-q4_k_m.gguf",
        4683073536,
        "509287f78cb4d4cf6b3843734733b914b2c158e43e22a7f4bf5e963800894d3c",
        7.0,
        false,
        AutomaticSelection: false);

    public static readonly PinnedModelArtifact Glm47Flash = new(
        "glm47-flash-q4km",
        4,
        "GLM-4.7 Flash 30B-A3B MoE Q4_K_M",
        "GLM MoE для кода и agentic-задач на сильных системах",
        "GLM-4.7-Flash-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/GLM-4.7-Flash-GGUF/resolve/0d32489ecb9db6d2a4fc93bd27ef01519f95474d/GLM-4.7-Flash-Q4_K_M.gguf",
        18312339808,
        "29837ed2c0fc5f51981adf8ac8083fcf80743c598381f13e9f06cbad0498b174",
        30.0,
        false,
        ActiveParamsB: 3.0,
        MoeGpuWeightRatio: 0.22,
        InstallMinRamMb: 16384,
        InstallMinCombinedMb: 24576,
        AutomaticSelection: false);

    public static readonly IReadOnlyList<PinnedModelArtifact> All = CreateValidatedCatalog();

    public static int RecommendedModelLevel(HardwareSnapshot hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        if (hardware.MemoryPressure || hardware.CpuPressure)
        {
            return 1;
        }

        var ram = hardware.RamTotalMb;
        var vram = hardware.GpuPressure ? 0 : hardware.TotalVramMb;
        var cores = hardware.CpuCoresPhysical ?? hardware.CpuCoresLogical;
        if ((vram >= 16384 && ram >= 32768) || (ram >= 49152 && cores >= 12))
        {
            return 5;
        }

        if ((vram >= 8192 && ram >= 16384) || (ram >= 20480 && cores >= 8))
        {
            return 4;
        }

        if ((vram >= 4096 || ram >= 12288) && ram >= 8192)
        {
            return 3;
        }

        return ram >= 6144 ? 2 : 1;
    }

    public static PinnedModelArtifact RecommendedArtifact(HardwareSnapshot hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        var preferDenseNineB = PrefersDenseNineB(hardware);
        IReadOnlyList<PinnedModelArtifact> denseFallbacks = preferDenseNineB
            ? [Qwen9B, Qwen4B, Qwen2B, LightweightQwen]
            : [Qwen4B, Qwen9B, Qwen2B, LightweightQwen];
        IReadOnlyList<PinnedModelArtifact> candidates = RecommendedModelLevel(hardware) switch
        {
            >= 5 => [Qwen35BQ4, Qwen35BQ2, .. denseFallbacks],
            4 => [Qwen35BQ2, .. denseFallbacks],
            3 => [Qwen4B, Qwen2B, LightweightQwen],
            2 => [Qwen2B, LightweightQwen],
            _ => [LightweightQwen],
        };
        return candidates.FirstOrDefault(candidate => FitsArtifact(candidate, hardware)) ?? LightweightQwen;
    }

    internal static bool PrefersDenseNineB(HardwareSnapshot hardware) =>
        (!hardware.GpuPressure && hardware.TotalVramMb >= 8192) || (hardware.CpuCoresPhysical ?? hardware.CpuCoresLogical) >= 12;

    public static bool FitsArtifact(PinnedModelArtifact artifact, HardwareSnapshot hardware)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(hardware);
        var ramTotal = hardware.RamTotalMb;
        var vramTotal = hardware.GpuPressure ? 0 : hardware.TotalVramMb;
        if (ramTotal < artifact.InstallMinRamMb || ramTotal + vramTotal < artifact.InstallMinCombinedMb)
        {
            return false;
        }

        var requirementMb = artifact.SizeBytes / 1024.0 / 1024.0;
        var ramAvailable = hardware.RamAvailableMb ?? 0;
        var hostBudget = Math.Max(0, ramAvailable - 2500) * 0.82;
        var vramBudget = hardware.TotalVramMb > 0 && !hardware.GpuPressure && !hardware.MemoryPressure
            ? hardware.TotalVramMb * 0.72
            : 0.0;
        if (artifact.IsMoe)
        {
            return requirementMb <= hostBudget + vramBudget && ramAvailable >= 4096;
        }

        if (vramBudget > 0)
        {
            var hostReserve = 1536 + Math.Min(1024.0, requirementMb * 0.08);
            return requirementMb <= vramBudget && ramAvailable >= hostReserve;
        }

        return requirementMb <= hostBudget;
    }

    public static IReadOnlyList<PinnedModelArtifact> StartupArtifacts(HardwareSnapshot hardware, bool manualModelSelection)
    {
        if (manualModelSelection)
        {
            return [Qwen2B];
        }

        var recommended = RecommendedArtifact(hardware);
        if (recommended.Id is var id && id == LightweightQwen.Id)
        {
            return [LightweightQwen];
        }

        return id == Qwen2B.Id ? [Qwen2B] : [Qwen2B, recommended];
    }

    private static PinnedModelArtifact[] CreateValidatedCatalog()
    {
        PinnedModelArtifact[] catalog = [LightweightQwen, Qwen2B, Qwen4B, Coder7B, Qwen9B, Glm47Flash, Qwen35BQ2, Qwen35BQ4];
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var artifact in catalog)
        {
            artifact.ValidateDefinition();
            foreach (var part in artifact.FileParts)
            {
                if (!fileNames.Add(part.FileName))
                {
                    throw new InvalidOperationException("Pinned catalog part file names must be globally distinct.");
                }
            }
        }

        return catalog;
    }
}
