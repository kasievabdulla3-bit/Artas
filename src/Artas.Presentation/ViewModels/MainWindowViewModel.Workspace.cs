using System.Collections.ObjectModel;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Workspace;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Presentation.ViewModels;

public partial class MainWindowViewModel
{
    private readonly IWorkspaceService? _workspaceService;
    private WorkspaceDocument? _workspaceDocument;
    private WorkspaceNodeViewModel? _workspaceFileNode;
    private string _workspaceRootPath = string.Empty;
    private int _workspaceOpenVersion;
    private bool _workspaceEditorTextUpdating;
    private bool _workspaceSelectionUpdating;
    private WorkspaceDiscardAction _workspaceDiscardAction;
    private const string WorkspaceOverLimitStatus = "Текст превышает безопасный лимит мини-IDE; сохранение отключено до сокращения.";

    private enum WorkspaceDiscardAction
    {
        None,
        Reload,
        CloseEditor,
        HideWorkspace,
        HideWorkspaceForSettings,
    }

    public ObservableCollection<WorkspaceNodeViewModel> WorkspaceNodes { get; } = [];

    public ObservableCollection<WorkspaceNodeViewModel> WorkspaceVisibleNodes { get; } = [];

    public bool IsWorkspaceEmptyStateVisible => !IsWorkspaceLoading && WorkspaceVisibleNodes.Count == 0;

    public string WorkspaceEmptyTitle => WorkspaceFilterText.Trim().Length != 0
        ? "Файлы не найдены"
        : "Файлы проекта не показаны";

    public string WorkspaceEmptyText => WorkspaceFilterText.Trim().Length != 0
        ? "По фильтру ничего не найдено. Измените запрос или обновите проект; сканирование остаётся локальным."
        : "В доверенной папке нет доступных файлов либо они скрыты ограничениями сканирования. Содержимое не отправляется в облако.";

    public bool IsWorkspaceReadOnly => IsWorkspaceEditorVisible && !IsWorkspaceEditable;

    [ObservableProperty]
    private bool _isWorkspaceVisible;

    [ObservableProperty]
    private bool _isWorkspaceLoading;

    [ObservableProperty]
    private bool _isWorkspaceScanDegraded;

    [ObservableProperty]
    private bool _isWorkspaceScanUnavailable;

    [ObservableProperty]
    private bool _isWorkspaceFileLoading;

    [ObservableProperty]
    private string _workspaceStatus = "Откройте проект, чтобы увидеть файлы доверенной папки.";

    [ObservableProperty]
    private string _workspaceFilterText = string.Empty;

    [ObservableProperty]
    private WorkspaceNodeViewModel? _selectedWorkspaceNode;

    [ObservableProperty]
    private bool _isWorkspaceEditorVisible;

    [ObservableProperty]
    private string _workspaceEditorTitle = string.Empty;

    [ObservableProperty]
    private string _workspaceEditorPath = string.Empty;

    [ObservableProperty]
    private string _workspaceEditorMeta = string.Empty;

    [ObservableProperty]
    private string _workspaceEditorText = string.Empty;

    [ObservableProperty]
    private string _workspaceEditorStatus = string.Empty;

    [ObservableProperty]
    private bool _isWorkspaceEditable;

    [ObservableProperty]
    private bool _isWorkspaceDirty;

    [ObservableProperty]
    private bool _isWorkspaceSaving;

    [ObservableProperty]
    private bool _isWorkspaceDiscardConfirmationVisible;

    [ObservableProperty]
    private bool _workspaceDiscardFocusRequested;

    [ObservableProperty]
    private bool _workspaceEditorFocusRequested;

    [ObservableProperty]
    private string _workspaceDiscardText = string.Empty;

    public bool IsWorkspaceEditorOverLimit => WorkspaceEditorText.Length > WorkspaceTextLimits.MaxEditableChars || Encoding.UTF8.GetByteCount(WorkspaceEditorText) > WorkspaceTextLimits.MaxDocumentBytes;

