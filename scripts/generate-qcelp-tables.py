#!/usr/bin/env python3
"""Generates src/Aibell.Audio.Qcelp/QcelpTables.g.cs from the text of 3GPP2 C.S0020-0 (TIA/EIA/IS-733, "High Rate Speech Service Option 17
for Wideband Spread Spectrum Communication Systems", publish version of 17 November 1997), published by 3GPP2 at
https://www.3gpp2.org/Public_html/Specs/C.S0020-0.pdf.

usage: pdftotext -layout C.S0020-0.pdf c.s0020.txt
       generate-qcelp-tables.py c.s0020.txt <output dir>

Extracted tables:
- the five LSP vector quantization codebooks (Tables 2.4.3.2.6.3-1 to -5), in 2^-14 units (Equation 2.4.3.2.6.3-1);
- the two circular excitation codebooks (Tables 2.4.6.1-1 and 2.4.6.1-2), in 2^-13 units (Equation 2.4.6.1-1);
- the linear codebook gains with three fractional bits (Table 2.4.6.2.1-3), in 2^-3 units;
- the band-pass filter for the Rate 1/4 pseudorandom excitation (Table 2.4.8.1.2-1);
- the packet structures of every rate (Tables 2.4.7.1-1 to 2.4.7.4-1), checked against the bit allocations of Table 2.4.1-2;
- the packet bits that seed the Rate 1/4 pseudorandom generator (Table 2.4.6.1.5-1).

Values are read by position, never by the printed index, and each table's size is checked. The text has one known misprint: in
Table 2.4.3.2.6.3-1 the entry in the third column, eleventh row is printed with index 48 where 43 belongs; the position decides. Further
checks: the filter is symmetric, every gain equals round(8 * 10^(G/20)) / 8, and each packet table assigns every bit once and gives each
transmission code exactly the bits of Table 2.4.1-2.
"""
import math
import os
import re
import sys

NUMBER = r"-?\d+\.\d+(?:E[-+]?\d+)?"


def fail(message):
    sys.exit("generate-qcelp-tables: " + message)


def section(lines, start_pattern, end_pattern, occurrence=0):
    """The lines after the occurrence-th line matching start_pattern, up to the next line matching end_pattern."""
    starts = [i for i, line in enumerate(lines) if re.search(start_pattern, line)]
    if len(starts) <= occurrence:
        fail(f"no line matches {start_pattern!r}")
    first = starts[occurrence] + 1
    for i in range(first, len(lines)):
        if re.search(end_pattern, lines[i]):
            return lines[first:i]
    fail(f"{start_pattern!r} has no end {end_pattern!r}")


def lsp_table(lines, number, size):
    """A two-dimensional LSP codebook: each index row holds four (index, x) pairs, the next row the four y values. A part fills its four
    columns top to bottom, one after the other."""
    entries = {}
    base = 0
    for part in ([""] if size == 64 else [" (Part 1 of 2)", " (Part 2 of 2)"]):
        title = re.escape(f"Table 2.4.3.2.6.3-{number}. LSP Vector Quantization Table for LSPVQ{number}{part}")
        rows = [line for line in section(lines, title, r"^\s*2-\d+\s*$") if re.search(NUMBER, line)]
        if len(rows) % 2:
            fail(f"LSPVQ{number}: odd number of value rows")
        per_column = len(rows) // 2
        for r in range(0, len(rows), 2):
            first = re.findall(r"(\d+)\s+(" + NUMBER + ")", rows[r])
            second = re.findall(NUMBER, rows[r + 1])
            if len(first) != 4 or len(second) != 4:
                fail(f"LSPVQ{number}: row {rows[r]!r} does not hold four entries")
            for column in range(4):
                index = base + column * per_column + r // 2
                printed = int(first[column][0])
                if printed != index and not (number == 1 and index == 43 and printed == 48):
                    fail(f"LSPVQ{number}: index {printed} printed where {index} belongs")
                entries[index] = (float(first[column][1]), float(second[column]))
        base += 4 * per_column
    if sorted(entries) != list(range(size)):
        fail(f"LSPVQ{number}: {len(entries)} entries instead of {size}")
    return [entries[i] for i in range(size)]


def circular_codebook(lines, title):
    body = section(lines, re.escape(title), r"^\s*2-\d+\s*$")
    values = []
    for line in body:
        if re.match(r"\s*c\(n\)", line):
            values += [float(v) for v in re.findall(r"-?\d+\.\d+", line)]
    if len(values) != 128:
        fail(f"{title}: {len(values)} values instead of 128")
    return values


