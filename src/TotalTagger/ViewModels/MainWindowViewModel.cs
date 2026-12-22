using System.Collections.ObjectModel;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TagDisplay.Playback;
using TotalTagger.Lookup;
using TotalTagger.Undo;

namespace TotalTagger.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly TagLookup _lookup;
    private readonly UndoStore _undo;
    private readonly ObservableCollection<AudioFileRow> _rows = [];
    private IReadOnlyList<string> _openPaths = [];
    private CancellationTokenSource? _scan;

    public MainWindowViewModel(IAudioPlayer player, TagLookup lookup, UndoStore undo)
    {
        (_lookup, _undo) = (lookup, undo);
        Player = new PlayerViewModel(player);
        Files = new DataGridCollectionView(_rows) { Filter = IsVisible };
    }

    /// <summary>The rows after sorting and filtering.</summary>
    public DataGridCollectionView Files { get; }

    public PlayerViewModel Player { get; }

    [ObservableProperty]
    public partial string Location { get; set; } = "";

    /// <summary>On by default, because a music library is usually a folder per artist and album.</summary>
    [ObservableProperty]
    public partial bool IncludeSubfolders { get; set; } = true;

    [ObservableProperty]
    public partial string FilterText { get; set; } = "";

    [ObservableProperty]
    public partial string Status { get; set; } = "Open a folder or drop audio files here";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelScanCommand))]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial double ScanProgress { get; set; }

    [ObservableProperty]
    public partial bool HasFiles { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlaySelectedCommand))]
    [NotifyPropertyChangedFor(nameof(CanLookUp))]
    public partial AudioFileRow? SelectedFile { get; set; }

    /// <summary>Replaces the list with the audio files found in the given files and folders.</summary>
    public async Task OpenAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;

        _scan?.Cancel();
        var scan = new CancellationTokenSource();
        _scan = scan;

        _openPaths = paths;
        var root = paths.Count == 1 && Directory.Exists(paths[0]) ? paths[0] : null;
        Location = paths.Count == 1 ? paths[0] : $"{paths.Count} items";
        SelectedFile = null;
        _rows.Clear();
        HasFiles = false;
        ScanProgress = 0;
        IsScanning = true;
        Status = "Looking for audio files…";

        try
        {
            await foreach (var batch in AudioScanner.ScanAsync(paths, IncludeSubfolders, scan.Token))
            {
                // A newer scan owns the list now.
                if (_scan != scan) return;

                foreach (var file in batch.Files) _rows.Add(new AudioFileRow(file, DescribeFolder(file, root)));
                HasFiles = _rows.Count > 0;
                ScanProgress = batch.Total == 0 ? 1 : (double)batch.Completed / batch.Total;
                Status = $"Reading {batch.Completed} of {batch.Total}";
            }

            if (_scan == scan) Status = DescribeResult();
        }
        catch (OperationCanceledException)
        {
            if (_scan == scan) Status = $"Stopped. {DescribeResult()}";
        }
        catch (Exception exception)
        {
            if (_scan == scan) Status = $"Could not open {Location}: {exception.Message}";
        }
        finally
        {
            if (_scan == scan)
            {
                _scan = null;
                IsScanning = false;
            }

            scan.Dispose();
        }
    }

    [RelayCommand(CanExecute = nameof(IsScanning))]
    private void CancelScan() => _scan?.Cancel();

    /// <summary>Every selected row, while <see cref="SelectedFile"/> is only the first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLookUp))]
    public partial IReadOnlyList<AudioFileRow> SelectedFiles { get; set; } = [];

    /// <summary>Unreadable files cannot be tagged.</summary>
    public IReadOnlyList<AudioFileRow> FilesToLookUp =>
        [.. (SelectedFiles.Count > 0 ? SelectedFiles : SelectedFile is { } file ? [file] : []).Where(row => row.IsPlayable)];

    public bool CanLookUp => FilesToLookUp.Count > 0;

    private bool CanPlaySelected => SelectedFile is { IsPlayable: true };

    [RelayCommand(CanExecute = nameof(CanPlaySelected))]
    private Task PlaySelectedAsync() => Player.PlayOrPauseAsync(SelectedFile!);

    /// <summary>Reads everything about a file, ready to be compared with what the services know.</summary>
    public async Task<LookupWindowViewModel> LookUpAsync(AudioFileRow file)
    {
        var details = await Task.Run(() => AudioFileReader.ReadDetails(file.Path));
        return new LookupWindowViewModel(details, _lookup, edits => SaveAsync(file, details, edits, _undo.Begin()));
    }

    public BatchWindowViewModel LookUpBatch(IReadOnlyList<AudioFileRow> files) => new(files, _lookup, SaveAsync, _undo.Begin);

    public UndoWindowViewModel ShowUndo() => new(_undo, UndoAsync);

    private async Task SaveAsync(AudioFileRow file, AudioFileDetails original, TagEdits edits, UndoOperation undo)
    {
        await Player.WithFileClosedAsync(file, async () =>
        {
            var saved = await Task.Run(() =>
            {
                undo.Record(original, edits);
                return TagWriter.Save(original, edits);
            });
            file.Update(saved.Summary);
            return saved;
        });
        Player.Refresh();
        Status = $"Saved {file.FileName}";
    }

    // Returns what could not be brought back, or null.
    private async Task<string?> UndoAsync(UndoOperation operation, UndoFile file)
    {
        if (!File.Exists(file.Path)) return "The file is no longer there.";

        var row = _rows.FirstOrDefault(row => Path.GetFullPath(row.Path) == file.Path);
        return row is null ? (await UndoNowAsync()).Problem : await Player.WithFileClosedAsync(row, async () =>
        {
            var (saved, problem) = await UndoNowAsync();
            if (saved is not null) row.Update(saved);
            Player.Refresh();
            return problem;
        });

        Task<(AudioFileSummary? Saved, string? Problem)> UndoNowAsync() => Task.Run<(AudioFileSummary?, string?)>(() =>
        {
            var current = AudioFileReader.ReadDetails(file.Path);
            if (operation.CreatePlan(file, current) is not { } plan) return (null, "The file was changed again since.");
            var saved = TagWriter.Save(current, plan.Edits).Summary;
            return (saved, plan.Lost.Count == 0 ? null : $"The old value cannot be written back: {string.Join(", ", plan.Lost)}.");
        });
    }

    private static string DescribeFolder(AudioFileSummary file, string? root)
    {
        if (root is null) return file.Folder;
        var folder = Path.GetRelativePath(root, file.Folder);
        return folder == "." ? "" : folder;
    }

    private string DescribeResult()
    {
        if (_rows.Count == 0) return "No audio files found";

        var unreadable = _rows.Count(row => !row.IsPlayable);
        var text = _rows.Count == 1 ? "1 file" : $"{_rows.Count} files";
        return unreadable == 0 ? text : $"{text}, {unreadable} unreadable";
    }

    private bool IsVisible(object item) =>
        FilterText.Trim() is not { Length: > 0 } filter || ((AudioFileRow)item).Matches(filter);

    partial void OnFilterTextChanged(string value) => Files.Refresh();

    partial void OnIncludeSubfoldersChanged(bool value)
    {
        if (_openPaths.Any(Directory.Exists)) _ = OpenAsync(_openPaths);
    }
}
