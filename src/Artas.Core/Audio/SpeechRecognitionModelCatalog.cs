namespace Artas.Core.Audio;

public static class SpeechRecognitionModelCatalog
{
    private const string Revision = "v5";
    private const string Root = "https://huggingface.co/sandrohanea/whisper.net/resolve/" + Revision + "/q5_0/";

    public static readonly SpeechRecognitionModelArtifact Tiny = new(
        "whisper-tiny-q5_0",
        "tiny",
        "Whisper Tiny Q5_0",
        "ggml-tiny-q5_0.bin",
        Root + "ggml-tiny.bin",
        29875721,
        "bf65504605bf1b8c7775b641aae82990010ea27d589e3b84ac82592cbdd38ed0");

    public static readonly SpeechRecognitionModelArtifact Base = new(
        "whisper-base-q5_0",
        "base",
        "Whisper Base Q5_0",
        "ggml-base-q5_0.bin",
        Root + "ggml-base.bin",
        55295433,
        "0238cb211a43e8ec0c64c0c4f98d4dbd22682579fa2ab20b49f083c529e7d1f3");

    public static readonly SpeechRecognitionModelArtifact Small = new(
        "whisper-small-q5_0",
        "small",
        "Whisper Small Q5_0",
        "ggml-small-q5_0.bin",
        Root + "ggml-small.bin",
        175209663,
        "23ad5215d37677f8eb8cbc41b4d0d4e451229f811be5206ff116dd9337eba748");

    public static IReadOnlyList<SpeechRecognitionModelArtifact> All { get; } = [Tiny, Base, Small];

    static SpeechRecognitionModelCatalog()
    {
        foreach (var artifact in All)
        {
            artifact.ValidateDefinition();
        }
    }


    public static bool TryGetConcrete(string? key, out SpeechRecognitionModelArtifact artifact)
    {
        artifact = All.FirstOrDefault(candidate => string.Equals(candidate.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase))!;
        return artifact is not null;
    }

    public static SpeechRecognitionModelArtifact ForKey(string? key) => key?.Trim().ToLowerInvariant() switch
    {
        "tiny" => Tiny,
        "base" => Base,
        "small" => Small,
        _ => Small,
    };
}
