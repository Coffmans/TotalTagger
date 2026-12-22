using CommunityToolkit.Mvvm.ComponentModel;
using TagDisplay.Core;
using TagDisplay.Playback;

namespace TotalTagger.ViewModels;

/// <summary>One row of the main grid.</summary>
public sealed class AudioFileRow(AudioFileSummary summary) : ObservableObject, IPlayableFile
{
    public AudioFileSummary Summary { get; } = summary;

    public string Path => Summary.Path;
    public string FileName => Summary.FileName;
    public string Folder => Summary.Folder;
    public string Title => Summary.Title;
    public string Artist => Summary.Artist;
    public string Album => Summary.Album;
    public TimeSpan Duration => Summary.Duration;
    public bool IsPlayable => Summary.Error is null;

    public string Heading => Title.Length > 0 ? Title : FileName;
    public string Format => IsPlayable ? Summary.Format : "Unreadable";
    public string DurationText => IsPlayable ? DisplayFormat.Duration(Duration) : "";

    public bool Matches(string filter) =>
        new[] { Title, Artist, Album, FileName, Folder, Format }
            .Any(text => text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
}
