# Collation witness files

The reserved key check refuses a key that starts with a form the engine keeps for itself: `caller|`,
`approval-moved|` and `due-state|`. It reads a key through each code point's compatibility decomposition, and a code
point in its fold table (`ReservedKeyFold`) also as each of the table's readings. A store that ignores case and
accents compares keys through its collation's weights instead. So a code point that a collation equates with a letter
of a reserved form, but that does not decompose to that letter, could make a key that the store treats as a reserved
form. The witness checks the check against real collations.

`ReservedKeyCollationTests` runs two witnesses:

- **.NET's own collation**, computed on every test run: the invariant culture's `CompareInfo`, ignoring case, marks,
  width and kana type. On net10.0 it reads ICU; on net48 on Windows it reads NLS.
- **SQL Server collations**, read once from a real store into the CSV files of this folder. The test checks every
  line of every file here on every run.

The three files here were read on 2026-12-02 from SQL Server 12.0.2000.8 (Azure SQL Database), each file's first
comment line naming its collation and the version property it reported:

| File | Ranges | Code points | Misses after the fold table |
|---|---|---|---|
| `Latin1_General_CI_AI.csv` | 480 | 1,068,614 | 12, all carried |
| `SQL_Latin1_General_CP1_CI_AI.csv` | 480 | 1,068,614 | 12, all carried |
| `Latin1_General_100_CI_AI_SC.csv` | 714 | 6,245 | 15, all carried |

The first check against them missed 22 readings of letters, which the fold table now holds (16 new code points, and a
second reading for 6 it held, such as the esh, U+0283, which the version 80 collations equate with `e` and the others
with `s`), and 18 marks, which are carried (below). A folder that holds only this README checks nothing in the second
witness.

## What a file holds

One file per collation, named for it, such as `Latin1_General_100_CI_AI_SC.csv`. Each file lists every code point the
collation equates with a piece of a reserved form (1 to 3 characters, as the form spells it, such as `c`, `st` or
`er|`), or with nothing (no weight at all). Code points it equates with neither are not listed.

The format, which `CollationWitnessFile` reads:

- A line that starts with `#` is a comment. Blank lines are skipped.
- The first other line is the header `first,last,reading`.
- Every other line is one range: the first and the last code point, as 4 to 6 upper-case hex digits with no `U+`,
  and the reading. The reading is the piece every code point of the range equates with, or empty for no weight.
- Ranges come in ascending order of their first code point, and two ranges of one reading never overlap. A collation
  can equate one code point with more than one reading, and the file then lists it once for each, so ranges of
  different readings may overlap. A surrogate code point (D800 to DFFF) inside a range is skipped, since a surrogate
  alone is not text.

For example:

```
# Latin1_General_100_CI_AI_SC, read on <date>
first,last,reading
0000,0008,
0043,0043,c
00C7,00C7,c
```

Anything else in a file fails the test with the file and the line, so a broken file never passes as an empty one.

## How the files are made

The store suite's opt-in case `CollationWitnessTests` runs against a SQL Server database. It needs
`PRODUCT_TEST_SQLSERVER` and `PRODUCT_COLLATION_WITNESS_OUT`, and writes one file per collation into the output
folder: `Latin1_General_CI_AI`, `Latin1_General_100_CI_AI_SC` and `SQL_Latin1_General_CP1_CI_AI`. For every code
point from U+0000 to U+10FFFF but the surrogates, it compares inside a frame, `N'a' + NCHAR(cp) + N'b' = N'a' + s +
N'b'`, so SQL Server's padding of trailing spaces gives no false hit. A supplementary code point is sent as its
surrogate pair. Every reading a code point equals is written, not only the first. Consecutive code points with the
same reading are written as one range, which keeps a file small under a version 80 collation, where many code points
equal nothing.

The files are copied here by hand after the run, and the test runs over them before they are kept.

## What a miss means

Each code point and reading gives keys: the code point in place of the piece, at every place a reserved form spells
it, or, for no weight, the code point inside each form. Every such key must be refused. A key that is not refused is
a miss, of one of three kinds:

- **Printable ASCII** (U+0020 to U+007E) is carried, never fixed. The check reads printable ASCII as itself, so no
  reading of the check could refuse it. It is listed in the test's `CarriedPrintableAscii`, and a new one fails the
  test until it is recorded there.
- **Not yet folded**: a known miss, listed in the test's `NotYetFolded` and carried. An entry leaves the list once the
  check reads it as its piece; another test fails until it does. Today the list holds the 18 marks the SQL files
  equate with `a`: the Arabic shadda (U+0651) and its presentation forms (U+FE7C, U+FE7D), the iteration marks (U+3005,
  U+3031 to U+3035, U+303B, U+309D, U+309E, U+A015), the prolonged sound marks (U+30FC, U+FF70), the katakana iteration
  marks (U+30FD, U+30FE) and the katakana double hyphen (U+30A0). Each repeats or lengthens the character before it in
  the collation, and in the frame that character is `a`, so folding them as `a` would be wrong. That they repeat the
  character before them is inferred from what the marks are and from the one frame, not measured: every one reads as
  `a` or as nothing in each file, never as another letter. A second frame, such as `N'c' + NCHAR(cp) + N'b'`, would
  measure it. A check that reads such a mark as the character before it needs a design of its own. No store today
  compares keys ignoring case and accents, so the miss is latent.
- **Any other miss** fails the test.

Language collations, such as German phonebook order, are out of scope: the witness reads the SQL Server collations a
store binding is likely to use. The Azure SQL store itself compares keys in a binary collation, so none of the three
collations above is used by a store today.
