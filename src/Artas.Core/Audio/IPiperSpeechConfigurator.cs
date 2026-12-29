namespace Artas.Core.Audio;

public interface IPiperSpeechConfigurator
{
    PiperSpeechConfigurationResult ConfigurePiperSpeech(string executablePath, string voiceModelPath);
}
