using System.Runtime.InteropServices;

namespace Gdimm.Core;

/// <summary>What stands under a name, without following it when it is a link.</summary>
enum Thing { Nothing, File, Folder, Link, Other }

/// <summary>
/// Files in folders that somebody else can have prepared: a game's folder from a friend, a prefix, a download. Under any name the manager is
/// about to use there can be a link that leads to a file of the player's. So nothing here is opened, written, given permissions or
/// deleted through a link: a link is a thing of its own, and where one is in the way it goes, and what it leads to stays.
///
/// What stays open: a program that runs at the same time and puts a link there between the look and the opening. New files are made so
/// that the system itself refuses a name that is taken (CreateNew), and permissions are given without following (fchmodat), so this is
/// about reading, and about the folders above a file. Who can do that is running on this PC already.
/// </summary>
static class SafeFile
{
    /// <summary>Linux' answer about one name, as the kernel lays it out on every processor (statx).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct Facts
    {
        [FieldOffset(16)] public uint Names;
        [FieldOffset(28)] public ushort Mode;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    static extern int LinuxFacts(int folder, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out Facts facts);
    const int Here = -100, NoFollow = 0x100, KindAndNames = 1 | 4;
    const int NotThere = 2, NotAFolder = 20, NotAllowed = 13;

    static bool _noStatx = !OperatingSystem.IsLinux();

    static Facts? Ask(string path, bool follow, out int error)
    {
        error = 0;
        if (_noStatx) return null;
        try
        {
            if (LinuxFacts(Here, path, follow ? 0 : NoFollow, KindAndNames, out var facts) == 0) return facts;
            error = Marshal.GetLastPInvokeError();
            if (error is not (NotThere or NotAFolder or NotAllowed)) error = 0;      // a kernel or a drive that doesn't know the question: .NET's own answer then
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _noStatx = true; }
        return null;
    }

    static Thing KindOf(Facts facts) => (facts.Mode & 0xF000) switch { 0x8000 => Thing.File, 0x4000 => Thing.Folder, 0xA000 => Thing.Link, _ => Thing.Other };

    public static Thing Look(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);      // with one at its end Linux follows a link
        if (Ask(path, follow: false, out var error) is { } facts) return KindOf(facts);
        if (error is NotThere or NotAFolder) return Thing.Nothing;
        if (error == NotAllowed) throw new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Thing.Nothing; }
        if ((attributes & FileAttributes.ReparsePoint) != 0 && (!OperatingSystem.IsWindows() || LeadsElsewhere(path))) return Thing.Link;
        return (attributes & FileAttributes.Directory) != 0 ? Thing.Folder : Thing.File;
    }

    /// <summary>Whether a path is an ordinary file in the end, whatever links lead there. A pipe isn't one, and opening it would wait for ever.</summary>
    public static bool IsOrdinary(string path) => Ask(path, follow: true, out var error) is { } facts ? KindOf(facts) == Thing.File : error == 0 && File.Exists(path);

    /// <summary>How many names a file has on its drive: what is done to it under one is done to it under all. 1 where that isn't known.</summary>
    public static uint NamesOf(string path) => Ask(path, follow: false, out _)?.Names ?? 1;

    // ---- Windows: links and junctions are "reparse points", and so are files that OneDrive keeps in the cloud. Only the first lead to another name

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Found
    {
        public uint Attributes, CreatedLow, CreatedHigh, ReadLow, ReadHigh, WrittenLow, WrittenHigh, SizeHigh, SizeLow, Tag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    [DllImport("kernel32", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr WindowsFind(string path, out Found found);
    [DllImport("kernel32", EntryPoint = "FindClose")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool WindowsFindClose(IntPtr handle);

    static bool LeadsElsewhere(string path)
    {
        const uint nameSurrogate = 0x20000000;      // symbolic links, junctions and mounted folders have this bit in their tag
        var handle = WindowsFind(OneDrive.Long(path), out var found);
        if (handle == new IntPtr(-1)) return true;      // not known: then it counts as one
        WindowsFindClose(handle);
        return (found.Tag & nameSurrogate) != 0;
    }

    // ---- what is done to a name

    /// <summary>Takes away a file or a link, and never what a link leads to. A folder isn't taken away: that is an error.</summary>
    public static void Clear(string path)
    {
        switch (Look(path))
        {
            case Thing.Nothing: return;
            case Thing.Folder: throw new IOException($"{path} is a folder.");
            case Thing.Link: DeleteLink(path); return;
            default: AtomicFile.Delete(path); return;
        }
    }

    public static void DeleteLink(string path)
    {
        // to Windows a link to a folder is a folder, and deleting it (not with what is in it) takes only the link
        if (OperatingSystem.IsWindows() && (File.GetAttributes(path) & FileAttributes.Directory) != 0) Directory.Delete(path);
        else File.Delete(path);
    }

    /// <summary>Makes a new, empty file under a name that is the manager's own to use (a temporary file, say). What was there goes, and a link isn't followed.</summary>
    public static FileStream Create(string path, FileShare share = FileShare.None, FileAccess access = FileAccess.Write)
    {
        Clear(path);
        return CreateNew(path, share, access);      // refused when something stands there again
    }

    /// <summary>The same for a name that nothing may stand under, not even a link: then it is an error.</summary>
    public static FileStream CreateNew(string path, FileShare share, FileAccess access = FileAccess.Write)
    {
        var stream = new FileStream(path, FileMode.CreateNew, access, share);
        // Windows may follow a link that leads to nothing and make the file there
        if (!OperatingSystem.IsWindows() || Look(path) == Thing.File) return stream;
        stream.Dispose();
        throw new IOException($"{path} became a link while it was being written.");
    }

    /// <summary>Opens a file to read it, and refuses a link or anything else that isn't one.</summary>
    public static FileStream OpenRead(string path, FileShare share = FileShare.Read)
    {
        switch (Look(path))
        {
            case Thing.File: return new FileStream(path, FileMode.Open, FileAccess.Read, share);
            case Thing.Nothing: throw new FileNotFoundException($"Could not find file '{path}'.", path);
            default: throw new IOException($"{path} is not an ordinary file.");
        }
    }

    /// <summary>A copy under a new name. What stood there goes first, and nothing is written through a link. The file it is a copy of can be a link of the player's.</summary>
    public static void Copy(string from, string to)
    {
        if (!IsOrdinary(from)) throw new IOException($"{from} is not an ordinary file.");
        using (var input = File.OpenRead(from))
        using (var output = Create(to))
        {
            input.CopyTo(output);
            output.Flush(true);
            // its time and permissions, through the opening and not by the name
            try
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(output.SafeFileHandle, File.GetUnixFileMode(input.SafeFileHandle));
                File.SetLastWriteTimeUtc(output.SafeFileHandle, File.GetLastWriteTimeUtc(input.SafeFileHandle));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // a drive that knows no such thing
        }
    }

    /// <summary>Writes a small file that isn't there yet, or takes the place of one.</summary>
    public static void WriteText(string path, string text)
    {
        using var output = new StreamWriter(Create(path));
        output.Write(text);
    }

    /// <summary>
    /// Gives a file another name, over one that is there. On another drive it is copied beside that first: .NET's own File.Move would
    /// then write into what stands under the name, and that can be a link.
    /// </summary>
    public static void MoveOver(string from, string to)
    {
        if (Look(from) != Thing.File) throw new IOException($"{from} is not an ordinary file.");
        if (Look(to) == Thing.Folder) throw new IOException($"{to} is a folder.");
        AtomicFile.MakeWritable(to);
        if (OneDrive.Move(from, to)) return;
        var half = to + ".gdimm-new";
        Copy(from, half);
        File.Move(half, to, overwrite: true);
        AtomicFile.Delete(from);
    }

    /// <summary>Every ordinary file below a folder. Links in it are left out, and nothing behind one is looked at.</summary>
    public static IEnumerable<string> FilesIn(string dir) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, ReturnSpecialDirectories = false });

    /// <summary>Makes sure that a folder of the manager's own is there, and is one.</summary>
    public static void Folder(string dir)
    {
        if (Look(dir) == Thing.Nothing) Directory.CreateDirectory(dir);
        if (Look(dir) != Thing.Folder) throw new IOException($"{dir} is not a folder.");
    }

    // ---- permissions

    [DllImport("libc", EntryPoint = "fchmodat", SetLastError = true)]
    static extern int UnixChangeMode(int folder, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode, int flags);

    /// <summary>Changes a file's permissions, and not those of what a link leads to.</summary>
    public static void ChangeMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) return;
        try { if (OperatingSystem.IsLinux() && UnixChangeMode(Here, path, (uint)mode, NoFollow) == 0) return; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        // a system that can't do it in one step: looked at right before
        if (Look(path) == Thing.File) File.SetUnixFileMode(path, mode);
    }
}
