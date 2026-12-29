using System.Collections.ObjectModel;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public partial class MainWindowViewModel
{
    private const int MaxQueuedCommands = 10;
    private readonly List<QueuedCommandRequest> _queuedCommandRequests = [];
    private bool _restoredQueueRequiresResume;
    private bool _queuePersistenceDegraded;

    [ObservableProperty]
    private bool _isRestoredQueueAwaitingResume;

    public ObservableCollection<QueuedCommandItemViewModel> QueuedCommands { get; } = [];

    public bool HasQueuedCommands => QueuedCommands.Count != 0;

    public string QueuedCommandsSummary
    {
        get
        {
            var count = QueuedCommands.Count;
            if (count == 0)
            {
                return string.Empty;
            }

            var noun = count == 1 ? "команда" : count is 2 or 3 or 4 ? "команды" : "команд";
            var verb = count == 1 ? "ожидает" : "ожидают";
            var persistence = _commandQueueStore is null
                ? "только этот запуск"
                : _queuePersistenceDegraded
                    ? "локальное сохранение недоступно"
                    : _restoredQueueRequiresResume
                        ? "восстановлена · ждёт продолжения"
                        : "сохраняется локально";
            return count + " " + noun + " " + verb + " · строго в порядке постановки · максимум " + MaxQueuedCommands + " · " + persistence;
        }
    }

    private bool IsCommandExecutionBlocked => IsBusy || IsConfirmationRequired || IsAutonomousPaused || _restoredQueueRequiresResume;

    private void EnqueueCommand(string command)
    {
        if (_queuedCommandRequests.Count >= MaxQueuedCommands)
        {
            StatusText = "Очередь команд заполнена: максимум " + MaxQueuedCommands + ". Дождитесь завершения текущей работы или уберите лишнюю команду из очереди.";
            AppendTranscript(StatusText);
            return;
        }

        var capturedTrustedRootPath = CommandRoot.Trim();
        if (capturedTrustedRootPath.Length != 0)
        {
            var trustedRootIsUsable = true;
            try
            {
                capturedTrustedRootPath = TrustedRoot.Create(capturedTrustedRootPath).FullPath;
            }
            catch (ArtasException)
            {
                trustedRootIsUsable = false;
            }

            if (!trustedRootIsUsable && CommandMayNeedTrustedRoot(command))
            {
                if (!TryCreateTrustedRoot(out var capturedRoot, capturedTrustedRootPath))
                {
                    StatusText += " Команда не добавлена в очередь.";
                    AppendTranscript("Команда не добавлена в очередь: доверенная папка недоступна.");
                    return;
                }

                capturedTrustedRootPath = capturedRoot!.FullPath;
            }
        }

        var request = new QueuedCommandRequest(Guid.NewGuid(), command, capturedTrustedRootPath, DateTimeOffset.UtcNow);
        _queuedCommandRequests.Add(request);
        if (!TryPersistCommandQueue(out var persistError))
        {
            _queuedCommandRequests.Remove(request);
            RefreshQueuedCommandItems();
            StatusText = "Команда не добавлена в очередь: " + persistError;
            AppendTranscript(StatusText);
            return;
        }

        RefreshQueuedCommandItems();
        DraftCommand = string.Empty;
        var position = _queuedCommandRequests.Count;
        var persistence = _commandQueueStore is null
            ? "Очередь хранится только в текущем запуске Artas."
            : "Очередь сохраняется локально в данных Artas; после перезапуска она не начнётся автоматически.";
        StatusText = "Команда добавлена в очередь: позиция " + position + ". Она начнётся только после завершения текущей работы, паузы или ожидающего подтверждения. Доверенная папка сохранена на момент постановки. " + persistence;
        AppendTranscript("Очередь +" + position + ": " + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(command), 180));
    }

    private bool CommandMayNeedTrustedRoot(string command) =>
        DeterministicRouter.Match(command) is { Count: > 0 }
        || (_autonomousOrchestrator is not null && ObjectiveShape.IsComplexObjective(command));

    private void CancelQueuedCommand(Guid id)
    {
        var index = _queuedCommandRequests.FindIndex(item => item.Id == id);
        if (index < 0)
        {
            return;
        }

        var request = _queuedCommandRequests[index];
        var command = request.Command;
        _queuedCommandRequests.RemoveAt(index);
        if (!TryPersistCommandQueue(out var persistError))
        {
            _queuedCommandRequests.Insert(Math.Min(index, _queuedCommandRequests.Count), request);
            RefreshQueuedCommandItems();
            StatusText = "Отмена команды не применена: " + persistError + " Это защищает от скрытого повторного появления разных состояний очереди после перезапуска.";
            AppendTranscript(StatusText);
            return;
        }

        if (_queuedCommandRequests.Count == 0)
        {
            _restoredQueueRequiresResume = false;
            IsRestoredQueueAwaitingResume = false;
        }

        RefreshQueuedCommandItems();
        StatusText = "Команда из очереди отменена; она не начинала выполняться.";
        AppendTranscript("Очередь: команда отменена до начала выполнения — " + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(command), 180));
    }

    private void PumpCommandQueue()
    {
        if (IsCommandExecutionBlocked || _queuedCommandRequests.Count == 0)
        {
            return;
        }

        var next = _queuedCommandRequests[0];
        _queuedCommandRequests.RemoveAt(0);
        if (!TryPersistCommandQueue(out var persistError))
        {
            _queuedCommandRequests.Insert(0, next);
            RefreshQueuedCommandItems();
            StatusText = "Следующая команда не запущена: " + persistError + " Это предотвращает повторное выполнение после перезапуска.";
            AppendTranscript(StatusText);
            return;
        }

        if (_queuedCommandRequests.Count == 0)
        {
            _restoredQueueRequiresResume = false;
            IsRestoredQueueAwaitingResume = false;
        }

        RefreshQueuedCommandItems();
        _ = RunQueuedCommandAsync(next);
    }

    private async Task RunQueuedCommandAsync(QueuedCommandRequest request)
    {
        try
        {
            await RunAsync(request.Command, null, 0, null, trustedRootPathOverride: request.TrustedRootPath, fromQueue: true).ConfigureAwait(true);
        }
        catch (Exception error)
        {
            StatusText = "Команда из очереди завершилась внутренней ошибкой: " + ExternalTextSanitizer.SanitizeSingleLine(error.Message, 180);
            CompleteCompanionActivity(CompanionActivityKind.Error, StatusText);
            AppendTranscript(StatusText);
        }
        finally
        {
            PumpCommandQueue();
        }
    }

    [RelayCommand]
    private void ResumeRestoredQueue()
    {
        if (!_restoredQueueRequiresResume)
        {
            return;
        }

        _restoredQueueRequiresResume = false;
        IsRestoredQueueAwaitingResume = false;
        OnPropertyChanged(nameof(QueuedCommandsSummary));
        StatusText = "Восстановленная очередь продолжена пользователем. Команды выполняются строго по одной; опасные действия по-прежнему требуют точных подтверждений.";
        AppendTranscript(StatusText);
        PumpCommandQueue();
    }

    private void RestorePersistedCommandQueue()
    {
        if (_commandQueueStore is null)
        {
            return;
        }

        IReadOnlyList<Artas.Core.Tasks.PersistedQueuedCommand> restored;
        string? loadError;
        try
        {
            restored = _commandQueueStore.Load(out loadError);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            restored = [];
            loadError = "Не удалось проверить сохранённую очередь команд.";
        }

        if (loadError is not null)
        {
            _queuePersistenceDegraded = true;
            StatusText = loadError;
            AppendTranscript(StatusText);
            CompleteCompanionActivity(CompanionActivityKind.Warning, StatusText);
            return;
        }

        if (restored.Count == 0)
        {
            return;
        }

        foreach (var command in restored)
        {
            _queuedCommandRequests.Add(new QueuedCommandRequest(command.Id, command.Command, command.TrustedRootPath, command.EnqueuedAtUtc));
        }

        _restoredQueueRequiresResume = true;
        IsRestoredQueueAwaitingResume = true;
        RefreshQueuedCommandItems();
        var firstPreview = ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(restored[0].Command), 160);
        var noun = restored.Count == 1 ? "команда ожидает" : restored.Count is 2 or 3 or 4 ? "команды ожидают" : "команд ожидают";
        StatusText = "Восстановлена локально сохранённая очередь команд после перезапуска: " + restored.Count + " " + noun + ". Ничего не выполнено автоматически. Нажмите «Продолжить» в блоке очереди, чтобы запустить строгий FIFO, или отмените ненужные команды. Первая: " + firstPreview;
        AppendTranscript(StatusText);
        CompleteCompanionActivity(CompanionActivityKind.Paused, "Очередь восстановлена после перезапуска и ждёт явного продолжения; автозапуска нет.");
    }

    private bool TryPersistCommandQueue(out string? errorMessage)
    {
        errorMessage = null;
        if (_commandQueueStore is null)
        {
            return true;
        }

        var snapshot = _queuedCommandRequests
            .Select(request => new Artas.Core.Tasks.PersistedQueuedCommand(request.Id, request.Command, request.TrustedRootPath, request.EnqueuedAtUtc))
            .ToArray();
        var success = snapshot.Length == 0
            ? _commandQueueStore.TryClear(out errorMessage)
            : _commandQueueStore.TrySave(snapshot, out errorMessage);
        _queuePersistenceDegraded = !success;
        OnPropertyChanged(nameof(QueuedCommandsSummary));
        return success;
    }

    private void RefreshQueuedCommandItems()
    {
        QueuedCommands.Clear();
        for (var index = 0; index < _queuedCommandRequests.Count; index++)
        {
            var request = _queuedCommandRequests[index];
            QueuedCommands.Add(new QueuedCommandItemViewModel(request.Id, index + 1, request.Command, request.TrustedRootPath, CancelQueuedCommand));
        }

        OnPropertyChanged(nameof(HasQueuedCommands));
        OnPropertyChanged(nameof(QueuedCommandsSummary));
        NotifyOperatorStateChanged();
    }

    private sealed record QueuedCommandRequest(Guid Id, string Command, string TrustedRootPath, DateTimeOffset EnqueuedAtUtc);
}
