using System.Collections.ObjectModel;
using Artas.Core.Privacy;
using Artas.Core.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public partial class MainWindowViewModel
{
    private const int PrivacyAuditDisplayPageSize = 10;
    private const int TaskAuditDisplayPageSize = 5;
    private int _privacyAuditDisplayLimit = PrivacyAuditDisplayPageSize;
    private int _taskAuditDisplayLimit = TaskAuditDisplayPageSize;
    private bool _auditPanelLoaded;
    private string? _pendingTaskHistoryClearFingerprint;

    public ObservableCollection<OperatorPrivacyAuditEventItemViewModel> PrivacyAuditEvents { get; } = [];

    public ObservableCollection<TaskRunItemViewModel> TaskAuditRuns { get; } = [];

    [ObservableProperty]
    private OperatorPrivacyAuditSnapshot _operatorPrivacyAudit = OperatorPrivacyAuditSnapshot.Unavailable("privacy-журнал ещё не загружен");

    [ObservableProperty]
    private OperatorPrivacyAuditSummaryViewModel _operatorPrivacyAuditSummary = new(OperatorPrivacyAuditSnapshot.Unavailable("privacy-журнал ещё не загружен"));

    [ObservableProperty]
    private string _auditStatus = "Журнал активности и приватности загрузится при открытии настроек.";

    [ObservableProperty]
    private string _auditHealthStatus = "Журнал активности и приватности загрузится при открытии настроек.";

    [ObservableProperty]
    private bool _showPrivacyAuditEmpty = true;

    [ObservableProperty]
    private bool _showTaskAuditEmpty = true;

    [ObservableProperty]
    private bool _canShowMorePrivacyAuditEvents;

    [ObservableProperty]
    private bool _canShowMoreTaskAuditRuns;

    [RelayCommand]
    private void RefreshAudit() => RefreshAuditSnapshot();

    [RelayCommand]
    private void ShowMorePrivacyAuditEvents()
    {
        _privacyAuditDisplayLimit += PrivacyAuditDisplayPageSize;
        RefreshAuditSnapshot();
    }

    [RelayCommand]
    private void ShowMoreTaskAuditRuns()
    {
        _taskAuditDisplayLimit += TaskAuditDisplayPageSize;
        RefreshAuditSnapshot();
    }

    [RelayCommand]
    private async Task RequestClearTaskHistoryAsync()
    {
        if (_taskHistoryStore is null)
        {
            StatusText = "Журнал автономных задач недоступен в этой конфигурации.";
            return;
        }

        if (!EnsureAuditControlsAvailable())
        {
            return;
        }

        try
        {
            var fingerprint = await Task.Run(() => _taskHistoryStore.CurrentFingerprint()).ConfigureAwait(true);
            if (!EnsureAuditControlsAvailable())
            {
                return;
            }

            if (fingerprint == "missing")
            {
                StatusText = "Журнал автономных задач уже пуст.";
                return;
            }

            _pendingTaskHistoryClearFingerprint = fingerprint;
            ConfirmationText = "Удалить локальный журнал автономных задач?\n\nБудут удалены цели, планы, статусы, шаги и длительность прошлых запусков. Резервной копии не будет. Это не удаляет отдельные undo-метаданные организации файлов внутри доверенных папок. Если журнал изменится до подтверждения, очистка не выполнится.";
            OperatorConfirmation = OperatorConfirmationProjector.ForTaskHistoryClear(ConfirmationText);
            IsConfirmationRequired = true;
            StatusText = "Требуется подтверждение очистки журнала задач.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            StatusText = "Не удалось безопасно проверить журнал задач; очистка не начиналась.";
        }
    }

    private async Task ConfirmPendingTaskHistoryClearAsync()
    {
        if (_taskHistoryStore is null || _pendingTaskHistoryClearFingerprint is null)
        {
            ClearPendingConfirmation();
            StatusText = "Очистка журнала задач не выполнена: хранилище недоступно.";
            return;
        }

        var fingerprint = _pendingTaskHistoryClearFingerprint;
        IsBusy = true;
        try
        {
            var cleared = await Task.Run(() => _taskHistoryStore.ClearIfUnchanged(fingerprint)).ConfigureAwait(true);
            ClearPendingConfirmation();
            RefreshAuditSnapshot();
            StatusText = cleared
                ? "Локальный журнал автономных задач очищен."
                : "Журнал задач изменился после показа подтверждения; очистка не выполнена. Список обновлён.";
            CompleteCompanionActivity(cleared ? CompanionActivityKind.Success : CompanionActivityKind.Warning, StatusText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            ClearPendingConfirmation();
            RefreshAuditSnapshot();
            StatusText = "Журнал задач не очищен: не удалось безопасно удалить файл журнала.";
            CompleteCompanionActivity(CompanionActivityKind.Error, StatusText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool EnsureAuditControlsAvailable()
    {
        if (IsBusy)
        {
            StatusText = "Дождитесь завершения текущей операции перед изменением журнала задач.";
            return false;
        }

        if (IsConfirmationRequired)
        {
            StatusText = "Сначала завершите текущее подтверждение.";
            return false;
        }

        return true;
    }

    private void RefreshAuditSnapshot()
    {
        _auditPanelLoaded = true;
        PrivacyAuditEvents.Clear();
        TaskAuditRuns.Clear();
        ShowPrivacyAuditEmpty = false;
        ShowTaskAuditEmpty = false;
        CanShowMorePrivacyAuditEvents = false;
        CanShowMoreTaskAuditRuns = false;

        PrivacyAuditSnapshot? privacySnapshot = null;
        TaskHistorySnapshot? taskSnapshot = null;
        var privacyUnavailable = _privacyAuditReader is null;
        var tasksUnavailable = _taskHistoryStore is null;
        if (_privacyAuditReader is not null)
        {
            try
            {
                privacySnapshot = _privacyAuditReader.ReadRecent(_privacyAuditDisplayLimit + 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                privacyUnavailable = true;
            }
        }

        if (_taskHistoryStore is not null)
        {
            try
            {
                taskSnapshot = _taskHistoryStore.ReadRecent(_taskAuditDisplayLimit + 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                tasksUnavailable = true;
            }
        }

        if (privacySnapshot is not null)
        {
            OperatorPrivacyAudit = OperatorPrivacyAuditProjector.Project(privacySnapshot, _privacyAuditDisplayLimit);
            foreach (var auditEvent in OperatorPrivacyAudit.Events)
            {
                PrivacyAuditEvents.Add(new OperatorPrivacyAuditEventItemViewModel(auditEvent));
            }

            CanShowMorePrivacyAuditEvents = OperatorPrivacyAudit.HasMore;
            ShowPrivacyAuditEmpty = privacySnapshot.Events.Count == 0 && !privacySnapshot.ReadError && privacySnapshot.InvalidLines == 0;
        }
        else
        {
            OperatorPrivacyAudit = OperatorPrivacyAuditSnapshot.Unavailable(privacyUnavailable ? "privacy-журнал недоступен" : "privacy-журнал не загружен");
            ShowPrivacyAuditEmpty = false;
        }

        if (taskSnapshot is not null)
        {
            foreach (var run in taskSnapshot.Runs.Take(_taskAuditDisplayLimit))
            {
                TaskAuditRuns.Add(new TaskRunItemViewModel(run));
            }

            CanShowMoreTaskAuditRuns = taskSnapshot.Runs.Count > TaskAuditRuns.Count;
            ShowTaskAuditEmpty = taskSnapshot.Runs.Count == 0 && !taskSnapshot.ReadError && taskSnapshot.InvalidLines == 0;
        }
        else
        {
            ShowTaskAuditEmpty = false;
        }

        var parts = new List<string>
        {
            "Показаны решения privacy gateway без содержимого prompt, файлов и поисковых запросов, а также локальные автономные задачи с целями, планами, статусами, tool и проверками шагов. Журналы хранятся только на этом компьютере; raw output инструментов не записывается.",
        };
        if (privacyUnavailable)
        {
            parts.Add("Журнал внешних запросов недоступен.");
        }
        else if (privacySnapshot is not null)
        {
            if (privacySnapshot.ReadError)
            {
                parts.Add("Не удалось прочитать журнал внешних запросов.");
            }
            else
            {
                if (privacySnapshot.Truncated)
                {
                    parts.Add("Файл privacy-журнала превышает лимит; показаны только последние строки.");
                }

                if (privacySnapshot.RetentionTruncated)
                {
                    parts.Add("Privacy-журнал ограничен по размеру; старые записи удалены retention-политикой" + (privacySnapshot.RetentionMarkerCount > 1 ? " неоднократно" : string.Empty) + ".");
                }

                if (privacySnapshot.InvalidLines > 0)
                {
                    parts.Add("Повреждённых строк privacy-журнала пропущено: " + privacySnapshot.InvalidLines + ".");
                }
            }
        }

        if (tasksUnavailable)
        {
            parts.Add("Журнал автономных задач недоступен.");
        }
        else if (taskSnapshot is not null)
        {
            if (taskSnapshot.ReadError)
            {
                parts.Add("Не удалось прочитать журнал автономных задач.");
            }
            else
            {
                if (taskSnapshot.Truncated)
                {
                    parts.Add("Файл журнала задач превышает лимит; показаны только последние строки.");
                }

                if (taskSnapshot.InvalidLines > 0)
                {
                    parts.Add("Повреждённых строк журнала задач пропущено: " + taskSnapshot.InvalidLines + ".");
                }
            }
        }

        AuditStatus = string.Join('\n', parts);
        var healthParts = parts.Skip(1).ToArray();
        AuditHealthStatus = healthParts.Length == 0
            ? "Журналы читаются без пропусков и ошибок."
            : string.Join('\n', healthParts);
    }

    partial void OnOperatorPrivacyAuditChanged(OperatorPrivacyAuditSnapshot value)
    {
        OperatorPrivacyAuditSummary = new OperatorPrivacyAuditSummaryViewModel(value);
    }

    private void RefreshAuditIfLoaded()
    {
        if (_auditPanelLoaded)
        {
            RefreshAuditSnapshot();
        }
    }
}
