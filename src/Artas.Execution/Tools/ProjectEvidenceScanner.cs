using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Artas.Core.Paths;
using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Execution.Tools;

internal static class ProjectEvidenceScanner
{
    public const int MaxScanFiles = 1500;
    private const int MaxDepth = 7;
    private const int MaxDirectoryEntries = 500;
    private const int MaxFileReadBytes = 24000;
    private const int MaxTotalReadBytes = 192000;
    private const int MaxPythonFiles = 8;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(3);
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".idea", ".vscode", "node_modules", "vendor", "venv", ".venv", "env", ".env", "__pycache__", ".pytest_cache", ".mypy_cache", "dist", "build", "target", "bin", "obj", "coverage", "htmlcov", "logs",
    };

    private static readonly Dictionary<string, string> LanguageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        [".py"] = "Python", [".js"] = "JavaScript", [".jsx"] = "JavaScript", [".ts"] = "TypeScript", [".tsx"] = "TypeScript",
        [".cs"] = "C#", [".java"] = "Java", [".go"] = "Go", [".rs"] = "Rust", [".cpp"] = "C++", [".cc"] = "C++", [".c"] = "C",
        [".h"] = "C/C++ header", [".hpp"] = "C++ header", [".html"] = "HTML", [".css"] = "CSS", [".sql"] = "SQL",
    };

    private static readonly HashSet<string> TextSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".py", ".js", ".jsx", ".ts", ".tsx", ".cs", ".java", ".go", ".rs", ".c", ".cc", ".cpp", ".h", ".hpp", ".json", ".toml", ".yaml", ".yml", ".xml", ".md", ".txt", ".html", ".css", ".sql", ".ini", ".cfg", ".csproj", ".props", ".targets", ".sln", ".slnx",
    };

    private static readonly HashSet<string> ManifestNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "requirements.txt", "pyproject.toml", "package.json", "cargo.toml", "go.mod", "pom.xml", "build.gradle", "build.gradle.kts", "composer.json", "gemfile", "directory.packages.props",
    };

    private static readonly HashSet<string> CiNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gitlab-ci.yml", ".gitlab-ci.yaml", "azure-pipelines.yml", "jenkinsfile",
    };

    private static readonly HashSet<string> EntrypointNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "main.py", "app.py", "manage.py", "server.py", "index.js", "main.js", "main.ts", "program.cs", "main.go", "main.rs",
    };

    private static readonly Regex TodoRegex = new("""\b(?:TODO|FIXME|HACK)\b""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PythonClassRegex = new("""^class\s+([A-Za-z_][A-Za-z0-9_]*)\s*[(:]""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PythonFunctionRegex = new("""^(?:async\s+)?def\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
    private static readonly Regex PythonImportRegex = new("""^(?:from\s+([A-Za-z_][A-Za-z0-9_.]*)\s+import|import\s+([A-Za-z_][A-Za-z0-9_.]*))""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));

    public static async Task<ProjectEvidence> ScanAsync(string rootPath, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        var deadline = started + ScanBudget;
        var root = new DirectoryInfo(rootPath);
        var evidence = new ProjectEvidence(root.FullName, root.Name.Length == 0 ? root.FullName : root.Name);
        var candidates = new List<CandidateFile>();
        var stack = new Stack<(DirectoryInfo Directory, int Depth)>();
        stack.Push((root, 0));
        var stopEnumeration = false;
        while (stack.Count != 0 && !stopEnumeration)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (evidence.Files >= MaxScanFiles || DateTime.UtcNow >= deadline)
            {
                evidence.Truncations.Add(evidence.Files >= MaxScanFiles ? "превышен лимит числа файлов" : "превышен лимит времени сканирования");
                break;
            }

            var (directory, depth) = stack.Pop();
            string[] entries;
            var overflow = false;
            try
            {
                var limited = new List<string>(MaxDirectoryEntries);
                using var enumerator = Directory.EnumerateFileSystemEntries(directory.FullName).GetEnumerator();
                while (enumerator.MoveNext())
                {
                    if (limited.Count >= MaxDirectoryEntries)
                    {
                        overflow = true;
                        break;
                    }

                    limited.Add(enumerator.Current);
                }

                entries = limited.ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                evidence.Errors++;
                continue;
            }

            if (overflow)
            {
                evidence.Truncations.Add("превышен лимит entries в одной директории");
            }

            var directories = new List<(DirectoryInfo Directory, int Depth)>();
            foreach (var entry in entries.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (evidence.Files >= MaxScanFiles || DateTime.UtcNow >= deadline)
                {
                    evidence.Truncations.Add(evidence.Files >= MaxScanFiles ? "превышен лимит числа файлов" : "превышен лимит времени сканирования");
                    stopEnumeration = true;
                    break;
                }

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    evidence.Errors++;
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    evidence.SkippedAliases++;
                    continue;
                }

                if (SensitivePathGuard.GetReason(entry) is not null)
                {
                    evidence.SkippedSensitive++;
                    continue;
                }

                var relative = Path.GetRelativePath(root.FullName, entry).Replace(Path.DirectorySeparatorChar, '/');
                var name = Path.GetFileName(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (IgnoredDirectories.Contains(name))
                    {
                        evidence.SkippedGenerated++;
                        continue;
                    }

                    evidence.Directories++;
                    if (depth == 0 && evidence.TopLevel.Count < 30)
                    {
                        evidence.TopLevel.Add(name + "/");
                    }

                    if (depth < MaxDepth)
                    {
                        directories.Add((new DirectoryInfo(entry), depth + 1));
                    }
                    else
                    {
                        evidence.Truncations.Add("превышена глубина сканирования");
                    }

                    continue;
                }

                FileInfo file;
                try
                {
                    file = new FileInfo(entry);
                    if (!file.Exists)
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    evidence.Errors++;
                    continue;
                }

                evidence.Files++;
                evidence.Bytes += file.Length;
                if (file.Length > 1024 * 1024)
                {
                    evidence.LargeFiles++;
                }

                var extension = file.Extension;
                if (LanguageNames.TryGetValue(extension, out var language))
                {
                    evidence.Languages[language] = evidence.Languages.GetValueOrDefault(language) + 1;
                }

                if (depth == 0 && evidence.TopLevel.Count < 30)
                {
                    evidence.TopLevel.Add(name);
                }

                var lowerParts = relative.Split('/').Select(part => part.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
                var lowerName = name.ToLowerInvariant();
                if (lowerName.StartsWith("test_", StringComparison.Ordinal) || lowerName.EndsWith("_test.py", StringComparison.Ordinal) || lowerName.EndsWith(".test.js", StringComparison.Ordinal) || lowerName.EndsWith(".spec.js", StringComparison.Ordinal) || lowerName == "tests.py" || lowerParts.Contains("tests") || lowerParts.Contains("test"))
                {
                    evidence.Tests++;
                }

                if (CiNames.Contains(lowerName) || (lowerParts.Contains(".github") && (extension.Equals(".yml", StringComparison.OrdinalIgnoreCase) || extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase))) || lowerParts.Contains(".gitlab"))
                {
                    evidence.CiFiles.Add(relative);
                }

                if (lowerName.StartsWith("readme", StringComparison.Ordinal) || lowerName.StartsWith("license", StringComparison.Ordinal) || lowerName.StartsWith("licence", StringComparison.Ordinal) || lowerName.StartsWith("changelog", StringComparison.Ordinal) || lowerName.StartsWith("contributing", StringComparison.Ordinal))
                {
                    evidence.DocumentationFiles.Add(relative);
                }

                if (EntrypointNames.Contains(lowerName))
                {
                    evidence.Entrypoints.Add(relative);
                }

                var manifest = ManifestNames.Contains(lowerName) || extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) || extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) || extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase);
                if (manifest)
                {
                    evidence.ManifestFiles.Add(relative);
                }

                var textual = TextSuffixes.Contains(extension) || manifest || lowerName.StartsWith("readme", StringComparison.Ordinal) || lowerName.StartsWith("license", StringComparison.Ordinal) || lowerName == "dockerfile";
                if (textual)
                {
                    candidates.Add(new CandidateFile(file.FullName, relative, lowerName, extension, manifest, file.Length));
                }
            }

            foreach (var item in directories.OrderByDescending(item => item.Directory.FullName, StringComparer.OrdinalIgnoreCase))
            {
                stack.Push(item);
            }
        }

        if (evidence.Files >= MaxScanFiles)
        {
            evidence.Truncations.Add("превышен лимит числа файлов");
        }

        await ReadBoundedEvidenceAsync(candidates, evidence, deadline, cancellationToken).ConfigureAwait(false);
        evidence.ScanMilliseconds = Math.Max(0, (DateTime.UtcNow - started).TotalMilliseconds);
        evidence.Truncations = evidence.Truncations.Distinct(StringComparer.Ordinal).ToList();
        return evidence;
    }

    private static async Task ReadBoundedEvidenceAsync(List<CandidateFile> candidates, ProjectEvidence evidence, DateTime deadline, CancellationToken cancellationToken)
    {
        var pythonStructuralFiles = 0;
        foreach (var candidate in candidates
            .OrderBy(candidate => candidate.Manifest ? 0 : candidate.Name is "dockerfile" || candidate.Name.StartsWith("readme", StringComparison.Ordinal) || candidate.Name.StartsWith("license", StringComparison.Ordinal) || EntrypointNames.Contains(candidate.Name) ? 1 : 2)
            .ThenBy(candidate => candidate.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= deadline)
            {
                evidence.Truncations.Add("превышен лимит времени сканирования");
                break;
            }

            var remaining = MaxTotalReadBytes - evidence.ReadBytes;
            if (remaining <= 0)
            {
                evidence.Truncations.Add("превышен лимит чтения содержимого");
                break;
            }

            var budget = Math.Min(MaxFileReadBytes, remaining);
            byte[] raw;
            try
            {
                await using var stream = new FileStream(candidate.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous);
                var buffer = new byte[budget + 1];
                var offset = 0;
                while (offset < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    offset += read;
                }

                raw = buffer.Take(offset).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                evidence.Errors++;
                continue;
            }

            var fileTruncated = raw.Length > budget;
            if (fileTruncated)
            {
                raw = raw.Take(budget).ToArray();
                evidence.TruncatedFiles++;
            }

            var text = DecodeBounded(raw);
            if (text is null)
            {
                continue;
            }

            evidence.ReadFiles++;
            evidence.ReadBytes += raw.Length;
            evidence.TodoCount += TodoRegex.Count(text);
            var secretFindings = PrivacyGateway.ScanDistinct(text);
            var secretCount = secretFindings.Sum(finding => finding.Count);
            if (secretCount != 0)
            {
                evidence.SecretFindings += secretCount;
                evidence.SecretFileCount++;
                if (evidence.SecretFiles.Count < 8)
                {
                    evidence.SecretFiles.Add(candidate.RelativePath);
                }
            }

            if (candidate.Manifest)
            {
                foreach (var dependency in ExtractDependencies(candidate.Name, candidate.Extension, text))
                {
                    if (!evidence.Dependencies.Contains(dependency, StringComparer.OrdinalIgnoreCase) && evidence.Dependencies.Count < 40)
                    {
                        evidence.Dependencies.Add(dependency);
                    }
                }
            }

            if (candidate.Extension.Equals(".py", StringComparison.OrdinalIgnoreCase) && pythonStructuralFiles < MaxPythonFiles)
            {
                pythonStructuralFiles++;
                evidence.PythonFiles++;
                ScanPythonStructure(text, evidence);
            }
        }
    }

    private static string? DecodeBounded(byte[] raw)
    {
        if (raw.Length == 0 || raw.Take(Math.Min(4096, raw.Length)).Contains((byte)0))
        {
            return null;
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                return Encoding.GetEncoding(1251).GetString(raw);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.UTF8.GetString(raw);
            }
        }
    }

    private static void ScanPythonStructure(string text, ProjectEvidence evidence)
    {
        foreach (var rawLine in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            if (rawLine.Length == 0 || char.IsWhiteSpace(rawLine[0]))
            {
                continue;
            }

            var classMatch = PythonClassRegex.Match(rawLine);
            if (classMatch.Success)
            {
                evidence.PythonClasses++;
                if (evidence.PythonClassNames.Count < 24 && !evidence.PythonClassNames.Contains(classMatch.Groups[1].Value, StringComparer.Ordinal))
                {
                    evidence.PythonClassNames.Add(classMatch.Groups[1].Value);
                }

                continue;
            }

            var functionMatch = PythonFunctionRegex.Match(rawLine);
            if (functionMatch.Success)
            {
                evidence.PythonFunctions++;
                if (evidence.PythonFunctionNames.Count < 32 && !evidence.PythonFunctionNames.Contains(functionMatch.Groups[1].Value, StringComparer.Ordinal))
                {
                    evidence.PythonFunctionNames.Add(functionMatch.Groups[1].Value);
                }

                continue;
            }

            var importMatch = PythonImportRegex.Match(rawLine);
            if (importMatch.Success)
            {
                var module = (importMatch.Groups[1].Success ? importMatch.Groups[1].Value : importMatch.Groups[2].Value).Split('.')[0];
                if (module.Length != 0)
                {
                    evidence.PythonImports[module] = evidence.PythonImports.GetValueOrDefault(module) + 1;
                }
            }
        }
    }

    internal static IReadOnlyList<string> ExtractDependencies(string name, string extension, string text)
    {
        try
        {
            if (name.Equals("requirements.txt", StringComparison.OrdinalIgnoreCase))
            {
                return RequirementDependencies(text);
            }

            if (name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
            {
                return PackageJsonDependencies(text);
            }

            if (name.Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase))
            {
                return TomlArrayDependencies(text, "dependencies");
            }

            if (name.Equals("cargo.toml", StringComparison.OrdinalIgnoreCase))
            {
                return TomlKeyDependencies(text, "dependencies");
            }

            if (name.Equals("go.mod", StringComparison.OrdinalIgnoreCase))
            {
                return GoDependencies(text);
            }

            return extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) || name.Equals("directory.packages.props", StringComparison.OrdinalIgnoreCase) ? MsBuildDependencies(text) : [];
        }
        catch (Exception ex) when (ex is JsonException or System.Xml.XmlException or InvalidOperationException)
        {
            return [];
        }
    }

    private static List<string> RequirementDependencies(string text)
    {
        var result = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0 || line.StartsWith('-') || line.StartsWith("git+", StringComparison.OrdinalIgnoreCase) || line.StartsWith("http:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = Regex.Split(line, """[<>=!~;\[]""", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))[0].Trim();
            if (Regex.IsMatch(name, """^[A-Za-z0-9_.-]{1,80}$""", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)) && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(name);
            }

            if (result.Count >= 30)
            {
                break;
            }
        }

        return result;
    }

    private static string[] PackageJsonDependencies(string text)
    {
        using var document = JsonDocument.Parse(text);
        var result = new List<string>();
        foreach (var key in new[] { "dependencies", "devDependencies" })
        {
            if (document.RootElement.TryGetProperty(key, out var dependencies) && dependencies.ValueKind == JsonValueKind.Object)
            {
                foreach (var dependency in dependencies.EnumerateObject())
                {
                    if (!result.Contains(dependency.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(dependency.Name);
                    }
                }
            }
        }

        return result.Take(30).ToArray();
    }

    private static string[] TomlArrayDependencies(string text, string key)
    {
        var result = new List<string>();
        var inArray = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.StartsWith('['))
            {
                inArray = false;
                continue;
            }

            if (line.StartsWith(key + " = [", StringComparison.Ordinal) || line.StartsWith(key + "=[", StringComparison.Ordinal))
            {
                inArray = true;
            }

            if (!inArray)
            {
                continue;
            }

            foreach (Match match in Regex.Matches(line, """[\"']([A-Za-z0-9_.-]{1,80})(?:[<>=!~;\[\s][^\"']*)?[\"']""", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            {
                var name = match.Groups[1].Value;
                if (!result.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(name);
                }
            }

            if (line.Contains(']'))
            {
                inArray = false;
            }

            if (result.Count >= 30)
            {
                break;
            }
        }

        return result.Take(30).ToArray();
    }

    private static string[] TomlKeyDependencies(string text, string section)
    {
        var result = new List<string>();
        var active = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                active = line.Equals("[" + section + "]", StringComparison.Ordinal);
                continue;
            }

            if (!active)
            {
                continue;
            }

            var match = Regex.Match(line, """^([A-Za-z0-9_-]{1,80})\s*=""", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            if (match.Success && !result.Contains(match.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(match.Groups[1].Value);
            }
        }

        return result.Take(30).ToArray();
    }

    private static string[] GoDependencies(string text)
    {
        var result = new List<string>();
        var inBlock = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("require (", StringComparison.Ordinal))
            {
                inBlock = true;
                continue;
            }

            if (inBlock && line == ")")
            {
                inBlock = false;
                continue;
            }

            if (!line.StartsWith("require ", StringComparison.Ordinal) && !inBlock)
            {
                continue;
            }

            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var token = line.StartsWith("require ", StringComparison.Ordinal) ? fields.Skip(1).FirstOrDefault() : fields.FirstOrDefault();
            if (token?.Contains('/', StringComparison.Ordinal) == true && !result.Contains(token, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(token);
            }
        }

        return result.Take(30).ToArray();
    }

    private static string[] MsBuildDependencies(string text)
    {
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 100000 };
        using var reader = System.Xml.XmlReader.Create(new StringReader(text), settings);
        var document = XDocument.Load(reader, LoadOptions.None);
        return document.Descendants().Where(element => element.Name.LocalName is "PackageReference" or "PackageVersion").Select(element => (string?)element.Attribute("Include") ?? (string?)element.Attribute("Update")).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).Cast<string>().ToArray();
    }

    public static string ReportContent(ProjectEvidence evidence, string dateText, string? synthesis = null, string synthesisStatus = "модель не вызывалась", bool evidencePromptTruncated = false)
    {
        string Safe(object? value, int limit = 240) => ExternalTextSanitizer.SanitizeSingleLine(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, limit);
        string Join(IEnumerable<string> values, int limit) => string.Join(", ", values.Take(limit).Select(value => Safe(value, 160)));
        var languages = evidence.Languages.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(8).Select(pair => $"{pair.Key}: {pair.Value}").ToArray();
        var lines = new List<string>
        {
            "Локальный анализ программного проекта",
            "Проект: " + Safe(evidence.Name),
            "Папка: " + Safe(evidence.RootPath, 500),
            "Дата: " + dateText,
            string.Empty,
            "Важно: статический bounded анализ без выполнения кода. Это не аудит безопасности, не доказательство корректности и не полный обзор всех файлов. Содержимое проекта не отправлялось внешним провайдерам.",
            string.Empty,
            "Детерминированный профиль",
            $"Учтено файлов: {evidence.Files}; директорий: {evidence.Directories}; суммарный размер: {FormatBytes(evidence.Bytes)}; время сканирования: {evidence.ScanMilliseconds:0.##} мс.",
            "Языки: " + (languages.Length == 0 ? "не определены" : string.Join(", ", languages)),
            "Верхний уровень: " + (evidence.TopLevel.Count == 0 ? "не определён" : Join(evidence.TopLevel, 20)),
            "Манифесты: " + (evidence.ManifestFiles.Count == 0 ? "не найдены" : Join(evidence.ManifestFiles, 12)),
            "Зависимости: " + (evidence.Dependencies.Count == 0 ? "не извлечены" : Join(evidence.Dependencies, 30)),
            "Точки входа: " + (evidence.Entrypoints.Count == 0 ? "не найдены" : Join(evidence.Entrypoints, 10)),
            $"Python structural summary: разобрано файлов {evidence.PythonFiles}, классов {evidence.PythonClasses}, функций {evidence.PythonFunctions}; это построчный bounded анализ, не полный AST.",
            "Python classes: " + (evidence.PythonClassNames.Count == 0 ? "нет" : Join(evidence.PythonClassNames, 16)),
            "Python functions: " + (evidence.PythonFunctionNames.Count == 0 ? "нет" : Join(evidence.PythonFunctionNames, 20)),
            "Частые Python imports: " + (evidence.PythonImports.Count == 0 ? "нет" : Join(evidence.PythonImports.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(12).Select(pair => pair.Key), 12)),
            string.Empty,
            "Детерминированные наблюдения",
        };
        foreach (var observation in Observations(evidence))
        {
            lines.Add("• " + observation);
        }

        lines.Add(string.Empty);
        lines.Add("Границы сканирования");
        lines.Add($"Пропущено generated/vendor директорий: {evidence.SkippedGenerated}; sensitive entries: {evidence.SkippedSensitive}; symlink/reparse aliases: {evidence.SkippedAliases}; ошибок доступа: {evidence.Errors}; per-file truncated reads: {evidence.TruncatedFiles}.");
        lines.Add("Ограничения: " + (evidence.Truncations.Count == 0 ? "лимиты не достигнуты" : string.Join(", ", evidence.Truncations.Select(value => Safe(value, 160)))));
        lines.Add("Evidence prompt для локальной модели: " + (evidencePromptTruncated ? "дополнительно усечён context-window budget" : "не потребовал дополнительного усечения") + ".");
        lines.Add(string.Empty);
        lines.Add("Интерпретация локальной модели");
        if (!string.IsNullOrWhiteSpace(synthesis))
        {
            lines.Add("Маршрут интерпретации: " + Safe(synthesisStatus, 160));
            lines.Add("Ниже AI-черновик интерпретации deterministic evidence, не проверенные факты:");
            lines.Add(synthesis.Trim());
        }
        else
        {
            lines.Add("Локальная модельная интерпретация не выполнена: " + Safe(synthesisStatus, 500) + ". Детерминированный профиль выше сохранён без отправки исходников в облако.");
        }
        if (evidence.SecretFiles.Count != 0)
        {
            lines.Add(string.Empty);
            lines.Add("Файлы с секретоподобными строками (без содержимого):");
            lines.AddRange(evidence.SecretFiles.Order(StringComparer.Ordinal).Select(value => "• " + Safe(value, 240)));
        }

        return string.Join('\n', lines).Trim() + '\n';
    }

    private static IEnumerable<string> Observations(ProjectEvidence evidence)
    {
        yield return evidence.Truncations.Count == 0
            ? "Базовые лимиты сканирования не достигнуты для учтённого дерева, но generated/vendor/sensitive/alias areas всё равно пропущены."
            : "Сканирование неполное: " + string.Join(", ", evidence.Truncations) + "; выводы ограничены учтённой частью проекта.";
        yield return evidence.Tests == 0
            ? "Тестоподобные файлы в bounded scan не обнаружены; это не доказывает их отсутствие вне пропущенных областей."
            : $"Обнаружено тестоподобных файлов: {evidence.Tests}; это структурный признак, не доказательство качества или прохождения тестов.";
        yield return evidence.CiFiles.Count == 0 ? "CI-конфигурация в bounded scan не обнаружена." : "Обнаружены CI-признаки: " + string.Join(", ", evidence.CiFiles.Take(5).Select(value => ExternalTextSanitizer.SanitizeSingleLine(value, 160))) + ".";
        yield return evidence.SecretFindings == 0
            ? "Секретоподобные строки в прочитанной bounded части не обнаружены; это не гарантия отсутствия секретов."
            : $"Обнаружено секретоподобных строк: {evidence.SecretFindings} в {evidence.SecretFileCount} файлах; содержимое не включено. Проверь локально и при подтверждении удали/ротируй секреты.";
        if (evidence.Languages.GetValueOrDefault("Python") > evidence.PythonFiles)
        {
            yield return $"Python structural parsing ограничен: разобрано {evidence.PythonFiles} из {evidence.Languages.GetValueOrDefault("Python")} Python-файлов в bounded scan; остальные учтены только как файлы/язык.";
        }

        if (evidence.TodoCount != 0)
        {
            yield return $"Маркеров TODO/FIXME/HACK в прочитанной части: {evidence.TodoCount}.";
        }

        if (evidence.DocumentationFiles.Count == 0)
        {
            yield return "README/license/changelog в bounded scan не обнаружены.";
        }

        if (evidence.LargeFiles != 0)
        {
            yield return $"Файлов больше 1 МиБ: {evidence.LargeFiles}; они могут быть generated/binary artifacts.";
        }

        if (evidence.TruncatedFiles != 0)
        {
            yield return $"Прочитано с per-file truncation: {evidence.TruncatedFiles} файлов; содержимое после bounded prefix не анализировалось.";
        }
    }

    private static string FormatBytes(long value)
    {
        var size = (double)value;
        foreach (var unit in new[] { "Б", "КБ", "МБ", "ГБ" })
        {
            if (size < 1024 || unit == "ГБ")
            {
                return unit == "Б" ? $"{value} Б" : $"{size:0.0} {unit}";
            }

            size /= 1024;
        }

        return value + " Б";
    }

    private sealed record CandidateFile(string FullPath, string RelativePath, string Name, string Extension, bool Manifest, long Length);
}