def gain_table(lines):
    body = section(lines, re.escape("Table 2.4.6.2.1-3. Table for Conversion from G1 to G a"), r"^\s*2-\d+\s*$")
    table = {}
    for line in body:
        for g, value in re.findall(r"(\d+)\s+(\d+\.\d{3})", line):
            table[int(g)] = float(value)
    if sorted(table) != list(range(61)):
        fail("Table 2.4.6.2.1-3 does not cover G1 = 0 to 60")
    out = []
    for g in range(61):
        eighths = round(table[g] * 8)
        if eighths != round(8 * 10 ** (g / 20)) or abs(table[g] * 8 - eighths) > 1e-9:
            fail(f"Table 2.4.6.2.1-3: G1 = {g} gives {table[g]}, not round(8 * 10^(G1/20)) / 8")
        out.append(eighths)
    return out


def band_pass(lines):
    body = section(lines, re.escape("Table 2.4.8.1.2-1. Impulse Response of BPF"), r"The scaled code vector")
    taps = {}
    for line in body:
        for n, value in re.findall(r"(\d+)\s+(" + NUMBER + ")", line):
            taps[int(n)] = float(value)
    if sorted(taps) != list(range(1, 22)):
        fail("Table 2.4.8.1.2-1 does not hold h(1) to h(21)")
    h = [taps[n] for n in range(1, 22)]
    if h != h[::-1]:
        fail("Table 2.4.8.1.2-1 is not symmetric")
    return h


# The transmission codes, numbered as QcelpCodes in the decoder. Table 2.4.7.1-1 spells CBINDEX as CINDEX.
CODES = (["LSPV%d" % i for i in range(1, 6)] + ["LSP%d" % i for i in range(1, 11)] + ["PLAG%d" % i for i in range(1, 5)]
         + ["PFRAC%d" % i for i in range(1, 5)] + ["PGAIN%d" % i for i in range(1, 5)] + ["CBINDEX%d" % i for i in range(1, 17)]
         + ["CBGAIN%d" % i for i in range(1, 17)] + ["CBSIGN%d" % i for i in range(1, 17)] + ["CBSEED", "RESERVED"])
RATES = ["1", "1/2", "1/4", "1/8"]


def allocations(lines):
    """Table 2.4.1-2: the number of bits of each code at each rate."""
    body = section(lines, re.escape("Table 2.4.1-2. Transmission Codes and Bit Allocations (Part 1 of 2)"), r"2\.4\.2 Input Audio Interface")
    bits = {}
    for line in body:
        for name, values in re.findall(r"\b([A-Z]+\d*)\s+((?:(?:\d+|—|–)\s+){3}(?:\d+|—|–))", line):
            if name in ("Code", "Rate"):
                continue
            bits[name] = [0 if v in "—–" else int(v) for v in values.split()]
    for code in CODES[:-1]:
        if code not in bits:
            fail(f"Table 2.4.1-2 has no row for {code}")
    return bits


def packet(lines, title, end, size, rate, bits):
    body = section(lines, re.escape(title), end)
    owner = {}
    for line in body:
        for bit, code, index, reserved in re.findall(r"\b(\d+)\s+(?:([A-Z]+\d*)\[(\d)\]|(RESERVED)\b)", line):
            code = code or reserved
            code = "CBINDEX" + code[6:] if code.startswith("CINDEX") else code
            if code not in CODES:
                fail(f"{title}: unknown code {code}")
            bit = int(bit)
            if bit in owner:
                fail(f"{title}: bit {bit} assigned twice")
            owner[bit] = (code, 0 if code == "RESERVED" else int(index))
    if sorted(owner) != list(range(size)):
        fail(f"{title}: the bits are not exactly 0 to {size - 1}")
    column = RATES.index(rate)
    used = {}
    for code, index in owner.values():
        used.setdefault(code, set()).add(index)
    for code, width in bits.items():
        expected = set(range(width[column]))
        if used.get(code, set()) != expected:
            fail(f"{title}: {code} has bits {sorted(used.get(code, set()))}, Table 2.4.1-2 gives {width[column]}")
    # First transmitted bit first: bit size-1 down to bit 0.
    return [CODES.index(owner[b][0]) * 8 + owner[b][1] for b in range(size - 1, -1, -1)], owner


def quarter_seed(lines, owner):
    body = section(lines, re.escape("Table 2.4.6.1.5-1. Rate 1/4 Frame Bits Used as the Seed"), r"2\.4\.6\.1\.6 Converting")
    left, right = [], []
    for line in body:
        pairs = re.findall(r"\b(\d+)\s+([A-Z]+\d)\[(\d)\]", line)
        if len(pairs) == 2:
            left.append(pairs[0])
            right.append(pairs[1])
    order = left + right
    if len(order) != 16:
        fail("Table 2.4.6.1.5-1 does not list 16 bits")
    for bit, code, index in order:
        if owner[int(bit)] != (code, int(index)):
            fail(f"Table 2.4.6.1.5-1: bit {bit} is {owner[int(bit)]} in Table 2.4.7.3-1, not {code}[{index}]")
    return [int(bit) for bit, _, _ in order]


