using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.AI.Contracts;
using Artas.AI.Runtime;
using Artas.Core.Errors;
using Artas.Core.Hardware;
using Artas.Core.Models;
using Artas.Execution.Models;

namespace Artas.Execution.Reasoning;

public sealed class LocalLlamaReasoningProvider : ILocalReasoningProvider, IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private const int MaxLocalResponseTokens = 8192;
    private const double MinAutomaticFastLaneParamsB = 2.0;
    private const double MinAutomaticStructuredFastLaneParamsB = 3.0;

    private readonly HttpClient _httpClient;
    private readonly JsonObject _settings;
    private readonly LlamaRuntimeInstaller _runtimeInstaller;
    private readonly string _runtimeCacheDirectory;
    private readonly PinnedModelDownloadService? _modelDownloadService;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _localApiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    private readonly ServerSlot _fastSlot = new("fast");
    private readonly ServerSlot _strongSlot = new("strong");
    private readonly LlamaServerOwnershipStore _ownershipStore;
    private readonly Func<bool>? _isWindowVisible;
    private readonly Func<bool>? _severeMemoryPressureProbe;
    private readonly TimeSpan _reclaimCheckInterval;
    private readonly CancellationTokenSource _reclaimCancellation = new();
    private readonly Task _reclaimTask;
    private readonly RuntimeModelSettings? _runtimeModelSettings;
    private readonly HardwareSnapshot? _hardwareSnapshot;
    private bool _disposed;

    public LocalLlamaReasoningProvider(HttpClient httpClient, JsonObject settings, LlamaRuntimeInstaller runtimeInstaller, string runtimeCacheDirectory, PinnedModelDownloadService? modelDownloadService = null, Func<bool>? isWindowVisible = null, Func<bool>? severeMemoryPressureProbe = null, TimeSpan? reclaimCheckInterval = null, RuntimeModelSettings? runtimeModelSettings = null, HardwareSnapshot? hardwareSnapshot = null)
    {
        _httpClient = httpClient;
        _settings = settings;
        _runtimeInstaller = runtimeInstaller;
        _runtimeCacheDirectory = runtimeCacheDirectory;
        _modelDownloadService = modelDownloadService;
        _isWindowVisible = isWindowVisible;
        _severeMemoryPressureProbe = severeMemoryPressureProbe;
        _reclaimCheckInterval = reclaimCheckInterval is { } interval && interval > TimeSpan.Zero ? interval : TimeSpan.FromSeconds(10);
        _runtimeModelSettings = runtimeModelSettings;
        _hardwareSnapshot = hardwareSnapshot;
        _ownershipStore = new LlamaServerOwnershipStore(runtimeCacheDirectory);
        StartupOwnershipReconciliation = _ownershipStore.ReconcileOrphanedServers();
        if (_runtimeModelSettings is not null)
        {
            _runtimeModelSettings.Changed += OnRuntimeModelSettingsChanged;
        }

        _reclaimTask = Task.Run(ReclaimLoopAsync);
    }

    public ReasoningMode Mode => ReasoningMode.FastLocal;

    internal LlamaServerOwnershipStore.ReconciliationResult StartupOwnershipReconciliation { get; }

    public async Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Пустой запрос не отправляется локальной модели.");
        }

        if (request.Prompt.Length > 100000)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Запрос превышает безопасный локальный лимит 100000 символов и не был отправлен модели.");
        }

        if (request.ResponseJsonSchema?.Length > 12000)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "JSON schema для structured local output превышает безопасный лимит 12000 символов.");
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        LaunchConfiguration? config = null;
        try
        {
            config = await ReadLaunchConfigurationAsync(request.PreferredMode, request, cancellationToken).ConfigureAwait(false);
            await EnsureServerAsync(config, cancellationToken).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var inferenceTimeout = TimeSpan.FromSeconds(Math.Clamp(ReadDouble("local_inference_timeout", 180), 5, 600));
            deadline.CancelAfter(inferenceTimeout);
            return await SendCompletionAsync(config, request, inferenceTimeout, cancellationToken, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (config is null)
            {
                StopAllOwnedProcesses();
            }
            else
            {
                StopOwnedProcess(SlotFor(config.Mode));
            }

            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureServerAsync(LaunchConfiguration config, CancellationToken cancellationToken)
    {
        var slot = SlotFor(config.Mode);
        if (slot.Process is { HasExited: false }
            && string.Equals(slot.CompatibleFingerprint, config.CompatibleFingerprint, StringComparison.Ordinal)
            && slot.ContextSize >= config.ContextSize)
        {
            return;
        }

        StopOwnedProcess(slot);
        var otherSlot = config.Mode == ReasoningMode.FastLocal ? _strongSlot : _fastSlot;
        if (otherSlot.Process is { HasExited: false }
            && otherSlot.ModelPath is { Length: > 0 } otherModelPath
            && SameModelPath(otherModelPath, config.ModelPath))
        {
            StopOwnedProcess(otherSlot);
        }

        await EnsureRuntimeAsync(config, cancellationToken).ConfigureAwait(false);
        var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = config.ServerExecutable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(config.ServerExecutable) ?? Environment.CurrentDirectory,
        };
        foreach (var argument in config.Arguments(_localApiKey))
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.StartInfo.Environment.Clear();
        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        process.StartInfo.Environment["SystemRoot"] = systemRoot;
        process.StartInfo.Environment["PATH"] = Path.Combine(systemRoot, "System32");

        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            process.Dispose();
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Не удалось запустить локальный llama-server; путь runtime или права установки некорректны.", technicalDetails: null, innerException: ex);
        }

        if (!_ownershipStore.TryTrack(slot.Name, process, config.ServerExecutable, config.Port, out var ownershipError))
        {
            StopFailedStart(process);
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "llama-server запущен не был: не удалось атомарно записать служебные данные владения процессом для cleanup после crash. " + ownershipError);
        }

        if (!WindowsProcessJob.TryCreateKillOnClose(process, out var windowsJobOwnership, out var jobError))
        {
            _ownershipStore.Untrack(slot.Name);
            StopFailedStart(process);
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "llama-server запущен не был: Windows kill-on-close защита процесса недоступна. " + jobError);
        }

        try
        {
            process.OutputDataReceived += static (_, args) => { };
            process.ErrorDataReceived += static (_, args) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            slot.Process = process;
            slot.WindowsJobOwnership = windowsJobOwnership;
            slot.Fingerprint = config.Fingerprint;
            slot.CompatibleFingerprint = config.CompatibleFingerprint;
            slot.ContextSize = config.ContextSize;
            slot.ModelPath = config.ModelPath;
            slot.LastActivityUtc = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            windowsJobOwnership?.Dispose();
            _ownershipStore.Untrack(slot.Name);
            StopFailedStart(process);
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "llama-server запущен не был: не удалось безопасно подключить процесс к owner lifecycle.", technicalDetails: null, innerException: ex);
        }
        var readyTimeout = EstimateServerReadyTimeout(config.ModelBytes);
        var deadline = DateTime.UtcNow + readyTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                StopOwnedProcess(slot);
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "llama-server завершился до готовности. Проверьте GGUF-модель, runtime backend и доступную память; содержимое stdout/stderr не сохраняется по privacy policy.");
            }

            if (await IsHealthyAsync(config.Port, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }

        StopOwnedProcess(slot);
        throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, $"llama-server не стал готов за {(int)readyTimeout.TotalSeconds} секунд; процесс остановлен без скрытого fallback. На slow storage cold load большой GGUF может занимать минуты; warm restart обычно значительно быстрее.");
    }

    internal static TimeSpan EstimateServerReadyTimeout(long modelBytes)
    {
        if (modelBytes <= 0)
        {
            return TimeSpan.FromSeconds(180);
        }

        const double conservativeColdLoadBytesPerSecond = 20.0 * 1024 * 1024;
        var estimatedSeconds = 30 + modelBytes / conservativeColdLoadBytesPerSecond;
        return TimeSpan.FromSeconds(Math.Clamp(estimatedSeconds, 180, 600));
    }

    private async Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await _httpClient.GetAsync($"http://127.0.0.1:{port}/health", timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task EnsureRuntimeAsync(LaunchConfiguration config, CancellationToken cancellationToken)
    {
        if (File.Exists(config.ServerExecutable))
        {
            return;
        }

        if (!ReadBoolean("runtime_auto_download", true))
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "llama-server не установлен, а автоматическая загрузка pinned runtime выключена.");
        }

        var preferVulkan = config.RuntimeDirectory.Contains("vulkan", StringComparison.OrdinalIgnoreCase);
        var result = await _runtimeInstaller.EnsureInstalledAsync(config.RuntimeDirectory, preferVulkan, _runtimeCacheDirectory, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, result.Message);
        }
    }

    private async Task<ReasoningResponse> SendCompletionAsync(LaunchConfiguration config, ReasoningRequest request, TimeSpan inferenceTimeout, CancellationToken userCancellationToken, CancellationToken deadlineToken)
    {
        try
        {
            return await SendCompletionCoreAsync(config, request, inferenceTimeout, userCancellationToken, deadlineToken).ConfigureAwait(false);
        }
        finally
        {
            SlotFor(config.Mode).LastActivityUtc = DateTime.UtcNow;
        }
    }

    private async Task<ReasoningResponse> SendCompletionCoreAsync(LaunchConfiguration config, ReasoningRequest request, TimeSpan inferenceTimeout, CancellationToken userCancellationToken, CancellationToken deadlineToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{config.Port}/v1/chat/completions");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _localApiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var messages = new JsonArray();
        if (request.StablePromptPrefixLength is { } stablePrefixLength)
        {
            if (stablePrefixLength <= 0 || stablePrefixLength >= request.Prompt.Length
                || (char.IsHighSurrogate(request.Prompt[stablePrefixLength - 1]) && char.IsLowSurrogate(request.Prompt[stablePrefixLength])))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Stable prompt prefix boundary для local prompt cache находится вне допустимой границы текста; запрос не был отправлен.");
            }

            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = request.Prompt[..stablePrefixLength],
            });
            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = request.Prompt[stablePrefixLength..],
            });
        }
        else
        {
            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = request.Prompt,
            });
        }

        var payload = new JsonObject
        {
            ["messages"] = messages,
            ["max_tokens"] = config.ResponseBudget,
            ["temperature"] = 0.2,
            ["stream"] = false,
            ["chat_template_kwargs"] = new JsonObject
            {
                ["enable_thinking"] = request.ThinkingEnabled,
            },
        };
        if (!string.IsNullOrWhiteSpace(request.ResponseJsonSchema))
        {
            try
            {
                payload["json_schema"] = JsonNode.Parse(request.ResponseJsonSchema) as JsonObject ?? throw new InvalidDataException();
                ((JsonArray)payload["messages"]!).Insert(0, new JsonObject
                {
                    ["role"] = "system",
                    ["content"] = "Ты строгий генератор JSON. Возвращай только JSON, соответствующий schema. Если запрос требует русский язык, все человекочитаемые string values пиши по-русски. Ключи schema всегда сохраняй точно. Не используй markdown.",
                });
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or InvalidDataException)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "JSON schema для structured local output некорректна и запрос не был отправлен.", technicalDetails: null, innerException: ex);
            }
        }

        message.Content = JsonContent.Create(payload);

        try
        {
            using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadlineToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, $"llama-server вернул HTTP {(int)response.StatusCode}; локальный ответ не был получен.");
            }

            var bytes = await ReadBoundedAsync(response, deadlineToken).ConfigureAwait(false);
            JsonObject root;
            try
            {
                root = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("local response root is not an object");
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "llama-server вернул некорректный JSON.", technicalDetails: null, innerException: ex);
            }

            var choice = root["choices"] is JsonArray choices && choices.Count != 0 && choices[0] is JsonObject first ? first : null;
            var text = Artas.AI.AssistantContent.Read(choice?["message"]);
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Локальная модель вернула пустой ответ или исчерпала лимит до финального content; reasoning trace не используется как ответ.");
            }

            var usage = root["usage"] as JsonObject;
            var promptTokens = ReadUsageInt(usage, "prompt_tokens");
            var completionTokens = ReadUsageInt(usage, "completion_tokens");
            var totalTokens = usage is not null && usage["total_tokens"] is not null ? ReadUsageInt(usage, "total_tokens") : promptTokens + completionTokens;
            return new ReasoningResponse(text.Trim(), config.Mode, "local:" + Path.GetFileName(config.ModelPath), false, promptTokens, completionTokens, totalTokens, 0m);
        }
        catch (OperationCanceledException) when (!userCancellationToken.IsCancellationRequested)
        {
            StopOwnedProcess(SlotFor(config.Mode));
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, $"Локальная модель не ответила за {(int)inferenceTimeout.TotalSeconds} секунд; сервер остановлен без скрытого retry.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            if (SlotFor(config.Mode).Process is { HasExited: true })
            {
                StopOwnedProcess(SlotFor(config.Mode));
            }

            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Соединение с локальным llama-server оборвалось; скрытый повтор не выполнялся.", technicalDetails: null, innerException: ex);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(capacity: Math.Min(MaxResponseBytes, 256 * 1024));
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return output.ToArray();
            }

            if (output.Length + read > MaxResponseBytes)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Ответ локальной модели превышает безопасный лимит 2 MiB и был отклонён.");
            }

            output.Write(buffer, 0, read);
        }
    }

    private async Task<LaunchConfiguration> ReadLaunchConfigurationAsync(ReasoningMode preferredMode, ReasoningRequest request, CancellationToken cancellationToken)
    {
        var modelSettings = CurrentModelSettings();
        var configuredMainModelPath = modelSettings.ModelPath;
        var manualMainSelection = string.Equals(modelSettings.SelectionMode, "manual", StringComparison.OrdinalIgnoreCase) || configuredMainModelPath.Length != 0;
        var strongModelPath = ResolveStrongModelPath(configuredMainModelPath, manualMainSelection);
        var modelPath = strongModelPath;
        var usedFastLane = false;
        if (preferredMode == ReasoningMode.FastLocal && modelSettings.FastModelEnabled)
        {
            var fastModelPath = ResolveFastModelPath(modelSettings.FastModelPath, forStructuredOutput: !string.IsNullOrWhiteSpace(request.ResponseJsonSchema));
            if (fastModelPath.Length != 0 && (strongModelPath.Length == 0 || !SameModelPath(fastModelPath, strongModelPath)))
            {
                modelPath = fastModelPath;
                usedFastLane = true;
            }
        }

        if (modelPath.Length == 0)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Локальная GGUF-модель не найдена: откройте настройки моделей и установите или выберите модель явно; автоматическая загрузка при запуске выключена.");
        }

        try
        {
            modelPath = Path.GetFullPath(modelPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Путь локальной модели некорректен.", technicalDetails: null, innerException: ex);
        }

        if (!modelPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !File.Exists(modelPath))
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Выбранная локальная GGUF-модель отсутствует или имеет неожиданное расширение.");
        }

        if ((File.GetAttributes(modelPath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Локальная модель является symlink/reparse point и не будет запущена.");
        }

        var runtimeFilePaths = new List<string> { modelPath };
        if (MultipartGgufPlan.HasShardSuffix(modelPath))
        {
            if (!MultipartGgufPlan.TryCreate(modelPath, out var multipartPlan) || multipartPlan is null)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Выбран auxiliary или malformed shard multipart GGUF; выберите primary файл -00001-of-….");
            }

            var missingParts = multipartPlan.MissingPartPaths();
            if (missingParts.Count != 0)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, $"Multipart GGUF неполон: отсутствует sibling parts {missingParts.Count} из {multipartPlan.PartCount}; llama-server не запускался с неполными весами.");
            }

            runtimeFilePaths.AddRange(multipartPlan.EnumerateExpectedPaths().Skip(1));
            foreach (var siblingPath in runtimeFilePaths.Skip(1))
            {
                FileAttributes siblingAttributes;
                try
                {
                    siblingAttributes = File.GetAttributes(siblingPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Sibling shard локальной модели не удалось объективно проверить; запуск отклонён.", technicalDetails: null, innerException: ex);
                }

                if ((siblingAttributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Sibling shard локальной модели является symlink/reparse point и не будет запущен.");
                }
            }
        }

        var ggufMetadata = GgufMetadataReader.Read(modelPath);
        if (ggufMetadata is null)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Локальная модель имеет повреждённый или неподдерживаемый GGUF header; llama-server не запускался.");
        }

        var catalogArtifact = PinnedModelCatalog.All.FirstOrDefault(candidate => string.Equals(candidate.FileName, Path.GetFileName(modelPath), StringComparison.OrdinalIgnoreCase));
        if (_modelDownloadService is not null)
        {
            var catalogTrust = await _modelDownloadService.ValidateCatalogCandidateAsync(modelPath, cancellationToken).ConfigureAwait(false);
            if (!catalogTrust.Trusted)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "GGUF файл использует имя pinned каталожной модели, но не проходит cryptographic integrity check: " + catalogTrust.Error);
            }
        }
        else if (catalogArtifact is not null)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "GGUF файл использует имя pinned каталожной модели, но cryptographic validation service недоступен; запуск отклонён fail-closed.");
        }

        var runtimeDirectory = ReadString("llama_bin_dir").Trim();
        if (runtimeDirectory.Length == 0)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Папка llama.cpp runtime не настроена.");
        }

        runtimeDirectory = Path.GetFullPath(runtimeDirectory);
        var serverExecutable = Path.Combine(runtimeDirectory, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
        var mode = usedFastLane ? ReasoningMode.FastLocal : ReasoningMode.StrongLocal;
        var basePort = ReadInt("server_port", 8091);
        var port = mode == ReasoningMode.FastLocal ? (basePort == 65535 ? basePort - 1 : basePort + 1) : basePort;
        var context = Math.Clamp(ReadInt("context_size", 4096), 512, 131072);
        if (mode == ReasoningMode.FastLocal)
        {
            context = Math.Min(context, 4096);
        }

        var gpuLayers = Math.Clamp(ReadInt("gpu_layers", 0), -1, 999);
        var totalVramMb = _hardwareSnapshot?.TotalVramMb ?? 0;
        var cpuMoePlan = CpuMoeLaunchPlanner.Plan(catalogArtifact, ggufMetadata, gpuLayers, context, totalVramMb);
        gpuLayers = cpuMoePlan.GpuLayers;
        var useCpuMoe = cpuMoePlan.UseCpuMoe;

        var threads = Math.Clamp(ReadInt("inference_threads", 1), 1, 256);
        var configuredBatchThreads = ReadInt("inference_batch_threads", 0);
        var batchThreads = configuredBatchThreads > 0
            ? Math.Clamp(configuredBatchThreads, 1, 256)
            : AdaptiveBatchThreads(_hardwareSnapshot, threads);
        var sleepIdle = Math.Clamp(ReadInt("server_sleep_idle", 20), 0, 86400);
        long modelBytes = 0;
        foreach (var runtimeFilePath in runtimeFilePaths)
        {
            try
            {
                modelBytes = checked(modelBytes + new FileInfo(runtimeFilePath).Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Не удалось объективно определить размер локальной модели для bounded startup timeout; запуск отклонён.", technicalDetails: null, innerException: ex);
            }
        }

        var responseTokenBudget = Math.Clamp(request.MaxTokens, 1, MaxLocalResponseTokens);
        var reserved = EstimatePromptTokens(request.Prompt) + 512;
        var modelContextLimit = ggufMetadata.ContextLength is { } modelContextLength ? Math.Clamp(modelContextLength, 512, 131072) : 131072;
        var adaptiveContextLimit = Math.Min(modelContextLimit, AdaptiveContextLimit(context, modelBytes));
        responseTokenBudget = FitResponseBudget(responseTokenBudget, adaptiveContextLimit - reserved, request.ResponseJsonSchema is not null);
        var requiredContext = reserved + responseTokenBudget;
        if (requiredContext > adaptiveContextLimit)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, $"Запрос требует примерно {requiredContext} tokens контекста, но безопасный hardware/model limit для текущего запуска — {adaptiveContextLimit}; уменьшите контекст запроса или освободите память. Локальный запуск не выполнялся.");
        }

        context = Math.Min(modelContextLimit, Math.Max(context, requiredContext));
        return new LaunchConfiguration(modelPath, runtimeDirectory, serverExecutable, port, context, gpuLayers, threads, batchThreads, sleepIdle, mode, useCpuMoe, modelBytes, responseTokenBudget);
    }

    // A reply limit is a ceiling. Preserve the full prompt and reserve for the chat template.
    // Structured generation must retain its budget so an action plan cannot be silently truncated.
    internal static int FitResponseBudget(int requested, int available, bool structured) =>
        !structured && available >= 128 ? Math.Min(requested, available) : requested;

    private static int EstimatePromptTokens(string prompt)
    {
        var ascii = 0;
        var nonAscii = 0;
        foreach (var character in prompt)
        {
            if (character <= 0x7f)
            {
                ascii++;
            }
            else
            {
                nonAscii++;
            }
        }

        return ascii / 4 + nonAscii + 64;
    }

    private int AdaptiveContextLimit(int configuredContext, long modelBytes)
    {
        if (_hardwareSnapshot is null || _hardwareSnapshot.MemoryPressure || IsSevereMemoryPressure())
        {
            return configuredContext;
        }

        var availableMb = _hardwareSnapshot.RamAvailableMb ?? _hardwareSnapshot.RamTotalMb / 2;
        var modelMb = modelBytes / (1024 * 1024);
        var headroomMb = availableMb - modelMb - 2048;
        if (headroomMb >= 12288)
        {
            return 16384;
        }

        if (headroomMb >= 6144)
        {
            return 12288;
        }

        if (headroomMb >= 4096)
        {
            return 8192;
        }

        return configuredContext;
    }

    private static bool SameModelPath(string first, string second)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(first, second, StringComparison.Ordinal);
        }
    }

    private static int AdaptiveBatchThreads(HardwareSnapshot? hardware, int inferenceThreads)
    {
        if (hardware is null || hardware.MemoryPressure || hardware.CpuPressure || hardware.GpuPressure)
        {
            return inferenceThreads;
        }

        return Math.Clamp(Math.Min(hardware.CpuCoresLogical, inferenceThreads * 2), inferenceThreads, 256);
    }

    private RuntimeModelSettingsSnapshot CurrentModelSettings() =>
        _runtimeModelSettings?.Snapshot ?? RuntimeModelSettings.FromSettings(_settings);

    private string ResolveFastModelPath(string configuredFastPath, bool forStructuredOutput)
    {
        if (configuredFastPath.Length != 0)
        {
            return configuredFastPath;
        }

        var minimumParamsB = forStructuredOutput ? MinAutomaticStructuredFastLaneParamsB : MinAutomaticFastLaneParamsB;
        if (_modelDownloadService?.TryGetFastestReadyModel(out var fastModel, out _, minimumParamsB) != true)
        {
            return string.Empty;
        }

        // Product floor for automatic fast answers is 2B: smaller models are too
        // weak for reliable operator behavior. Bounded probes also showed 2B
        // degenerating on multi-edit structured output, so structured output
        // keeps the conservative 3B floor. Manual user choice stays authoritative.
        return fastModel;
    }

    private string ResolveStrongModelPath(string configuredMainModelPath, bool manualMainSelection)
    {
        if (manualMainSelection)
        {
            return configuredMainModelPath;
        }

        var autoModelPath = ReadProfileString("selected_model_path");
        var downloadedSelection = SelectAutomaticDownloadedModel();
        if (downloadedSelection.Path.Length != 0)
        {
            var autoParams = ReadProfileDouble("selected_model_params_b");
            var autoFitConfident = ReadProfileBoolean("model_fit_confident");
            if (autoModelPath.Length == 0 || !File.Exists(autoModelPath) || autoParams <= 0 || !autoFitConfident || downloadedSelection.Artifact?.ParamsB >= autoParams)
            {
                return downloadedSelection.Path;
            }
        }

        return autoModelPath;
    }

    private (string Path, PinnedModelArtifact? Artifact) SelectAutomaticDownloadedModel()
    {
        if (_modelDownloadService is null)
        {
            return (string.Empty, null);
        }

        var ready = _modelDownloadService.ReadyModels();
        if (ready.Count == 0)
        {
            return (string.Empty, null);
        }

        var selected = ReadyModelSelector.Select(ready, _hardwareSnapshot);
        return selected is { } value ? (value.Path, value.Artifact) : (string.Empty, null);
    }

    private string ReadProfileString(string key)
    {
        return _settings["hardware_profile"] is JsonObject profile
            && profile.TryGetPropertyValue(key, out var node)
            && node?.GetValueKind() == JsonValueKind.String
            ? node.GetValue<string>().Trim()
            : string.Empty;
    }

    private bool ReadProfileBoolean(string key)
    {
        return _settings["hardware_profile"] is JsonObject profile
            && profile.TryGetPropertyValue(key, out var node)
            && node?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            && node.GetValue<bool>();
    }

    private double ReadProfileDouble(string key)
    {
        if (_settings["hardware_profile"] is not JsonObject profile || !profile.TryGetPropertyValue(key, out var node) || node?.GetValueKind() != JsonValueKind.Number)
        {
            return 0;
        }

        return node.AsValue().TryGetValue<double>(out var value) ? value : 0;
    }

    private bool ReadBoolean(string key, bool fallback) =>
        _settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? node!.GetValue<bool>() : fallback;

    private string ReadString(string key) =>
        _settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : string.Empty;

    private int ReadInt(string key, int fallback)
    {
        if (!_settings.TryGetPropertyValue(key, out var node) || node?.GetValueKind() != JsonValueKind.Number)
        {
            return fallback;
        }

        if (node.AsValue().TryGetValue<int>(out var direct))
        {
            return direct;
        }

        if (TryReadDouble(node, out var numeric) && numeric >= int.MinValue && numeric <= int.MaxValue && numeric == Math.Truncate(numeric))
        {
            return (int)numeric;
        }

        return fallback;
    }

    private double ReadDouble(string key, double fallback)
    {
        if (!_settings.TryGetPropertyValue(key, out var node) || node?.GetValueKind() != JsonValueKind.Number || !TryReadDouble(node, out var value) || !double.IsFinite(value))
        {
            return fallback;
        }

        return value;
    }

    private static bool TryReadDouble(JsonNode node, out double value)
    {
        var jsonValue = node.AsValue();
        if (jsonValue.TryGetValue<double>(out value))
        {
            return true;
        }

        try
        {
            if (jsonValue.GetValue<object>() is IConvertible convertible)
            {
                value = convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException or FormatException or OverflowException)
        {
        }

        value = 0;
        return false;
    }

    private static int ReadUsageInt(JsonObject? usage, string key)
    {
        if (usage is null || usage[key]?.GetValueKind() != JsonValueKind.Number)
        {
            return 0;
        }

        return usage[key]!.AsValue().TryGetValue<int>(out var value) ? Math.Max(0, value) : 0;
    }

    private ServerSlot SlotFor(ReasoningMode mode) =>
        mode == ReasoningMode.FastLocal ? _fastSlot : _strongSlot;

    private void StopOwnedProcess(ServerSlot slot)
    {
        var process = slot.Process;
        var windowsJobOwnership = slot.WindowsJobOwnership;
        slot.Process = null;
        slot.WindowsJobOwnership = null;
        slot.Fingerprint = null;
        slot.CompatibleFingerprint = null;
        slot.ContextSize = 0;
        slot.ModelPath = null;
        slot.LastActivityUtc = null;
        if (process is null)
        {
            windowsJobOwnership?.Dispose();
            return;
        }

        var stoppedOrExited = process.HasExited;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                stoppedOrExited = process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            windowsJobOwnership?.Dispose();
            if (!stoppedOrExited && OperatingSystem.IsWindows())
            {
                try
                {
                    stoppedOrExited = process.WaitForExit(1000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }

            if (stoppedOrExited || process.HasExited)
            {
                _ownershipStore.Untrack(slot.Name);
            }

            process.Dispose();
        }
    }

    private static void StopFailedStart(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private void OnRuntimeModelSettingsChanged(object? sender, EventArgs arguments)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(ReconcileRuntimeModelSettingsAsync);
    }

    private async Task ReconcileRuntimeModelSettingsAsync()
    {
        var entered = false;
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            entered = true;
            if (_disposed)
            {
                return;
            }

            var modelSettings = CurrentModelSettings();
            var configuredMainModelPath = modelSettings.ModelPath;
            var manualMainSelection = string.Equals(modelSettings.SelectionMode, "manual", StringComparison.OrdinalIgnoreCase) || configuredMainModelPath.Length != 0;
            var strongModelPath = ResolveStrongModelPath(configuredMainModelPath, manualMainSelection);
            var fastModelPath = string.Empty;
            if (modelSettings.FastModelEnabled)
            {
                var candidate = ResolveFastModelPath(modelSettings.FastModelPath, forStructuredOutput: false);
                if (candidate.Length != 0 && (strongModelPath.Length == 0 || !SameModelPath(candidate, strongModelPath)))
                {
                    fastModelPath = candidate;
                }
            }

            ReconcileSlot(_fastSlot, fastModelPath);
            ReconcileSlot(_strongSlot, strongModelPath);
        }
        catch (ObjectDisposedException) when (_disposed)
        {
        }
        finally
        {
            if (entered)
            {
                try
                {
                    _gate.Release();
                }
                catch (ObjectDisposedException) when (_disposed)
                {
                }
            }
        }
    }

    private void ReconcileSlot(ServerSlot slot, string desiredModelPath)
    {
        if (slot.Process is null)
        {
            return;
        }

        if (slot.Process.HasExited || desiredModelPath.Length == 0 || slot.ModelPath is not { Length: > 0 } activeModelPath || !SameModelPath(activeModelPath, desiredModelPath))
        {
            StopOwnedProcess(slot);
        }
    }

    private async Task ReclaimLoopAsync()
    {
        while (!_reclaimCancellation.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_reclaimCheckInterval, _reclaimCancellation.Token).ConfigureAwait(false);
                await ReclaimIdleServersAsync(_reclaimCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_reclaimCancellation.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (_reclaimCancellation.IsCancellationRequested || _disposed)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    private async Task ReclaimIdleServersAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        var entered = false;
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            var severeMemoryPressure = IsSevereMemoryPressure();
            var windowVisible = IsWindowVisible();
            ReclaimSlotIfIdle(_fastSlot, severeMemoryPressure, windowVisible);
            ReclaimSlotIfIdle(_strongSlot, severeMemoryPressure, windowVisible);
        }
        finally
        {
            if (entered)
            {
                _gate.Release();
            }
        }
    }

    private void ReclaimSlotIfIdle(ServerSlot slot, bool severeMemoryPressure, bool windowVisible)
    {
        if (slot.Process is null)
        {
            return;
        }

        if (slot.Process.HasExited)
        {
            StopOwnedProcess(slot);
            return;
        }

        if (slot.LastActivityUtc is not { } lastActivity)
        {
            return;
        }

        var idleSeconds = Math.Max(0, (DateTime.UtcNow - lastActivity).TotalSeconds);
        var ordinaryIdleSeconds = Math.Clamp(ReadDouble("server_kill_idle", 300), 0, 86400);
        var hiddenRestricted = ReadBoolean("kill_only_when_window_hidden", true);
        if (ordinaryIdleSeconds > 0 && idleSeconds > ordinaryIdleSeconds && (!hiddenRestricted || !windowVisible))
        {
            StopOwnedProcess(slot);
            return;
        }

        var pressureIdleSeconds = Math.Clamp(ReadDouble("server_pressure_kill_idle", 90), 0, 86400);
        if (pressureIdleSeconds > 0 && idleSeconds > pressureIdleSeconds && severeMemoryPressure)
        {
            StopOwnedProcess(slot);
        }
    }

    private bool IsWindowVisible()
    {
        if (_isWindowVisible is null)
        {
            return true;
        }

        try
        {
            return _isWindowVisible();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return true;
        }
    }

    private bool IsSevereMemoryPressure()
    {
        if (_severeMemoryPressureProbe is not null)
        {
            try
            {
                return _severeMemoryPressureProbe();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return false;
            }
        }

        return DetectSevereMemoryPressure();
    }

    private static bool DetectSevereMemoryPressure()
    {
        if (OperatingSystem.IsWindows())
        {
            return DetectWindowsSevereMemoryPressure();
        }

        return false;
    }


    private static bool DetectWindowsSevereMemoryPressure()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var status = new MemoryStatusEx
        {
            Length = (uint)Marshal.SizeOf<MemoryStatusEx>(),
        };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return false;
        }

        return status.MemoryLoad >= 90 || status.AvailPhys < 768UL * 1024 * 1024;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    private void StopAllOwnedProcesses()
    {
        StopOwnedProcess(_fastSlot);
        StopOwnedProcess(_strongSlot);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_runtimeModelSettings is not null)
        {
            _runtimeModelSettings.Changed -= OnRuntimeModelSettingsChanged;
        }

        _reclaimCancellation.Cancel();
        var reclaimFinished = false;
        try
        {
            reclaimFinished = _reclaimTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        StopAllOwnedProcesses();
        if (reclaimFinished)
        {
            _reclaimCancellation.Dispose();
            _gate.Dispose();
        }
    }

    private sealed class ServerSlot(string name)
    {
        public string Name { get; } = name;

        public Process? Process { get; set; }

        public IDisposable? WindowsJobOwnership { get; set; }

        public string? Fingerprint { get; set; }

        public string? CompatibleFingerprint { get; set; }

        public int ContextSize { get; set; }

        public string? ModelPath { get; set; }

        public DateTime? LastActivityUtc { get; set; }
    }

    private sealed record LaunchConfiguration(string ModelPath, string RuntimeDirectory, string ServerExecutable, int Port, int ContextSize, int GpuLayers, int Threads, int BatchThreads, int SleepIdleSeconds, ReasoningMode Mode, bool UseCpuMoe, long ModelBytes, int ResponseBudget)
    {
        public string Fingerprint => string.Join('|', ModelPath, ServerExecutable, Port, ContextSize, GpuLayers, Threads, BatchThreads, SleepIdleSeconds, UseCpuMoe);

        public string CompatibleFingerprint => string.Join('|', ModelPath, ServerExecutable, Port, GpuLayers, Threads, BatchThreads, SleepIdleSeconds, UseCpuMoe);

        public IEnumerable<string> Arguments(string apiKey)
        {
            yield return "-m";
            yield return ModelPath;
            yield return "--jinja";
            yield return "-ngl";
            yield return GpuLayers.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return "-c";
            yield return ContextSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return "--parallel";
            yield return "1";
            yield return "--threads";
            yield return Threads.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return "--threads-batch";
            yield return BatchThreads.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return "--host";
            yield return "127.0.0.1";
            yield return "--port";
            yield return Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return "--sleep-idle-seconds";
            yield return SleepIdleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return "--api-key";
            yield return apiKey;
            if (UseCpuMoe)
            {
                yield return "--cpu-moe";
            }

            yield return "--no-webui";
        }
    }
}
