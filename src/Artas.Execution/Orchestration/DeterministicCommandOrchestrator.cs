using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;

using Artas.Execution;

namespace Artas.Execution.Orchestration;

public sealed class DeterministicCommandOrchestrator(IToolDispatcher dispatcher, LiveControlModeState? liveControlModeState = null, LastCreatedArtifactState? lastCreatedArtifactState = null)
{
    private sealed record SearchSelection(string Scope, string? Root, bool Folders, string[] Hits, long Time);
    private volatile SearchSelection? selection;

    public static int SearchIndex(string input)
    {
        if (input.Length > 90) return 0;
        var words = AssistantDialogue.Normalize(input).ToLowerInvariant().TrimEnd('.', '!', '?').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || words[0] is not ("открой" or "откройте" or "покажи")) return 0;
        var ordinal = 0;
        foreach (var word in words.Skip(1))
        {
            if (word is "из" or "найденных" or "номер" or "мне" or "результат" or "списка" or "поиска" or "совпадение") continue;
            if (ordinal != 0) return 0;
            ordinal = word switch
            {
                "первый" or "первую" or "первое" => 1,
                "второй" or "вторую" or "второе" => 2,
                "третий" or "третью" or "третье" => 3,
                "четвёртый" or "четвертый" or "четвертую" or "четвёртую" => 4,
                "пятый" or "пятую" => 5, "шестой" or "шестую" => 6, "седьмой" or "седьмую" => 7,
                "восьмой" or "восьмую" => 8, "девятый" or "девятую" => 9, "десятый" or "десятую" => 10,
                _ when int.TryParse(word, out var n) && n is > 0 and <= 99 => n,
                _ => 0
            };
            if (ordinal == 0) return 0;
        }
        return ordinal;
    }

    public ToolDefinition? FindToolDefinition(string toolName) => dispatcher.FindDefinition(toolName);

    public async Task<CommandOrchestrationResult> ExecuteAsync(
        string input,
        TrustedRoot? trustedRoot,
        ToolApproval? approval,
        CancellationToken cancellationToken,
        int startIndex = 0)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return new CommandOrchestrationResult(CommandOrchestrationStatus.Failed, "Command is empty.", [], null);
        }

        IReadOnlyList<FastIntent>? intents = null;
        var scope = trustedRoot?.ArtifactScope ?? "";
        var number = SearchIndex(input);
        if (number > 0)
        {
            var last = selection;
            if (last is null || last.Scope != scope || last.Root != trustedRoot?.FullPath || Environment.TickCount64 - last.Time > 180_000)
                return new(CommandOrchestrationStatus.Blocked, "Сначала найдите файл или папку в этом чате. Например, «найди файл смета».", [], null);
            if (number > last.Hits.Length)
                return new(CommandOrchestrationStatus.Blocked, $"Результатов поиска — {last.Hits.Length}. Уточните номер.", [], null);
            intents = [new FastIntent(last.Folders ? "open_folder" : "open_file",
                new Dictionary<string, object?> { ["path"] = last.Hits[number-1] }, 1, "search-selection")];
        }
        if (IsOpenLastCreatedArtifactCommand(input) && lastCreatedArtifactState?.Find(scope, input) is { } recent)
        {
            intents = [new FastIntent(recent.IsFolder ? "open_folder" : "open_file",
                new Dictionary<string, object?> { ["path"] = recent.Path }, .9, "last-created-artifact")];
        }

        intents ??= DeterministicRouter.Match(input);
        // The Russian presentation shortcut supplies a default desktop alias. An IDE command
        // or a folder picked for this run supplies its own destination for that implicit alias.
        if (intents is not null && trustedRoot is not null && trustedRoot.ArtifactScope.Length > 0
            && !input.Contains("рабоч", StringComparison.OrdinalIgnoreCase) && !input.Contains("desktop", StringComparison.OrdinalIgnoreCase)
            && intents.Any(x => x.Tool == "compile_research_report"))
        {
            intents = intents.Select(x => x.Tool is "compile_research_report" or "open_file"
                && x.Arguments.TryGetValue("path", out var path) && path is string name
                && name.StartsWith("рабочий стол/", StringComparison.OrdinalIgnoreCase)
                    ? x with { Arguments = new Dictionary<string,object?>(x.Arguments) { ["path"] = name["рабочий стол/".Length..] } }
                    : x).ToArray();
        }

        var fallback = intents is null || intents.Count == 0;
        var controlsInput = intents?.Any(x => x.Tool is "operate_screen" or "click_cursor" or "drag_cursor"
            or "move_cursor" or "scroll_cursor" or "press_keys" or "type_text") == true;
        using var live = (fallback || controlsInput) && liveControlModeState?.IsEnabled == true
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, liveControlModeState.Acquire())
            : null;
        if (live is not null)
        {
            cancellationToken = live.Token;
            var goal = input.Trim();
            if (fallback && goal.Length is >= 3 and <= 400 && !goal.Any(char.IsControl))
            {
                intents = [new FastIntent("operate_screen", new Dictionary<string, object?> { ["goal"] = goal, ["max_steps"] = 10 }, .88, "live-control-mode")];
            }
        }

        if (intents is null || intents.Count == 0)
        {
            return new CommandOrchestrationResult(CommandOrchestrationStatus.NotDeterministic, "No safe deterministic route exists for this request yet; model orchestration is not migrated.", [], null);
        }

        if (startIndex < 0 || startIndex >= intents.Count)
        {
            return new CommandOrchestrationResult(CommandOrchestrationStatus.Failed, "Confirmation continuation is outside the deterministic command sequence.", [], null);
        }

        var steps = new List<CommandStepResult>(intents.Count - startIndex);
        for (var index = startIndex; index < intents.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new CommandOrchestrationResult(CommandOrchestrationStatus.Cancelled, "Детерминированный маршрут остановлен на безопасной границе перед шагом " + (index + 1) + "; этот шаг не запускался.", steps, null);
            }

            var intent = intents[index];
            if (intent.Tool == "append_file"
                && intent.Arguments.TryGetValue("path", out var artifactMarker)
                && string.Equals(artifactMarker?.ToString(), "$last-created-artifact", StringComparison.Ordinal)
                && lastCreatedArtifactState?.Find(scope,"открой последний файл") is { IsFolder: false } createdFileArtifact)
            {
                intent = intent with { Arguments = new Dictionary<string, object?>(intent.Arguments) { ["path"] = createdFileArtifact.Path } };
            }

            if (intent.Tool == "open_file"
                && index > 0
                && intents[index - 1].Tool == "compile_research_report"
                && steps.Count != 0
                && steps[^1].Result.OutputPaths is { Count: > 0 } generatedOutput
                && intents[index - 1].Arguments.TryGetValue("path", out var requestedReportPath)
                && intent.Arguments.TryGetValue("path", out var openPath)
                && string.Equals(openPath?.ToString(), requestedReportPath?.ToString(), StringComparison.Ordinal))
            {
                intent = intent with { Arguments = new Dictionary<string, object?>(intent.Arguments) { ["path"] = generatedOutput[0] } };
            }

            if (intent.Tool is "search_files" or "search_folders") selection = null;
            var stepApproval = index == startIndex ? approval : null;
            var result = await dispatcher.ExecuteAsync(new ToolExecutionRequest(intent, trustedRoot, stepApproval), cancellationToken).ConfigureAwait(false);
            steps.Add(new CommandStepResult(intent, result));
            if (result.Status == ToolExecutionStatus.Success)
            {
                if (intent.Tool is "search_files" or "search_folders" && result.OutputPaths is { Count: > 0 } hits)
                    selection = new(scope, trustedRoot?.FullPath, intent.Tool == "search_folders", hits.Take(30).ToArray(), Environment.TickCount64);
                RememberCreatedArtifact(intent, result, scope);
            }
            if (result.Status != ToolExecutionStatus.Success)
            {
                return new CommandOrchestrationResult(MapStatus(result.Status), BuildMessage(steps), steps, result.Status == ToolExecutionStatus.RequiresConfirmation ? result : null, result.Status == ToolExecutionStatus.RequiresConfirmation ? index : null);
            }
        }

        return new CommandOrchestrationResult(CommandOrchestrationStatus.Completed, BuildMessage(steps), steps, null);


    }

    private void RememberCreatedArtifact(FastIntent intent, ToolExecutionResult result, string scope)
    {
        if (lastCreatedArtifactState is null)
        {
            return;
        }

        var key = intent.Tool switch
        {
            "create_file" or "compile_research_report" or "take_screenshot" => "path",
            "create_folder" => "path",
            "create_archive" => "destination",
            _ => null,
        };
        if (key is not null)
        {
            var path = result.OutputPaths is { Count: > 0 } outputPaths ? outputPaths[0] : null
                ?? (intent.Arguments.TryGetValue(key, out var rawPath) ? rawPath as string : null);
            if (path is not null)
            {
                lastCreatedArtifactState.Remember(path, intent.Tool is "create_folder", scope);
            }
        }
    }

    public string? RecentName(string scope) => Path.GetFileName(lastCreatedArtifactState?.Find(scope)?.Path);
    public bool CanOpenRecent(string input, string scope) =>
        SearchIndex(input) > 0 || IsOpenLastCreatedArtifactCommand(input) && lastCreatedArtifactState?.Find(scope, input) is not null;

    public static bool IsOpenLastCreatedArtifactCommand(string input) =>
        input.Trim().Trim('.', '!').Equals("открой её", StringComparison.OrdinalIgnoreCase)
        || input.Trim().Trim('.', '!').Equals("открой его", StringComparison.OrdinalIgnoreCase)
        || input.Trim().Trim('.', '!').Equals("открой этот файл", StringComparison.OrdinalIgnoreCase)
        || input.Trim().Trim('.', '!').Equals("открой эту папку", StringComparison.OrdinalIgnoreCase)
        || input.Trim().Trim('.', '!').Equals("открой последнюю презентацию", StringComparison.OrdinalIgnoreCase)
        || input.Trim().Trim('.', '!').Equals("открой последний документ", StringComparison.OrdinalIgnoreCase)
        || input.Trim().Trim('.', '!').Equals("открой последний файл", StringComparison.OrdinalIgnoreCase);

    private static CommandOrchestrationStatus MapStatus(ToolExecutionStatus status) => status switch
    {
        ToolExecutionStatus.RequiresConfirmation => CommandOrchestrationStatus.ConfirmationRequired,
        ToolExecutionStatus.Blocked => CommandOrchestrationStatus.Blocked,
        ToolExecutionStatus.Cancelled => CommandOrchestrationStatus.Cancelled,
        ToolExecutionStatus.Failed => CommandOrchestrationStatus.Failed,
        ToolExecutionStatus.Skipped => CommandOrchestrationStatus.Failed,
        _ => CommandOrchestrationStatus.Completed,
    };

    private static string BuildMessage(List<CommandStepResult> steps)
    {
        var succeeded = steps.Count(x => x.Result.Status == ToolExecutionStatus.Success);
        var last = steps[^1].Result;
        return $"Шаги {succeeded}/{steps.Count} · {last.Message}";
    }
}
