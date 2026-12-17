# RAR (and RSN)

![Archive](https://img.shields.io/badge/type-archive-64748b)
![Library](https://img.shields.io/badge/library-Aibell.Archive.Rar-7c3aed)
![Formats](https://img.shields.io/badge/RAR-1.5--4.x%20%7C%205.0-0891b2)

An in-memory RAR reader, there so [SPC](SPC.md) sound tracks packed in `.rsn` sets can be played — but it opens ordinary RAR archives too.

## At a glance

| | |
| --- | --- |
| **Classes** | `RarArchive`, `RarEntry` |
| **Entry points** | `RarArchive.Open(Stream)`, `Open(Stream, Func<int, Stream?>)`, `Parse(byte[])` |
| **Formats** | RAR 1.3/1.4, RAR 1.5–4.x headers and RAR 5.0 |
| **Compression** | stored, RAR 1.3–1.5, RAR 2.x (LZ and audio), RAR 3.x/4.x (LZ + PPMd + the six standard filters), RAR 5.0 (including RAR 7.0's algorithm version 1) |
| **Extras** | solid archives, multi-volume sets, self-extractor stubs, CRC-32 check |
| **Limits** | archive ≤ `MaxArchiveBytes` (1 GiB), entry ≤ `MaxEntryBytes` (512 MiB) |

## Quick start

```csharp
using Aibell.Archive.Rar;

using FileStream file = File.OpenRead("set.part1.rar");
RarArchive archive = RarArchive.Open(file);
foreach (RarEntry entry in archive.Entries)
{
    Console.WriteLine($"{entry.Name,-40} {entry.Size,12:N0} {entry.Modified:yyyy-MM-dd}");
    if (!entry.IsDirectory) File.WriteAllBytes(Path.GetFileName(entry.Name), archive.Extract(entry));
}
```

## Old archives and passwords

RAR 1.3/1.4 archives (signature `RE~^`) are read like the others, including their old-style volumes (`NAME.RAR`, `NAME.R00`, …). A
file encrypted with their cipher is extracted with a password; it has no check value, so a wrong password shows up as a
`RarPasswordException` once the data fails its checksum.

```csharp
RarEntry entry = archive.Entries[0];
byte[] data = entry.IsEncrypted ? archive.Extract(entry, "password") : archive.Extract(entry);
```

## Multi-volume sets

`Open(Stream)` finds the next volumes beside a `FileStream`; give a callback to open them yourself:

```csharp
string second = RarArchive.VolumeName("set.part1.rar", 1); // "set.part2.rar"
RarArchive custom = RarArchive.Open(file, index =>
    File.Exists(RarArchive.VolumeName("set.part1.rar", index)) ? File.OpenRead(RarArchive.VolumeName("set.part1.rar", index)) : null);
```

| Naming | Volumes |
| --- | --- |
| RAR 3.0 and later | `name.part1.rar`, `name.part2.rar`, … |
| Older | `name.rar`, `name.r00` … `name.r99`, `name.s00` … |

## `RarEntry`

| Property | Meaning |
| --- | --- |
| `Name` | path inside the archive |
| `Size` / `PackedSize` | unpacked / stored bytes |
| `IsDirectory` | a directory entry |
| `Modified` | modification time (RAR 4.x: local time), or null |
| `Crc32` | stored CRC-32, verified by `Extract` (RAR 1.3/1.4 files have a 16-bit checksum instead, also verified) |
| `IsEncrypted` | the data is encrypted: extract it with `Extract(entry, password)` |

## Errors

| Exception | When |
| --- | --- |
| `RarPasswordException` | a file encrypted with the RAR 1.3/1.4 cipher, extracted without its password or with a wrong one |
| `NotSupportedException` | other encrypted entries, encrypted headers, unknown compression versions, entries over 512 MiB |
| `InvalidDataException` | not a RAR archive, damaged data, checksum mismatch, missing volume |

> [!NOTE]
> An instance is **not** thread-safe: it keeps the decoder state of a solid chain between `Extract` calls.

## See also

[SPC](SPC.md) · [Home](Home.md)
