using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Artas.Infrastructure.Audio;

internal sealed class PythonVoiceServer : IDisposable
{
    private const string ProtocolPrefix = "ARTAS_JSON:";
    private static readonly ConcurrentDictionary<string, PythonVoiceServer> Servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly VoicePythonRuntime _runtime;
    private readonly string _engine;
    private readonly string _repository;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _processLock = new();
    private readonly List<string> _errors = [];
    private Process? _process;
    private int _nextId;

    private PythonVoiceServer(VoicePythonRuntime runtime, string engine, string repository)
    {
        _runtime = runtime;
        _engine = engine;
        _repository = repository;
    }

    public static PythonVoiceServer Get(VoicePythonRuntime runtime, string engine, string repository) =>
        Servers.GetOrAdd(engine + "|" + repository, _ => new PythonVoiceServer(runtime, engine, repository));

    public async Task SynthesizeAsync(string voice, string text, double speed, string output, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var process = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
            var id = Interlocked.Increment(ref _nextId);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var request = JsonSerializer.Serialize(new { id, cmd = "synthesize", voice, text, speed, output });
            try
            {
                await process.StandardInput.WriteLineAsync(request.AsMemory(), timeout.Token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);
                var response = await ReadProtocolLineAsync(process, line => HasResponseId(line, id), timeout.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(response);
                var root = document.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                {
                    var error = root.TryGetProperty("error", out var message) ? message.GetString() : null;
                    throw new InvalidOperationException("Local voice runtime не смог синтезировать речь: " + (string.IsNullOrWhiteSpace(error) ? "unknown sidecar error" : error));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                KillProcess();
                throw;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or TimeoutException)
            {
                KillProcess();
                if (error is InvalidOperationException invalid && invalid.Message.StartsWith("Local voice runtime", StringComparison.Ordinal)) throw;
                throw new InvalidOperationException("Local voice runtime закрылся или вернул некорректный ответ." + ErrorTail(), error);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Process> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        lock (_processLock)
        {
            if (_process is { HasExited: false }) return _process;
        }

        var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = _runtime.PythonPath(_engine),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(_runtime.SidecarPath(_engine));
        process.StartInfo.ArgumentList.Add("serve");
        process.StartInfo.ArgumentList.Add("--engine");
        process.StartInfo.ArgumentList.Add(_engine);
        process.StartInfo.ArgumentList.Add("--repo");
        process.StartInfo.ArgumentList.Add(_repository);
        process.StartInfo.ArgumentList.Add("--model-dir");
        process.StartInfo.ArgumentList.Add(_runtime.ModelDirectory(_engine, _repository));
        PlatformSoundCuePlayer.ScrubSecretEnvironment(process.StartInfo);
        process.StartInfo.Environment["PYTHONUTF8"] = "1";
        process.StartInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        process.EnableRaisingEvents = true;
        try
        {
            process.Start();
        }
        catch (Win32Exception error)
        {
            process.Dispose();
            throw new InvalidOperationException("Не удалось запустить local voice runtime.", error);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                {
                    if (line.Trim().Length == 0) continue;
                    lock (_errors)
                    {
                        var clean = line.Trim();
                        _errors.Add(clean.Length <= 500 ? clean : clean[..500]);
                        if (_errors.Count > 40) _errors.RemoveAt(0);
                    }
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }, CancellationToken.None);

        using var startupTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startupTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await ReadProtocolLineAsync(process, line => line.Contains("\"ready\"", StringComparison.Ordinal), startupTimeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException or JsonException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process.Dispose();
            throw new InvalidOperationException("Local voice runtime не подтвердил запуск." + ErrorTail(), error);
        }

        lock (_processLock)
        {
            _process?.Dispose();
            _process = process;
        }

        return process;
    }

    private static bool HasResponseId(string json, int id)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("id", out var value) && value.TryGetInt32(out var responseId) && responseId == id;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<string> ReadProtocolLineAsync(Process process, Func<string, bool> accept, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited) throw new IOException("voice runtime exited");
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null) throw new IOException("voice runtime closed stdout");
            if (!line.StartsWith(ProtocolPrefix, StringComparison.Ordinal)) continue;
            var json = line[ProtocolPrefix.Length..];
            if (accept(json)) return json;
        }
    }

    private void KillProcess()
    {
        lock (_processLock)
        {
            try
            {
                if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }

            _process?.Dispose();
            _process = null;
        }
    }

    public void Dispose()
    {
        KillProcess();
        _gate.Dispose();
    }

    private string ErrorTail()
    {
        lock (_errors)
        {
            return _errors.Count == 0 ? string.Empty : " " + string.Join(" ", _errors.TakeLast(4));
        }
    }
}
