namespace Artas.Presentation.ViewModels;

public enum OperatorConfirmationRisk
{
    Unknown,
    ReadOnly,
    LocalMutation,
    ExternalEffect,
    Destructive,
}
