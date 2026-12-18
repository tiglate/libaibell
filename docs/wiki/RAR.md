# RAR (and RSN)

![Archive](https://img.shields.io/badge/type-archive-64748b)
![Library](https://img.shields.io/badge/library-Aibell.Archive.Rar-7c3aed)
![Formats](https://img.shields.io/badge/RAR-1.5--4.x%20%7C%205.0-0891b2)

An in-memory RAR reader, there so [SPC](SPC.md) sound tracks packed in `.rsn` sets can be played — but it opens ordinary RAR archives too.

## At a glance

| | |
| --- | --- |
| **Classes** | `RarArchive`, `RarEntry` |
| **Entry points** | `RarArchive.Open(Stream)`, `Open(Stream, Func<int, Stream?>, string?)`, `Parse(byte[], string?)` |
| **Formats** | RAR 1.3/1.4, RAR 1.5–4.x headers and RAR 5.0 |
| **Compression** | stored, RAR 1.3–1.5, RAR 2.x (LZ and audio), RAR 3.x/4.x (LZ + PPMd + the six standard filters), RAR 5.0 (including RAR 7.0's algorithm version 1) |
| **Extras** | solid archives, multi-volume sets, self-extractor stubs, links and file copies, CRC-32 and BLAKE2sp checks |
| **Encryption** | RAR 5 AES-256 and RAR 2.9–4.x AES-128 (files and headers), the RAR 1.3, 1.5 and 2.x ciphers |
| **Limits** | archive ≤ `MaxArchiveBytes` (1 GiB); `Extract` returns an entry ≤ `MaxEntryBytes` (512 MiB), while `ExtractTo(entry, stream)` writes an entry of any size as it decodes it, in bounded memory |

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

## Passwords

An encrypted file is extracted with its password; `IsEncrypted` says which files need one.

```csharp
RarEntry entry = archive.Entries[0];
byte[] data = entry.IsEncrypted ? archive.Extract(entry, "password") : archive.Extract(entry);
```

An archive made with `rar -hp` encrypts its headers too, so even its file list needs the password: give it to `Open` (or `Parse`), and
`Extract(entry)` then uses it for the files. The second argument opens the later volumes of a set, as `Open(Stream, Func<int, Stream?>)`
does (see below); with null only the first volume is read.

```csharp
const string first = "secret.part1.rar";
RarArchive secret = RarArchive.Open(File.OpenRead(first), index =>
    File.Exists(RarArchive.VolumeName(first, index)) ? File.OpenRead(RarArchive.VolumeName(first, index)) : null, "password");
byte[] data = secret.Extract(secret.Entries[0]);
```

| Archive | Cipher | Password taken as | Wrong password found |
| --- | --- | --- | --- |
| RAR 5 | AES-256, keys by PBKDF2-HMAC-SHA256 | UTF-8 | at once, by the stored check value (when the archive has one) |
| RAR 2.9–4.x | AES-128, keys by 2^18 rounds of SHA-1 | UTF-16 | when the data fails its checksum |
| RAR 2.x, 1.5, 1.3/1.4 | RAR's own ciphers | one byte per character (Latin-1) | when the data fails its checksum |

Either way a wrong password ends in a `RarPasswordException`. RAR 5 can key its checksums with the password, so that they reveal nothing
about the data; they are checked with the key.

## Old archives

RAR 1.3/1.4 archives (signature `RE~^`) are read like the others, including their old-style volumes (`NAME.RAR`, `NAME.R00`, …).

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
| `LinkKind` / `LinkTarget` | a symbolic link, junction, hard link or file copy, and what it points to |

## Links and file copies

RAR 5 stores a symbolic link, a Windows junction, a hard link or a copy of an identical file (`rar -ol`, `-oh`, `-oi`) as an entry with a
target instead of data. `LinkKind` says which it is and `LinkTarget` holds the target, and `Extract` returns:

| `LinkKind` | `Extract` returns |
| --- | --- |
| `HardLink`, `FileCopy` | the data of the earlier file the entry names |
| `UnixSymbolicLink` | the link target as UTF-8 bytes (what the link file holds on Unix) |
| `WindowsSymbolicLink`, `Junction` | no bytes |

Older archives store a Unix symbolic link as a file whose data is its target: it is marked `UnixSymbolicLink`, with a null `LinkTarget`.
Nothing is created on disk: writing links out is left to the caller, who should check where a target points first.

## Errors

| Exception | When |
| --- | --- |
| `RarPasswordException` | an encrypted file extracted, or an archive with encrypted headers opened, without its password or with a wrong one |
| `NotSupportedException` | unknown compression or encryption versions, RarVM programs other than the standard filters, entries over 512 MiB |
| `InvalidDataException` | not a RAR archive, damaged data, checksum mismatch, missing volume |

> [!NOTE]
> An instance is **not** thread-safe: it keeps the decoder state of a solid chain between `Extract` calls.

## See also

[SPC](SPC.md) · [Home](Home.md)
