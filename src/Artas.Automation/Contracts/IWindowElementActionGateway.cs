namespace Artas.Automation.Contracts;

public interface IWindowElementActionGateway
{
    Task<AccessibilityActionResolution> ResolveDefaultActionAsync(AccessibilityObjectReference reference, CancellationToken cancellationToken);

    Task<AccessibilityActionInvocationStatus> InvokeActionAsync(AccessibilityObjectReference reference, AccessibilityActionInfo action, CancellationToken cancellationToken);
}
