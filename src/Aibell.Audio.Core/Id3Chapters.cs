namespace Aibell.Audio;

/// <summary>A chapter of an ID3v2 tag: a <c>CHAP</c> frame (id3.org "ID3v2 Chapter Frame Addendum" 1.0).</summary>
/// <param name="ElementId">The chapter's identifier, unique in the tag; tables of contents name chapters by it.</param>
/// <param name="Start">Where the chapter starts, from the start of the audio.</param>
/// <param name="End">Where the chapter ends, from the start of the audio.</param>
/// <param name="StartOffset">The byte offset from the start of the file of the first audio frame of the chapter, or −1 when the frame does not give it.</param>
/// <param name="EndOffset">The byte offset from the start of the file of the first byte after the chapter, or −1 when the frame does not give it.</param>
/// <param name="Tags">The tags of the chapter's embedded frames (its title, a picture, a URL's description…); <see cref="AudioTags.Empty"/> when there are none.</param>
public sealed record Id3Chapter(string ElementId, TimeSpan Start, TimeSpan End, long StartOffset, long EndOffset, AudioTags Tags)
{
    /// <summary>The chapter's title (an embedded <c>TIT2</c>), or null.</summary>
    public string? Title => Tags.Title;
}

/// <summary>A table of contents of an ID3v2 tag: a <c>CTOC</c> frame listing chapters or other tables of contents.</summary>
/// <param name="ElementId">The table's identifier, unique in the tag.</param>
/// <param name="IsTopLevel">True for the root of the table-of-contents tree.</param>
/// <param name="IsOrdered">True when its entries are meant to be played in the listed order.</param>
/// <param name="ChildElementIds">The element IDs of its entries (chapters or tables of contents), in order.</param>
/// <param name="Tags">The tags of its embedded frames (its title…); <see cref="AudioTags.Empty"/> when there are none.</param>
public sealed record Id3TableOfContents(string ElementId, bool IsTopLevel, bool IsOrdered, IReadOnlyList<string> ChildElementIds, AudioTags Tags)
{
    /// <summary>The table's title (an embedded <c>TIT2</c>), or null.</summary>
    public string? Title => Tags.Title;
}

/// <summary>The chapters and tables of contents of an ID3v2 tag, from <see cref="Id3Tags.ReadChapters"/>.</summary>
/// <param name="Chapters">The <c>CHAP</c> frames, in tag order (which need not be time order).</param>
/// <param name="TablesOfContents">The <c>CTOC</c> frames, in tag order.</param>
public sealed record Id3ChapterIndex(IReadOnlyList<Id3Chapter> Chapters, IReadOnlyList<Id3TableOfContents> TablesOfContents)
{
    /// <summary>No chapters and no tables of contents.</summary>
    public static Id3ChapterIndex Empty { get; } = new([], []);
}
