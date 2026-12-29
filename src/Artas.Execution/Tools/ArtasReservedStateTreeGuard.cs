using Artas.Core.Errors;
using Artas.Core.Paths;

namespace Artas.Execution.Tools;

internal static class ArtasReservedStateTreeGuard
{
    public static void EnsureTreeMutationAllowed(string path, int maxEntries, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var entries = 0;
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                entries++;
                if (entries > maxEntries)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Folder is too large for complete reserved-state validation.", path);
                }

                if (ArtasReservedPathNames.IsReservedComponent(Path.GetFileName(child)))
                {
                    throw new ArtasException(ArtasErrorCode.ProtectedPath, "Directory contains reserved Artas recovery state and cannot be copied, moved, renamed, archived or deleted as a whole.", child);
                }

                SensitivePathGuard.EnsureNotSensitive(child);
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Folder contains a symlink, junction or reparse point; recursive operation is blocked.", child);
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(child);
                }
            }
        }
    }
}
