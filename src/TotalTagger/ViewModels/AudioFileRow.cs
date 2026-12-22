using CommunityToolkit.Mvvm.ComponentModel;
using TagDisplay.Core;
using TagDisplay.Playback;

namespace TotalTagger.ViewModels;

/// <summary>One row of the main grid.</summary>
public sealed class AudioFileRow(AudioFileSummary summary, string folder) : ObservableObject, IPlayableFile
{
    public AudioFileSummary Summary { get; private set; } = summary;

    public string Path => Summary.Path;
    public string FileName => Summary.FileName;

    /// <summary>Relative to the folder that was opened, if there is only one.</summary>
    public string Folder { get; } = folder;

    public string Title => Summary.Title;
    public string Artist => Summary.Artist;
    public string Album => Summary.Album;
    public TimeSpan Duration => Summary.Duration;
    public bool IsPlayable => Summary.Error is null;

    public string Heading => Title.Length > 0 ? Title : FileName;
    public string Format => IsPlayable ? Summary.Format : "Unreadable";
    public string DurationText => IsPlayable ? DisplayFormat.Duration(Duration) : "";

    /// <summary>Null until it was checked, which takes longer than reading the other tags.</summary>
    public bool? HasCover { get; set; }

    /// <summary>Shows the file as it is after its tags were changed.</summary>
    public void Update(AudioFileDetails details)
    {
        Summary = details.Summary;
        HasCover = details.Artwork.Count > 0;
        OnPropertyChanged(string.Empty);
    }

    public bool Matches(string filter) =>
        new[] { Title, Artist, Album, FileName, Folder, Format }
            .Any(text => text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
}
