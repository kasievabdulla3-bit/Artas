namespace Artas.Infrastructure.Audio;

public sealed class VoicePythonRuntime(string rootDirectory)
{
    private const int DependencyRevision = 2;
    private readonly string _root = rootDirectory;

    public string PythonPath(string engine) => Path.Combine(EngineDirectory(engine), "venv", OperatingSystem.IsWindows() ? "Scripts\\python.exe" : "bin/python");
    public string SidecarPath(string engine) => Path.Combine(EngineDirectory(engine), "voice_sidecar.py");
    public string EngineDirectory(string engine) => Path.Combine(_root, engine);
    public string ModelDirectory(string engine, string repo) => Path.Combine(EngineDirectory(engine), "models", SafeName(repo));

    public bool IsEngineReady(string engine, string repo) =>
        File.Exists(PythonPath(engine)) && File.Exists(SidecarPath(engine)) && File.Exists(ModelDirectory(engine, repo) + ".ready");

    public async Task EnsureEngineAsync(string engine, string repo, Action<string, int> progress, CancellationToken cancellationToken)
    {
        ValidateRepository(engine, repo);
        EnsureDiskSpace(engine, repo);
        Directory.CreateDirectory(EngineDirectory(engine));
        progress("Проверка Python runtime", 6);
        var python = await FindPythonAsync(cancellationToken).ConfigureAwait(false);
        if (python is null)
        {
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Python 3.12 не найден; автоматическая установка runtime сейчас поддерживается на Windows.");
            python = await InstallPythonAsync(progress, cancellationToken).ConfigureAwait(false);
        }

        var venvPython = PythonPath(engine);
        if (!File.Exists(venvPython))
        {
            progress("Создание изолированного окружения", 10);
            await VoiceProcessRunner.RunAsync(python, ["-m", "venv", Path.Combine(EngineDirectory(engine), "venv")], TimeSpan.FromMinutes(4), null, cancellationToken).ConfigureAwait(false);
        }

        progress("Подготовка voice sidecar", 13);
        await File.WriteAllTextAsync(SidecarPath(engine), SidecarScript, cancellationToken).ConfigureAwait(false);
        var depsMarker = Path.Combine(EngineDirectory(engine), "deps-v" + DependencyRevision + ".ready");
        if (!File.Exists(depsMarker))
        {
            progress("Установка вычислительных dependencies", 17);
            var torchPackages = engine == "kokoro"
                ? new[] { "-m", "pip", "install", "--disable-pip-version-check", "torch", "--index-url", "https://download.pytorch.org/whl/cpu" }
                : new[] { "-m", "pip", "install", "--disable-pip-version-check", "torch", "torchaudio", "--index-url", "https://download.pytorch.org/whl/cpu" };
            await VoiceProcessRunner.RunAsync(venvPython, torchPackages, TimeSpan.FromMinutes(60), line => progress("Установка PyTorch CPU · " + line, 22), cancellationToken).ConfigureAwait(false);

            progress("Установка TTS dependencies", 34);
            var packages = engine == "kokoro"
                ? new[] { "-m", "pip", "install", "--disable-pip-version-check", "kokoro==0.9.4", "soundfile", "huggingface_hub", "ruaccent==2.0.0" }
                : new[] { "-m", "pip", "install", "--disable-pip-version-check", "--no-deps", "qwen-tts==0.1.1" };
            await VoiceProcessRunner.RunAsync(venvPython, packages, TimeSpan.FromMinutes(60), line => progress("Установка TTS dependencies · " + line, 39), cancellationToken).ConfigureAwait(false);
            if (engine != "kokoro")
            {
                await VoiceProcessRunner.RunAsync(
                    venvPython,
                    ["-m", "pip", "install", "--disable-pip-version-check", "transformers==4.57.3", "accelerate==1.12.0", "librosa", "soundfile", "onnxruntime", "einops", "huggingface_hub"],
                    TimeSpan.FromMinutes(60),
                    line => progress("Установка inference dependencies · " + line, 44),
                    cancellationToken).ConfigureAwait(false);
            }

            await File.WriteAllTextAsync(depsMarker, DateTimeOffset.UtcNow.ToString("O"), cancellationToken).ConfigureAwait(false);
        }

        var modelDir = ModelDirectory(engine, repo);
        if (!File.Exists(modelDir + ".ready"))
        {
            progress("Скачивание модели " + repo, 55);
            var tempDir = modelDir + ".download-" + Guid.NewGuid().ToString("N");
            try
            {
                await VoiceProcessRunner.RunAsync(
                    venvPython,
                    [SidecarPath(engine), "download", "--repo", repo, "--target", tempDir],
                    TimeSpan.FromHours(4),
                    line => progress("Скачивание модели · " + line, 66),
                    cancellationToken).ConfigureAwait(false);
                ValidateModelDownload(engine, repo, tempDir);
                if (engine == "kokoro" && repo == "zaakirio/kokoro-ru")
                {
                    progress("Подготовка русского G2P и stress model", 82);
                    await VoiceProcessRunner.RunAsync(venvPython, [SidecarPath(engine), "prepare", "--repo", repo, "--model-dir", tempDir], TimeSpan.FromMinutes(25), line => progress("Подготовка русского G2P · " + line, 86), cancellationToken).ConfigureAwait(false);
                }

                if (Directory.Exists(modelDir)) Directory.Delete(modelDir, recursive: true);
                Directory.Move(tempDir, modelDir);
                await File.WriteAllTextAsync(modelDir + ".ready", repo, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                throw;
            }
        }

        progress("Голосовой engine готов", 94);
    }

    internal static void ValidateRepository(string engine, string repo)
    {
        if (engine is not ("kokoro" or "qwen")) throw new InvalidOperationException("Неизвестный local voice engine: " + engine);
        if (string.IsNullOrWhiteSpace(repo) || repo.Length > 180 || repo.Any(char.IsControl) || repo.Contains("..", StringComparison.Ordinal) || repo.Contains('\\', StringComparison.Ordinal))
            throw new InvalidOperationException("Некорректный идентификатор модели Hugging Face.");
    }

    internal static void ValidateModelDownload(string engine, string repo, string directory)
    {
        string Required(string relative)
        {
            var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? path : throw new InvalidOperationException("Скачанный artifact не содержит обязательный файл " + relative + ".");
        }

        if (engine == "qwen")
        {
            Required("config.json");
            Required("model.safetensors");
            return;
        }

        if (repo == "zaakirio/kokoro-ru")
        {
            Required("ru_g2p.py");
            Required("kokoro-config.json");
            Required("kokoro-ru-v2-base.pth");
            Required("voices/sveta.pt");
            Required("voices/masha.pt");
            Required("voices/dima.pt");
            if (!Directory.Exists(Path.Combine(directory, "espeak-data"))) throw new InvalidOperationException("Скачанный kokoro-ru artifact не содержит acute-aware espeak-data.");
            return;
        }

        if (repo == "hexgrad/Kokoro-82M")
        {
            Required("config.json");
            Required("kokoro-v1_0.pth");
            if (!Directory.Exists(Path.Combine(directory, "voices"))) throw new InvalidOperationException("Скачанный Kokoro artifact не содержит voicepacks.");
        }
    }

    private void EnsureDiskSpace(string engine, string repo)
    {
        var required = engine == "qwen" ? 8L * 1024 * 1024 * 1024 : 5L * 1024 * 1024 * 1024;
        var fullPath = Path.GetFullPath(_root);
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root)) return;
        var drive = new DriveInfo(root);
        if (drive.IsReady && drive.AvailableFreeSpace < required)
        {
            throw new InvalidOperationException("Недостаточно места для voice runtime: нужно примерно " + required / (1024 * 1024 * 1024) + " ГБ свободно, доступно " + Math.Max(0, drive.AvailableFreeSpace / (1024 * 1024 * 1024)) + " ГБ.");
        }
    }

    private static string SafeName(string value) => string.Join("_", value.Split(Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).ToArray(), StringSplitOptions.RemoveEmptyEntries));

    private static async Task<string?> FindPythonAsync(CancellationToken cancellationToken)
    {
        foreach (var candidate in new[] { "python", "py" })
        {
            try
            {
                var arguments = candidate == "py"
                    ? new[] { "-3.12", "-c", "import sys;print(sys.executable)" }
                    : new[] { "-c", "import sys;print(sys.executable)" };
                var output = await VoiceProcessRunner.RunAsync(candidate, arguments, TimeSpan.FromSeconds(8), null, cancellationToken).ConfigureAwait(false);
                foreach (var token in output.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (File.Exists(token) && token.Contains("python", StringComparison.OrdinalIgnoreCase)) return token;
                }
            }
            catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
            {
            }
        }

        return null;
    }

    private async Task<string> InstallPythonAsync(Action<string, int> progress, CancellationToken cancellationToken)
    {
        var installer = Path.Combine(_root, "python-3.12.10-amd64.exe");
        if (!File.Exists(installer))
        {
            progress("Скачивание Python 3.12", 8);
            using var client = new HttpClient();
            await using var remote = await client.GetStreamAsync("https://www.python.org/ftp/python/3.12.10/python-3.12.10-amd64.exe", cancellationToken).ConfigureAwait(false);
            await using var local = new FileStream(installer, FileMode.Create, FileAccess.Write, FileShare.None);
            await remote.CopyToAsync(local, cancellationToken).ConfigureAwait(false);
        }

        var target = Path.Combine(_root, "python");
        progress("Установка Python runtime", 9);
        await VoiceProcessRunner.RunAsync(installer, ["/quiet", "InstallAllUsers=0", "TargetDir=" + target, "PrependPath=0", "Include_test=0", "Include_doc=0"], TimeSpan.FromMinutes(15), null, cancellationToken).ConfigureAwait(false);
        var python = Path.Combine(target, "python.exe");
        return File.Exists(python) ? python : throw new InvalidOperationException("Python installer завершился, но python.exe не найден.");
    }

    private const string SidecarScript = """
import argparse, sys, os, json, traceback, re


def emit(**payload):
    print('ARTAS_JSON:' + json.dumps(payload, ensure_ascii=False), flush=True)


def local_file(root, relative):
    path = os.path.join(root, *relative.split('/'))
    return path if os.path.exists(path) else None


def write_wav(path, audio, sr):
    import soundfile as sf
    import numpy as np
    data = np.asarray(audio)
    if data.ndim > 1:
        data = data.reshape(-1)
    sf.write(path, data, sr)


def concatenate(parts):
    import numpy as np
    arrays = []
    for part in parts:
        if hasattr(part, 'detach'):
            part = part.detach().cpu().numpy()
        arrays.append(np.asarray(part).reshape(-1))
    return np.concatenate(arrays) if arrays else np.zeros(1, dtype=np.float32)


def split_text(text, limit=280):
    pieces = [x.strip() for x in re.split(r'(?<=[.!?…])\s+', text) if x.strip()]
    chunks, current = [], ''
    for piece in pieces or [text]:
        if current and len(current) + len(piece) + 1 > limit:
            chunks.append(current)
            current = piece
        else:
            current = (current + ' ' + piece).strip()
        while len(current) > limit:
            chunks.append(current[:limit])
            current = current[limit:].strip()
    if current:
        chunks.append(current)
    return chunks or ['']


class KokoroSynth:
    def __init__(self, repo, model_dir):
        self.repo = repo
        self.model_dir = model_dir
        self.stock_model = None
        self.pipelines = {}
        self.ru_models = {}
        self.ru_g2p = None
        self.packs = {}

    def model_config(self, name='config.json'):
        return local_file(self.model_dir, name)

    def russian(self, voice, text, speed):
        import torch
        from kokoro import KModel
        checkpoint_name = 'kokoro-ru-v2-dima.pth' if voice == 'dima' else 'kokoro-ru-v2-base.pth'
        checkpoint = local_file(self.model_dir, checkpoint_name)
        if checkpoint is None:
            from huggingface_hub import hf_hub_download
            checkpoint = hf_hub_download('zaakirio/kokoro-ru', checkpoint_name, local_dir=self.model_dir)
        key = checkpoint_name
        if key not in self.ru_models:
            kwargs = {'repo_id': 'zaakirio/kokoro-ru', 'model': checkpoint}
            config = self.model_config()
            if config:
                kwargs['config'] = config
            self.ru_models[key] = KModel(**kwargs).eval()
        if self.ru_g2p is None:
            sys.path.insert(0, self.model_dir)
            from ru_g2p import RuG2P
            self.ru_g2p = RuG2P(
                espeak_data=os.path.join(self.model_dir, 'espeak-data'),
                vocab_path=os.path.join(self.model_dir, 'kokoro-config.json'))
        outputs = []
        with torch.no_grad():
            for chunk in split_text(text):
                ipa, oov = self.ru_g2p(chunk)
                pack_path = local_file(self.model_dir, 'voices/' + voice + '.pt')
                if pack_path is None:
                    from huggingface_hub import hf_hub_download
                    pack_path = hf_hub_download('zaakirio/kokoro-ru', 'voices/' + voice + '.pt', local_dir=self.model_dir)
                if pack_path not in self.packs:
                    self.packs[pack_path] = torch.load(pack_path, map_location='cpu', weights_only=False)
                pack = self.packs[pack_path]
                outputs.append(self.ru_models[key](ipa, pack[len(ipa) - 1], speed, return_output=True).audio.cpu().numpy())
        return concatenate(outputs), 24000

    def stock(self, voice, text, speed):
        import torch
        from kokoro import KModel, KPipeline
        if self.stock_model is None:
            kwargs = {'repo_id': self.repo}
            config = self.model_config()
            weights = local_file(self.model_dir, 'kokoro-v1_0.pth')
            if config:
                kwargs['config'] = config
            if weights:
                kwargs['model'] = weights
            self.stock_model = KModel(**kwargs).eval()
        lang = 'b' if voice.startswith('b') else 'a'
        if lang not in self.pipelines:
            self.pipelines[lang] = KPipeline(lang_code=lang, repo_id=self.repo, model=self.stock_model, device='cpu')
        pack_path = local_file(self.model_dir, 'voices/' + voice + '.pt')
        voice_arg = pack_path or voice
        outputs = []
        for item in self.pipelines[lang](text, voice=voice_arg, speed=speed):
            outputs.append(item.audio if hasattr(item, 'audio') else item[-1])
        return concatenate(outputs), 24000

    def synthesize(self, voice, text, speed, output):
        if voice in ('sveta', 'masha', 'dima'):
            audio, sr = self.russian(voice, text, speed)
        else:
            audio, sr = self.stock(voice, text, speed)
        write_wav(output, audio, sr)


class QwenSynth:
    def __init__(self, repo, model_dir):
        self.repo = repo
        self.model_dir = model_dir
        self.model = None

    def load(self):
        if self.model is not None:
            return self.model
        import torch
        from qwen_tts import Qwen3TTSModel
        torch.set_num_threads(max(1, min(8, os.cpu_count() or 4)))
        source = self.model_dir if os.path.exists(os.path.join(self.model_dir, 'config.json')) else self.repo
        self.model = Qwen3TTSModel.from_pretrained(
            source,
            device_map='cpu',
            dtype=torch.float32,
            attn_implementation='sdpa')
        return self.model

    def synthesize(self, voice, text, speed, output):
        model = self.load()
        wavs, sr = model.generate_custom_voice(text=text, language='Auto', speaker=voice)
        audio = wavs[0]
        if abs(speed - 1.0) > 0.01:
            import librosa
            audio = librosa.effects.time_stretch(audio, rate=speed)
        write_wav(output, audio, sr)


def download(args):
    from huggingface_hub import snapshot_download
    patterns = None
    if args.repo == 'zaakirio/kokoro-ru':
        patterns = ['config.json', 'kokoro-config.json', 'ru_g2p.py', 'kokoro-ru-v2-*.pth', 'voices/*.pt', 'espeak-data/**']
    elif args.repo == 'hexgrad/Kokoro-82M':
        patterns = ['config.json', 'kokoro-v1_0.pth', 'voices/*.pt']
    kwargs = {'repo_id': args.repo, 'local_dir': args.target}
    if patterns:
        kwargs['allow_patterns'] = patterns
    path = snapshot_download(**kwargs)
    print('downloaded:' + str(path), flush=True)


def prepare(args):
    if args.repo == 'zaakirio/kokoro-ru':
        sys.path.insert(0, args.model_dir)
        from ru_g2p import RuG2P
        RuG2P(espeak_data=os.path.join(args.model_dir, 'espeak-data'), vocab_path=os.path.join(args.model_dir, 'kokoro-config.json'))
        print('ru g2p ready', flush=True)


def serve(args):
    runtime = {'value': None}

    def get_runtime():
        if runtime['value'] is None:
            runtime['value'] = KokoroSynth(args.repo, args.model_dir) if args.engine == 'kokoro' else QwenSynth(args.repo, args.model_dir)
        return runtime['value']

    emit(type='ready')
    for line in sys.stdin:
        try:
            request = json.loads(line)
            if request.get('cmd') == 'close':
                emit(id=request.get('id'), ok=True)
                return
            if request.get('cmd') != 'synthesize':
                raise ValueError('unknown command')
            get_runtime().synthesize(
                str(request['voice']),
                str(request['text']),
                float(request.get('speed') or 1.0),
                str(request['output']))
            emit(id=request.get('id'), ok=True)
        except Exception as error:
            try:
                request_id = request.get('id') if 'request' in locals() else None
            except Exception:
                request_id = None
            emit(id=request_id, ok=False, error=(str(error) or error.__class__.__name__)[:1200])


def main():
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest='command', required=True)
    d = sub.add_parser('download')
    d.add_argument('--repo', required=True)
    d.add_argument('--target', required=True)
    p = sub.add_parser('prepare')
    p.add_argument('--repo', required=True)
    p.add_argument('--model-dir', required=True)
    for name in ('synthesize', 'serve'):
        s = sub.add_parser(name)
        s.add_argument('--engine', required=True)
        s.add_argument('--repo', required=True)
        s.add_argument('--model-dir', required=True)
        if name == 'synthesize':
            s.add_argument('--voice', required=True)
            s.add_argument('--text', required=True)
            s.add_argument('--output', required=True)
            s.add_argument('--speed', type=float, default=1.0)
    args = parser.parse_args()
    if args.command == 'download':
        download(args)
    elif args.command == 'prepare':
        prepare(args)
    elif args.command == 'serve':
        serve(args)
    else:
        runtime = KokoroSynth(args.repo, args.model_dir) if args.engine == 'kokoro' else QwenSynth(args.repo, args.model_dir)
        runtime.synthesize(args.voice, args.text, args.speed, args.output)


if __name__ == '__main__':
    main()
""";
}
