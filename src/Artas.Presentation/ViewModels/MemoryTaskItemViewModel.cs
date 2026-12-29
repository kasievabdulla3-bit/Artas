using System.Globalization;
using Artas.Core.Memory;
using Artas.Core.Security;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public sealed class MemoryTaskItemViewModel
{
    public MemoryTaskItemViewModel(LocalMemoryTask task, Func<MemoryTaskItemViewModel, Task> delete)
    {
        Snapshot = task;
        Objective = task.Objective;
        StatusText = task.Success ? "успешно" : "не успешно";
        IsSuccessful = task.Success;
        DetailsText = "Шаги: " + task.Steps.ToString(CultureInfo.CurrentCulture) + " · " + task.Route;
        SavedAtText = task.SavedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        DeleteAutomationName = "Удалить запись задачи " + ExternalTextSanitizer.SanitizeSingleLine(task.Objective, 80);
        DeleteCommand = new AsyncRelayCommand(() => delete(this));
    }

    public LocalMemoryTask Snapshot { get; }

    public string Objective { get; }

    public string StatusText { get; }

    public bool IsSuccessful { get; }

    public bool IsUnsuccessful => !IsSuccessful;

    public string DetailsText { get; }

    public string SavedAtText { get; }

    public string DeleteAutomationName { get; }

    public AsyncRelayCommand DeleteCommand { get; }
}
