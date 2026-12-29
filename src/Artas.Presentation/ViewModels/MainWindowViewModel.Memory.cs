using System.Collections.ObjectModel;
using Artas.Core.Memory;
using Artas.Core.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public partial class MainWindowViewModel
{
    private const int MemoryDisplayPageSize = 20;
    private int _memoryFactDisplayLimit = MemoryDisplayPageSize;
    private int _memoryTaskDisplayLimit = MemoryDisplayPageSize;
    private bool _memoryPanelLoaded;
    private PendingMemoryOperation? _pendingMemoryOperation;

    public ObservableCollection<MemoryFactItemViewModel> MemoryFacts { get; } = [];

    public ObservableCollection<MemoryTaskItemViewModel> MemoryTasks { get; } = [];

    [ObservableProperty]
    private string _memoryStatus = "Локальная память загрузится при открытии настроек.";

    [ObservableProperty]
    private bool _showMemoryFactsEmpty = true;

    [ObservableProperty]
    private bool _showMemoryTasksEmpty = true;

    [ObservableProperty]
    private bool _canShowMoreMemoryFacts;

    [ObservableProperty]
    private bool _canShowMoreMemoryTasks;

    [RelayCommand]
    private void RefreshMemory() => RefreshMemorySnapshot();

    [RelayCommand]
    private void ShowMoreMemoryFacts()
    {
        _memoryFactDisplayLimit += MemoryDisplayPageSize;
        RefreshMemorySnapshot();
    }

    [RelayCommand]
    private void ShowMoreMemoryTasks()
    {
        _memoryTaskDisplayLimit += MemoryDisplayPageSize;
        RefreshMemorySnapshot();
    }

    [RelayCommand]
    private async Task RequestClearMemoryAsync()
    {
        if (_memoryStore is null)
        {
            StatusText = "Локальная память недоступна в этой конфигурации.";
            return;
        }

        if (!EnsureMemoryControlsAvailable())
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() => _memoryStore.Load()).ConfigureAwait(true);
            if (!EnsureMemoryControlsAvailable())
            {
                return;
            }

            if (!snapshot.IsCorrupt && snapshot.Facts.Count == 0 && snapshot.Tasks.Count == 0)
            {
                StatusText = "Локальная память уже пуста.";
                return;
            }

            var text = snapshot.IsCorrupt
                ? "Очистить повреждённый файл локальной памяти? Artas сначала создаст резервную копию со скрытыми секретами, затем заменит файл пустой памятью. Если файл изменится до подтверждения, очистка не выполнится."
                : $"Удалить всю локальную память? Фактов: {snapshot.Facts.Count}; записей задач: {snapshot.Tasks.Count}. Artas больше не будет использовать их в локальном контексте. Действие необратимо. Если память изменится до подтверждения, очистка не выполнится.";
            BeginMemoryConfirmation(new PendingMemoryOperation(PendingMemoryOperationKind.ClearAll, null, null, snapshot, LocalMemoryFingerprint.ForSnapshot(snapshot)), text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Не удалось прочитать локальную память; очистка не начиналась.";
        }
    }

    private async Task SaveMemoryFactAsync(MemoryFactItemViewModel item)
    {
        if (_memoryStore is null || !EnsureMemoryControlsAvailable())
        {
            return;
        }

        var cleanedValue = LocalMemoryText.Clean(item.DraftValue, 300);
        if (cleanedValue.Length == 0)
        {
            StatusText = "Факт памяти не сохранён: введите непустое значение; секреты нельзя хранить в памяти.";
            return;
        }

        if (!string.Equals(cleanedValue, item.DraftValue, StringComparison.Ordinal))
        {
            item.DraftValue = cleanedValue;
            StatusText = "Значение факта нормализовано и секретоподобные данные скрыты. Проверьте результат и сохраните ещё раз.";
            return;
        }

        try
        {
            var updated = await Task.Run(() => _memoryStore.UpdateFact(item.Snapshot, cleanedValue)).ConfigureAwait(true);
            RefreshMemorySnapshot();
            StatusText = updated
                ? "Факт памяти обновлён."
                : "Факт памяти изменился в другом месте; редактирование не выполнено. Список обновлён.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RefreshMemorySnapshot();
            StatusText = "Факт памяти не сохранён: не удалось безопасно записать файл памяти.";
        }
    }

    private async Task RequestMemoryFactDeletionAsync(MemoryFactItemViewModel item)
    {
        if (_memoryStore is null || !EnsureMemoryControlsAvailable())
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() => _memoryStore.Load()).ConfigureAwait(true);
            if (!EnsureMemoryControlsAvailable())
            {
                return;
            }

            if (!snapshot.Facts.TryGetValue(item.Key, out var fact) || !string.Equals(LocalMemoryFingerprint.ForFact(fact), LocalMemoryFingerprint.ForFact(item.Snapshot), StringComparison.Ordinal))
            {
                RefreshMemorySnapshot();
                StatusText = "Факт памяти изменился или уже удалён; список обновлён.";
                return;
            }

            var text = "Удалить факт памяти '" + ExternalTextSanitizer.SanitizeSingleLine(fact.Key, 80) + "'?\n\nТекущее значение: " + ExternalTextSanitizer.SanitizeSingleLine(fact.Value, 220) + "\n\nArtas больше не будет использовать его в локальном контексте. Если память изменится до подтверждения, удаление не выполнится.";
            BeginMemoryConfirmation(new PendingMemoryOperation(PendingMemoryOperationKind.DeleteFact, fact, null, null, LocalMemoryFingerprint.ForFact(fact)), text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Не удалось прочитать локальную память; удаление не начиналось.";
        }
    }

    private async Task RequestMemoryTaskDeletionAsync(MemoryTaskItemViewModel item)
    {
        if (_memoryStore is null || !EnsureMemoryControlsAvailable())
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(() => _memoryStore.Load()).ConfigureAwait(true);
            if (!EnsureMemoryControlsAvailable())
            {
                return;
            }

            var task = snapshot.Tasks.FirstOrDefault(candidate => string.Equals(LocalMemoryFingerprint.ForTask(candidate), LocalMemoryFingerprint.ForTask(item.Snapshot), StringComparison.Ordinal));
            if (task is null)
            {
                RefreshMemorySnapshot();
                StatusText = "Запись задачи изменилась или уже удалена; список обновлён.";
                return;
            }

            var text = "Удалить запись задачи из памяти?\n\nЗадача: " + ExternalTextSanitizer.SanitizeSingleLine(task.Objective, 240) + "\nСтатус: " + (task.Success ? "успешно" : "не успешно") + "\n\nArtas больше не будет использовать её как похожий прошлый опыт. Если память изменится до подтверждения, удаление не выполнится.";
            BeginMemoryConfirmation(new PendingMemoryOperation(PendingMemoryOperationKind.DeleteTask, null, task, null, LocalMemoryFingerprint.ForTask(task)), text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusText = "Не удалось прочитать локальную память; удаление не начиналось.";
        }
    }

    private bool EnsureMemoryControlsAvailable()
    {
        if (IsBusy)
        {
            StatusText = "Дождитесь завершения текущей операции перед изменением памяти.";
            return false;
        }

        if (IsConfirmationRequired)
        {
            StatusText = "Сначала завершите текущее подтверждение.";
            return false;
        }

        if (_memoryStore is null)
        {
            StatusText = "Локальная память недоступна в этой конфигурации.";
            return false;
        }

        return true;
    }

    private void BeginMemoryConfirmation(PendingMemoryOperation operation, string text)
    {
        _pendingMemoryOperation = operation;
        ConfirmationText = text;
        var actionKind = operation.Kind switch
        {
            PendingMemoryOperationKind.ClearAll => OperatorConfirmationActionKind.MemoryClear,
            _ => OperatorConfirmationActionKind.MemoryDelete,
        };
        var targetSummary = operation.Kind switch
        {
            PendingMemoryOperationKind.ClearAll => "вся локальная память",
            PendingMemoryOperationKind.DeleteFact => operation.Fact is null ? null : "факт памяти '" + operation.Fact.Key + "'",
            PendingMemoryOperationKind.DeleteTask => operation.Task is null ? null : "запись задачи: " + operation.Task.Objective,
            _ => null,
        };
        int? affectedCount = operation.Kind switch
        {
            PendingMemoryOperationKind.ClearAll when operation.Snapshot is null || operation.Snapshot.IsCorrupt => null,
            PendingMemoryOperationKind.ClearAll => operation.Snapshot.Facts.Count + operation.Snapshot.Tasks.Count,
            PendingMemoryOperationKind.DeleteFact when operation.Fact is null => null,
            PendingMemoryOperationKind.DeleteTask when operation.Task is null => null,
            _ => 1,
        };
        OperatorConfirmation = OperatorConfirmationProjector.ForMemoryConfirmation(
            actionKind,
            targetSummary,
            affectedCount,
            operation.Snapshot?.IsCorrupt == true,
            text);
        IsConfirmationRequired = true;
        StatusText = "Требуется подтверждение изменения локальной памяти.";
    }

    private async Task ConfirmPendingMemoryOperationAsync()
    {
        if (_memoryStore is null || _pendingMemoryOperation is null)
        {
            ClearPendingConfirmation();
            StatusText = "Изменение памяти не выполнено: локальное хранилище недоступно.";
            return;
        }

        var operation = _pendingMemoryOperation;
        IsBusy = true;
        try
        {
            var success = operation.Kind switch
            {
                PendingMemoryOperationKind.DeleteFact => operation.Fact is not null
                    && string.Equals(LocalMemoryFingerprint.ForFact(operation.Fact), operation.Fingerprint, StringComparison.Ordinal)
                    && await Task.Run(() => _memoryStore.ForgetFact(operation.Fact)).ConfigureAwait(true),
                PendingMemoryOperationKind.DeleteTask => operation.Task is not null
                    && string.Equals(LocalMemoryFingerprint.ForTask(operation.Task), operation.Fingerprint, StringComparison.Ordinal)
                    && await Task.Run(() => _memoryStore.ForgetTask(operation.Task)).ConfigureAwait(true),
                PendingMemoryOperationKind.ClearAll => operation.Snapshot is not null
                    && string.Equals(LocalMemoryFingerprint.ForSnapshot(operation.Snapshot), operation.Fingerprint, StringComparison.Ordinal)
                    && await Task.Run(() => _memoryStore.Clear(operation.Snapshot)).ConfigureAwait(true),
                _ => false,
            };

            ClearPendingConfirmation();
            RefreshMemorySnapshot();
            if (!success)
            {
                StatusText = "Память изменилась после подтверждения; действие не выполнено. Список обновлён.";
                CompleteCompanionActivity(CompanionActivityKind.Warning, StatusText);
                return;
            }

            StatusText = operation.Kind switch
            {
                PendingMemoryOperationKind.DeleteFact => "Факт удалён из локальной памяти.",
                PendingMemoryOperationKind.DeleteTask => "Запись задачи удалена из локальной памяти.",
                PendingMemoryOperationKind.ClearAll when operation.Snapshot?.IsCorrupt == true => "Повреждённая память очищена; резервная копия со скрытыми секретами сохранена рядом с файлом памяти.",
                PendingMemoryOperationKind.ClearAll => "Локальная память очищена.",
                _ => "Изменение памяти выполнено.",
            };
            CompleteCompanionActivity(CompanionActivityKind.Success, StatusText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ClearPendingConfirmation();
            RefreshMemorySnapshot();
            StatusText = "Изменение памяти не выполнено: не удалось безопасно записать файл памяти.";
            CompleteCompanionActivity(CompanionActivityKind.Error, StatusText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RefreshMemorySnapshot()
    {
        _memoryPanelLoaded = true;
        var dirtyDrafts = MemoryFacts.Where(fact => fact.IsDirty).ToDictionary(fact => fact.Key, fact => (fact.Snapshot, fact.DraftValue), StringComparer.Ordinal);
        MemoryFacts.Clear();
        MemoryTasks.Clear();
        ShowMemoryFactsEmpty = false;
        ShowMemoryTasksEmpty = false;
        CanShowMoreMemoryFacts = false;
        CanShowMoreMemoryTasks = false;
        if (_memoryStore is null)
        {
            MemoryStatus = "Локальная память недоступна в этой конфигурации.";
            return;
        }

        try
        {
            var snapshot = _memoryStore.Load();
            var facts = snapshot.Facts.Values.OrderByDescending(fact => fact.SavedAt).ToArray();
            var tasks = snapshot.Tasks.ToArray();
            foreach (var fact in facts.Take(_memoryFactDisplayLimit))
            {
                var item = new MemoryFactItemViewModel(fact, SaveMemoryFactAsync, RequestMemoryFactDeletionAsync);
                if (dirtyDrafts.TryGetValue(fact.Key, out var dirtyDraft) && dirtyDraft.Snapshot == fact)
                {
                    item.DraftValue = dirtyDraft.DraftValue;
                }

                MemoryFacts.Add(item);
            }

            foreach (var task in tasks.Take(_memoryTaskDisplayLimit))
            {
                MemoryTasks.Add(new MemoryTaskItemViewModel(task, RequestMemoryTaskDeletionAsync));
            }

            ShowMemoryFactsEmpty = !snapshot.IsCorrupt && facts.Length == 0;
            ShowMemoryTasksEmpty = !snapshot.IsCorrupt && tasks.Length == 0;
            CanShowMoreMemoryFacts = facts.Length > MemoryFacts.Count;
            CanShowMoreMemoryTasks = tasks.Length > MemoryTasks.Count;
            if (snapshot.IsCorrupt)
            {
                MemoryStatus = "Файл памяти повреждён и не читается. Artas не считает его пустым и не перезаписывает его обычными записями; очистка создаст резервную копию со скрытыми секретами рядом с файлом перед заменой.";
                return;
            }

            var truncation = facts.Length > MemoryFacts.Count || tasks.Length > MemoryTasks.Count
                ? " Показаны первые записи; используйте «Показать ещё»."
                : string.Empty;
            MemoryStatus = "Фактов: " + facts.Length + "; записей задач: " + tasks.Length + "." + truncation;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MemoryStatus = "Не удалось прочитать локальную память; данные не изменены.";
        }
    }

    private void RefreshMemoryIfToolsChanged(IEnumerable<string> tools)
    {
        if (_memoryPanelLoaded && tools.Any(tool => tool is "remember_fact" or "forget_fact" or "clear_memory"))
        {
            RefreshMemorySnapshot();
        }
    }

    private enum PendingMemoryOperationKind
    {
        DeleteFact,
        DeleteTask,
        ClearAll,
    }

    private sealed record PendingMemoryOperation(PendingMemoryOperationKind Kind, LocalMemoryFact? Fact, LocalMemoryTask? Task, LocalMemorySnapshot? Snapshot, string Fingerprint);
}
