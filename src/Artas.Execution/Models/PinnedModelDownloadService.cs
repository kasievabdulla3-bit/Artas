using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Privacy;

namespace Artas.Execution.Models;

public sealed class PinnedModelDownloadService : IDisposable
{
    private const int CopyBufferBytes = 1024 * 1024;
    private const int ParallelRangeThresholdBytes = 64 * 1024 * 1024;
    private const int ParallelRangeChunkBytes = 16 * 1024 * 1024;
    private const int ParallelRangeWorkerCount = 4;
    private static readonly TimeSpan[] RetryBackoffs = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)];

    private readonly HttpClient _httpClient;
    private readonly PrivacyGateway? _privacyGateway;
    private volatile PinnedModelArtifact[] _artifacts;
    private readonly string _registryPath;
    private readonly string _statePath;
    private readonly object _startLock = new();
    private readonly CancellationTokenSource _serviceCancellation = new();
    private readonly ConcurrentDictionary<string, string> _validatedModelPaths = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PinnedModelArtifact> _validatedModelArtifactDefinitions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _artifactErrors = new(StringComparer.Ordinal);
    private CancellationTokenSource? _downloadCancellation;
    private Task? _downloadTask;
    private ModelDownloadSnapshot _snapshot;
    private DateTime _nextRetryUtc = DateTime.MinValue;
    private bool _fatalDownloadBlocked;
    private volatile bool _userCancelled;
    private volatile bool _activeDownloadCancellationWasUser;
    private bool _disposed;

    public PinnedModelDownloadService(HttpClient httpClient, string dataDirectory, PinnedModelArtifact? artifact = null, PrivacyGateway? privacyGateway = null)
        : this(httpClient, dataDirectory, [artifact ?? PinnedModelCatalog.LightweightQwen], privacyGateway)
    {
    }

    public PinnedModelDownloadService(HttpClient httpClient, string dataDirectory, IReadOnlyList<PinnedModelArtifact> artifacts, PrivacyGateway? privacyGateway = null, string? modelsDirectory = null)
    {
        var validatedArtifacts = ValidateArtifacts(artifacts);
        _httpClient = httpClient;
        _privacyGateway = privacyGateway;
        _artifacts = validatedArtifacts;
        ModelsDirectory = string.IsNullOrWhiteSpace(modelsDirectory)
            ? Path.Combine(dataDirectory, "models")
            : Path.GetFullPath(modelsDirectory);
        _registryPath = Path.Combine(dataDirectory, "model_registry.json");
        _statePath = Path.Combine(dataDirectory, "model_download_state.json");
        var primary = validatedArtifacts[0];
        _snapshot = new ModelDownloadSnapshot(ModelDownloadStatus.Idle, primary.Id, primary.Name, 0, primary.SizeBytes, "Локальные модели ещё не загружены.");
    }

    public void UpdateArtifacts(IReadOnlyList<PinnedModelArtifact> artifacts)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _artifacts = ValidateArtifacts(artifacts);
    }

    private static PinnedModelArtifact[] ValidateArtifacts(IReadOnlyList<PinnedModelArtifact> artifacts)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        if (artifacts.Count == 0 || artifacts.Select(artifact => artifact.Id).Distinct(StringComparer.Ordinal).Count() != artifacts.Count || artifacts.Select(artifact => artifact.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != artifacts.Count)
        {
            throw new ArgumentException("Pinned model startup artifacts must be non-empty and distinct.", nameof(artifacts));
        }

        var partFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var artifact in artifacts)
        {
            artifact.ValidateDefinition();
            foreach (var part in artifact.FileParts)
            {
                if (!partFileNames.Add(part.FileName))
                {
                    throw new ArgumentException("Pinned model startup artifacts cannot share shard file names.", nameof(artifacts));
                }
            }
        }

        return artifacts.ToArray();
    }

    public string ModelsDirectory { get; }

    public string LightweightModelPath => Path.Combine(ModelsDirectory, _artifacts[0].FileName);

    public event EventHandler<ModelDownloadSnapshot>? StateChanged;

    // Explicit, one-file transfers share only verified results with automatic routing.
    // They never add an artifact to the startup download queue.
    public void IncludeCompletedTransfer(PinnedModelDownloadService source)
    {
        if (source.ModelsDirectory != ModelsDirectory || source.Snapshot.Status != ModelDownloadStatus.Done) return;
        foreach (var ready in source.ReadyModels())
        {
            if (PinnedModelCatalog.All.Any(artifact => string.Equals(artifact.Id, ready.Artifact.Id, StringComparison.Ordinal)))
            {
                RegisterReadyArtifact(ready.Artifact, ready.Path);
            }
        }
    }

    public bool Downloading => _downloadTask is { IsCompleted: false };

    public ModelDownloadSnapshot Snapshot => _snapshot;

    public bool TryGetReadyModel(out string path) =>
        TryGetReadyModel(out path, out _);

    public bool TryGetReadyModel(out string path, out PinnedModelArtifact? readyArtifact)
    {
        foreach (var item in ValidatedReadyModels().Where(item => item.Artifact.AutomaticSelection).OrderByDescending(item => (item.Artifact.Level, item.Artifact.ParamsB, item.Artifact.SizeBytes)))
        {
            path = item.Path;
            readyArtifact = item.Artifact;
            return true;
        }

        path = string.Empty;
        readyArtifact = null;
        return false;
    }

    public IReadOnlyList<(PinnedModelArtifact Artifact, string Path)> ReadyModels() => ValidatedReadyModels().ToArray();

    private IEnumerable<(PinnedModelArtifact Artifact, string Path)> ValidatedReadyModels()
    {
        foreach (var (id, path) in _validatedModelPaths)
        {
            var artifact = _validatedModelArtifactDefinitions.TryGetValue(id, out var validatedArtifact)
                ? validatedArtifact
                : _artifacts.Concat(PinnedModelCatalog.All).FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (artifact is not null && File.Exists(path))
            {
                yield return (artifact, path);
            }
        }
    }


    private void RegisterReadyArtifact(PinnedModelArtifact artifact, string path)
    {
        _validatedModelArtifactDefinitions[artifact.Id] = artifact;
        _validatedModelPaths[artifact.Id] = path;
    }

    public bool TryGetFastestReadyModel(out string path) =>
        TryGetFastestReadyModel(out path, out _, minimumParamsB: 0);

    public bool TryGetFastestReadyModel(out string path, out PinnedModelArtifact? readyArtifact, double minimumParamsB = 0)
    {
        var artifacts = _artifacts;
        foreach (var item in ValidatedReadyModels().Where(item => item.Artifact.AutomaticSelection).OrderBy(item => (item.Artifact.Level, item.Artifact.ParamsB, item.Artifact.SizeBytes)))
        {
            if (item.Artifact.ParamsB >= minimumParamsB)
            {
                path = item.Path;
                readyArtifact = item.Artifact;
                return true;
            }
        }

        path = string.Empty;
        readyArtifact = null;
        return false;
    }


    public async Task<(bool Trusted, string? Error)> ValidateCatalogCandidateAsync(string path, CancellationToken cancellationToken)
    {
        var catalogMatch = FindCatalogArtifact(path);
        if (catalogMatch.Artifact is null)
        {
            return (true, null);
        }

        if (catalogMatch.AuxiliaryShard)
        {
            return (false, "выбрана auxiliary-часть multipart GGUF; выберите primary файл -00001-of-…, sibling parts не запускаются напрямую");
        }

        var artifact = catalogMatch.Artifact;
        var validation = await ValidateCompleteArtifactAsync(path, artifact, cancellationToken).ConfigureAwait(false);
        if (!validation.Valid)
        {
            return (false, validation.Error);
        }

        if (!RegistryFresh(path, artifact))
        {
            await RegisterValidatedModelAsync(path, artifact, validation, cancellationToken).ConfigureAwait(false);
        }

        RegisterReadyArtifact(artifact, path);
        _artifactErrors.TryRemove(artifact.Id, out _);

        return (true, null);
    }

    public async Task<(bool Trusted, string? Error)> ValidateCatalogCandidateReadOnlyAsync(string path, CancellationToken cancellationToken)
    {
        var catalogMatch = FindCatalogArtifact(path);
        if (catalogMatch.Artifact is null)
        {
            return (true, null);
        }

        if (catalogMatch.AuxiliaryShard)
        {
            return (false, "выбрана auxiliary-часть multipart GGUF; выберите primary файл -00001-of-…, sibling parts не запускаются напрямую");
        }

        var validation = await ValidateCompleteArtifactAsync(path, catalogMatch.Artifact, cancellationToken).ConfigureAwait(false);
        return validation.Valid ? (true, null) : (false, validation.Error);
    }

    private (PinnedModelArtifact? Artifact, bool AuxiliaryShard) FindCatalogArtifact(string path)
    {
        var fileName = Path.GetFileName(path);
        foreach (var candidate in _artifacts.Concat(PinnedModelCatalog.All).GroupBy(artifact => artifact.Id, StringComparer.Ordinal).Select(group => group.First()))
        {
            if (string.Equals(fileName, candidate.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return (candidate, false);
            }

            if (candidate.FileParts.Skip(1).Any(part => string.Equals(fileName, part.FileName, StringComparison.OrdinalIgnoreCase)))
            {
                return (candidate, true);
            }
        }

        return (null, false);
    }

    public bool EnsureStarted(bool userInitiated = false) => EnsureStartedCore(userInitiated, null);

    public bool EnsureArtifactStarted(string artifactId, bool userInitiated = true)
    {
        var artifact = _artifacts.Concat(PinnedModelCatalog.All).FirstOrDefault(candidate => string.Equals(candidate.Id, artifactId, StringComparison.Ordinal));
        if (artifact is null)
        {
            throw new ArgumentException("Pinned model artifact id is unknown.", nameof(artifactId));
        }

        return EnsureStartedCore(userInitiated, [artifact]);
    }

    private bool EnsureStartedCore(bool userInitiated, IReadOnlyList<PinnedModelArtifact>? requestedArtifacts)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (userInitiated)
        {
            _userCancelled = false;
            _nextRetryUtc = DateTime.MinValue;
        }

        lock (_startLock)
        {
            var downloadArtifacts = requestedArtifacts ?? _artifacts;
            if (downloadArtifacts.All(artifact => _validatedModelPaths.ContainsKey(artifact.Id)) || _userCancelled)
            {
                return false;
            }

            if (_downloadTask is { IsCompleted: false } || DateTime.UtcNow < _nextRetryUtc)
            {
                return _downloadTask is { IsCompleted: false };
            }

            _downloadCancellation?.Dispose();
            _downloadCancellation = CancellationTokenSource.CreateLinkedTokenSource(_serviceCancellation.Token);
            var downloadToken = _downloadCancellation.Token;
            _downloadTask = Task.Run(async () =>
            {
                try
                {
                    await DownloadWithRetriesAsync(downloadArtifacts, downloadToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (downloadToken.IsCancellationRequested)
                {
                    if (!_serviceCancellation.IsCancellationRequested)
                    {
                        var message = _activeDownloadCancellationWasUser
                            ? "Загрузка локальной модели остановлена пользователем."
                            : "Загрузка локальной модели остановлена из-за изменения настроек модели.";
                        await SetStateAsync(ModelDownloadStatus.Idle, 0, message, downloadArtifacts[0], CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    await SetErrorAsync("Внутренняя ошибка загрузки локальной модели: " + ex.Message, downloadArtifacts[0], CancellationToken.None).ConfigureAwait(false);
                }
            });
            return true;
        }
    }

    private async Task DownloadWithRetriesAsync(IReadOnlyList<PinnedModelArtifact> downloadArtifacts, CancellationToken cancellationToken)
    {
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifacts = downloadArtifacts;
            var artifact = artifacts.FirstOrDefault(candidate => !attempted.Contains(candidate.Id) && !_validatedModelPaths.ContainsKey(candidate.Id));
            if (artifact is null)
            {
                break;
            }

            attempted.Add(artifact.Id);
            await DownloadArtifactWithRetriesAsync(artifact, cancellationToken).ConfigureAwait(false);
        }

        var finalArtifacts = downloadArtifacts;
        var failed = finalArtifacts.FirstOrDefault(artifact => _artifactErrors.ContainsKey(artifact.Id));
        if (failed is not null && _artifactErrors.TryGetValue(failed.Id, out var error))
        {
            await SetStateAsync(ModelDownloadStatus.Error, ArtifactProgressBytes(failed), "Не все запрошенные модели готовы: " + error, failed, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task DownloadArtifactWithRetriesAsync(PinnedModelArtifact artifact, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (attempt != 0)
            {
                await Task.Delay(RetryBackoffs[attempt - 1], cancellationToken).ConfigureAwait(false);
            }

            var result = await DownloadOnceAsync(artifact, cancellationToken).ConfigureAwait(false);
            if (result || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (_fatalDownloadBlocked)
            {
                _nextRetryUtc = DateTime.MaxValue;
                return;
            }

            _nextRetryUtc = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        }
    }

    private async Task<bool> DownloadOnceAsync(PinnedModelArtifact artifact, CancellationToken cancellationToken)
    {
        var primaryTarget = Path.Combine(ModelsDirectory, artifact.FileName);
        try
        {
            Directory.CreateDirectory(ModelsDirectory);
            _fatalDownloadBlocked = false;
            using var attemptDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var timeout = ArtifactAttemptTimeout(artifact);
            attemptDeadline.CancelAfter(timeout);
            var attemptToken = attemptDeadline.Token;

            if (artifact.FileParts.All(spec => File.Exists(Path.Combine(ModelsDirectory, spec.FileName))))
            {
                var completeValidation = await ValidateCompleteArtifactAsync(primaryTarget, artifact, attemptToken).ConfigureAwait(false);
                if (!completeValidation.Valid)
                {
                    _fatalDownloadBlocked = true;
                    await SetErrorAsync("Файл с именем каталожной модели или sibling shard уже существует, но не проходит проверку; Artas не перезаписывает пользовательские файлы.", artifact, cancellationToken).ConfigureAwait(false);
                    return false;
                }

                await RegisterValidatedModelAsync(primaryTarget, artifact, completeValidation, cancellationToken).ConfigureAwait(false);
                RegisterReadyArtifact(artifact, primaryTarget);
                _artifactErrors.TryRemove(artifact.Id, out _);
                await SetStateAsync(ModelDownloadStatus.Done, artifact.SizeBytes, "Локальная модель " + artifact.Name + " уже установлена и проверена.", artifact, cancellationToken).ConfigureAwait(false);
                return true;
            }

            var validatedTargets = new HashSet<string>(StringComparer.Ordinal);
            var foreignFile = false;
            foreach (var spec in artifact.FileParts)
            {
                var target = Path.Combine(ModelsDirectory, spec.FileName);
                if (!File.Exists(target))
                {
                    continue;
                }

                var inspection = await InspectExpectedFileAsync(target, spec, attemptToken).ConfigureAwait(false);
                if (!inspection.Valid)
                {
                    foreignFile = true;
                    break;
                }

                var validation = await ValidateFileBytesAsync(target, spec, isPrimary: string.Equals(spec.FileName, artifact.FileName, StringComparison.Ordinal), attemptToken).ConfigureAwait(false);
                if (!validation.Valid)
                {
                    foreignFile = true;
                    break;
                }

                validatedTargets.Add(spec.FileName);
            }

            if (foreignFile)
            {
                _fatalDownloadBlocked = true;
                await SetErrorAsync("Файл с именем каталожной модели или sibling shard уже существует, но не проходит проверку; Artas не перезаписывает пользовательские файлы.", artifact, cancellationToken).ConfigureAwait(false);
                return false;
            }

            foreach (var spec in artifact.FileParts)
            {
                if (validatedTargets.Contains(spec.FileName))
                {
                    continue;
                }

                var partialPath = Path.Combine(ModelsDirectory, spec.FileName) + ".part";
                var partialSafety = await ValidatePartialFileSafetyAsync(partialPath, cancellationToken).ConfigureAwait(false);
                if (!partialSafety.Valid)
                {
                    _fatalDownloadBlocked = true;
                    await SetErrorAsync(partialSafety.Error, artifact, cancellationToken).ConfigureAwait(false);
                    return false;
                }
            }

            var remaining = artifact.SizeBytes - ArtifactProgressBytes(artifact);
            var required = remaining + 128 * 1024 * 1024;
            var root = Path.GetPathRoot(Path.GetFullPath(ModelsDirectory)) ?? Path.GetFullPath(ModelsDirectory);
            if (new DriveInfo(root).AvailableFreeSpace < required)
            {
                _fatalDownloadBlocked = true;
                await SetErrorAsync($"Недостаточно свободного места для локальной модели: нужно около {required / 1024 / 1024} MiB.", artifact, cancellationToken).ConfigureAwait(false);
                return false;
            }

            var completedParts = new List<(string PartialPath, string TargetPath)>();
            for (var index = 0; index < artifact.FileParts.Count; index++)
            {
                var spec = artifact.FileParts[index];
                if (validatedTargets.Contains(spec.FileName))
                {
                    continue;
                }

                var target = Path.Combine(ModelsDirectory, spec.FileName);
                var partialPath = target + ".part";
                await DownloadPartAsync(artifact, spec, index, partialPath, attemptToken, cancellationToken).ConfigureAwait(false);
                await SetStateAsync(ModelDownloadStatus.Running, ArtifactProgressBytes(artifact), $"Проверка части {index + 1} из {artifact.FileParts.Count}…", artifact, cancellationToken).ConfigureAwait(false);
                var validation = await ValidateFileBytesAsync(partialPath, spec, isPrimary: index == 0, attemptToken).ConfigureAwait(false);
                if (!validation.Valid)
                {
                    TryDelete(partialPath);
                    throw new InvalidDataException(validation.Error);
                }

                completedParts.Add((partialPath, target));
            }

            foreach (var completed in completedParts)
            {
                File.Move(completed.PartialPath, completed.TargetPath, overwrite: false);
            }

            await SetStateAsync(ModelDownloadStatus.Running, artifact.SizeBytes, "Итоговая проверка complete multipart artifact…", artifact, cancellationToken).ConfigureAwait(false);
            var finalValidation = await ValidateCompleteArtifactAsync(primaryTarget, artifact, attemptToken, ignoreRegistry: true).ConfigureAwait(false);
            if (!finalValidation.Valid)
            {
                throw new InvalidDataException("Модель изменилась или повредилась после публикации и не будет использована: " + finalValidation.Error);
            }

            await RegisterValidatedModelAsync(primaryTarget, artifact, finalValidation, cancellationToken).ConfigureAwait(false);
            RegisterReadyArtifact(artifact, primaryTarget);
            _artifactErrors.TryRemove(artifact.Id, out _);
            await SetStateAsync(ModelDownloadStatus.Done, artifact.SizeBytes, "Локальная модель " + artifact.Name + " установлена и проверена; локальные ответы теперь могут выполняться без облака.", artifact, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await SetStateAsync(ModelDownloadStatus.Idle, ArtifactProgressBytes(artifact), "Загрузка локальной модели остановлена; частичные файлы сохранены для продолжения.", artifact, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await SetErrorAsync("Загрузка локальной модели превысила bounded time budget для pinned artifact; частичные файлы сохранены для продолжения.", artifact, CancellationToken.None).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or JsonException)
        {
            await SetErrorAsync(ex.Message, artifact, CancellationToken.None).ConfigureAwait(false);
            return false;
        }
    }

    private async Task DownloadPartAsync(PinnedModelArtifact artifact, PinnedModelPart spec, int index, string partialPath, CancellationToken attemptToken, CancellationToken cancellationToken)
    {
        var partialInfo = new FileInfo(partialPath);
        partialInfo.Refresh();
        var downloaded = partialInfo.Exists ? partialInfo.Length : 0;
        if (downloaded > spec.SizeBytes)
        {
            File.Delete(partialPath);
            downloaded = 0;
        }

        if (spec.SizeBytes >= ParallelRangeThresholdBytes)
        {
            await DownloadPartInParallelRangesAsync(artifact, spec, index, partialPath, attemptToken, cancellationToken).ConfigureAwait(false);
            return;
        }

        var reconnects = 0;
        while (downloaded != spec.SizeBytes)
        {
            try
            {
                await SetStateAsync(ModelDownloadStatus.Running, ArtifactProgressBytes(artifact), $"Подключение к Hugging Face для части {index + 1} из {artifact.FileParts.Count}…", artifact, cancellationToken).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, spec.Url);
                request.Headers.UserAgent.ParseAdd("Artas-model-manager/1.0");
                if (downloaded != 0)
                {
                    request.Headers.Range = new RangeHeaderValue(downloaded, null);
                }

                _privacyGateway?.RecordExternalTransmission(spec.Url, "huggingface", "model_bootstrap", "Pinned GGUF artifact GET; fixed URL, no user content");
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptToken).ConfigureAwait(false);
                if (downloaded != 0 && response.StatusCode != HttpStatusCode.PartialContent)
                {
                    File.Delete(partialPath);
                    downloaded = 0;
                }
                else if (downloaded != 0 && !ValidContentRange(response, downloaded, spec.SizeBytes))
                {
                    throw new InvalidDataException("Сервер вернул некорректный Content-Range для продолжения загрузки; частичный файл сохранён без смешивания байтов.");
                }

                if (!response.IsSuccessStatusCode
                    && (int)response.StatusCode is >= 400 and < 500
                    && response.StatusCode is not HttpStatusCode.RequestTimeout
                    && (int)response.StatusCode != 429)
                {
                    throw new InvalidDataException("Hugging Face отклонил pinned model download HTTP " + (int)response.StatusCode + "; скрытый retry не выполнялся.");
                }

                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(attemptToken).ConfigureAwait(false);
                await using var output = new FileStream(partialPath, downloaded == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, CopyBufferBytes, useAsync: true);
                var buffer = new byte[CopyBufferBytes];
                var lastUpdate = DateTime.UtcNow;
                while (true)
                {
                    int read;
                    try
                    {
                        read = await ReadWithInactivityTimeoutAsync(input, buffer, attemptToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException error)
                    {
                        throw new IOException("Pinned model download не передавал данные более 30 секунд; соединение будет пересоздано с validated range resume.", error);
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    downloaded += read;
                    if (downloaded > spec.SizeBytes)
                    {
                        TryDelete(partialPath);
                        throw new InvalidDataException("Загруженная часть модели превышает закреплённый размер артефакта.");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), attemptToken).ConfigureAwait(false);
                    if (DateTime.UtcNow - lastUpdate > TimeSpan.FromMilliseconds(500))
                    {
                        await SetStateAsync(ModelDownloadStatus.Running, ArtifactProgressBytes(artifact), $"Загрузка части {index + 1} из {artifact.FileParts.Count} pinned GGUF модели {artifact.Name}…", artifact, cancellationToken).ConfigureAwait(false);
                        lastUpdate = DateTime.UtcNow;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                if (downloaded >= spec.SizeBytes)
                {
                    throw;
                }

                reconnects++;
                if (reconnects > 8)
                {
                    throw new InvalidDataException("Pinned model download repeatedly disconnected despite validated range resume; частичный файл сохранён без смешивания байтов.", ex);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500 * reconnects), attemptToken).ConfigureAwait(false);
                continue;
            }

            if (downloaded != spec.SizeBytes)
            {
                reconnects++;
                if (reconnects > 8)
                {
                    throw new InvalidDataException("Pinned model download repeatedly ended before the exact pinned size; частичный файл сохранён без смешивания байтов.");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500 * reconnects), attemptToken).ConfigureAwait(false);
            }
        }
    }

    private async Task DownloadPartInParallelRangesAsync(PinnedModelArtifact artifact, PinnedModelPart spec, int index, string partialPath, CancellationToken attemptToken, CancellationToken cancellationToken)
    {
        var reconnects = 0;
        while (true)
        {
            var partialInfo = new FileInfo(partialPath);
            partialInfo.Refresh();
            var downloaded = partialInfo.Exists ? partialInfo.Length : 0;
            if (downloaded > spec.SizeBytes)
            {
                File.Delete(partialPath);
                downloaded = 0;
            }

            if (downloaded == spec.SizeBytes)
            {
                return;
            }

            try
            {
                await SetStateAsync(ModelDownloadStatus.Running, ArtifactProgressBytes(artifact), $"Параллельная загрузка части {index + 1} из {artifact.FileParts.Count} pinned GGUF модели {artifact.Name}…", artifact, cancellationToken).ConfigureAwait(false);
                using var batchCancellation = CancellationTokenSource.CreateLinkedTokenSource(attemptToken);
                var tasks = new List<(long Start, long End, Task<byte[]> Bytes)>(ParallelRangeWorkerCount);
                var offset = downloaded;
                while (offset < spec.SizeBytes && tasks.Count < ParallelRangeWorkerCount)
                {
                    var end = Math.Min(spec.SizeBytes, offset + ParallelRangeChunkBytes) - 1;
                    tasks.Add((offset, end, DownloadExactRangeAsync(spec, offset, end, batchCancellation.Token)));
                    offset = end + 1;
                }

                try
                {
                    Exception? failure = null;
                    await using (var output = new FileStream(partialPath, downloaded == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, CopyBufferBytes, useAsync: true))
                    {
                        foreach (var chunk in tasks)
                        {
                            byte[] bytes;
                            try
                            {
                                bytes = await chunk.Bytes.ConfigureAwait(false);
                            }
                            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException)
                            {
                                failure = ex;
                                await batchCancellation.CancelAsync().ConfigureAwait(false);
                                break;
                            }

                            var expectedLength = chunk.End - chunk.Start + 1;
                            if (bytes.LongLength != expectedLength)
                            {
                                failure = new InvalidDataException("Pinned parallel range вернул размер, отличный от точного Content-Range; части не будут смешаны.");
                                await batchCancellation.CancelAsync().ConfigureAwait(false);
                                break;
                            }

                            await output.WriteAsync(bytes, attemptToken).ConfigureAwait(false);
                            await output.FlushAsync(attemptToken).ConfigureAwait(false);
                            downloaded += bytes.LongLength;
                            await SetStateAsync(ModelDownloadStatus.Running, ArtifactProgressBytes(artifact), $"Загрузка части {index + 1} из {artifact.FileParts.Count} pinned GGUF модели {artifact.Name}…", artifact, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    if (failure is not null)
                    {
                        throw failure;
                    }
                }
                finally
                {
                    if (tasks.Any(chunk => !chunk.Bytes.IsCompleted))
                    {
                        await batchCancellation.CancelAsync().ConfigureAwait(false);
                    }

                    try
                    {
                        await Task.WhenAll(tasks.Select(chunk => chunk.Bytes)).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ordered processing already preserved the authoritative failure; this only observes sibling cancellation/network errors.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                reconnects++;
                if (reconnects > 8)
                {
                    throw new InvalidDataException("Pinned parallel model download repeatedly disconnected despite validated ordered ranges; частичный файл сохранён без смешивания байтов.", ex);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500 * reconnects), attemptToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<byte[]> DownloadExactRangeAsync(PinnedModelPart spec, long start, long end, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, spec.Url);
        request.Headers.UserAgent.ParseAdd("Artas-model-manager/1.0");
        request.Headers.Range = new RangeHeaderValue(start, end);
        _privacyGateway?.RecordExternalTransmission(spec.Url, "huggingface", "model_bootstrap", "Pinned GGUF artifact bounded range GET; fixed URL, no user content");
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode
            && (int)response.StatusCode is >= 400 and < 500
            && response.StatusCode is not HttpStatusCode.RequestTimeout
            && (int)response.StatusCode != 429)
        {
            throw new InvalidDataException("Hugging Face отклонил bounded range pinned model download HTTP " + (int)response.StatusCode + "; скрытый retry не выполнялся.");
        }

        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent || !ValidExactContentRange(response, start, end, spec.SizeBytes))
        {
            throw new InvalidDataException("Сервер вернул некорректный Content-Range для parallel model download; частичный файл сохранён без смешивания байтов.");
        }

        var expectedLength = end - start + 1;
        if (expectedLength > int.MaxValue)
        {
            throw new InvalidDataException("Pinned parallel range превышает bounded memory chunk.");
        }

        var bytes = new byte[(int)expectedLength];
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var total = 0;
        while (total < bytes.Length)
        {
            int read;
            try
            {
                read = await ReadWithInactivityTimeoutAsync(input, bytes.AsMemory(total), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException error)
            {
                throw new IOException("Pinned parallel range не передавал данные более 30 секунд; batch будет пересоздан с validated ordered resume.", error);
            }

            if (read == 0)
            {
                break;
            }

            total += read;
        }

        if (total != bytes.Length)
        {
            throw new IOException("Pinned parallel range ended before the exact bounded Content-Range length.");
        }

        return bytes;
    }

    private static async Task<int> ReadWithInactivityTimeoutAsync(Stream input, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        using var inactivity = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        inactivity.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await input.ReadAsync(buffer, inactivity.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Pinned model download stalled without bytes for 30 seconds.");
        }
    }

    private static async Task<(bool Valid, string Error)> ValidatePartialFileSafetyAsync(string partialPath, CancellationToken cancellationToken)
    {
        var partialInfo = new FileInfo(partialPath);
        partialInfo.Refresh();
        if (!partialInfo.Exists)
        {
            return (true, string.Empty);
        }

        if ((partialInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return (false, "Частичный файл модели является symlink/reparse point и не будет открыт или перезаписан.");
        }

        if (OperatingSystem.IsWindows() && !IsSingleWindowsHardLink(partialPath))
        {
            return (false, "Частичный файл модели имеет hard-link aliases или не является обычным файлом и не будет открыт для записи.");
        }

        return (true, string.Empty);
    }

    private long ArtifactProgressBytes(PinnedModelArtifact artifact)
    {
        long total = 0;
        foreach (var spec in artifact.FileParts)
        {
            var target = Path.Combine(ModelsDirectory, spec.FileName);
            var partial = target + ".part";
            total += Math.Min(spec.SizeBytes, Math.Max(SafeLength(target), SafeLength(partial)));
        }

        return Math.Min(artifact.SizeBytes, total);
    }

    private static TimeSpan ArtifactAttemptTimeout(PinnedModelArtifact artifact)
    {
        var minutes = artifact.SizeBytes / (256.0 * 1024 * 1024) * 2 + 10;
        return TimeSpan.FromMinutes(Math.Clamp(minutes, 30, 300));
    }





    private static bool IsSingleWindowsHardLink(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
            return GetFileInformationByHandle(stream.SafeFileHandle, out var information)
                && (information.FileAttributes & 0x10) == 0
                && information.NumberOfLinks == 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out ByHandleFileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }


    private static bool ValidExactContentRange(HttpResponseMessage response, long start, long end, long expectedTotal)
    {
        var range = response.Content.Headers.ContentRange;
        return range is not null && range.From == start && range.To == end && range.Length == expectedTotal;
    }

    private static bool ValidContentRange(HttpResponseMessage response, long start, long expectedTotal)
    {
        var range = response.Content.Headers.ContentRange;
        return range is not null && range.From == start && range.Length == expectedTotal;
    }

    private async Task<ModelValidation> ValidateCompleteArtifactAsync(string primaryPath, PinnedModelArtifact artifact, CancellationToken cancellationToken, bool ignoreRegistry = false)
    {
        try
        {
            if (!string.Equals(Path.GetFileName(primaryPath), artifact.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return ModelValidation.Invalid("primary файл multipart GGUF не совпадает с именем pinned каталожной модели");
            }

            var directory = Path.GetDirectoryName(primaryPath) ?? string.Empty;
            var evidence = new List<ExpectedFileEvidence>(artifact.FileParts.Count);
            for (var index = 0; index < artifact.FileParts.Count; index++)
            {
                var spec = artifact.FileParts[index];
                var path = index == 0 ? primaryPath : Path.Combine(directory, spec.FileName);
                var inspection = await InspectExpectedFileAsync(path, spec, cancellationToken).ConfigureAwait(false);
                if (!inspection.Valid)
                {
                    return ModelValidation.Invalid(inspection.Error);
                }

                evidence.Add(inspection.Evidence!);
            }

            if (!ignoreRegistry && RegistryFresh(primaryPath, artifact))
            {
                return new ModelValidation(
                    true,
                    string.Empty,
                    artifact.Sha256,
                    evidence[0].Length,
                    evidence[0].MtimeTicks,
                    evidence.Skip(1).Select(item => new ValidatedModelPart(item.Spec.FileName, item.Spec.Sha256, item.Length, item.MtimeTicks)).ToArray());
            }

            var validated = new List<ValidatedModelPart>(Math.Max(0, artifact.FileParts.Count - 1));
            var primaryDigest = string.Empty;
            for (var index = 0; index < evidence.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = evidence[index];
                var validation = await ValidateFileBytesAsync(item.Path, item.Spec, isPrimary: index == 0, cancellationToken).ConfigureAwait(false);
                if (!validation.Valid)
                {
                    return ModelValidation.Invalid(validation.Error);
                }

                if (index == 0)
                {
                    primaryDigest = validation.Sha256;
                }
                else
                {
                    validated.Add(new ValidatedModelPart(item.Spec.FileName, validation.Sha256, item.Length, item.MtimeTicks));
                }
            }

            for (var index = 0; index < evidence.Count; index++)
            {
                var item = evidence[index];
                var current = new FileInfo(item.Path);
                current.Refresh();
                if (!current.Exists || current.Length != item.Length || current.LastWriteTimeUtc.Ticks != item.MtimeTicks)
                {
                    return ModelValidation.Invalid("файл модели изменился во время проверки; повторите проверку");
                }
            }

            return new ModelValidation(true, string.Empty, primaryDigest, evidence[0].Length, evidence[0].MtimeTicks, validated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ModelValidation.Invalid("не удалось проверить модель: " + ex.Message);
        }
    }

    private static async Task<(bool Valid, string Error, ExpectedFileEvidence? Evidence)> InspectExpectedFileAsync(string path, PinnedModelPart spec, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(path);
            info.Refresh();
            if (!info.Exists || info.Length != spec.SizeBytes)
            {
                return (false, "размер модели или sibling shard не совпадает с закреплённым каталожным артефактом", null);
            }

            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return (false, "модель или sibling shard является symlink/reparse point и не будет использована", null);
            }

            return (true, string.Empty, new ExpectedFileEvidence(spec, path, info.Length, info.LastWriteTimeUtc.Ticks));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (false, "не удалось проверить файл модели: " + ex.Message, null);
        }
    }

    private static async Task<(bool Valid, string Error, string Sha256)> ValidateFileBytesAsync(string path, PinnedModelPart spec, bool isPrimary, CancellationToken cancellationToken)
    {
        var before = new FileInfo(path);
        before.Refresh();
        var beforeTicks = before.LastWriteTimeUtc.Ticks;
        string digest;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, useAsync: true))
        {
            digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
        }

        var after = new FileInfo(path);
        after.Refresh();
        if (!after.Exists || after.Length != before.Length || after.LastWriteTimeUtc.Ticks != beforeTicks)
        {
            return (false, "файл модели изменился во время проверки; повторите проверку", string.Empty);
        }

        if (!digest.Equals(spec.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "SHA-256 модели или sibling shard не совпадает с закреплённым каталожным артефактом", string.Empty);
        }

        if (isPrimary && GgufMetadataReader.Read(path) is null)
        {
            return (false, "GGUF header primary файла модели повреждён или неподдерживается", string.Empty);
        }

        if (isPrimary)
        {
            var afterHeader = new FileInfo(path);
            afterHeader.Refresh();
            if (!afterHeader.Exists || afterHeader.Length != before.Length || afterHeader.LastWriteTimeUtc.Ticks != beforeTicks)
            {
                return (false, "файл модели изменился во время проверки; повторите проверку", string.Empty);
            }
        }

        return (true, string.Empty, digest);
    }

    private bool RegistryFresh(string path, PinnedModelArtifact artifact)
    {
        try
        {
            if (!File.Exists(_registryPath) || JsonNode.Parse(File.ReadAllText(_registryPath)) is not JsonObject root || root["entries"] is not JsonObject entries || entries[artifact.Id] is not JsonObject entry)
            {
                return false;
            }

            var primary = new FileInfo(path);
            primary.Refresh();
            if (!primary.Exists
                || !string.Equals(entry["path"]?.GetValue<string>(), path, StringComparison.Ordinal)
                || !string.Equals(entry["sha256"]?.GetValue<string>(), artifact.Sha256, StringComparison.OrdinalIgnoreCase)
                || entry["size_bytes"]?.GetValue<long>() != primary.Length
                || entry["mtime_ticks"]?.GetValue<long>() != primary.LastWriteTimeUtc.Ticks)
            {
                return false;
            }

            var expectedParts = artifact.FileParts.Skip(1).ToArray();
            if (expectedParts.Length == 0)
            {
                return true;
            }

            if (entry["parts"] is not JsonArray parts || parts.Count != expectedParts.Length)
            {
                return false;
            }

            var directory = Path.GetDirectoryName(path) ?? string.Empty;
            for (var index = 0; index < expectedParts.Length; index++)
            {
                if (parts[index] is not JsonObject partEntry)
                {
                    return false;
                }

                var spec = expectedParts[index];
                var partPath = Path.Combine(directory, spec.FileName);
                var info = new FileInfo(partPath);
                info.Refresh();
                if (!info.Exists
                    || !string.Equals(partEntry["filename"]?.GetValue<string>(), spec.FileName, StringComparison.Ordinal)
                    || !string.Equals(partEntry["sha256"]?.GetValue<string>(), spec.Sha256, StringComparison.OrdinalIgnoreCase)
                    || partEntry["size_bytes"]?.GetValue<long>() != info.Length
                    || partEntry["mtime_ticks"]?.GetValue<long>() != info.LastWriteTimeUtc.Ticks)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private async Task RegisterValidatedModelAsync(string path, PinnedModelArtifact artifact, ModelValidation validation, CancellationToken cancellationToken)
    {
        var root = new JsonObject { ["version"] = 1, ["entries"] = new JsonObject() };
        try
        {
            if (File.Exists(_registryPath) && JsonNode.Parse(await File.ReadAllTextAsync(_registryPath, cancellationToken).ConfigureAwait(false)) is JsonObject existing && existing["entries"] is JsonObject existingEntries)
            {
                root["entries"] = (JsonObject)existingEntries.DeepClone();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        var entry = new JsonObject
        {
            ["path"] = path,
            ["sha256"] = validation.Sha256,
            ["size_bytes"] = validation.SizeBytes,
            ["mtime_ticks"] = validation.MtimeTicks,
            ["validated_at"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["source"] = "catalog",
            ["catalog_id"] = artifact.Id,
            ["display_name"] = artifact.Name,
        };
        if (validation.Parts.Count != 0)
        {
            var parts = new JsonArray();
            foreach (var part in validation.Parts)
            {
                parts.Add(new JsonObject
                {
                    ["filename"] = part.FileName,
                    ["sha256"] = part.Sha256,
                    ["size_bytes"] = part.SizeBytes,
                    ["mtime_ticks"] = part.MtimeTicks,
                });
            }

            entry["parts"] = parts;
        }

        root["entries"]![artifact.Id] = entry;
        await WriteJsonAtomicallyAsync(_registryPath, root, cancellationToken).ConfigureAwait(false);
    }

    private async Task SetStateAsync(ModelDownloadStatus status, long downloadedBytes, string message, PinnedModelArtifact artifact, CancellationToken cancellationToken)
    {
        _snapshot = new ModelDownloadSnapshot(status, artifact.Id, artifact.Name, Math.Min(downloadedBytes, artifact.SizeBytes), artifact.SizeBytes, message);
        var root = new JsonObject
        {
            ["status"] = status.ToString().ToLowerInvariant(),
            ["model_id"] = artifact.Id,
            ["name"] = artifact.Name,
            ["downloaded_bytes"] = _snapshot.DownloadedBytes,
            ["total_bytes"] = artifact.SizeBytes,
            ["message"] = message,
            ["updated_at"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        try
        {
            await WriteJsonAtomicallyAsync(_statePath, root, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
        }

        StateChanged?.Invoke(this, _snapshot);
    }

    private Task SetErrorAsync(string message, PinnedModelArtifact artifact, CancellationToken cancellationToken)
    {
        _artifactErrors[artifact.Id] = message;
        return SetStateAsync(ModelDownloadStatus.Error, ArtifactProgressBytes(artifact), message, artifact, cancellationToken);
    }

    private static async Task WriteJsonAtomicallyAsync(string path, JsonObject root, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, root.ToJsonString(), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    private static long SafeLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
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

    public void Cancel() => CancelActiveDownload(userCancelled: true);

    public void CancelForReconfiguration() => CancelActiveDownload(userCancelled: false);

    private void CancelActiveDownload(bool userCancelled)
    {
        lock (_startLock)
        {
            if (_downloadTask is not { IsCompleted: false })
            {
                return;
            }

            if (userCancelled)
            {
                _userCancelled = true;
            }

            _activeDownloadCancellationWasUser = userCancelled;
        }

        try
        {
            _downloadCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _serviceCancellation.Cancel();
        try
        {
            _downloadCancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        try
        {
            _downloadTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _downloadCancellation?.Dispose();
        _serviceCancellation.Dispose();
    }

    private sealed record ExpectedFileEvidence(PinnedModelPart Spec, string Path, long Length, long MtimeTicks);

    private sealed record ValidatedModelPart(string FileName, string Sha256, long SizeBytes, long MtimeTicks);

    private sealed record ModelValidation(bool Valid, string Error, string Sha256, long SizeBytes, long MtimeTicks, IReadOnlyList<ValidatedModelPart> Parts)
    {
        public static ModelValidation Invalid(string error) => new(false, error, string.Empty, 0, 0, []);
    }
}
