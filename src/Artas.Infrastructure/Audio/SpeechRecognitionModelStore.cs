using System.Net;
using System.Security.Cryptography;
using Artas.Core.Audio;

namespace Artas.Infrastructure.Audio;

public sealed class SpeechRecognitionModelStore : ISpeechRecognitionModelStore
{
    private const int CopyBufferBytes = 128 * 1024;
    private static readonly TimeSpan[] RetryBackoffs = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];
    private readonly HttpClient _httpClient;
    private readonly string _modelsDirectory;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _serviceCancellation = new();
    private CancellationTokenSource? _downloadCancellation;
    private Task? _downloadTask;
    private volatile bool _userCancelled;
    private volatile bool _disposed;
    private string? _validatedPath;
    private long _validatedLength;
    private long _validatedMtimeTicks;
    private SpeechModelDownloadSnapshot _snapshot;

    public SpeechRecognitionModelStore(HttpClient httpClient, string modelsDirectory, SpeechRecognitionModelArtifact artifact)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (string.IsNullOrWhiteSpace(modelsDirectory))
        {
            throw new ArgumentException("Speech model directory is required.", nameof(modelsDirectory));
        }

        Artifact = artifact ?? throw new ArgumentNullException(nameof(artifact));
        Artifact.ValidateDefinition();
        _modelsDirectory = modelsDirectory;
        _snapshot = IdleSnapshot("Локальная voice-модель ещё не проверялась.");
    }

    public event EventHandler<SpeechModelDownloadSnapshot>? StateChanged;

    public SpeechModelDownloadSnapshot Snapshot
    {
        get
        {
            lock (_sync)
            {
                return _snapshot;
            }
        }
    }

    public SpeechRecognitionModelArtifact Artifact { get; }

    private string TargetPath => Path.Combine(_modelsDirectory, Artifact.FileName);

    public bool TryGetReadyModelPath(out string path, out string? validationError)
    {
        path = string.Empty;
        validationError = null;
        try
        {
            var target = TargetPath;
            var info = new FileInfo(target);
            info.Refresh();
            if (!info.Exists)
            {
                validationError = Snapshot.Status == SpeechModelDownloadStatus.Running
                    ? "локальная voice-модель сейчас загружается и ещё не проверена"
                    : "локальная voice-модель не установлена";
                return false;
            }

            if (info.Length != Artifact.SizeBytes)
            {
                validationError = "файл voice-модели не совпадает с размером pinned каталога; Artas не использует и не перезаписывает его";
                return false;
            }

            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                validationError = "voice-модель является symlink/reparse point и не будет использована";
                return false;
            }

            lock (_sync)
            {
                if (string.Equals(_validatedPath, target, StringComparison.Ordinal)
                    && _validatedLength == info.Length
                    && _validatedMtimeTicks == info.LastWriteTimeUtc.Ticks)
                {
                    path = target;
                    return true;
                }
            }

            var beforeTicks = info.LastWriteTimeUtc.Ticks;
            string digest;
            using (var stream = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.SequentialScan))
            {
                digest = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }

            info.Refresh();
            if (!info.Exists || info.Length != Artifact.SizeBytes || info.LastWriteTimeUtc.Ticks != beforeTicks)
            {
                validationError = "voice-модель изменилась во время проверки; повторите попытку";
                return false;
            }

            if (!digest.Equals(Artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                validationError = "SHA-256 voice-модели не совпадает с pinned каталогом; Artas не использует и не перезаписывает файл";
                return false;
            }

            lock (_sync)
            {
                _validatedPath = target;
                _validatedLength = info.Length;
                _validatedMtimeTicks = info.LastWriteTimeUtc.Ticks;
            }

            path = target;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            validationError = "не удалось проверить voice-модель: " + ex.Message;
            return false;
        }
    }

    public bool EnsureStarted(bool userInitiated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_sync)
        {
            if (userInitiated)
            {
                _userCancelled = false;
            }

            if (_userCancelled || TryGetReadyModelPath(out _, out _))
            {
                return false;
            }

            if (_downloadTask is { IsCompleted: false })
            {
                return true;
            }

            _downloadCancellation?.Dispose();
            _downloadCancellation = CancellationTokenSource.CreateLinkedTokenSource(_serviceCancellation.Token);
            var token = _downloadCancellation.Token;
            _downloadTask = Task.Run(async () =>
            {
                try
                {
                    await DownloadWithRetriesAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    if (!_serviceCancellation.IsCancellationRequested)
                    {
                        Publish(SpeechModelDownloadStatus.Idle, 0, "Загрузка локальной voice-модели остановлена пользователем.");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidOperationException or TaskCanceledException)
                {
                    Publish(SpeechModelDownloadStatus.Error, 0, "Не удалось подготовить локальную voice-модель: " + ex.Message);
                }
            });
            return true;
        }
    }

    public void Cancel()
    {
        lock (_sync)
        {
            _userCancelled = true;
            _downloadCancellation?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _downloadCancellation?.Cancel();
            _downloadCancellation?.Dispose();
            _serviceCancellation.Dispose();
        }
    }

    private async Task DownloadWithRetriesAsync(CancellationToken cancellationToken)
    {
        if (TryGetReadyModelPath(out var existing, out _))
        {
            Publish(SpeechModelDownloadStatus.Done, Artifact.SizeBytes, "Локальная voice-модель уже установлена и проверена.");
            return;
        }

        Exception? lastError = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt != 0)
            {
                await Task.Delay(RetryBackoffs[attempt - 1], cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await DownloadOnceAsync(cancellationToken).ConfigureAwait(false);
                if (TryGetReadyModelPath(out _, out var validationError))
                {
                    Publish(SpeechModelDownloadStatus.Done, Artifact.SizeBytes, "Локальная voice-модель " + Artifact.Name + " установлена и проверена по exact SHA-256.");
                    return;
                }

                lastError = new InvalidOperationException(validationError ?? "модель не прошла проверку после загрузки");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidOperationException or TaskCanceledException)
            {
                lastError = ex;
                if (ex is InvalidOperationException && ex.Message.Contains("не перезаписывает", StringComparison.Ordinal))
                {
                    break;
                }
            }
        }

        Publish(SpeechModelDownloadStatus.Error, 0, "Локальная voice-модель не готова: " + (lastError?.Message ?? "неизвестная ошибка"));
    }

    private async Task DownloadOnceAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_modelsDirectory);

        var target = TargetPath;
        if (File.Exists(target))
        {
            if (!TryGetReadyModelPath(out _, out _))
            {
                throw new InvalidOperationException("файл с именем pinned voice-модели уже существует, но не проходит проверку; Artas не перезаписывает пользовательские файлы");
            }

            return;
        }

        var root = Path.GetPathRoot(Path.GetFullPath(_modelsDirectory)) ?? Path.GetFullPath(_modelsDirectory);
        var required = Artifact.SizeBytes + 32 * 1024 * 1024;
        if (new DriveInfo(root).AvailableFreeSpace < required)
        {
            throw new InvalidOperationException("недостаточно свободного места для voice-модели");
        }

        var partial = target + ".part";
        try
        {
            if (File.Exists(partial))
            {
                File.Delete(partial);
            }

            using var response = await _httpClient.GetAsync(Artifact.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new HttpRequestException("Hugging Face вернул HTTP " + (int)response.StatusCode + " для pinned voice-модели");
            }

            if (response.Content.Headers.ContentLength is { } contentLength && contentLength != Artifact.SizeBytes)
            {
                throw new InvalidOperationException("размер ответа не совпадает с pinned voice-моделью");
            }

            Publish(SpeechModelDownloadStatus.Running, 0, "Загрузка локальной voice-модели " + Artifact.Name + "; аудио пользователя в сеть не отправляется.");
            await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes, useAsync: true))
            {

                var buffer = new byte[CopyBufferBytes];
                long copied = 0;
                long nextReport = 1024 * 1024;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    copied += read;
                    if (copied > Artifact.SizeBytes)
                    {
                        throw new InvalidOperationException("загружено больше байт, чем разрешено pinned voice-моделью");
                    }

                    if (copied >= nextReport)
                    {
                        Publish(SpeechModelDownloadStatus.Running, copied, "Загрузка локальной voice-модели " + Artifact.Name + "…");
                        nextReport = copied + 1024 * 1024;
                    }
                }

                if (copied != Artifact.SizeBytes)
                {
                    throw new InvalidOperationException("загрузка voice-модели оборвалась до pinned размера");
                }
            }

            Publish(SpeechModelDownloadStatus.Running, Artifact.SizeBytes, "Проверка exact SHA-256 voice-модели…");
            string digest;
            await using (var verify = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, useAsync: true))
            {
                digest = Convert.ToHexString(await SHA256.HashDataAsync(verify, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
            }

            if (!digest.Equals(Artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("SHA-256 загруженной voice-модели не совпадает с pinned каталогом");
            }

            File.Move(partial, target, overwrite: false);
        }
        finally
        {
            try
            {
                if (File.Exists(partial))
                {
                    File.Delete(partial);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private SpeechModelDownloadSnapshot IdleSnapshot(string message) => new(SpeechModelDownloadStatus.Idle, Artifact.Id, Artifact.Name, 0, Artifact.SizeBytes, message);

    private void Publish(SpeechModelDownloadStatus status, long downloadedBytes, string message)
    {
        SpeechModelDownloadSnapshot snapshot;
        lock (_sync)
        {
            _snapshot = new SpeechModelDownloadSnapshot(status, Artifact.Id, Artifact.Name, Math.Min(downloadedBytes, Artifact.SizeBytes), Artifact.SizeBytes, message);
            snapshot = _snapshot;
        }

        StateChanged?.Invoke(this, snapshot);
    }
}
