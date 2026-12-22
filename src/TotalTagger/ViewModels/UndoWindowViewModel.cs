using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TotalTagger.Undo;

namespace TotalTagger.ViewModels;

/// <summary>Lists earlier saves and undoes them.</summary>
public sealed partial class UndoWindowViewModel(UndoStore store, Func<UndoOperation, UndoFile, Task<string?>> undo) : ObservableObject
{
    public ObservableCollection<UndoItem> Items { get; } =
        [.. store.Load().Select(operation => new UndoItem(operation))];

    public bool IsEmpty => Items.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    public partial UndoItem? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>One line for each file that did not get its old tags back.</summary>
    [ObservableProperty]
    public partial string Problems { get; private set; } = "";

    private bool CanUndo => SelectedItem is not null;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        var item = SelectedItem!;
        var (restored, canRetry) = (0, false);
        var problems = new List<string>();
        Problems = "";

        // Newest first, in case a file is in here twice.
        var files = item.Operation.Files.Reverse().ToList();
        foreach (var file in files)
        {
            Status = $"Undoing {restored + problems.Count + 1} of {files.Count}";
            string? problem;
            try
            {
                problem = await undo(item.Operation, file);
            }
            catch (Exception exception) when (exception is TagSaveException or IOException or UnauthorizedAccessException)
            {
                problem = exception.Message;
                canRetry = true;
            }

            if (problem is null) restored++;
            else problems.Add($"{Path.GetFileName(file.Path)}: {problem}");
        }

        Problems = string.Join('\n', problems);
        Status = $"{(restored == 1 ? "1 file has" : $"{restored} files have")} the old tags again.";
        if (problems.Count > 0) Status += $" {problems.Count} did not get all of them back:";

        // For example, another program was using one of the files.
        if (canRetry) return;
        Items.Remove(item);
        OnPropertyChanged(nameof(IsEmpty));
        try
        {
            await Task.Run(item.Operation.Delete);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It stays in the list next time, and undoing it again does no harm.
        }
    }
}

public sealed class UndoItem(UndoOperation operation)
{
    public UndoOperation Operation => operation;
    public string Time => operation.Time.ToString("g", CultureInfo.CurrentCulture);
    public string Count => operation.Files.Count == 1 ? "1 file" : $"{operation.Files.Count} files";
    public string Names => string.Join(", ", operation.Files.Take(5).Select(file => Path.GetFileName(file.Path)))
        + (operation.Files.Count > 5 ? "…" : "");
}
