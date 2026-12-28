using HomeVideoLibrary.Core;
using HomeVideoLibrary.UI.Logic;

namespace HomeVideoLibrary.Desktop.ViewModels.Editing;

/// <summary>One video involved in a completed edit (either a newly created output or a source clip), with inline title
/// renaming, preview/open triggers, and optional Trash actions for source clips.</summary>
public sealed class EditableVideoRowViewModel : ViewModelBase
{
    private readonly Func<Guid, string, CancellationToken, Task>? _renameAsync;
    private readonly Func<EditableVideoRowViewModel, Task>? _previewAsync;
    private readonly Func<Guid, Task>? _openAsync;
    private readonly Func<EditableVideoRowViewModel, Task>? _trashAsync;
    private readonly Action? _selectionChanged;
    private readonly string? _adoptTitleSource;
    private readonly string _activePreviewTooltip;
    private string _savedTitle;
    private string _titleDraft;
    private bool _isSaving;
    private bool _isSaved;
    private bool _isTrashed;
    private bool _isSelectedForTrash;
    private bool _isPreviewing;
    private string? _errorMessage;

    public EditableVideoRowViewModel(
        LibraryVideo video,
        string roleBadge,
        bool isOutput,
        Func<Guid, string, CancellationToken, Task>? renameAsync = null,
        Func<EditableVideoRowViewModel, Task>? previewAsync = null,
        Func<Guid, Task>? openAsync = null,
        Func<EditableVideoRowViewModel, Task>? trashAsync = null,
        bool showTrashCheckBox = false,
        bool initiallySelectedForTrash = false,
        Action? selectionChanged = null,
        string? adoptTitleSource = null,
        string? adoptTitleLabel = null,
        string? activePreviewTooltip = null)
    {
        ArgumentNullException.ThrowIfNull(video);
        Id = video.Id;
        Duration = video.Duration;
        RoleBadge = roleBadge;
        IsOutput = isOutput;
        ShowTrashCheckBox = showTrashCheckBox && !isOutput;
        _renameAsync = renameAsync;
        _previewAsync = previewAsync;
        _openAsync = openAsync;
        _trashAsync = trashAsync;
        _selectionChanged = selectionChanged;
        _activePreviewTooltip = activePreviewTooltip ?? "Stop previewing and return to the original video";
        _savedTitle = video.Label;
        _titleDraft = video.Label;
        _isSelectedForTrash = ShowTrashCheckBox && initiallySelectedForTrash;

        SaveTitleCommand = new AsyncCommand(SaveTitleCoreAsync, () => CanSaveTitle,
            onError: exception => ErrorMessage = exception.Message, context: "Rename video");
        ResetTitleCommand = new RelayCommand(ResetTitle, () => !IsTrashed && !IsSaving && (IsDirty || ErrorMessage is not null));
        PreviewCommand = previewAsync is not null
            ? new AsyncCommand(_ => previewAsync(this), () => CanPreview, onError: exception => ErrorMessage = exception.Message, context: "Preview video")
            : null;
        OpenCommand = openAsync is not null
            ? new AsyncCommand(_ => openAsync(Id), () => CanOpen, onError: exception => ErrorMessage = exception.Message, context: "Open video")
            : null;
        TrashCommand = trashAsync is not null && !isOutput
            ? new AsyncCommand(_ => trashAsync(this), () => CanTrash, onError: exception => ErrorMessage = exception.Message, context: PlatformText.MoveToTrash)
            : null;

        if (!string.IsNullOrWhiteSpace(adoptTitleSource) && !string.IsNullOrWhiteSpace(adoptTitleLabel))
        {
            _adoptTitleSource = adoptTitleSource.Trim();
            AdoptTitleLabel = adoptTitleLabel;
            AdoptTitleCommand = new RelayCommand(() =>
            {
                if (!CanAdoptTitle) return;
                TitleDraft = _adoptTitleSource;
            }, () => CanAdoptTitle);
        }
    }

