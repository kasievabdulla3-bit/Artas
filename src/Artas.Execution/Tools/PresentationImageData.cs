namespace Artas.Execution.Tools;

internal sealed record PresentationImageData(byte[] Bytes, string Extension, string SourceUrl, int Width, int Height, int SlideIndex = -1);
