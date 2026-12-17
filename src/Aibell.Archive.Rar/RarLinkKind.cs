namespace Aibell.Archive.Rar;

/// <summary>What a RAR entry that is not an ordinary file or directory stands for (<see cref="RarEntry.LinkKind"/>).</summary>
public enum RarLinkKind
{
    /// <summary>An ordinary file or directory.</summary>
    None,

    /// <summary>A Unix symbolic link. Its data is the link target (UTF-8 in RAR 5 archives).</summary>
    UnixSymbolicLink,

    /// <summary>A Windows symbolic link (RAR 5). It has no data.</summary>
    WindowsSymbolicLink,

    /// <summary>A Windows junction, a link to a directory (RAR 5). It has no data.</summary>
    Junction,

    /// <summary>A hard link to an earlier file of the archive (RAR 5). Its data is that file's.</summary>
    HardLink,

    /// <summary>A copy of an earlier file of the archive, stored once (RAR 5). Its data is that file's.</summary>
    FileCopy,
}
