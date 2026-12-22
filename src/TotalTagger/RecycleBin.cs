using System.Runtime.InteropServices;

namespace TotalTagger;

public interface IRecycleBin
{
    /// <exception cref="IOException">The file is still there. The message explains why, in words for the user.</exception>
    void Move(string path);
}

/// <summary>The Windows Recycle Bin. Never deletes a file for good.</summary>
public sealed class RecycleBin : IRecycleBin
{
    private const uint Delete = 3;
    private const ushort Silent = 0x4;
    private const ushort NoConfirmation = 0x10;
    private const ushort AllowUndo = 0x40;
    private const ushort NoErrorDialog = 0x400;

    // Windows asks first when it would delete the file for good, for example because it is too large for the bin.
    private const ushort WarnBeforeDeleting = 0x4000;

    public void Move(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Moving files to the Recycle Bin only works on Windows.");
        if (!HasRecycleBin(path)) throw new IOException("This drive has no Recycle Bin, so the file was left where it is.");
        if (!Environment.Is64BitProcess) throw new IOException("Moving files to the Recycle Bin needs the 64-bit version.");

        var operation = new FileOperation
        {
            Function = Delete,
            From = Path.GetFullPath(path) + '\0', // A list, which ends with an extra null.
            Flags = Silent | NoConfirmation | AllowUndo | NoErrorDialog | WarnBeforeDeleting,
        };
        var result = SHFileOperation(ref operation);
        if (result != 0 || operation.WasAborted || File.Exists(path))
        {
            throw new IOException("Windows could not move the file to the Recycle Bin. Another program may be using it.");
        }
    }

    // Windows deletes files on network drives and memory cards for good.
    private static bool HasRecycleBin(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveType == DriveType.Fixed;
        }
        catch (ArgumentException)
        {
            return false; // \\server\share
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref FileOperation operation);

    // Laid out like this only in 64-bit processes.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool WasAborted;
        public nint NameMappings;
        public string? ProgressTitle;
    }
}
