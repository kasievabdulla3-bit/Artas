namespace Artas.Automation.Contracts;

public interface ISemanticScreenContextProvider
{
    Task<ScreenSemanticSnapshot> CaptureAsync(int maxElements, CancellationToken cancellationToken);
}
