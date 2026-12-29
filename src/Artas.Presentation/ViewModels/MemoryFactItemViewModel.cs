using System.Globalization;
using Artas.Core.Memory;
using Artas.Core.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public sealed partial class MemoryFactItemViewModel : ObservableObject
{
    public MemoryFactItemViewModel(LocalMemoryFact fact, Func<MemoryFactItemViewModel, Task> save, Func<MemoryFactItemViewModel, Task> delete)
    {
        Snapshot = fact;
        Key = fact.Key;
        Value = fact.Value;
        SavedAtText = fact.SavedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        ValueAutomationName = "Значение факта " + ExternalTextSanitizer.SanitizeSingleLine(fact.Key, 80);
        SaveAutomationName = "Сохранить факт " + ExternalTextSanitizer.SanitizeSingleLine(fact.Key, 80);
        DeleteAutomationName = "Удалить факт " + ExternalTextSanitizer.SanitizeSingleLine(fact.Key, 80);
        _draftValue = fact.Value;
        SaveCommand = new AsyncRelayCommand(() => save(this), () => IsDirty);
        DeleteCommand = new AsyncRelayCommand(() => delete(this));
    }

    public LocalMemoryFact Snapshot { get; }

    public string Key { get; }

    public string Value { get; }

    public string SavedAtText { get; }

    public string ValueAutomationName { get; }

    public string SaveAutomationName { get; }

    public string DeleteAutomationName { get; }

    [ObservableProperty]
    private string _draftValue;

    public bool IsDirty => !string.Equals(DraftValue, Value, StringComparison.Ordinal);

    public AsyncRelayCommand SaveCommand { get; }

    public AsyncRelayCommand DeleteCommand { get; }

    partial void OnDraftValueChanged(string value)
    {
        OnPropertyChanged(nameof(IsDirty));
        SaveCommand.NotifyCanExecuteChanged();
    }
}
