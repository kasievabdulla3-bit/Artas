using System.IO.Compression;
using System.Security.Cryptography;
using Artas.Core.Errors;

namespace Artas.AI.Runtime;

public sealed class LlamaRuntimeInstaller(HttpClient httpClient)
{
    public const string Release = "b13523";
    private const int MaxArchiveEntries = 200;
    private const long MaxArchiveUncompressedBytes = 180 * 1024 * 1024;
    private const int CopyBufferBytes = 1024 * 1024;
    private const string WindowsServerSha256 = "0c54e90d31ab9d996ffad19cff7fc9e98d802325399eba3028358afcf6caea87";
    private const string WindowsServerImplSha256 = "5602ff956e9f16ecd6a33a47a6e9d21895c271bcf993d4b4d12f5832a22d2418";

    private static readonly RuntimeArtifact WindowsCpu = new(
        "cpu",
        "llama.cpp b13523 Windows CPU x64",
        "llama-b13523-bin-win-cpu-x64.zip",
        "https://github.com/ggml-org/llama.cpp/releases/download/b13523/llama-b13523-bin-win-cpu-x64.zip",
        27719470,
        "73b79955ad6f384718c9456752e745209f7ddf0fd1600aa29d550a12301aa43e",
        WindowsServerSha256,
        WindowsServerImplSha256);

    private static readonly RuntimeArtifact WindowsVulkan = new(
        "vulkan",
        "llama.cpp b13523 Windows Vulkan x64",
        "llama-b13523-bin-win-vulkan-x64.zip",
        "https://github.com/ggml-org/llama.cpp/releases/download/b13523/llama-b13523-bin-win-vulkan-x64.zip",
        31100698,
        "6f2583e64c182300175528b444c16830eb3badf535404263049080f6cf25440a",
        WindowsServerSha256,
        WindowsServerImplSha256);

    public static RuntimeArtifact? PinnedArtifactForCurrentPlatform(bool preferVulkan)
    {
        if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64)
        {
            return preferVulkan ? WindowsVulkan : WindowsCpu;
        }