internal sealed class ProjectEvidence(string rootPath, string name)
{
    public string RootPath { get; } = rootPath;
    public string Name { get; } = name;
    public int Files { get; set; }
    public int Directories { get; set; }
    public long Bytes { get; set; }
    public Dictionary<string, int> Languages { get; } = new(StringComparer.Ordinal);
    public List<string> TopLevel { get; } = [];
    public List<string> ManifestFiles { get; } = [];
    public List<string> Dependencies { get; } = [];
    public int Tests { get; set; }
    public List<string> CiFiles { get; } = [];
    public List<string> DocumentationFiles { get; } = [];
    public List<string> Entrypoints { get; } = [];
    public int PythonFiles { get; set; }
    public int PythonClasses { get; set; }
    public int PythonFunctions { get; set; }
    public List<string> PythonClassNames { get; } = [];
    public List<string> PythonFunctionNames { get; } = [];
    public Dictionary<string, int> PythonImports { get; } = new(StringComparer.Ordinal);
    public int TodoCount { get; set; }
    public int SecretFindings { get; set; }
    public int SecretFileCount { get; set; }
    public List<string> SecretFiles { get; } = [];
    public int LargeFiles { get; set; }
    public int SkippedGenerated { get; set; }
    public int SkippedSensitive { get; set; }
    public int SkippedAliases { get; set; }
    public int Errors { get; set; }
    public List<string> Truncations { get; set; } = [];
    public int ReadBytes { get; set; }
    public int ReadFiles { get; set; }
    public int TruncatedFiles { get; set; }
    public double ScanMilliseconds { get; set; }
}
