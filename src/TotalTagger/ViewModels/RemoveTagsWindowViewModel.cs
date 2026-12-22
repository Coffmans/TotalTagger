using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TotalTagger.Undo;

namespace TotalTagger.ViewModels;

/// <summary>Asks before removing every tag, then does it.</summary>
public sealed partial class RemoveTagsWindowViewModel(
    IReadOnlyList<AudioFileRow> files, Func<AudioFileRow, UndoOperation, Task> remove, Func<UndoOperation> beginUndo) : ObservableObject
{
    private bool _isStopping;

    public string Question => files.Count == 1
        ? $"Remove every tag and picture from {files[0].FileName}?"
        : $"Remove every tag and picture from {files.Count} files?";

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>One line for each file that still has its tags.</summary>
    [ObservableProperty]
    public partial string Problems { get; private set; } = "";

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial bool IsDone { get; private set; }

    private bool CanRemove => !IsDone;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        var undo = beginUndo();
        var removed = 0;
        var problems = new List<string>();
        foreach (var file in files)
        {
            if (_isStopping) break;
            Status = $"File {removed + problems.Count + 1} of {files.Count}";
            Progress = (double)(removed + problems.Count) / files.Count;
            try
            {
                await remove(file, undo);
                removed++;
            }
            catch (TagSaveException exception)
            {
                problems.Add($"{file.FileName}: {exception.Message}");
            }
        }

        Status = $"Removed the tags from {(removed == 1 ? "1 file" : $"{removed} files")}."
            + (_isStopping ? " Stopped before the rest." : "");
        Problems = string.Join('\n', problems);
        IsDone = true;
    }

    [RelayCommand]
    private void Stop() => _isStopping = true;
}
