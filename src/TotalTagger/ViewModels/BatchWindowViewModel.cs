using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TotalTagger.Lookup;
using TotalTagger.Undo;

namespace TotalTagger.ViewModels;

public delegate Task SaveFile(AudioFileRow file, AudioFileDetails original, TagEdits edits, UndoOperation undo);

/// <summary>Looks up many files, and saves what the user agrees with.</summary>
public sealed partial class BatchWindowViewModel : ObservableObject, IDisposable
{
    private readonly TagLookup _lookup;
    private readonly SaveFile _save;
    private readonly Func<UndoOperation> _beginUndo;
    private readonly Dictionary<string, byte[]?> _covers = [];
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _work;

    public BatchWindowViewModel(IReadOnlyList<AudioFileRow> files, TagLookup lookup, SaveFile save, Func<UndoOperation> beginUndo)
    {
        (_lookup, _save, _beginUndo) = (lookup, save, beginUndo);
        Items = [.. files.DistinctBy(file => file.Path).Select(file => new BatchItem(file))];
        VisibleItems = [.. Items];
    }

    public IReadOnlyList<BatchItem> Items { get; }

    /// <summary>The items that pass the filter.</summary>
    public ObservableCollection<BatchItem> VisibleItems { get; }

    /// <summary>The state to show, or null for all.</summary>
    [ObservableProperty]
    public partial BatchState? Filter { get; set; }

