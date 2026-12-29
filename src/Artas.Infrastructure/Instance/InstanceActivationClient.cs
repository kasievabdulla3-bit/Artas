using System.IO.Pipes;

namespace Artas.Infrastructure.Instance;

public static class InstanceActivationClient
{
    public static async Task<bool> TryActivateAsync(string pipeName, CancellationToken cancellationToken, int attempts = 30)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        attempts = Math.Clamp(attempts, 1, 20);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (await TryActivateOnceAsync(pipeName, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            if (attempt + 1 < attempts)
            {
                try
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }
            }
        }

        return false;
    }

    private static async Task<bool> TryActivateOnceAsync(string pipeName, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var buffer = new byte[3];
            await client.ReadExactlyAsync(buffer, timeout.Token).ConfigureAwait(false);
            return buffer.AsSpan().SequenceEqual("ok\n"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or NotSupportedException or PlatformNotSupportedException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }
}
