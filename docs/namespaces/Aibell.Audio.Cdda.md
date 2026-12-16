---
uid: Aibell.Audio.Cdda
summary: *content
---
Audio CD tracks read by digital audio extraction on Linux and Windows, located by the disc's table of contents ([CdTableOfContents](xref:Aibell.Audio.Cdda.CdTableOfContents)) and described by its CD-Text ([CdText](xref:Aibell.Audio.Cdda.CdText)), ISRCs and catalog number. [CdSecureRip](xref:Aibell.Audio.Cdda.CdSecureRip) copies a track with re-reads and read offset correction, and reports its AccurateRip checksums; [AccurateRipVerifier](xref:Aibell.Audio.Cdda.AccurateRipVerifier) checks them against the records of an AccurateRip database file ([AccurateRipDatabase](xref:Aibell.Audio.Cdda.AccurateRipDatabase)) named by the disc's key ([AccurateRipDiscId](xref:Aibell.Audio.Cdda.AccurateRipDiscId)), which [AccurateRipLookup](xref:Aibell.Audio.Cdda.AccurateRipLookup) fetches from the database's server.
