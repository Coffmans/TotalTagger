using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TotalTagger.Lookup;

namespace TotalTagger.ViewModels;

/// <summary>Shows copies of the same recording and moves the ones the user picks to the Recycle Bin.</summary>
public sealed partial class DuplicatesWindowViewModel(
    IReadOnlyList<AudioFileRow> files, Func<AudioFileRow, Task> play, Func<AudioFileRow, Task> recycle) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _closed = new();

    public ObservableCollection<DuplicateGroupItem> Groups { get; } = [];

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    /// <summary>One line for each file that could not be moved.</summary>
    [ObservableProperty]
    public partial string Problems { get; private set; } = "";

    public string RecycleText => Checked.Count() switch
    {
        0 => "Move to Recycle Bin",
        1 => "Move 1 file to Recycle Bin",
        var count => $"Move {count} files to Recycle Bin",
    };

    private IEnumerable<DuplicateItem> Checked => Groups.SelectMany(group => group.Files).Where(file => file.IsChecked);

    public async Task SearchAsync()
    {
        IsSearching = true;
        Status = "Comparing files…";
        try
        {
            var byPath = files.DistinctBy(file => file.Path).ToDictionary(file => file.Path);
            var progress = new Progress<double>(value => Progress = value);
            var found = await Task.Run(() => DuplicateFinder.FindAsync([.. files.Select(file => file.Summary)], progress, _closed.Token));
            foreach (var group in found)
            {
                Groups.Add(new DuplicateGroupItem(group.IsSameAudio, group.Files.Select(file => byPath[file.Path]), OnCheckedChanged));
            }

            Status = Describe();
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private Task PlayAsync(DuplicateItem file) => play(file.File);

    private bool CanRecycle => Checked.Any() && !Groups.Any(group => group.IsNothingLeft);

    [RelayCommand(CanExecute = nameof(CanRecycle))]
    private async Task RecycleAsync()
    {
        Problems = "";
        var problems = new List<string>();
        var moved = 0;
        foreach (var file in Checked.ToList())
        {
            try
            {
                await recycle(file.File);
                moved++;
                var group = Groups.First(group => group.Files.Contains(file));
                group.Files.Remove(file);
                if (group.Files.Count < 2) Groups.Remove(group);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{file.File.FileName}: {exception.Message}");
            }
        }

        Status = $"Moved {(moved == 1 ? "1 file" : $"{moved} files")} to the Recycle Bin. {Describe()}";
        Problems = string.Join('\n', problems);
        OnCheckedChanged();
    }

    private string Describe() => Groups.Count switch
    {
        0 => "No duplicates.",
        1 => "1 recording has several files.",
        _ => $"{Groups.Count} recordings have several files.",
    };

    private void OnCheckedChanged()
    {
        OnPropertyChanged(nameof(RecycleText));
        RecycleCommand.NotifyCanExecuteChanged();
    }

    public void Dispose() => _closed.Cancel();
}

/// <summary>Files with the same recording, best quality first.</summary>
public sealed partial class DuplicateGroupItem : ObservableObject
{
    private readonly Action _checkedChanged;

    public DuplicateGroupItem(bool isSameAudio, IEnumerable<AudioFileRow> files, Action checkedChanged)
    {
        _checkedChanged = checkedChanged;
        Files = [.. files.Select(file => new DuplicateItem(file))];
        var named = Files.FirstOrDefault(item => item.File.Title.Length > 0)?.File ?? Files[0].File;
        Heading = named.Artist.Length > 0 ? $"{named.Artist} – {named.Heading}" : named.Heading;
        Reason = isSameAudio ? "Identical audio" : "Same title, artist and length";
        foreach (var file in Files) file.PropertyChanged += (_, _) => OnCheckedChanged();
    }

    public ObservableCollection<DuplicateItem> Files { get; }
    public string Heading { get; }
    public string Reason { get; }

    /// <summary>Every copy is checked, which is surely a mistake.</summary>
    public bool IsNothingLeft => Files.All(file => file.IsChecked);

    [RelayCommand]
    private void KeepBest()
    {
        foreach (var file in Files) file.IsChecked = file != Files[0];
    }

    private void OnCheckedChanged()
    {
        OnPropertyChanged(nameof(IsNothingLeft));
        _checkedChanged();
    }
}

public sealed partial class DuplicateItem(AudioFileRow file) : ObservableObject
{
    public AudioFileRow File => file;
    public string Album => file.Album.Length > 0 ? file.Album : "No album";
    public string Quality => string.Join("  •  ", new[]
    {
        file.Format, DisplayFormat.Bitrate(file.Summary.BitrateKbps, file.Summary.IsVariableBitrate),
        file.DurationText, DisplayFormat.FileSize(file.Summary.FileSizeBytes),
    }.Where(text => text.Length > 0));

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}
