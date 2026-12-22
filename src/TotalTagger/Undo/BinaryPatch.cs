namespace TotalTagger.Undo;

/// <summary>Stores how to turn one version of a file into another, without what both have in common.</summary>
/// <remarks>
/// Files with and without tags have the same audio, so a patch is about as large as the tags. It is a series of
/// parts: a number of bytes to copy and where from, or a negative number and that many new bytes.
/// </remarks>
public static class BinaryPatch
{
    // Small enough to fit between the page headers of Ogg files, which change when the tags do.
    private const int BlockSize = 1024;
    private const uint Factor = 16777619;

    /// <summary>Writes a patch that turns <paramref name="source"/> into <paramref name="target"/>.</summary>
    public static void Write(ReadOnlySpan<byte> source, ReadOnlySpan<byte> target, Stream patch)
    {
        using var writer = new BinaryWriter(patch, System.Text.Encoding.UTF8, leaveOpen: true);
        var blocks = new Dictionary<uint, int>();
        for (var offset = 0; offset + BlockSize <= source.Length; offset += BlockSize)
        {
            blocks.TryAdd(HashOf(source.Slice(offset, BlockSize)), offset);
        }

        uint oldestFactor = 1;
        for (var i = 1; i < BlockSize; i++) oldestFactor = unchecked(oldestFactor * Factor);

        var (written, position) = (0, 0);
        var hash = target.Length >= BlockSize ? HashOf(target[..BlockSize]) : 0;
        while (position + BlockSize <= target.Length)
        {
            if (blocks.TryGetValue(hash, out var offset))
            {
                var length = target[position..].CommonPrefixLength(source[offset..]);
                if (length >= BlockSize)
                {
                    WriteBytes(target[written..position]);
                    writer.Write(length);
                    writer.Write(offset);
                    written = position += length;
                    if (position + BlockSize <= target.Length) hash = HashOf(target.Slice(position, BlockSize));
                    continue;
                }
            }

            // Moves the hash on by one byte.
            if (position + BlockSize < target.Length)
            {
                hash = unchecked(((hash - (target[position] * oldestFactor)) * Factor) + target[position + BlockSize]);
            }

            position++;
        }

        WriteBytes(target[written..]);

        void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty) return;
            writer.Write(-bytes.Length);
            writer.Write(bytes);
        }
    }

    public static void Apply(ReadOnlySpan<byte> source, Stream patch, Stream target)
    {
        using var reader = new BinaryReader(patch, System.Text.Encoding.UTF8, leaveOpen: true);
        while (patch.Position < patch.Length)
        {
            var length = reader.ReadInt32();
            if (length < 0) target.Write(reader.ReadBytes(-length));
            else target.Write(source.Slice(reader.ReadInt32(), length));
        }
    }

    private static uint HashOf(ReadOnlySpan<byte> block)
    {
        uint hash = 0;
        foreach (var value in block) hash = unchecked((hash * Factor) + value);
        return hash;
    }
}