def fixed(values, scale):
    return [round(v * scale) for v in values]


def emit(name, kind, values, comment, per_line=16):
    # Byte tables live in the assembly's data; wider ones are arrays, as a span over them would allocate in unoptimized code.
    declaration = f"ReadOnlySpan<{kind}> {name} =>" if kind == "byte" else f"readonly {kind}[] {name} ="
    text = f"    /// <summary>{comment}</summary>\n    internal static {declaration}\n    [\n"
    for i in range(0, len(values), per_line):
        text += "        " + ", ".join(str(v) for v in values[i:i + per_line]) + ",\n"
    return text + "    ];\n\n"


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    with open(sys.argv[1], encoding="utf-8") as f:
        lines = f.read().split("\n")
    out = ("// <auto-generated>Produced by scripts/generate-qcelp-tables.py from 3GPP2 C.S0020-0 (TIA/EIA/IS-733). Do not edit.</auto-generated>\n"
           "namespace Aibell.Audio.Qcelp;\n\n"
           "/// <summary>The constant tables of 3GPP2 C.S0020-0 (TIA/EIA/IS-733) section 2.4.</summary>\n"
           "internal static class QcelpTables\n{\n")
    for number, size in ((1, 64), (2, 128), (3, 128), (4, 64), (5, 64)):
        pairs = lsp_table(lines, number, size)
        flat = [v for pair in pairs for v in pair]
        out += emit(f"LspVq{number}", "short", fixed(flat, 1 << 14),
                    f"Table 2.4.3.2.6.3-{number}: the {size} (x, y) LSP differences of LSPVQ{number}, interleaved, in 2^-14 units.")
    out += emit("Rate1Codebook", "short", fixed(circular_codebook(lines, "Table 2.4.6.1-2. Circular Codebook for Rate 1 Frames"), 1 << 13),
                "Table 2.4.6.1-2: the circular codebook of Rate 1 frames, in 2^-13 units.")
    out += emit("Rate2Codebook", "short", fixed(circular_codebook(lines, "Table 2.4.6.1-1. Circular Codebook for Rate 1/2 Frames"), 1 << 13),
                "Table 2.4.6.1-1: the circular codebook of Rate 1/2 frames, in 2^-13 units.")
    out += emit("LinearGain", "short", gain_table(lines),
                "Table 2.4.6.2.1-3: the linear codebook gain of each log gain from 0 to 60 dB, in 2^-3 units.")
    h = band_pass(lines)
    out += emit("BandPass", "double", [repr(v) for v in h], "Table 2.4.8.1.2-1: h(1) to h(21), the band-pass filter of the Rate 1/4 excitation.", 7)
    bits = allocations(lines)
    tables = [("Table 2.4.7.1-1. Rate 1 Packet Structure (Part 1 of 3)", r"2\.4\.7\.2 Rate 1/2 Packing", 266, "1", "Rate1Packing"),
              ("Table 2.4.7.2-1. Rate 1/2 Packet Structure", r"2\.4\.7\.3 Rate 1/4 Packing", 124, "1/2", "Rate2Packing"),
              ("Table 2.4.7.3-1. Rate 1/4 Packet Structure", r"2\.4\.7\.4 Rate 1/8 Packing", 54, "1/4", "Rate4Packing"),
              ("Table 2.4.7.4-1. Rate 1/8 Packet Structure", r"2\.4\.8 Decoding at the", 20, "1/8", "Rate8Packing")]
    for title, end, size, rate, name in tables:
        order, owner = packet(lines, title, end, size, rate, bits)
        out += emit(name, "ushort", order,
                    f"Table {title.split()[1][:-1]}: for each of the {size} bits, first transmitted first, the code (QcelpCodes) times 8 plus the bit.")
        if rate == "1/4":
            out += emit("Rate4Seed", "byte", quarter_seed(lines, owner),
                        "Table 2.4.6.1.5-1: the Rate 1/4 packet bits (numbered as in Table 2.4.7.3-1) that form DECSD, most significant first.")
    out = out.rstrip("\n") + "\n}\n"
    with open(os.path.join(sys.argv[2], "QcelpTables.g.cs"), "w", encoding="utf-8", newline="\n") as f:
        f.write(out)


main()