        return null;
    }

    public async Task<RuntimeInstallResult> EnsureInstalledAsync(string targetDirectory, bool preferVulkan, string cacheDirectory, CancellationToken cancellationToken,
        Action<long, long>? progress = null)
    {
        var artifact = PinnedArtifactForCurrentPlatform(preferVulkan);
        if (artifact is null)
        {
            return new RuntimeInstallResult(false, false, "Pinned llama.cpp runtime is available only for x64 Windows; install llama-server manually for this platform.", null);
        }

        return await InstallAsync(artifact, targetDirectory, cacheDirectory, cancellationToken, progress).ConfigureAwait(false);
    }

    public async Task<RuntimeInstallResult> InstallAsync(RuntimeArtifact artifact, string targetDirectory, string cacheDirectory, CancellationToken cancellationToken,
        Action<long, long>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        if (string.IsNullOrWhiteSpace(targetDirectory) || string.IsNullOrWhiteSpace(cacheDirectory))
        {
            return new RuntimeInstallResult(false, false, "Runtime target/cache directory is empty.", null);
        }

        string target;
        string cache;
        try
        {
            target = Path.GetFullPath(targetDirectory);
            cache = Path.GetFullPath(cacheDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new RuntimeInstallResult(false, false, "Runtime directory path is invalid.", null);
        }

        const string serverName = "llama-server.exe";
        var serverPath = Path.Combine(target, serverName);
        if (File.Exists(serverPath))
        {
            return new RuntimeInstallResult(true, true, "llama-server is already installed; existing runtime was not overwritten.", target);
        }

        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            return new RuntimeInstallResult(false, false, "llama.cpp directory already contains user files; Artas does not overwrite a manual runtime installation.", target);
        }

        try
        {
            Directory.CreateDirectory(cache);
            var requiredBytes = artifact.SizeBytes + MaxArchiveUncompressedBytes + artifact.SizeBytes / 10;
            var root = Path.GetPathRoot(cache) ?? cache;
            if (new DriveInfo(root).AvailableFreeSpace < requiredBytes)
            {
                return new RuntimeInstallResult(false, false, $"Not enough free space for llama.cpp runtime; about {requiredBytes / 1024 / 1024} MiB is required.", target);
            }

            var archivePath = await DownloadPinnedArtifactAsync(artifact, cache, cancellationToken, progress).ConfigureAwait(false);
            var staging = Path.Combine(Path.GetDirectoryName(target) ?? cache, Path.GetFileName(target) + ".staging-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(staging);
                await ExtractZipAsync(archivePath, staging, cancellationToken).ConfigureAwait(false);

                ValidateExtractedRuntime(staging, artifact);
                if (Directory.Exists(target))
                {
                    Directory.Delete(target, recursive: false);
                }

                Directory.Move(staging, target);
                return new RuntimeInstallResult(true, false, "llama.cpp runtime installed and pinned hashes verified.", target);
            }
            catch
            {
                TryDeleteDirectory(staging);
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDeleteFile(Path.Combine(cache, artifact.FileName + ".part"));
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeleteFile(Path.Combine(cache, artifact.FileName + ".part"));
            return new RuntimeInstallResult(false, false, "llama.cpp runtime download timed out after 5 minutes; partial data was not installed.", target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or ArtasException)
        {
            TryDeleteFile(Path.Combine(cache, artifact.FileName + ".part"));
            return new RuntimeInstallResult(false, false, ex is ArtasException artas ? artas.UserMessage : "llama.cpp runtime installation failed safely: " + ex.Message, target);
        }
    }

    private async Task<string> DownloadPinnedArtifactAsync(RuntimeArtifact artifact, string cacheDirectory, CancellationToken cancellationToken,
        Action<long, long>? progress = null)
    {
        progress?.Invoke(0, artifact.SizeBytes);
        var finalPath = Path.Combine(cacheDirectory, artifact.FileName);
        var partPath = finalPath + ".part";
        if (File.Exists(finalPath) && (await HashFileAsync(finalPath, cancellationToken).ConfigureAwait(false)).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return finalPath;
        }

        if (File.Exists(finalPath))
        {
            throw new InvalidDataException("Cached runtime archive differs from the pinned hash and was not overwritten.");
        }

        using var downloadDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        downloadDeadline.CancelAfter(TimeSpan.FromMinutes(5));
        var downloadToken = downloadDeadline.Token;
        using (var response = await httpClient.GetAsync(artifact.Url, HttpCompletionOption.ResponseHeadersRead, downloadToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(downloadToken).ConfigureAwait(false);
            await using var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferBytes, useAsync: true);
            var buffer = new byte[CopyBufferBytes];
            long written = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, downloadToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                written += read;
                if (written > artifact.SizeBytes)
                {
                    throw new InvalidDataException("Downloaded runtime exceeds the pinned byte size.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), downloadToken).ConfigureAwait(false);
                progress?.Invoke(written, artifact.SizeBytes);
            }
        }

        var info = new FileInfo(partPath);
        if (!info.Exists || info.Length != artifact.SizeBytes)
        {
            TryDeleteFile(partPath);
            throw new InvalidDataException("Downloaded runtime byte size does not match the pinned artifact metadata.");
        }

        var digest = await HashFileAsync(partPath, downloadToken).ConfigureAwait(false);
        if (!digest.Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(partPath);
            throw new InvalidDataException("Downloaded runtime SHA-256 does not match the pinned artifact hash.");
        }

        if (File.Exists(finalPath))
        {
            var existingDigest = await HashFileAsync(finalPath, cancellationToken).ConfigureAwait(false);
            if (!existingDigest.Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Cached runtime archive differs from the pinned hash and was not overwritten.");
            }

            TryDeleteFile(partPath);
        }
        else
        {
            File.Move(partPath, finalPath);
        }

        return finalPath;
    }

    private static Task ExtractZipAsync(string archivePath, string staging, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaxArchiveEntries)
        {
            throw new InvalidDataException("Runtime archive contains too many entries.");
        }

        long totalBytes = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = NormalizeArchiveName(entry.FullName);
            if (!IsWindowsRuntimePayload(name))
            {
                continue;
            }

            if (!names.Add(name))
            {
                throw new InvalidDataException("Runtime archive contains duplicate payload names.");
            }

            totalBytes += entry.Length;
            if (totalBytes > MaxArchiveUncompressedBytes)
            {
                throw new InvalidDataException("Runtime archive exceeds the extraction byte budget.");
            }

            entry.ExtractToFile(Path.Combine(staging, name), overwrite: false);
        }

        if (!names.Contains("llama-server.exe") || !names.Contains("llama-server-impl.dll"))
        {
            throw new InvalidDataException("Runtime archive does not contain the required llama-server executable.");
        }

        return Task.CompletedTask;
    }

    private static string NormalizeArchiveName(string rawName)
    {
        var name = rawName.Replace('\\', '/').TrimStart('/');
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(static part => part is "." or ".."))
        {
            throw new InvalidDataException("Runtime archive contains an unsafe path.");
        }

        if (parts.Length == 1)
        {
            return ValidateFlatName(parts[0]);
        }

        if (parts.Length == 2 && parts[0].StartsWith("llama-b", StringComparison.Ordinal))
        {
            return ValidateFlatName(parts[1]);
        }

        throw new InvalidDataException("Runtime archive contains nested or unexpected paths.");
    }

    private static string ValidateFlatName(string name)
    {
        if (name.Length == 0 || name.Length > 140 || name.EndsWith('.') || name.Any(static c => c < 32 || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
        {
            throw new InvalidDataException("Runtime archive contains an unsafe file name.");
        }

        return name;
    }

    private static bool IsWindowsRuntimePayload(string name) =>
        name.Equals("llama-server.exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    private static void ValidateExtractedRuntime(string staging, RuntimeArtifact artifact)
    {
        var server = Path.Combine(staging, "llama-server.exe");
        var impl = Path.Combine(staging, "llama-server-impl.dll");
        if (!File.Exists(server) || !File.Exists(impl) || !HashFile(server).Equals(artifact.ServerSha256, StringComparison.OrdinalIgnoreCase) || !HashFile(impl).Equals(artifact.ServerImplSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Extracted llama-server hash does not match the pinned runtime hash.");
        }
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
