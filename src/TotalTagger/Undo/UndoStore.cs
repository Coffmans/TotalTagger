using System.Globalization;

namespace TotalTagger.Undo;

/// <summary>Keeps the old tags of changed files on disk, so that changes can be undone even after a restart.</summary>
/// <remarks>Each operation has its own folder, named after the time.</remarks>
public sealed class UndoStore(string folder)
{
    private const int OperationsToKeep = 100;
    private const string TimeFormat = "yyyyMMdd-HHmmss-fff";

    public static UndoStore CreateDefault() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "TotalTagger", "Undo"));

    /// <summary>Starts an operation. Nothing is written until its first file.</summary>
    public UndoOperation Begin()
    {
        var now = DateTime.UtcNow;
        var name = $"{now.ToString(TimeFormat, CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
        return new UndoOperation(Path.Combine(folder, name), now);
    }

    /// <summary>Returns the operations that can be undone, newest first.</summary>
    public IReadOnlyList<UndoOperation> Load()
    {
        var operations = Find();
        foreach (var old in operations.Skip(OperationsToKeep)) TryDelete(old);
        return [.. operations.Take(OperationsToKeep).Where(operation => operation.Files.Count > 0)];
    }

    private static void TryDelete(UndoOperation operation)
    {
        try
        {
            operation.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another time.
        }
    }

    private List<UndoOperation> Find()
    {
        if (!Directory.Exists(folder)) return [];
        return
        [
            .. from path in Directory.GetDirectories(folder)
               let name = Path.GetFileName(path)
               where name.Length > TimeFormat.Length
               let time = DateTime.TryParseExact(name[..TimeFormat.Length], TimeFormat, CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) ? parsed : (DateTime?)null
               where time is not null
               orderby name descending
               select new UndoOperation(path, time.Value),
        ];
    }
}
