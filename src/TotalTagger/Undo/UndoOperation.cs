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
    private const long LargestFile = 1024 * 1024 * 1024;

    private readonly string _journal = Path.Combine(folder, "files.jsonl");
    private IReadOnlyList<UndoFile>? _files;

    public DateTime Time => timeUtc.ToLocalTime();

    public IReadOnlyList<UndoFile> Files => _files ??= Read();

    /// <summary>Must be called before a file is changed.</summary>
    /// <exception cref="TagSaveException">The old tags could not be stored, so the file should not be changed.</exception>
    public void Record(AudioFileDetails before, TagEdits edits)
    {
        WriteToJournal(() => new UndoFile
        {
            Path = Path.GetFullPath(before.Summary.Path),
            Before = edits.Values.Keys.ToDictionary(tag => tag, tag => before.Editable.GetValueOrDefault(tag, "")),
            After = edits.Values.ToDictionary(),
            ChangesCover = edits.Cover is not null,
            CoverBefore = edits.Cover is null ? null : StoreCover(CoverOf(before)),
            CoverAfter = NameOf(edits.Cover?.Image),
        });
    }

    /// <summary>Must be called before a file is replaced by a copy without tags.</summary>
    /// <remarks>
    /// Removing takes away tags that this app cannot write, so this stores the difference between the files instead.
    /// </remarks>
    /// <exception cref="TagSaveException">The difference could not be stored, so the file should not be replaced.</exception>
    public void RecordRemoval(string path, string copyWithoutTags) => WriteToJournal(() =>
    {
        var (before, after) = (ReadFile(path), ReadFile(copyWithoutTags));
        var name = $"{Guid.NewGuid():N}.patch";
        using (var patch = File.Create(Path.Combine(folder, name)))
        {
            BinaryPatch.Write(after, before, patch);
            patch.Flush(flushToDisk: true);
        }

        return new UndoFile { Path = Path.GetFullPath(path), Patch = name, HashBefore = HashOf(before), HashAfter = HashOf(after) };
    });

    /// <summary>Makes a file identical to what it was before its tags were removed.</summary>
    /// <returns>False when the file was changed again since.</returns>
    /// <exception cref="TagSaveException">The file could not be changed.</exception>
    public bool RestoreRemoved(UndoFile file)
    {
        var current = ReadFile(file.Path);
        var hash = HashOf(current);
        if (hash == file.HashBefore) return true;
        if (hash != file.HashAfter) return false;

        TagWriter.Replace(file.Path, temporary =>
        {
            using (var patch = File.OpenRead(Path.Combine(folder, file.Patch!)))
            using (var target = File.Create(temporary))
            {
                try
                {
                    BinaryPatch.Apply(current, patch, target);
                }
                catch (Exception exception) when (exception is ArgumentException or EndOfStreamException)
                {
                    // Damaged, which the check below finds out.
                }
            }

            if (HashOf(File.ReadAllBytes(temporary)) != file.HashBefore)
            {
                throw new TagSaveException("What was stored for undo is damaged, so the file was left as it is.");
            }
        });
        return true;
    }

    private void WriteToJournal(Func<UndoFile> create)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var file = create();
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

    private static string HashOf(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static byte[] ReadFile(string path) => new FileInfo(path).Length <= LargestFile
        ? File.ReadAllBytes(path)
        : throw new TagSaveException("This file is too large to be able to undo this, so it was left as it was.");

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
    public Dictionary<EditableTag, string> Before { get; init; } = [];
    public Dictionary<EditableTag, string> After { get; init; } = [];
    public bool ChangesCover { get; init; }

    /// <summary>The name of the file with the old cover, or null when there was none.</summary>
    public string? CoverBefore { get; init; }

    public string? CoverAfter { get; init; }

    /// <summary>Set when all tags were removed: the name of the file with the difference. The tags above are then empty.</summary>
    public string? Patch { get; init; }

    public string? HashBefore { get; init; }
    public string? HashAfter { get; init; }
}
