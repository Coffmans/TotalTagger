using System.Security.Cryptography;
using System.Text.Json;
using TagDisplay.Core;

namespace TotalTagger.Undo;

/// <summary>The old tags of the files that were saved together.</summary>
/// <remarks>
/// A line is added to the journal before each file is changed, so an interrupted save can be undone too. When it was
/// not changed after all, undoing finds the old tags there and does nothing.
/// </remarks>
public sealed class UndoOperation(string folder, DateTime timeUtc)
{
    private readonly string _journal = Path.Combine(folder, "files.jsonl");
    private IReadOnlyList<UndoFile>? _files;

    public DateTime Time => timeUtc.ToLocalTime();

    public IReadOnlyList<UndoFile> Files => _files ??= Read();

    /// <summary>Must be called before a file is changed.</summary>
    /// <exception cref="TagSaveException">The old tags could not be stored, so the file should not be changed.</exception>
    public void Record(AudioFileDetails before, TagEdits edits)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var oldCover = CoverOf(before);
            var file = new UndoFile
            {
                Path = Path.GetFullPath(before.Summary.Path),
                Before = edits.Values.Keys.ToDictionary(tag => tag, tag => before.Editable.GetValueOrDefault(tag, "")),
                After = edits.Values.ToDictionary(),
                ChangesCover = edits.Cover is not null,
                CoverBefore = edits.Cover is null ? null : StoreCover(oldCover),
                CoverAfter = NameOf(edits.Cover?.Image),
            };
            using var stream = new FileStream(_journal, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write([.. JsonSerializer.SerializeToUtf8Bytes(file), (byte)'\n']);
            stream.Flush(flushToDisk: true);
            _files = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new TagSaveException("The old tags could not be stored for undo, so the file was left as it was.", exception);
        }
    }

    /// <summary>Returns how to bring a file's old tags back, or null when it was changed again since.</summary>
    public UndoPlan? CreatePlan(UndoFile file, AudioFileDetails current)
    {
        var cover = file.ChangesCover ? NameOf(CoverOf(current)) : null;
        if (Matches(file.Before) && (!file.ChangesCover || cover == file.CoverBefore)) return new UndoPlan(new TagEdits(), []);
        if (!Matches(file.After) || (file.ChangesCover && cover != file.CoverAfter)) return null;

        // A file can hold values that TagWriter does not write, such as track "A3" or a GIF cover.
        var lost = file.Before.Where(pair => TagEdits.Validate(pair.Key, pair.Value) is not null).Select(pair => pair.Key).ToList();
        var lostNames = lost.ConvertAll(TagEdits.NameOf);
        CoverEdit? coverEdit = null;
        if (file.ChangesCover)
        {
            coverEdit = new CoverEdit(file.CoverBefore is { } name ? File.ReadAllBytes(Path.Combine(folder, name)) : null);
            if (coverEdit.Image is { } image && !CoverEdit.IsSupportedImage(image))
            {
                coverEdit = null;
                lostNames.Add("Cover");
            }
        }

        return new UndoPlan(
            new TagEdits { Values = file.Before.Where(pair => !lost.Contains(pair.Key)).ToDictionary(), Cover = coverEdit }, lostNames);

        bool Matches(Dictionary<EditableTag, string> values) =>
            values.All(pair => IsSame(pair.Key, pair.Value, current.Editable.GetValueOrDefault(pair.Key, "")));
    }

    public void Delete()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    private IReadOnlyList<UndoFile> Read()
    {
        if (!File.Exists(_journal)) return [];
        var files = new List<UndoFile>();
        foreach (var line in File.ReadLines(_journal))
        {
            try
            {
                if (JsonSerializer.Deserialize<UndoFile>(line) is { } file) files.Add(file);
            }
            catch (JsonException)
            {
                // Cut short by a crash, before the file was changed.
            }
        }

        return files;
    }

    // Named after its content, because the files of an album usually have the same cover.
    private string? StoreCover(byte[]? image)
    {
        if (NameOf(image) is not { } name) return null;
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) File.WriteAllBytes(path, image!);
        return name;
    }

    private static string? NameOf(byte[]? image) => image is { Length: > 0 } ? $"{Convert.ToHexString(SHA256.HashData(image))}.cover" : null;

    // The picture that TagWriter replaces.
    private static byte[]? CoverOf(AudioFileDetails details) =>
        (details.Artwork.FirstOrDefault(item => item.Type == "Front cover") ?? details.Artwork.FirstOrDefault())?.Data;

    // Files can say "04" for track 4, and lists can have a space after each separator or not.
    private static bool IsSame(EditableTag tag, string first, string second) => TagEdits.IsNumber(tag)
        ? first.TrimStart('0') == second.TrimStart('0')
        : first.Split(';', StringSplitOptions.TrimEntries).SequenceEqual(second.Split(';', StringSplitOptions.TrimEntries));
}

/// <param name="Edits">Empty when the file already has its old tags.</param>
/// <param name="Lost">The names of old tags that cannot be written back.</param>
public sealed record UndoPlan(TagEdits Edits, IReadOnlyList<string> Lost);

/// <summary>One line of the journal.</summary>
public sealed record UndoFile
{
    public required string Path { get; init; }
    public required Dictionary<EditableTag, string> Before { get; init; }
    public required Dictionary<EditableTag, string> After { get; init; }
    public bool ChangesCover { get; init; }

    /// <summary>The name of the file with the old cover, or null when there was none.</summary>
    public string? CoverBefore { get; init; }

    public string? CoverAfter { get; init; }
}
