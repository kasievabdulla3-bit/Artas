using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public partial class WorkspaceNodeViewModel(string name, string relativePath, bool isDirectory, long sizeBytes, int depth, Action<WorkspaceNodeViewModel>? expansionChanged = null) : ObservableObject
{
    [ObservableProperty]
    private bool _isExpanded = depth == 0;

    [ObservableProperty]
    private bool _isExpansionEnabled = true;

    public string Name { get; } = name;

    public string RelativePath { get; } = relativePath;

    public bool IsDirectory { get; } = isDirectory;

    public bool IsFile => !IsDirectory;

    public long SizeBytes { get; } = sizeBytes;

    public int Depth { get; } = depth;

    public ObservableCollection<WorkspaceNodeViewModel> Children { get; } = [];

    public string ExpansionText => IsDirectory ? IsExpanded ? "▾" : "▸" : string.Empty;

    public bool IsExpansionControlVisible => IsDirectory && IsExpansionEnabled;

    public string ExpansionAccessibilityText => IsExpanded ? "Свернуть папку " + Name : "Развернуть папку " + Name;

    public string DetailText
    {
        get
        {
            if (IsDirectory)
            {
                return "папка";
            }

            var culture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
            if (SizeBytes < 1024)
            {
                return SizeBytes + " Б";
            }

            return SizeBytes < 1024 * 1024
                ? (SizeBytes / 1024.0).ToString("0.#", culture) + " КБ"
                : (SizeBytes / (1024.0 * 1024.0)).ToString("0.#", culture) + " МБ";
        }
    }

    [RelayCommand]
    private void ToggleExpansion() => SetExpansion(!IsExpanded);

    public void SetExpansion(bool expanded)
    {
        if (!IsDirectory || IsExpanded == expanded)
        {
            return;
        }

        IsExpanded = expanded;
        expansionChanged?.Invoke(this);
    }

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ExpansionText));
        OnPropertyChanged(nameof(ExpansionAccessibilityText));
    }

    partial void OnIsExpansionEnabledChanged(bool value) => OnPropertyChanged(nameof(IsExpansionControlVisible));
}