    public bool CanSaveWorkspaceFile => IsWorkspaceDirty
        && IsWorkspaceEditable
        && !IsWorkspaceEditorOverLimit
        && !IsWorkspaceSaving
        && !IsWorkspaceFileLoading
        && !IsConfirmationRequired
        && !IsWorkspaceDiscardConfirmationVisible;

    [RelayCommand]
    private async Task ToggleWorkspaceAsync()
    {
        if (IsWorkspaceVisible)
        {
            if (IsWorkspaceDirty)
            {
                RequestWorkspaceDiscard(WorkspaceDiscardAction.HideWorkspace);
                return;
            }

            IsWorkspaceVisible = false;
            return;
        }

        IsSettingsVisible = false;
        IsWorkspaceVisible = true;
        if (WorkspaceNodes.Count == 0)
        {
            await RefreshWorkspaceAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task RefreshWorkspaceAsync()
    {
        if (_workspaceService is null)
        {
            IsWorkspaceScanDegraded = false;
            IsWorkspaceScanUnavailable = true;
            WorkspaceStatus = "Просмотр проекта недоступен в этой конфигурации.";
            return;
        }

        if (!TryCreateWorkspaceRoot(out var root))
        {
            IsWorkspaceScanDegraded = false;
            IsWorkspaceScanUnavailable = true;
            WorkspaceNodes.Clear();
            RebuildVisibleWorkspaceNodes();
            ClearWorkspaceEditor();
            return;
        }

        IsWorkspaceLoading = true;
        IsWorkspaceScanDegraded = false;
        IsWorkspaceScanUnavailable = false;
        WorkspaceStatus = "Сканирую доверенную папку…";
        try
        {
            var expansionState = CaptureWorkspaceExpansionState();
            var openFilePath = _workspaceFileNode?.RelativePath;
            var scan = await Task.Run(() => _workspaceService.Scan(root, CancellationToken.None)).ConfigureAwait(true);
            WorkspaceNodes.Clear();
            foreach (var node in BuildWorkspaceTree(scan.Entries))
            {
                WorkspaceNodes.Add(node);
            }

            ApplyWorkspaceExpansionState(expansionState);
            RebuildVisibleWorkspaceNodes();
            if (openFilePath is not null && FindWorkspaceNode(openFilePath) is { } openNode)
            {
                _workspaceFileNode = openNode;
                _workspaceSelectionUpdating = true;
                SelectedWorkspaceNode = openNode;
                _workspaceSelectionUpdating = false;
            }
            _workspaceRootPath = root.FullPath;
            IsWorkspaceScanDegraded = scan.SkippedEntries != 0 || scan.Truncated;
            IsWorkspaceScanUnavailable = scan.ReadError;
            WorkspaceStatus = DescribeWorkspaceScan(scan);
        }
        catch (OperationCanceledException)
        {
            IsWorkspaceScanDegraded = false;
            IsWorkspaceScanUnavailable = false;
            WorkspaceStatus = "Сканирование проекта отменено.";
        }
        catch (Exception ex) when (ex is ArtasException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            WorkspaceNodes.Clear();
            RebuildVisibleWorkspaceNodes();
            IsWorkspaceScanDegraded = false;
            IsWorkspaceScanUnavailable = true;
            WorkspaceStatus = "Не удалось безопасно прочитать структуру проекта.";
        }
        finally
        {
            IsWorkspaceLoading = false;
        }
    }

    [RelayCommand]
    private void ExpandSelectedWorkspaceNode() => SelectedWorkspaceNode?.SetExpansion(true);

    [RelayCommand]
    private void CollapseSelectedWorkspaceNode() => SelectedWorkspaceNode?.SetExpansion(false);

    [RelayCommand]
    private async Task SaveWorkspaceFileAsync()
    {
        if (_workspaceService is null || _workspaceDocument is null || !CanSaveWorkspaceFile)
        {
            return;
        }

        if (!TryCreateWorkspaceRoot(out var root))
        {
            return;
        }

        var document = _workspaceDocument;
        IsWorkspaceSaving = true;
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
        WorkspaceEditorStatus = "Сохраняю локально; перед записью создаётся резервная копия…";
        try
        {
            var saved = await _workspaceService.SaveAsync(root, document.RelativePath, WorkspaceEditorText, document.Length, document.LastWriteTimeUtc, document.ContentFingerprint, CancellationToken.None).ConfigureAwait(true);
            ApplyWorkspaceDocument(saved);
            WorkspaceEditorStatus = "Файл сохранён локально; резервная копия создана.";
        }
        catch (ArtasException ex)
        {
            WorkspaceEditorStatus = DescribeWorkspaceError(ex, saving: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            WorkspaceEditorStatus = "Файл не сохранён: не удалось безопасно записать его на диск.";
        }
        finally
        {
            IsWorkspaceSaving = false;
            OnPropertyChanged(nameof(CanSaveWorkspaceFile));
        }
    }

    [RelayCommand]
    private async Task ReloadWorkspaceFileAsync()
    {
        if (_workspaceFileNode is null)
        {
            return;
        }

        if (IsWorkspaceDirty)
        {
            RequestWorkspaceDiscard(WorkspaceDiscardAction.Reload);
            return;
        }

        await OpenWorkspaceFileAsync(_workspaceFileNode, force: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private void CloseWorkspaceEditor()
    {
        if (!IsWorkspaceEditorVisible)
        {
            return;
        }

        if (IsWorkspaceDirty)
        {
            RequestWorkspaceDiscard(WorkspaceDiscardAction.CloseEditor);
            return;
        }

        ClearWorkspaceEditor();
    }

    [RelayCommand]
    private async Task ConfirmWorkspaceDiscardAsync()
    {
        var action = _workspaceDiscardAction;
        IsWorkspaceDiscardConfirmationVisible = false;
        _workspaceDiscardAction = WorkspaceDiscardAction.None;
        switch (action)
        {
            case WorkspaceDiscardAction.Reload when _workspaceFileNode is not null:
                await OpenWorkspaceFileAsync(_workspaceFileNode, force: true).ConfigureAwait(true);
                break;
            case WorkspaceDiscardAction.CloseEditor:
                ClearWorkspaceEditor();
                break;
            case WorkspaceDiscardAction.HideWorkspace:
                IsWorkspaceVisible = false;
                break;
            case WorkspaceDiscardAction.HideWorkspaceForSettings:
                IsWorkspaceVisible = false;
                IsSettingsVisible = true;
                RefreshMemorySnapshot();
                RefreshAuditSnapshot();
                break;
        }
    }

    [RelayCommand]
    private void CancelWorkspaceDiscard()
    {
        IsWorkspaceDiscardConfirmationVisible = false;
        _workspaceDiscardAction = WorkspaceDiscardAction.None;
    }

    partial void OnIsWorkspaceDiscardConfirmationVisibleChanged(bool value)
    {
        CancelConfirmationCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
        if (value)
        {
            PulseFocusRequest(focusRequested => WorkspaceDiscardFocusRequested = focusRequested);
        }
        else
        {
            PulseFocusRequest(focusRequested => WorkspaceEditorFocusRequested = focusRequested);
        }
    }

    partial void OnIsWorkspaceLoadingChanged(bool value) => OnPropertyChanged(nameof(IsWorkspaceEmptyStateVisible));

    partial void OnWorkspaceFilterTextChanged(string value)
    {
        RebuildVisibleWorkspaceNodes();
        OnPropertyChanged(nameof(WorkspaceEmptyTitle));
        OnPropertyChanged(nameof(WorkspaceEmptyText));
    }

    partial void OnIsWorkspaceEditorVisibleChanged(bool value) => OnPropertyChanged(nameof(IsWorkspaceReadOnly));

    partial void OnIsWorkspaceEditableChanged(bool value) => OnPropertyChanged(nameof(IsWorkspaceReadOnly));

    partial void OnSelectedWorkspaceNodeChanged(WorkspaceNodeViewModel? value)
    {
        if (_workspaceSelectionUpdating || value is null || value.IsDirectory)
        {
            return;
        }

        if (IsWorkspaceDirty && _workspaceFileNode is not null && !string.Equals(_workspaceFileNode.RelativePath, value.RelativePath, StringComparison.Ordinal))
        {
            WorkspaceEditorStatus = "Сначала сохраните или отмените несохранённые изменения.";
            _workspaceSelectionUpdating = true;
            SelectedWorkspaceNode = _workspaceFileNode;
            _workspaceSelectionUpdating = false;
            return;
        }

        _ = OpenWorkspaceFileAsync(value, force: false);
    }

    partial void OnWorkspaceEditorTextChanged(string value)
    {
        if (_workspaceEditorTextUpdating)
        {
            return;
        }

        IsWorkspaceDirty = _workspaceDocument is not null && !string.Equals(value, _workspaceDocument.Text, StringComparison.Ordinal);
        if (IsWorkspaceEditorOverLimit)
        {
            WorkspaceEditorStatus = WorkspaceOverLimitStatus;
        }
        else if (IsWorkspaceDirty && WorkspaceEditorStatus == WorkspaceOverLimitStatus)
        {
            WorkspaceEditorStatus = "Есть несохранённые изменения. Ctrl+S сохранит файл и создаст локальную резервную копию.";
        }

        OnPropertyChanged(nameof(IsWorkspaceEditorOverLimit));
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
    }

    private async Task OpenWorkspaceFileAsync(WorkspaceNodeViewModel node, bool force)
    {
        if (_workspaceService is null)
        {
            WorkspaceEditorStatus = "Мини-IDE недоступна в этой конфигурации.";
            return;
        }

        if (!force && _workspaceDocument is not null && string.Equals(_workspaceDocument.RelativePath, node.RelativePath, StringComparison.Ordinal))
        {
            return;
        }

        if (!TryCreateWorkspaceRoot(out var root))
        {
            return;
        }

        var version = ++_workspaceOpenVersion;
        IsWorkspaceEditorVisible = true;
        IsWorkspaceFileLoading = true;
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
        WorkspaceEditorTitle = node.Name;
        WorkspaceEditorPath = node.RelativePath;
        WorkspaceEditorMeta = string.Empty;
        WorkspaceEditorStatus = "Читаю локальный файл…";
        try
        {
            var document = await _workspaceService.OpenAsync(root, node.RelativePath, CancellationToken.None).ConfigureAwait(true);
            if (version != _workspaceOpenVersion)
            {
                return;
            }

            _workspaceFileNode = node;
            ApplyWorkspaceDocument(document);
            WorkspaceEditorStatus = document.Editable
                ? "Сохранение вручную: Ctrl+S или кнопка «Сохранить»; перед записью создаётся локальная резервная копия."
                : "Только чтение: " + document.EditReason + ".";
        }
        catch (ArtasException ex)
        {
            if (version == _workspaceOpenVersion)
            {
                MarkWorkspaceFileUnavailable(DescribeWorkspaceError(ex, saving: false));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (version == _workspaceOpenVersion)
            {
                MarkWorkspaceFileUnavailable("Не удалось безопасно прочитать файл.");
            }
        }
        finally
        {
            if (version == _workspaceOpenVersion)
            {
                IsWorkspaceFileLoading = false;
                OnPropertyChanged(nameof(CanSaveWorkspaceFile));
            }
        }
    }

    private void MarkWorkspaceFileUnavailable(string status)
    {
        _workspaceDocument = null;
        _workspaceFileNode = null;
        WorkspaceEditorMeta = string.Empty;
        WorkspaceEditorStatus = status;
        IsWorkspaceEditable = false;
        IsWorkspaceDirty = false;
        _workspaceEditorTextUpdating = true;
        WorkspaceEditorText = string.Empty;
        _workspaceEditorTextUpdating = false;
        OnPropertyChanged(nameof(IsWorkspaceEditorOverLimit));
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
        _workspaceSelectionUpdating = true;
        SelectedWorkspaceNode = null;
        _workspaceSelectionUpdating = false;
    }

    private void ApplyWorkspaceDocument(WorkspaceDocument document)
    {
        _workspaceDocument = document;
        WorkspaceEditorTitle = document.Name;
        WorkspaceEditorPath = document.RelativePath;
        WorkspaceEditorMeta = FormatByteCount(document.Length) + " на диске · UTF-8 · изменён " + document.LastWriteTimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        _workspaceEditorTextUpdating = true;
        WorkspaceEditorText = document.Text;
        _workspaceEditorTextUpdating = false;
        IsWorkspaceEditable = document.Editable;
        IsWorkspaceDirty = false;
        OnPropertyChanged(nameof(IsWorkspaceEditorOverLimit));
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
    }

    private void RequestWorkspaceDiscard(WorkspaceDiscardAction action)
    {
        _workspaceDiscardAction = action;
        WorkspaceDiscardText = action switch
        {
            WorkspaceDiscardAction.Reload => "Отменить несохранённые изменения и заново прочитать файл с диска? Внешняя версия заменит текст в редакторе.",
            WorkspaceDiscardAction.CloseEditor => "Закрыть редактор и отменить несохранённые изменения? Изменения не будут записаны.",
            WorkspaceDiscardAction.HideWorkspace or WorkspaceDiscardAction.HideWorkspaceForSettings => "Скрыть проект и отменить несохранённые изменения? Изменения не будут записаны.",
            _ => string.Empty,
        };
        IsWorkspaceDiscardConfirmationVisible = true;
    }

    private void ClearWorkspaceEditor()
    {
        _workspaceOpenVersion++;
        _workspaceDocument = null;
        _workspaceFileNode = null;
        IsWorkspaceEditorVisible = false;
        IsWorkspaceFileLoading = false;
        IsWorkspaceEditable = false;
        IsWorkspaceDirty = false;
        IsWorkspaceSaving = false;
        WorkspaceEditorTitle = string.Empty;
        WorkspaceEditorPath = string.Empty;
        WorkspaceEditorMeta = string.Empty;
        WorkspaceEditorStatus = string.Empty;
        _workspaceEditorTextUpdating = true;
        WorkspaceEditorText = string.Empty;
        _workspaceEditorTextUpdating = false;
        IsWorkspaceDiscardConfirmationVisible = false;
        _workspaceDiscardAction = WorkspaceDiscardAction.None;
        OnPropertyChanged(nameof(IsWorkspaceEditorOverLimit));
        OnPropertyChanged(nameof(CanSaveWorkspaceFile));
    }

    private void InvalidateWorkspaceForTrustedRootChange()
    {
        if (_workspaceRootPath.Length == 0)
        {
            return;
        }

        var input = TrustedRootPath.Trim();
        if (input.Length != 0)
        {
            try
            {
                if (TrustedRoot.PathsEqual(TrustedRoot.Create(input).FullPath, _workspaceRootPath))
                {
                    return;
                }
            }
            catch (ArtasException)
            {
            }
        }

        WorkspaceNodes.Clear();
        _workspaceRootPath = string.Empty;
        IsWorkspaceScanDegraded = false;
        IsWorkspaceScanUnavailable = false;
        ClearWorkspaceEditor();
        WorkspaceStatus = "Доверенная папка изменилась; список проекта нужно обновить.";
    }

    private bool TryCreateWorkspaceRoot(out TrustedRoot root)
    {
        root = null!;
        var input = TrustedRootPath.Trim();
        if (input.Length == 0)
        {
            WorkspaceStatus = "Сначала сохраните доверенную папку проекта в настройках.";
            return false;
        }

        try
        {
            root = TrustedRoot.Create(input);
            return true;
        }
        catch (ArtasException)
        {
            WorkspaceStatus = "Доверенная папка недоступна или не является обычной папкой.";
            return false;
        }
    }

    private WorkspaceNodeViewModel? FindWorkspaceNode(string relativePath)
    {
        foreach (var node in WorkspaceNodes)
        {
            if (FindWorkspaceNode(node, relativePath) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static WorkspaceNodeViewModel? FindWorkspaceNode(WorkspaceNodeViewModel node, string relativePath)
    {
        if (string.Equals(node.RelativePath, relativePath, StringComparison.Ordinal))
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (FindWorkspaceNode(child, relativePath) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private Dictionary<string, bool> CaptureWorkspaceExpansionState()
    {
        var state = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var node in WorkspaceNodes)
        {
            CaptureWorkspaceExpansionState(node, state);
        }

        return state;
    }

    private static void CaptureWorkspaceExpansionState(WorkspaceNodeViewModel node, Dictionary<string, bool> state)
    {
        if (node.IsDirectory)
        {
            state[node.RelativePath] = node.IsExpanded;
        }

        foreach (var child in node.Children)
        {
            CaptureWorkspaceExpansionState(child, state);
        }
    }

    private static void ApplyWorkspaceExpansionState(IReadOnlyDictionary<string, bool> state, IEnumerable<WorkspaceNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsDirectory && state.TryGetValue(node.RelativePath, out var expanded))
            {
                node.IsExpanded = expanded;
            }

            ApplyWorkspaceExpansionState(state, node.Children);
        }
    }

    private void ApplyWorkspaceExpansionState(IReadOnlyDictionary<string, bool> state) => ApplyWorkspaceExpansionState(state, WorkspaceNodes);

    private void RebuildVisibleWorkspaceNodes()
    {
        var selectedPath = SelectedWorkspaceNode?.RelativePath;
        WorkspaceVisibleNodes.Clear();
        var query = WorkspaceFilterText.Trim();
        SetWorkspaceExpansionUiState(WorkspaceNodes, query.Length == 0);
        foreach (var node in WorkspaceNodes)
        {
            if (query.Length == 0)
            {
                AddVisibleWorkspaceNode(node);
            }
            else
            {
                AddFilteredWorkspaceNode(node, query);
            }
        }

        if (selectedPath is not null && FindVisibleWorkspaceNodeOrAncestor(selectedPath) is { } visibleSelection && !ReferenceEquals(SelectedWorkspaceNode, visibleSelection))
        {
            _workspaceSelectionUpdating = true;
            SelectedWorkspaceNode = visibleSelection;
            _workspaceSelectionUpdating = false;
        }

        OnPropertyChanged(nameof(IsWorkspaceEmptyStateVisible));
        OnPropertyChanged(nameof(WorkspaceEmptyText));
    }

    private WorkspaceNodeViewModel? FindVisibleWorkspaceNodeOrAncestor(string relativePath)
    {
        var currentPath = relativePath;
        while (true)
        {
            var match = WorkspaceVisibleNodes.FirstOrDefault(node => string.Equals(node.RelativePath, currentPath, StringComparison.Ordinal));
            if (match is not null)
            {
                return match;
            }

            var parentPath = ParentWorkspacePath(currentPath);
            if (parentPath.Length == 0 || string.Equals(parentPath, currentPath, StringComparison.Ordinal))
            {
                return null;
            }

            currentPath = parentPath;
        }
    }

    private static void SetWorkspaceExpansionUiState(IEnumerable<WorkspaceNodeViewModel> nodes, bool enabled)
    {
        foreach (var node in nodes)
        {
            node.IsExpansionEnabled = enabled;
            SetWorkspaceExpansionUiState(node.Children, enabled);
        }
    }

    private bool AddFilteredWorkspaceNode(WorkspaceNodeViewModel node, string query)
    {
        var selfMatches = node.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || node.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase);
        var descendantMatches = node.Children.Any(child => WorkspaceNodeMatches(child, query));
        if (!selfMatches && !descendantMatches)
        {
            return false;
        }

        WorkspaceVisibleNodes.Add(node);
        foreach (var child in node.Children)
        {
            if (selfMatches)
            {
                AddVisibleWorkspaceSubtree(child);
            }
            else
            {
                AddFilteredWorkspaceNode(child, query);
            }
        }

        return true;
    }

    private void AddVisibleWorkspaceSubtree(WorkspaceNodeViewModel node)
    {
        WorkspaceVisibleNodes.Add(node);
        foreach (var child in node.Children)
        {
            AddVisibleWorkspaceSubtree(child);
        }
    }

    private static bool WorkspaceNodeMatches(WorkspaceNodeViewModel node, string query) =>
        node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || node.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
        || node.Children.Any(child => WorkspaceNodeMatches(child, query));

    private void AddVisibleWorkspaceNode(WorkspaceNodeViewModel node)
    {
        WorkspaceVisibleNodes.Add(node);
        if (!node.IsDirectory || !node.IsExpanded)
        {
            return;
        }

        foreach (var child in node.Children)
        {
            AddVisibleWorkspaceNode(child);
        }
    }

    private List<WorkspaceNodeViewModel> BuildWorkspaceTree(IReadOnlyList<WorkspaceEntry> entries)
    {
        var nodes = new Dictionary<string, WorkspaceNodeViewModel>(StringComparer.Ordinal);
        var roots = new List<WorkspaceNodeViewModel>();
        foreach (var entry in entries)
        {
            var node = new WorkspaceNodeViewModel(entry.Name, entry.RelativePath, entry.IsDirectory, entry.SizeBytes, entry.RelativePath.Count(character => character == '/'), _ => RebuildVisibleWorkspaceNodes());
            nodes[entry.RelativePath] = node;
            var parentPath = ParentWorkspacePath(entry.RelativePath);
            if (parentPath.Length != 0 && nodes.TryGetValue(parentPath, out var parent))
            {
                parent.Children.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }

        foreach (var node in nodes.Values)
        {
            SortWorkspaceChildren(node);
        }

        roots.Sort(CompareWorkspaceNodes);
        return roots;
    }

    private static void SortWorkspaceChildren(WorkspaceNodeViewModel node)
    {
        var ordered = node.Children.OrderBy(static child => !child.IsDirectory).ThenBy(static child => child.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        node.Children.Clear();
        foreach (var child in ordered)
        {
            node.Children.Add(child);
        }
    }

    private static int CompareWorkspaceNodes(WorkspaceNodeViewModel left, WorkspaceNodeViewModel right)
    {
        var directoryCompare = right.IsDirectory.CompareTo(left.IsDirectory);
        return directoryCompare != 0 ? directoryCompare : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static string ParentWorkspacePath(string relativePath)
    {
        var index = relativePath.LastIndexOf('/');
        return index < 0 ? string.Empty : relativePath[..index];
    }

    private static string FormatByteCount(long count)
    {
        var mod100 = count % 100;
        var mod10 = count % 10;
        var form = mod10 == 1 && mod100 != 11 ? "байт" : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? "байта" : "байтов";
        return count + " " + form;
    }

    private static string DescribeWorkspaceScan(WorkspaceScanResult scan)
    {
        if (scan.ReadError)
        {
            return "Не удалось прочитать корень проекта; структура не показана.";
        }

        if (scan.Entries.Count == 0)
        {
            return scan.SkippedEntries == 0 ? "В доверенной папке нет отображаемых файлов." : "Отображаемых файлов нет; часть элементов пропущена защитой.";
        }

        var parts = new List<string> { "В проекте доступно элементов: " + scan.Entries.Count };
        if (scan.SkippedEntries != 0)
        {
            parts.Add("пропущено защитой/ошибками: " + scan.SkippedEntries);
        }

        if (scan.Truncated)
        {
            parts.Add("список ограничен для безопасной работы — обновите или сузьте проект");
        }

        parts.Add("содержимое не отправляется в облако");
        return string.Join("; ", parts) + ".";
    }

    private static string DescribeWorkspaceError(ArtasException ex, bool saving)
    {
        return ex.Code switch
        {
            ArtasErrorCode.FileConflict => saving
                ? "Файл изменился вне мини-IDE. Новые внешние изменения не перезаписаны; обновите файл перед сохранением."
                : "Файл изменился или был удалён вне мини-IDE.",
            ArtasErrorCode.FileTooLarge => "Файл слишком большой для мини-IDE; он не был изменён.",
            ArtasErrorCode.PathUsesUnsafeLink => "Файл проходит через symlink/junction; мини-IDE не редактирует такие пути.",
            ArtasErrorCode.ProtectedPath => "Путь защищён локальной политикой безопасности.",
            ArtasErrorCode.InvalidInput when ex.Message.Contains("UTF-8", StringComparison.OrdinalIgnoreCase) => "Мини-IDE открывает только небольшие текстовые файлы в UTF-8, чтобы не испортить кодировку.",
            _ => (saving ? "Файл не сохранён: " : "Файл не открыт: ") + ex.UserMessage,
        };
    }
}