    public Guid Id { get; }
    public TimeSpan Duration { get; }
    public string RoleBadge { get; }
    public bool IsOutput { get; }
    public bool ShowTrashCheckBox { get; }
    public string AccentKey => SpineStyle.For(Id).AccentKey;
    public string DurationText => ScrubTimeline.FormatTimestamp(Duration);

    public string TitleInputName => $"Title for {RoleBadge}";
    public string PreviewButtonName => $"Preview {RoleBadge}: {SavedTitle}";
    public string OpenButtonName => $"Open {RoleBadge}: {SavedTitle}";
    public string TrashButtonName => $"Move {SavedTitle} {PlatformText.ToTrash}";
    public string SelectForTrashName => $"Select {SavedTitle} to move {PlatformText.ToTrash}";
    public string PreviewTooltip => IsPreviewing ? _activePreviewTooltip : "Preview this video right here";

    /// <summary>The title currently persisted in the video's MKV.</summary>
    public string SavedTitle
    {
        get => _savedTitle;
        private set
        {
            if (!SetProperty(ref _savedTitle, value)) return;
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(PreviewButtonName));
            OnPropertyChanged(nameof(OpenButtonName));
            OnPropertyChanged(nameof(TrashButtonName));
            OnPropertyChanged(nameof(SelectForTrashName));
            UpdateCommands();
        }
    }

    /// <summary>Inline editable title text; press Enter or click RENAME to write it to the MKV.</summary>
    public string TitleDraft
    {
        get => _titleDraft;
        set
        {
            var next = value ?? "";
            if (!SetProperty(ref _titleDraft, next)) return;
            IsSaved = false;
            ErrorMessage = null;
            OnPropertyChanged(nameof(IsDirty));
            UpdateCommands();
        }
    }

    public bool IsDirty => !string.Equals(TitleDraft.Trim(), SavedTitle.Trim(), StringComparison.Ordinal);

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!SetProperty(ref _isSaving, value)) return;
            UpdateCommands();
        }
    }

    public bool IsSaved
    {
        get => _isSaved;
        private set
        {
            if (!SetProperty(ref _isSaved, value)) return;
            OnPropertyChanged(nameof(HasStatusRow));
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (!SetProperty(ref _errorMessage, value)) return;
            ResetTitleCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsTrashed
    {
        get => _isTrashed;
        private set
        {
            if (!SetProperty(ref _isTrashed, value)) return;
            if (value)
            {
                IsSelectedForTrash = false;
                IsPreviewing = false;
                ErrorMessage = null;
            }
            OnPropertyChanged(nameof(IsAvailable));
            UpdateCommands();
        }
    }

    public bool IsAvailable => !IsTrashed;

    public bool IsSelectedForTrash
    {
        get => _isSelectedForTrash;
        set
        {
            var next = !IsTrashed && ShowTrashCheckBox && value;
            if (!SetProperty(ref _isSelectedForTrash, next)) return;
            _selectionChanged?.Invoke();
        }
    }

    public bool IsPreviewing
    {
        get => _isPreviewing;
        private set
        {
            if (!SetProperty(ref _isPreviewing, value)) return;
            OnPropertyChanged(nameof(PreviewTooltip));
        }
    }

    public bool CanRename => _renameAsync is not null && !IsTrashed;
    public bool CanEditTitle => CanRename && !IsSaving;
    public bool CanSaveTitle => CanRename && !IsSaving && IsDirty && !string.IsNullOrWhiteSpace(TitleDraft);
    public bool CanPreview => _previewAsync is not null && !IsTrashed && !IsSaving;
    public bool CanOpen => _openAsync is not null && !IsTrashed && !IsSaving;
    public bool CanTrash => _trashAsync is not null && !IsOutput && !IsTrashed && !IsSaving;
    public bool CanAdoptTitle => _adoptTitleSource is not null && CanEditTitle && !string.Equals(TitleDraft.Trim(), _adoptTitleSource, StringComparison.Ordinal);
    public bool HasStatusRow => IsAvailable && (IsSaved || IsSaving || CanAdoptTitle);
    public bool HasActions => IsAvailable && (PreviewCommand is not null || OpenCommand is not null || TrashCommand is not null);

    public string? AdoptTitleLabel { get; }
    public RelayCommand? AdoptTitleCommand { get; }
    public AsyncCommand SaveTitleCommand { get; }
    public RelayCommand ResetTitleCommand { get; }
    public AsyncCommand? PreviewCommand { get; }
    public AsyncCommand? OpenCommand { get; }
    public AsyncCommand? TrashCommand { get; }

    public void SetPreviewing(bool previewing) => IsPreviewing = !IsTrashed && previewing;

    /// <summary>Updates the row from the latest library snapshot. A null <paramref name="current"/> means the video
    /// left the library (for example, it was moved to the Trash).</summary>
    public void SyncFromLibrary(LibraryVideo? current)
    {
        if (current is null)
        {
            IsTrashed = true;
            return;
        }

        if (IsTrashed) IsTrashed = false;
        var label = current.Label;
        var wasDirty = IsDirty;
        var titleChanged = !string.Equals(_savedTitle, label, StringComparison.Ordinal);
        var draftChanged = !wasDirty && !string.Equals(_titleDraft, label, StringComparison.Ordinal);
        if (!titleChanged && !draftChanged) return;

        _savedTitle = label;
        if (draftChanged) _titleDraft = label;

        if (titleChanged)
        {
            OnPropertyChanged(nameof(SavedTitle));
            OnPropertyChanged(nameof(TrashButtonName));
            OnPropertyChanged(nameof(SelectForTrashName));
        }
        if (draftChanged) OnPropertyChanged(nameof(TitleDraft));
        OnPropertyChanged(nameof(IsDirty));
        UpdateCommands();
    }

    private async Task SaveTitleCoreAsync(CancellationToken cancellationToken)
    {
        if (_renameAsync is null || IsTrashed) return;
        var trimmed = TitleDraft.Trim();
        if (trimmed.Length == 0)
        {
            ErrorMessage = "Enter a title before renaming.";
            return;
        }

        ErrorMessage = null;
        IsSaving = true;
        try
        {
            await _renameAsync(Id, trimmed, cancellationToken);
            if (IsTrashed) return;
            _savedTitle = trimmed;
            OnPropertyChanged(nameof(SavedTitle));
            OnPropertyChanged(nameof(TrashButtonName));
            OnPropertyChanged(nameof(SelectForTrashName));
            if (!string.Equals(_titleDraft, trimmed, StringComparison.Ordinal))
            {
                _titleDraft = trimmed;
                OnPropertyChanged(nameof(TitleDraft));
            }
            IsSaved = true;
            OnPropertyChanged(nameof(IsDirty));
        }
        finally
        {
            IsSaving = false;
        }
    }

    private void ResetTitle()
    {
        if (IsTrashed || IsSaving) return;
        _titleDraft = _savedTitle;
        ErrorMessage = null;
        IsSaved = false;
        OnPropertyChanged(nameof(TitleDraft));
        OnPropertyChanged(nameof(IsDirty));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        OnPropertyChanged(nameof(CanRename));
        OnPropertyChanged(nameof(CanEditTitle));
        OnPropertyChanged(nameof(CanSaveTitle));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(CanTrash));
        OnPropertyChanged(nameof(CanAdoptTitle));
        OnPropertyChanged(nameof(HasStatusRow));
        OnPropertyChanged(nameof(HasActions));
        SaveTitleCommand.RaiseCanExecuteChanged();
        ResetTitleCommand.RaiseCanExecuteChanged();
        PreviewCommand?.RaiseCanExecuteChanged();
        OpenCommand?.RaiseCanExecuteChanged();
        TrashCommand?.RaiseCanExecuteChanged();
        AdoptTitleCommand?.RaiseCanExecuteChanged();
    }
}
