using System.Security.Cryptography;
using System.Text;
using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ClickElementToolAction(IWindowController windowController, IInputController inputController, IWindowElementInspector elementInspector, IWindowElementActionGateway actionGateway, IForegroundWindowTracker? foregroundTracker = null) : WindowInputToolActionBase(windowController, inputController, foregroundTracker)
{
    private const int MaxElementNameChars = 120;
    private static readonly string[] HighRiskClickWords =
    [
        "удалить", "стереть", "оплатить", "купить", "перевести", "отправить деньги",
        "подтвердить платеж", "подтвердить оплату", "delete", "erase", "pay", "purchase",
        "transfer", "send money", "confirm payment", "format", "erase all",
    ];

    public override ToolDefinition Definition { get; } = new("click_element", "Activate a freshly re-resolved semantic accessibility element after exact confirmation, preferring an unambiguous semantic action over pointer injection.", ToolRiskLevel.Destructive, false, false, true);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var validation = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (validation.Error is not null)
        {
            return ToolValidationResult.Blocked(validation.Error);
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser && !validation.Dangerous)
        {
            return ToolValidationResult.Allowed(validation.Target);
        }

        return ToolValidationResult.RequiresConfirmation(Explanation(validation), validation.Target!, validation.Fingerprint!, ConfirmationFacts(validation));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var initial = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (initial.Error is not null)
        {
            return ToolExecutionResult.Blocked(initial.Error);
        }

        var needsApproval = request.Origin == ToolExecutionOrigin.AutonomousPlan || initial.Dangerous;
        if (needsApproval && (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, initial.Fingerprint, StringComparison.Ordinal)))
        {
            return ToolExecutionResult.ConfirmationRequired(Explanation(initial), initial.Target!, initial.Fingerprint!, ConfirmationFacts(initial));
        }

        var fresh = initial;
        if (needsApproval)
        {
            fresh = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
            if (fresh.Error is not null)
            {
                return ToolExecutionResult.Blocked(fresh.Error + " Клик не выполнялся.");
            }

            if (!string.Equals(fresh.Fingerprint, initial.Fingerprint, StringComparison.Ordinal))
            {
                return ToolExecutionResult.ConfirmationRequired(
                    "Целевой элемент изменился после подтверждения; старое разрешение не использовано. " + Explanation(fresh),
                    fresh.Target!,
                    fresh.Fingerprint!,
                    ConfirmationFacts(fresh));
            }
        }

        var usesSemanticAction = fresh.SemanticAction is not null;
        if (!usesSemanticAction && !InputController.IsInputInjectionAvailable)
        {
            return ToolExecutionResult.Blocked("Нативная инъекция ввода недоступна, а однозначное accessibility action у элемента нет.");
        }

        if (!usesSemanticAction)
        {
            var activationError = await ActivateForInputAsync(fresh.Window!, cancellationToken).ConfigureAwait(false);
            if (activationError is not null)
            {
                return ToolExecutionResult.Blocked(activationError + " Клик не выполнялся.");
            }
        }

        try
        {
            if (fresh.SemanticAction is not null)
            {
                var invocation = await actionGateway.InvokeActionAsync(fresh.Element!.Reference, fresh.SemanticAction, cancellationToken).ConfigureAwait(false);
                if (invocation != AccessibilityActionInvocationStatus.Invoked)
                {
                    return ToolExecutionResult.Failed(
                        $"semantic action «{fresh.SemanticAction.Name}» не подтвердил активацию элемента.",
                        "Координатный fallback после неопределённой semantic-попытки не используется, потому что состояние приложения могло уже измениться.");
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                var semanticEvidence = needsApproval
                    ? await CollectPostClickEvidenceAsync(fresh, cancellationToken).ConfigureAwait(false)
                    : "пропущена в быстром direct-режиме";
                return ToolExecutionResult.Success(
                    $"semantic action «{fresh.SemanticAction.Name}» для элемента «{fresh.ElementName}» в окне «{fresh.Window!.Title}» принят.",
                    $"Это подтверждает только принятие accessibility action; указатель не использовался. semantic-инспекция после активации: {semanticEvidence}. Семантический эффект приложения не считается доказанным.");
            }

            if (!await TargetStillFocusedAsync(fresh.Window!, cancellationToken).ConfigureAwait(false))
            {
                return ToolExecutionResult.Blocked("Целевое окно потеряло фокус перед кликом — ввод отменён.");
            }

            await InputController.ClickAsync(new CursorAction(fresh.CenterX, fresh.CenterY, fresh.Button, false), cancellationToken).ConfigureAwait(false);
            var position = await InputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
            var positionVerified = Math.Abs(position.X - fresh.CenterX) <= 2 && Math.Abs(position.Y - fresh.CenterY) <= 2;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            var evidence = needsApproval
                ? await CollectPostClickEvidenceAsync(fresh, cancellationToken).ConfigureAwait(false)
                : "пропущена в быстром direct-режиме";
            var pointerEvidence = positionVerified
                ? "позиция указателя после инъекции проверена"
                : $"финальная позиция указателя {position.X},{position.Y}; перемещение могло конкурировать с инъекцией";
            return ToolExecutionResult.Success(
                $"Кликнул элемент «{fresh.ElementName}» в окне «{fresh.Window!.Title}».",
                $"Это подтверждает только ввод указателя: {pointerEvidence}. semantic-инспекция после клика: {evidence}. Семантический эффект приложения не считается доказанным.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось выполнить клик по элементу.", ex.Message);
        }
    }

    private static ToolConfirmationFacts ConfirmationFacts(ClickValidation validation)
    {
        var semantic = validation.SemanticAction is not null;
        return new ToolConfirmationFacts(
            validation.Target,
            null,
            null,
            null,
            null,
            null,
            semantic
                ? "Будет вызвано точное accessibility action без инъекции указателя; семантический эффект приложения заранее не гарантирован."
                : "В точный элемент будет введён реальный клик указателя; он может активировать команды или изменить состояние приложения.",
            "Отмена не вызывает accessibility action и не вводит клик.",
            InputInjection: !semantic);
    }

    private async Task<string> CollectPostClickEvidenceAsync(ClickValidation validation, CancellationToken cancellationToken)
    {
        try
        {
            var geometry = await WindowController.GetWindowGeometryAsync(validation.Window!.Id, cancellationToken).ConfigureAwait(false);
            var inspection = await elementInspector.InspectWindowAsync(validation.Window!, geometry, cancellationToken).ConfigureAwait(false);
            if (inspection.Status != WindowElementInspectionStatus.Success)
            {
                return "повторное чтение дерева недоступно";
            }

            if (inspection.ScanTruncated)
            {
                return "повторное дерево усечено, проверка неполная";
            }

            var matches = FindBestMatches(inspection.Elements, validation.ElementName);
            if (matches.Count == 0)
            {
                return "одноимённый элемент больше не найден — состояние интерфейса изменилось, но целевой результат не доказан";
            }

            if (matches.Count > 1)
            {
                return "одноимённый элемент больше не уникален";
            }

            var post = matches[0];
            var pre = validation.Element!;
            var changes = new List<string>();
            if (!string.Equals(post.Role, pre.Role, StringComparison.Ordinal))
            {
                changes.Add($"тип {pre.Role}→{post.Role}");
            }

            if (post.Enabled != pre.Enabled)
            {
                changes.Add(post.Enabled ? "стал включён" : "стал отключён");
            }

            if (post.Offscreen != pre.Offscreen)
            {
                changes.Add(post.Offscreen ? "ушёл вне видимой области" : "стал видимым");
            }

            if (post.X != pre.X || post.Y != pre.Y || post.Width != pre.Width || post.Height != pre.Height)
            {
                changes.Add("изменилась геометрия");
            }

            if (!string.Equals(post.Reference.BusName, pre.Reference.BusName, StringComparison.Ordinal) || !string.Equals(post.Reference.Path, pre.Reference.Path, StringComparison.Ordinal))
            {
                changes.Add("accessibility-объект был пересоздан");
            }

            return changes.Count == 0
                ? "видимое состояние одноимённого элемента не изменилось"
                : string.Join(", ", changes) + " (эффект есть, целевое состояние не доказано)";
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return "повторная проверка недоступна";
        }
    }

    private async Task<ClickValidation> ValidateCoreAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadArguments(request, out var elementName, out var windowTitle, out var button, out var argumentError))
        {
            return ClickValidation.Failure(argumentError!);
        }

        var (window, windowError) = await ResolveWindowAsync(request, cancellationToken, requireInputBackend: false).ConfigureAwait(false);
        if (window is null)
        {
            return ClickValidation.Failure(windowError!);
        }

        WindowGeometry? geometry;
        try
        {
            geometry = await WindowController.GetWindowGeometryAsync(window.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ClickValidation.Failure(ex.Message);
        }

        if (geometry is null)
        {
            return ClickValidation.Failure("Не удалось подтвердить геометрию целевого окна.");
        }

        var inspection = await elementInspector.InspectWindowAsync(window, geometry, cancellationToken).ConfigureAwait(false);
        if (inspection.Status == WindowElementInspectionStatus.Unavailable)
        {
            return ClickValidation.Failure("Семантическая инспекция интерфейса недоступна в текущей системе — клик не выполнялся.");
        }

        if (inspection.Status == WindowElementInspectionStatus.NoMatchingAccessibleWindow)
        {
            return ClickValidation.Failure($"Не удалось сопоставить окно «{window.Title}» с деревом доступности — координатный fallback не используется.");
        }

        if (inspection.ScanTruncated && request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            return ClickValidation.Failure("Дерево интерфейса усечено по безопасному лимиту; уникальность элемента не доказана — автономный клик не выполнялся.");
        }

        var matches = FindBestMatches(inspection.Elements, elementName);
        if (matches.Count == 0)
        {
            return ClickValidation.Failure($"Не нашёл доступный элемент «{elementName}» в дереве окна.");
        }

        if (matches.Count > 1)
        {
            var candidates = string.Join(", ", matches.Take(5).Select(match => $"{match.Name} ({match.Role})").Distinct(StringComparer.Ordinal));
            return ClickValidation.Failure($"Элемент «{elementName}» не однозначен в окне; кандидаты: {candidates}.");
        }

        var element = matches[0];
        var stateError = ElementStateError(element);
        if (stateError is not null)
        {
            return ClickValidation.Failure(stateError + " — клик не выполнялся.");
        }

        if (!TryGetCenterInWindow(element, geometry, out var centerX, out var centerY))
        {
            return ClickValidation.Failure($"Центр элемента «{elementName}» находится вне целевого окна — клик отменён.");
        }

        AccessibilityActionInfo? semanticAction = null;
        if (button == CursorButton.Left)
        {
            var actionResolution = await actionGateway.ResolveDefaultActionAsync(element.Reference, cancellationToken).ConfigureAwait(false);
            if (actionResolution.Status == AccessibilityActionResolutionStatus.Ready && actionResolution.Action is not null)
            {
                semanticAction = actionResolution.Action;
            }
        }

        var canonicalName = NormalizeName(elementName);
        var fingerprintText = string.Join('|',
            "click_element",
            window.Id,
            window.Title,
            canonicalName,
            element.Role,
            element.Reference.BusName,
            element.Reference.Path,
            element.Enabled ? "enabled" : "disabled",
            element.Offscreen ? "offscreen" : "visible",
            element.X,
            element.Y,
            element.Width,
            element.Height,
            button.ToString().ToLowerInvariant(),
            semanticAction is null ? "pointer" : $"atspi-action:{semanticAction.Index}:{semanticAction.Name}");
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintText)));
        var dangerous = HighRiskClickWords.Any(word => canonicalName.Contains(word, StringComparison.OrdinalIgnoreCase));
        var method = semanticAction is null
            ? "указатель"
            : $"semantic action {ExternalTextSanitizer.SanitizeSingleLine(semanticAction.Name, 40)}";
        var target = $"{ExternalTextSanitizer.SanitizeSingleLine(window.Title, 120)} → {ExternalTextSanitizer.SanitizeSingleLine(element.Name, 120)}; {element.Role}; центр {centerX},{centerY}; {button.ToString().ToLowerInvariant()}; способ: {method}";
        return new ClickValidation(window, element, element.Name, button, centerX, centerY, target, fingerprint, dangerous, semanticAction, null);
    }

    private static List<WindowElementInfo> FindBestMatches(IReadOnlyList<WindowElementInfo> elements, string elementName)
    {
        var canonical = NormalizeName(elementName);
        var exact = elements.Where(element => string.Equals(NormalizeName(element.Name), canonical, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count != 0)
        {
            var actionableExact = exact.Where(element => IsActionableRole(element.Role)).ToList();
            return actionableExact.Count == 0 ? exact : actionableExact;
        }

        var partial = elements
            .Where(element => NormalizeName(element.Name).Contains(canonical, StringComparison.OrdinalIgnoreCase))
            .OrderBy(element => NormalizeName(element.Name).Length)
            .ToList();
        var actionablePartial = partial.Where(element => IsActionableRole(element.Role)).ToList();
        return actionablePartial.Count == 0 ? partial : actionablePartial;
    }

    private static bool IsActionableRole(string role) =>
        role.Contains("button", StringComparison.OrdinalIgnoreCase)
        || role.Contains("hyperlink", StringComparison.OrdinalIgnoreCase)
        || role.Contains("menuitem", StringComparison.OrdinalIgnoreCase)
        || role.Contains("listitem", StringComparison.OrdinalIgnoreCase)
        || role.Contains("tabitem", StringComparison.OrdinalIgnoreCase)
        || role.Contains("treeitem", StringComparison.OrdinalIgnoreCase)
        || role.Contains("edit", StringComparison.OrdinalIgnoreCase)
        || role.Contains("combobox", StringComparison.OrdinalIgnoreCase)
        || role.Contains("checkbox", StringComparison.OrdinalIgnoreCase)
        || role.Contains("radiobutton", StringComparison.OrdinalIgnoreCase);

    private static string? ElementStateError(WindowElementInfo element)
    {
        if (element.Name.Length == 0)
        {
            return "у элемента нет видимого имени";
        }

        if (!element.StateKnown)
        {
            return $"не удалось проверить состояние элемента «{element.Name}»";
        }

        if (!element.Enabled)
        {
            return $"элемент «{element.Name}» отключён";
        }

        if (element.Offscreen)
        {
            return $"элемент «{element.Name}» находится вне видимой области";
        }

        return !element.GeometryKnown || element.Width < 2 || element.Height < 2
            ? $"элемент «{element.Name}» не имеет безопасной видимой геометрии"
            : null;
    }

    private static bool TryGetCenterInWindow(WindowElementInfo element, WindowGeometry window, out int centerX, out int centerY)
    {
        centerX = (int)Math.Round(element.X + element.Width / 2.0);
        centerY = (int)Math.Round(element.Y + element.Height / 2.0);
        return window.X - 2 <= centerX
            && centerX <= window.X + window.Width + 2
            && window.Y - 2 <= centerY
            && centerY <= window.Y + window.Height + 2;
    }

    private static string NormalizeName(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Explanation(ClickValidation validation)
    {
        var consequence = validation.Dangerous
            ? "Имя элемента относится к потенциально необратимым действиям; клик может запустить удаление, оплату или передачу данных."
            : "Клик активирует реальный элемент интерфейса и может изменить состояние приложения.";
        return $"{consequence} Подтверждение привязано к точному окну, accessibility-объекту, имени, типу, состоянию, кнопке и способу активации.";
    }

    private static bool TryReadArguments(ToolExecutionRequest request, out string elementName, out string windowTitle, out CursorButton button, out string? error)
    {
        elementName = string.Empty;
        windowTitle = string.Empty;
        button = CursorButton.Left;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("element_name", out var rawElement) || rawElement?.ToString() is not { } suppliedElement)
        {
            error = "Требуется имя элемента интерфейса.";
            return false;
        }

        elementName = NormalizeName(suppliedElement);
        if (elementName.Length == 0 || elementName.Length > MaxElementNameChars || elementName.Any(char.IsControl))
        {
            error = "Некорректное имя элемента интерфейса.";
            return false;
        }

        if (request.Intent.Arguments.TryGetValue("window_title", out var rawWindow) && rawWindow?.ToString() is { } suppliedWindow)
        {
            windowTitle = suppliedWindow.Trim();
        }
        var buttonText = (request.Intent.Arguments.TryGetValue("button", out var rawButton) ? rawButton?.ToString() ?? "left" : "left").Trim().ToLowerInvariant();
        CursorButton? parsedButton = buttonText switch
        {
            "left" => CursorButton.Left,
            "right" => CursorButton.Right,
            _ => null,
        };
        if (parsedButton is null)
        {
            error = "Поддерживаются только левый и правый клик.";
            return false;
        }

        button = parsedButton.Value;
        return true;
    }

    private sealed record ClickValidation(
        WindowInfo? Window,
        WindowElementInfo? Element,
        string ElementName,
        CursorButton Button,
        int CenterX,
        int CenterY,
        string? Target,
        string? Fingerprint,
        bool Dangerous,
        AccessibilityActionInfo? SemanticAction,
        string? Error)
    {
        public static ClickValidation Failure(string error) => new(null, null, string.Empty, CursorButton.Left, 0, 0, null, null, false, null, error);
    }
}
