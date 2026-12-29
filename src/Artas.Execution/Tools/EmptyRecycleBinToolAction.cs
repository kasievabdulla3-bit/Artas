using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class EmptyRecycleBinToolAction : IToolAction
{
    private const string Operation = "empty-windows-recycle-bin";

    public ToolDefinition Definition { get; } = new("empty_recycle_bin", "Empty the Windows Recycle Bin after exact confirmation; deleted items cannot be restored.", ToolRiskLevel.Destructive, false, true, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(ToolValidationResult.Blocked("Очистка корзины поддерживается только на Windows."));
        }

        return Task.FromResult(ToolValidationResult.RequiresConfirmation(
            "Корзина Windows будет полностью очищена; файлы из неё нельзя будет восстановить.",
            Operation,
            Fingerprint(),
            new ToolConfirmationFacts(Operation, null, null, null, true, null, "Очистка корзины необратимо удалит её текущее содержимое.", "Отмена не удаляет файлы из корзины.")));
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(ToolExecutionResult.Blocked("Очистка корзины поддерживается только на Windows."));
        }

        var fingerprint = Fingerprint();
        if (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return Task.FromResult(ToolExecutionResult.ConfirmationRequired(
                "Корзина Windows будет полностью очищена; файлы из неё нельзя будет восстановить.",
                Operation,
                fingerprint));
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = SHEmptyRecycleBin(IntPtr.Zero, null, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound);
            return Task.FromResult(result == 0
                ? ToolExecutionResult.Success("Корзина Windows очищена.")
                : ToolExecutionResult.Failed("Windows не смогла очистить корзину, HRESULT 0x" + result.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + "."));
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or ExternalException)
        {
            return Task.FromResult(ToolExecutionResult.Failed("Очистка корзины Windows недоступна.", ex.Message));
        }
    }

    private static string Fingerprint() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Operation)));

    private const uint SherbNoConfirmation = 0x00000001;
    private const uint SherbNoProgressUi = 0x00000002;
    private const uint SherbNoSound = 0x00000004;

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
}