    [ObservableProperty]
    public partial BatchItem? SelectedItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(StopCommand))]
    public partial bool IsSearching { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(StopCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    public bool IsBusy => IsSearching || IsSaving;
    public string AllText => $"All ({Items.Count})";
    public string StrongText => $"Strong ({Count(BatchState.Strong)})";
    public string ReviewText => $"Needs review ({Count(BatchState.Review)})";
    public string NoMatchText => $"No match ({Count(BatchState.NoMatch)})";
    public string SaveText => FilesToSave switch { 0 => "Save", 1 => "Save 1 file", var count => $"Save {count} files" };

    private int FilesToSave => Items.Count(item => item.ChangeCount > 0);

    public async Task SearchAsync()
    {
        IsSearching = true;
        var problems = new List<string>();
        var done = 0;
        var token = StartWork();
        try
        {
            Status = $"Looking up {Items.Count} files…";
            var byPath = Items.ToDictionary(item => item.File.Path);
            await foreach (var answer in _lookup.CreateBatch().SearchAsync(Items.Select(item => item.File.Summary), token))
            {
                problems.AddRange(answer.Problems);
                foreach (var found in answer.Files)
                {
                    var item = byPath[found.File.Path];
                    if (found.Match is null)
                    {
                        item.State = BatchState.NoMatch;
                    }
                    else
                    {
                        // Pictures can be large, so only remember whether there is one.
                        var details = await Task.Run(() => AudioFileReader.ReadDetails(found.File.Path), token);
                        var comparison = new Comparison(details.Editable, details.Artwork.Count > 0, found.Match);
                        comparison.Changed += OnChoicesChanged;
                        item.Show(details.Editable, comparison);
                        if (item == SelectedItem) _ = LoadCoversAsync(item);
                    }

                    done++;
                }

                Progress = (double)done / Items.Count;
                Status = $"Looked up {done} of {Items.Count}";
                ShowItems();
            }

            Status = $"Looked up {Items.Count} files.";
        }
        catch (OperationCanceledException)
        {
            Status = $"Stopped after {done} of {Items.Count} files.";
        }
        finally
        {
            Status = string.Join(" ", [Status, .. problems.Distinct()]);
            IsSearching = false;
        }
    }

    private bool CanSave => !IsBusy && FilesToSave > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        var items = Items.Where(item => item.ChangeCount > 0).ToList();
        var undo = _beginUndo();
        var (saved, failed) = (0, 0);
        var ending = "";
        var token = StartWork();
        try
        {
            foreach (var item in items)
            {
                Status = $"Saving {saved + failed + 1} of {items.Count}";
                Progress = (double)(saved + failed) / items.Count;
                token.ThrowIfCancellationRequested();
                try
                {
                    await SaveAsync(item, undo, token);
                    saved++;
                }
                catch (TagSaveException exception)
                {
                    item.Fail(exception.Message);
                    failed++;
                }

                ShowItems();
            }
        }
        catch (OperationCanceledException)
        {
            ending = $" Stopped, so {items.Count - saved - failed} were not saved.";
        }
        finally
        {
            Status = $"Saved {(saved == 1 ? "1 file" : $"{saved} files")}.{(failed > 0 ? $" {failed} could not be saved." : "")}{ending}";
            IsSaving = false;
            ShowItems();
        }
    }

    private async Task SaveAsync(BatchItem item, UndoOperation undo, CancellationToken cancellationToken)
    {
        var comparison = item.Comparison!;
        var cover = comparison.UseCover ? await DownloadCoverAsync(comparison.Match, cancellationToken) : null;
        var details = await Task.Run(() => AudioFileReader.ReadDetails(item.File.Path), CancellationToken.None);
        if (details.Summary.Error is not null || !item.HasTags(details.Editable))
        {
            throw new TagSaveException("Another program has changed this file. Look it up again.");
        }

        var edits = new TagEdits { Values = comparison.ChosenValues, Cover = cover is null ? null : new CoverEdit(cover) };
        if (!edits.IsEmpty) await _save(item.File, details, edits, undo);
        item.Finish(comparison.UseCover && cover is null ? "The cover could not be downloaded." : "");
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Stop() => _work?.Cancel();

    /// <summary>For a file that was saved on its own.</summary>
    public void MarkAsSaved(BatchItem item)
    {
        item.Finish("");
        ShowItems();
    }

    private CancellationToken StartWork()
    {
        Progress = 0;
        _work = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        return _work.Token;
    }

    // The files of an album have the same cover.
    private async Task<byte[]?> DownloadCoverAsync(Match match, CancellationToken cancellationToken)
    {
        var key = match.Covers[0].Full;
        if (!_covers.TryGetValue(key, out var cover))
        {
            cover = _covers[key] = await _lookup.DownloadCoverAsync(match, thumbnail: false, cancellationToken);
        }

        return cover;
    }

    private int Count(BatchState state) => Items.Count(item => item.State == state);

    private void OnChoicesChanged()
    {
        OnPropertyChanged(nameof(SaveText));
        SaveCommand.NotifyCanExecuteChanged();
    }

    // Changes only what is different, so that the list keeps its position and selection.
    private void ShowItems()
    {
        var index = 0;
        foreach (var item in Items)
        {
            var isShown = index < VisibleItems.Count && VisibleItems[index] == item;
            var shouldShow = Filter is null || item.State == Filter;
            if (isShown && !shouldShow) VisibleItems.RemoveAt(index);
            else if (!isShown && shouldShow) VisibleItems.Insert(index, item);
            if (shouldShow) index++;
        }

        OnPropertyChanged(nameof(StrongText));
        OnPropertyChanged(nameof(ReviewText));
        OnPropertyChanged(nameof(NoMatchText));
        OnChoicesChanged();
    }

    partial void OnFilterChanged(BatchState? value) => ShowItems();

    partial void OnSelectedItemChanged(BatchItem? value)
    {
        if (value is not null) _ = LoadCoversAsync(value);
    }

    private async Task LoadCoversAsync(BatchItem item)
    {
        if (item.Comparison is not { } comparison) return;
        try
        {
            comparison.CurrentCover ??= Comparison.Decode(await Task.Run(() => AudioFileReader.ReadCover(item.File.Path)));
            await comparison.LoadCoverAsync(_lookup, _closed.Token);
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
    }

    public void Dispose() => _closed.Cancel();
}

public enum BatchState
{
    Waiting,
    Strong,
    Review,
    NoMatch,
    Saved,
    Failed,
}

/// <summary>One file of a batch.</summary>
public sealed partial class BatchItem(AudioFileRow file) : ObservableObject
{
    private IReadOnlyDictionary<EditableTag, string> _tags = new Dictionary<EditableTag, string>();

    public AudioFileRow File => file;
    public string FileName => file.FileName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(ChangeCount), nameof(ChangeText), nameof(IsDone))]
    public partial BatchState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchText), nameof(HasComparison))]
    public partial Comparison? Comparison { get; private set; }

    /// <summary>What went wrong.</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = "";

    public bool HasComparison => Comparison is not null;
    public bool IsDone => State == BatchState.Saved;

    public string MatchText => Comparison?.Match is { } match
        ? string.Join("  •  ", new[] { $"{match[EditableTag.Artist]} – {match[EditableTag.Title]}", match[EditableTag.Album], match.Source }
            .Where(text => text.Length > 0))
        : "";

    public string StateText => State switch
    {
        BatchState.Waiting => "Waiting",
        BatchState.Strong => "Strong match",
        BatchState.Review => "Needs review",
        BatchState.NoMatch => "No match",
        BatchState.Saved => "Saved",
        _ => "Not saved",
    };

    public int ChangeCount => State is BatchState.Strong or BatchState.Review or BatchState.Failed ? Comparison?.ChangeCount ?? 0 : 0;

    public string ChangeText => State is BatchState.Strong or BatchState.Review or BatchState.Failed
        ? ChangeCount switch { 0 => "Nothing checked", 1 => "1 change", var count => $"{count} changes" }
        : "";

    internal void Show(IReadOnlyDictionary<EditableTag, string> tags, Comparison comparison)
    {
        _tags = tags;
        Comparison = comparison;
        comparison.Changed += () =>
        {
            OnPropertyChanged(nameof(ChangeCount));
            OnPropertyChanged(nameof(ChangeText));
        };
        State = comparison.Match.Confidence == Confidence.Strong ? BatchState.Strong : BatchState.Review;
    }

    internal bool HasTags(IReadOnlyDictionary<EditableTag, string> tags) => _tags.All(pair => tags.GetValueOrDefault(pair.Key, "") == pair.Value);

    internal void Finish(string message) => (Message, Comparison, State) = (message, null, BatchState.Saved);

    internal void Fail(string message) => (Message, State) = (message, BatchState.Failed);
}
