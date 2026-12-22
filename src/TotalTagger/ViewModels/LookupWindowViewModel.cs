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
    private const int CoverWidth = 240;

    private static readonly EditableTag[] ShownTags =
    [
        EditableTag.Title, EditableTag.Artist, EditableTag.Album, EditableTag.AlbumArtist, EditableTag.TrackNumber,
        EditableTag.TrackTotal, EditableTag.DiscNumber, EditableTag.DiscTotal, EditableTag.Year, EditableTag.Genre, EditableTag.Isrc,
    ];

    private readonly AudioFileDetails _details;
    private readonly TagLookup _lookup;
    private readonly Func<TagEdits, Task> _save;
    private readonly CancellationTokenSource _closed = new();

    /// <param name="save">Saves the edits. Throws <see cref="TagSaveException"/> when that is not possible.</param>
    public LookupWindowViewModel(AudioFileDetails details, TagLookup lookup, Func<TagEdits, Task> save)
    {
        (_details, _lookup, _save) = (details, lookup, save);
        var query = TrackQuery.FromFile(details.Summary);
        (Title, Artist, Album) = (query.Title, query.Artist, query.Album);

        var cover = details.Artwork.FirstOrDefault(item => item.Type == "Front cover") ?? details.Artwork.FirstOrDefault();
        CurrentCover = Decode(cover?.Data);
        HasCurrentCover = cover is not null;
    }

    /// <summary>The tags were saved, so the window can close.</summary>
    public event Action? Saved;

    public string FileName => _details.Summary.FileName;
    public string DurationText => DisplayFormat.Duration(_details.Summary.Duration);
    public Bitmap? CurrentCover { get; }
    private bool HasCurrentCover { get; }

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
    public partial IReadOnlyList<FieldChoice> Fields { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewCover))]
    public partial Bitmap? NewCover { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool UseCover { get; set; }

    /// <summary>The rest of the selected match is still being fetched.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SearchCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>Why the last attempt to save did not succeed.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    public bool HasSelection => SelectedMatch is not null;
    public bool HasNewCover => NewCover is not null;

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

    private void Insert(Match match)
    {
        var index = 0;
        while (index < Matches.Count && _lookup.Compare(Matches[index].Match, match) <= 0) index++;
        Matches.Insert(index, new MatchItem(match));
    }

    private bool CanSave => !IsSaving && !IsLoading && HasSelection && (UseCover || Fields.Any(item => item.IsChosen));

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsSaving = true;
        Error = null;
        try
        {
            CoverEdit? cover = null;
            if (UseCover)
            {
                var image = await _lookup.DownloadCoverAsync(SelectedMatch!.Match, thumbnail: false, _closed.Token);
                if (image is null)
                {
                    Error = "The cover could not be downloaded, so nothing was saved. Try again, or clear its check box.";
                    return;
                }

                cover = new CoverEdit(image);
            }

            var values = Fields.Where(field => field.IsChosen).ToDictionary(field => field.Tag, field => field.NewValue);
            await _save(new TagEdits { Values = values, Cover = cover });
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

    [RelayCommand]
    private void ChooseAll() => Choose(true);

    [RelayCommand]
    private void ChooseNone() => Choose(false);

    private void Choose(bool value)
    {
        foreach (var field in Fields.Where(field => field.IsDifferent)) field.IsChosen = value;
        UseCover = value && HasNewCover;
    }

    partial void OnSelectedMatchChanged(MatchItem? value)
    {
        Error = null;
        NewCover = null;
        UseCover = false;
        ShowFields(value);
        if (value is not null) _ = CompleteAsync(value);
        else IsLoading = false;
    }

    private async Task CompleteAsync(MatchItem item)
    {
        IsLoading = true;
        var problem = "";
        try
        {
            var cover = _lookup.DownloadCoverAsync(item.Match, thumbnail: true, _closed.Token);
            try
            {
                if (!item.IsComplete)
                {
                    item.Match = await _lookup.CompleteAsync(item.Match, _closed.Token);
                    item.IsComplete = true;
                }
            }
            catch (LookupException exception)
            {
                problem = $"Some tags are missing. {exception.Message}";
            }

            // Another match may have been selected meanwhile.
            if (SelectedMatch == item)
            {
                // Boxes may have been checked or cleared while the rest was on its way.
                ShowFields(item, keepChoices: true);
                if (problem.Length > 0) Error = problem;
            }

            var image = Decode(await cover);
            if (SelectedMatch != item) return;
            NewCover = image;
            UseCover = image is not null && !HasCurrentCover && item.Match.Confidence == Confidence.Strong;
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

    // Only a strong match is chosen for the user. Genre is a matter of taste, so one that is there is kept.
    private void ShowFields(MatchItem? item, bool keepChoices = false)
    {
        foreach (var field in Fields) field.PropertyChanged -= OnFieldChanged;
        var earlier = keepChoices ? Fields : [];
        Fields = item is null ? [] :
        [
            .. ShownTags.Select(tag =>
            {
                var field = new FieldChoice(tag, _details.Editable.GetValueOrDefault(tag, ""), item.Match[tag]);
                field.IsChosen = field.IsDifferent && item.Match.Confidence == Confidence.Strong
                    && (tag != EditableTag.Genre || field.CurrentValue.Length == 0);
                if (earlier.FirstOrDefault(old => old.Tag == tag && old.NewValue == field.NewValue) is { } old) field.IsChosen = old.IsChosen;
                return field;
            }),
        ];
        foreach (var field in Fields) field.PropertyChanged += OnFieldChanged;
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void OnFieldChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => SaveCommand.NotifyCanExecuteChanged();

    private static Bitmap? Decode(byte[]? data)
    {
        if (data is not { Length: > 0 }) return null;
        try
        {
            using var stream = new MemoryStream(data);
            return Bitmap.DecodeToWidth(stream, CoverWidth);
        }
        catch (Exception)
        {
            return null; // Damaged.
        }
    }

    public void Dispose() => _closed.Cancel();
}

/// <summary>One row of the list of matches.</summary>
public sealed class MatchItem(Match match)
{
    public Match Match { get; set; } = match;
    public bool IsComplete { get; set; }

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

/// <summary>The current and the suggested value of one tag.</summary>
public sealed partial class FieldChoice(EditableTag tag, string currentValue, string newValue) : ObservableObject
{
    public EditableTag Tag => tag;
    public string Name => TagEdits.NameOf(tag);
    public string CurrentValue => currentValue;
    public string NewValue => newValue;
    public bool IsDifferent => newValue.Length > 0 && Simplify(newValue) != Simplify(currentValue);

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    // Many files say "04" for track 4.
    private string Simplify(string value) => TagEdits.IsNumber(tag) ? value.TrimStart('0') : value;
}
