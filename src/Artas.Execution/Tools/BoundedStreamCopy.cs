using System.Buffers;

namespace Artas.Execution.Tools;

internal static class BoundedStreamCopy
{
    public static async Task CopyExactlyAsync(Stream input, Stream output, long expectedBytes, CancellationToken cancellationToken)
    {
        var rented = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            long copied = 0;
            while (copied < expectedBytes)
            {
                var remaining = expectedBytes - copied;
                var read = await input.ReadAsync(rented.AsMemory(0, (int)Math.Min(rented.Length, remaining)), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException("Input ended before the verified byte count was copied.");
                }

                await output.WriteAsync(rented.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                copied += read;
            }

            if (await input.ReadAsync(rented.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new InvalidDataException("Input produced more bytes than the verified byte count.");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
