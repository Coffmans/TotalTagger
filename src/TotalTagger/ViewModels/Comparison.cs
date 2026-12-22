using System.ComponentModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TagDisplay.Core;
using TotalTagger.Lookup;

namespace TotalTagger.ViewModels;

/// <summary>A file's tags next to those of a match, with a choice for each.</summary>
public sealed partial class Comparison : ObservableObject
{
    private const int CoverWidth = 240;

    private static readonly EditableTag[] ShownTags =
    [
        EditableTag.Title, EditableTag.Artist, EditableTag.Album, EditableTag.AlbumArtist, EditableTag.TrackNumber,
        EditableTag.TrackTotal, EditableTag.DiscNumber, EditableTag.DiscTotal, EditableTag.Year, EditableTag.Genre, EditableTag.Isrc,
    ];

    /// <param name="earlier">Choices to keep, when the same match is shown with more of its tags.</param>
    public Comparison(IReadOnlyDictionary<EditableTag, string> current, bool hasCover, Match match, Comparison? earlier = null)
    {
        Match = match;
        var isStrong = match.Confidence == Confidence.Strong;
        Fields =
        [
            .. ShownTags.Select(tag =>
            {
                var choice = new FieldChoice(tag, current.GetValueOrDefault(tag, ""), match[tag]);

                // Only a strong match is chosen for the user. Genre is a matter of taste, so one that is there is kept.
                choice.IsChosen = earlier?.Fields.FirstOrDefault(old => old.Tag == tag && old.NewValue == choice.NewValue)?.IsChosen
                    ?? (choice.IsDifferent && isStrong && (tag != EditableTag.Genre || choice.CurrentValue.Length == 0));
                return choice;
            }),
        ];
        foreach (var field in Fields) field.PropertyChanged += OnChoiceChanged;
        HasNewCover = match.Covers.Count > 0;
        UseCover = earlier?.UseCover ?? (HasNewCover && isStrong && !hasCover);
    }

    public event Action? Changed;

    public Match Match { get; }
    public IReadOnlyList<FieldChoice> Fields { get; }

    [ObservableProperty]
    public partial Bitmap? CurrentCover { get; set; }

    [ObservableProperty]
    public partial Bitmap? NewCover { get; private set; }

    /// <summary>True until it turns out that the service has no cover after all.</summary>
    [ObservableProperty]
    public partial bool HasNewCover { get; private set; }

    [ObservableProperty]
    public partial bool UseCover { get; set; }

    public int ChangeCount => Fields.Count(choice => choice.IsChosen) + (UseCover ? 1 : 0);

    public Dictionary<EditableTag, string> ChosenValues =>
        Fields.Where(choice => choice.IsChosen).ToDictionary(choice => choice.Tag, choice => choice.NewValue);

    public async Task LoadCoverAsync(TagLookup lookup, CancellationToken cancellationToken)
    {
        if (!HasNewCover || NewCover is not null) return;
        NewCover = Decode(await lookup.DownloadCoverAsync(Match, thumbnail: true, cancellationToken));
        if (NewCover is null) (HasNewCover, UseCover) = (false, false);
    }

    /// <summary>Returns null when there is no picture or it is damaged.</summary>
    public static Bitmap? Decode(byte[]? data)
    {
        if (data is not { Length: > 0 }) return null;
        try
        {
            using var stream = new MemoryStream(data);
            return Bitmap.DecodeToWidth(stream, CoverWidth);
        }
        catch (Exception)
        {
            return null;
        }
    }

    [RelayCommand]
    private void ChooseAll() => Choose(true);

    [RelayCommand]
    private void ChooseNone() => Choose(false);

    private void Choose(bool value)
    {
        foreach (var field in Fields.Where(choice => choice.IsDifferent)) field.IsChosen = value;
        UseCover = value && HasNewCover;
    }

    private void OnChoiceChanged(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke();

    partial void OnUseCoverChanged(bool value) => Changed?.Invoke();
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
