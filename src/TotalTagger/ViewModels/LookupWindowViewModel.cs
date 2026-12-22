using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TotalTagger.Lookup;

namespace TotalTagger.ViewModels;

/// <summary>Finds tags for one file and lets the user choose which to use.</summary>
public sealed partial class LookupWindowViewModel : ObservableObject, IDisposable
{
    private readonly AudioFileDetails _details;
    private readonly TagLookup _lookup;
    private readonly Func<TagEdits, Task> _save;
    private readonly CancellationTokenSource _closed = new();
    private readonly Bitmap? _currentCover;
    private readonly bool _hasCover;

    /// <param name="save">Saves the edits. Throws <see cref="TagSaveException"/> when that is not possible.</param>
    public LookupWindowViewModel(AudioFileDetails details, TagLookup lookup, Func<TagEdits, Task> save)
    {
        (_details, _lookup, _save) = (details, lookup, save);
        var query = TrackQuery.FromFile(details.Summary);
        (Title, Artist, Album) = (query.Title, query.Artist, query.Album);

        var cover = details.Artwork.FirstOrDefault(item => item.Type == "Front cover") ?? details.Artwork.FirstOrDefault();
        _currentCover = Comparison.Decode(cover?.Data);
        _hasCover = cover is not null;
    }

    /// <summary>The tags were saved, so the window can close.</summary>
    public event Action? Saved;

    public string FileName => _details.Summary.FileName;
    public string DurationText => DisplayFormat.Duration(_details.Summary.Duration);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string Artist { get; set; }

    [ObservableProperty]
    public partial string Album { get; set; }

    public ObservableCollection<MatchItem> Matches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial MatchItem? SelectedMatch { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial Comparison? Comparison { get; private set; }

    /// <summary>The rest of the selected match is still being fetched.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SearchCommand), nameof(RecognizeCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>Why the last attempt to save did not succeed.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    public bool HasSelection => SelectedMatch is not null;

    private bool CanSearch => Title.Trim().Length > 0 && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        SelectedMatch = null;
        Matches.Clear();
        Error = null;
        Status = "Searching…";
        try
        {
            var query = new TrackQuery(Title.Trim(), Artist.Trim(), Album.Trim(), _details.Summary.Duration);
            var problems = new List<string>();
            await foreach (var answer in _lookup.SearchEachAsync(query, _closed.Token))
            {
                problems.AddRange(answer.Problems);
                foreach (var match in answer.Matches) Insert(match);
            }

            var count = Matches.Count switch { 0 => "No matches found.", 1 => "1 match.", _ => $"{Matches.Count} matches." };
            Status = string.Join(" ", [count, .. problems]);
            SelectedMatch ??= Matches.FirstOrDefault(); // Unless one was selected during the search.
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
    }

    private bool CanRecognize => !IsSaving;

    /// <summary>Adds what the file sounds like to the matches.</summary>
    [RelayCommand(CanExecute = nameof(CanRecognize))]
    private async Task RecognizeAsync()
    {
        Error = null;
        Status = "Listening to the file…";
        try
        {
            var found = await _lookup.RecognizeAsync(_details.Summary, _closed.Token);
            foreach (var match in found)
            {
                // The search may have found it too.
                if (Matches.FirstOrDefault(item => IsSame(item.Match, match)) is { } known) Matches.Remove(known);
                Insert(match);
            }

            Status = found.Count == 0 ? "AcoustID does not know this recording." : $"This sounds like {found[0][EditableTag.Artist]} – {found[0][EditableTag.Title]}.";
            if (found.Count > 0) SelectedMatch = Matches.First(item => item.Match == found[0]);
        }
        catch (LookupException exception)
        {
            Status = "";
            Error = exception.Message;
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }

        static bool IsSame(Match first, Match second) => first.Source == second.Source && first.Id == second.Id
            && first[EditableTag.Title] == second[EditableTag.Title];
    }

    private void Insert(Match match)
    {
        var index = 0;
        while (index < Matches.Count && _lookup.Compare(Matches[index].Match, match) <= 0) index++;
        Matches.Insert(index, new MatchItem(match));
    }

    private bool CanSave => !IsSaving && !IsLoading && Comparison is { ChangeCount: > 0 };

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        Error = null;
        try
        {
            CoverEdit? cover = null;
            if (Comparison!.UseCover)
            {
                var image = await _lookup.DownloadCoverAsync(SelectedMatch!.Match, thumbnail: false, _closed.Token);
                if (image is null)
                {
                    Error = "The cover could not be downloaded, so nothing was saved. Try again, or clear its check box.";
                    return;
                }

                cover = new CoverEdit(image);
            }

            await _save(new TagEdits { Values = Comparison.ChosenValues, Cover = cover });
            Saved?.Invoke();
        }
        catch (TagSaveException exception)
        {
            Error = exception.Message;
        }
        catch (OperationCanceledException)
        {
            // The window was closed while the cover was being downloaded.
        }
        finally
        {
            IsSaving = false;
        }
    }

    partial void OnSelectedMatchChanged(MatchItem? value)
    {
        Error = null;
        Comparison = value is null ? null : Compare(value.Match);
        if (value is not null) _ = CompleteAsync(value);
        else IsLoading = false;
    }

    private Comparison Compare(Match match, Comparison? earlier = null)
    {
        var comparison = new Comparison(_details.Editable, _hasCover, match, earlier) { CurrentCover = _currentCover };
        comparison.Changed += SaveCommand.NotifyCanExecuteChanged;
        return comparison;
    }

    private async Task CompleteAsync(MatchItem item)
    {
        IsLoading = true;
        try
        {
            var problem = "";
            try
            {
                item.Match = await _lookup.CompleteAsync(item.Match, _closed.Token);
            }
            catch (LookupException exception)
            {
                problem = $"Some tags are missing. {exception.Message}";
            }

            // Another match may have been selected meanwhile.
            if (SelectedMatch != item) return;

            // Boxes may have been checked or cleared while the rest was on its way.
            var comparison = Comparison = Compare(item.Match, Comparison);
            if (problem.Length > 0) Error = problem;
            await comparison.LoadCoverAsync(_lookup, _closed.Token);
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        finally
        {
            if (SelectedMatch == item) IsLoading = false;
        }
    }

    public void Dispose() => _closed.Cancel();
}

/// <summary>One row of the list of matches.</summary>
public sealed class MatchItem(Match match)
{
    public Match Match { get; set; } = match;

    public string Source => Match.Source;
    public string Heading => $"{Match[EditableTag.Artist]} – {Match[EditableTag.Title]}";
    public string Details => string.Join("  •  ", new[]
    {
        Match[EditableTag.Album], Match[EditableTag.Year], Match.Duration > TimeSpan.Zero ? DisplayFormat.Duration(Match.Duration) : "",
    }.Where(text => text.Length > 0));

    public string ScoreText => $"{Match.Score * 100:0}%";
    public string ConfidenceText => Match.Confidence switch
    {
        Confidence.Strong => "Strong match",
        Confidence.Possible => "Possible match",
        _ => "Weak match",
    };
}
