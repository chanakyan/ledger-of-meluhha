#!/usr/bin/env -S dotnet fsi
// SPDX-License-Identifier: BSD-2-Clause
// Implements: Ledger of Meluhha §Sources — Mahadevan 1977 Phase 3 (per-text metadata + corpus_stat correction)
// Coding standard: spec/fsharp/reference/fsharp_coding_standard.tex
//
// Parse the Texts section of Mahadevan 1977 — The Indus Script:
// Texts, Concordance and Tables (ASI Memoir No. 77) — and ingest
// the per-text-line metadata into a new mahadevan_text_line table.
//
// Source: data/m77-archive/m77_djvu.txt (cached archive.org DjVuTXT).
//
// What Phase 3 adds:
//
//   1. NEW TABLE mahadevan_text_line — per-line metadata for each
//      text in the M77 corpus. Columns (text_no, side, line_no,
//      object_type, field_symbol, direction) encoded from the
//      6-digit metadata strings in the Texts section.
//
//      Encoding per M77 §Code 1 (p.20):
//        col 5    Type           1=Seal 2=Sealing 3=Mini-tablet
//                                4=PotteryGraffiti 5=CopperTablet
//                                6=BronzeImpl 7=IvoryBoneRod 9=Misc
//        col 6    Side           0=only 1-6=sides 1-6
//        col 7-8  Field symbol   00-99 (per Code 4)
//        col 9    Line number    0=only 1=first line 2=second line
//        col 10   Direction      1=RTL 2=LTR 3=single-sign 9=doubtful
//
//      Per-text sign sequences are NOT in this table — the OCR
//      renders signs as image-glyph garbage. Sign sequences remain
//      deferred-by-design until either JP2 + glyph segmentation or
//      the IDF80 digital concordance is pulled.
//
//   2. CORRECTION TO corpus_stat (per M77 §13.1, line 2114, verified):
//        "The corpus comprises 2906 texts in 3573 lines with
//         13372 legible sign occurrences"
//
//      Phase 1 used the project paper's number n_texts=3548 from
//      §Sources. The paper's number is wrong — M77 itself says 2906
//      texts (= number of inscribed objects; one text per object)
//      and 3573 lines. n_sign_occurrences=13372 was unknown in
//      Phase 1 (set to 0 sentinel); now set to the verified value.
//
//      Updated corpus_stat for MAHADEVAN:
//        n_artefacts        2906   (unchanged, was correct)
//        n_texts            2906   (was 3548 — corrected per M77 §13.1)
//        n_sign_occurrences 13372  (was 0     — set per M77 §13.1)
//        n_legible_signs    419    (unchanged)
//        n_distinct_signs   419    (unchanged)
//        sign_id_range_low  1      (unchanged)
//        sign_id_range_high 419    (unchanged)
//
// Parser caveats:
//
//   - Only "<text_no:4digit> <metadata:5-6digit>" full entries are
//     parsed. Continuation lines (just "L D" as 2 digits indicating
//     line 2 of a multi-line text) are NOT parsed in this pass.
//     Most M77 texts are single-line so this captures most rows but
//     undercounts lines for the ~5% of multi-line objects.
//
//   - OCR noise interspersed with valid entries is filtered out by
//     the regex. The Texts section bounds are defined by recognised
//     header strings ("TEXTS IN THE INDUS SCRIPT" / "CONCORDANCE TO
//     THE TEXTS").
//
// Usage:
//   dotnet fsi indus_ingest_mahadevan_phase3.fsx <output-db>
//   dotnet fsi indus_ingest_mahadevan_phase3.fsx indus_corpus.db

#r "nuget: Microsoft.Data.Sqlite, 8.0.13"

open System
open System.IO
open System.Text.RegularExpressions
open Microsoft.Data.Sqlite

let args = fsi.CommandLineArgs |> Array.tail

let dbPath =
    match args with
    | [| db |] -> db
    | _ ->
        eprintfn "Usage: dotnet fsi indus_ingest_mahadevan_phase3.fsx <output-db>"
        exit 1

if not (File.Exists dbPath) then
    eprintfn "ERROR: database not found: %s" dbPath
    exit 1

let sourceCode = "MAHADEVAN"

let m77TxtPath = Path.Combine(__SOURCE_DIRECTORY__, "data", "m77-archive", "m77_djvu.txt")

if not (File.Exists m77TxtPath) then
    eprintfn "ERROR: M77 OCR text not found: %s" m77TxtPath
    eprintfn "       Should have been committed in Phase 2."
    exit 1

// === PARSE Texts section =====================================================

type TextLine =
    { TextNo:      int
      Side:        int
      LineNo:      int
      ObjectType:  int
      FieldSymbol: int
      Direction:   int }

// Full entry: 4-digit text number + 5-6 digit metadata
let fullEntry = Regex(@"^\s*(\d{4})\s+(\d{5,6})\s*$", RegexOptions.Compiled)

// Section boundary markers
let textsHeader     = "TEXTS IN THE INDUS SCRIPT"
let endOfTextsHints =
    [| "CONCORDANCE TO THE TEXTS"
       "Concordance to the Texts"
       "TABLE I FREQUENCY"
       "APPENDIX I"
       "TABLES" |]

let decodeMetadata (textNo: int) (md: string) : TextLine option =
    // Pad 5-digit to 6 by inserting leading zero in field symbol position
    // (field code 0-9 vs 01-99 in the original layout).
    let md6 =
        if md.Length = 6 then md
        elif md.Length = 5 then md.[0..1] + "0" + md.[2..]
        else md
    if md6.Length <> 6 then None
    else
        let parseDigit (c: char) =
            if Char.IsDigit c then Some (int c - int '0')
            else None
        let parsePair (s: string) =
            match Int32.TryParse s with
            | true, n -> Some n
            | _ -> None
        match parseDigit md6.[0],
              parseDigit md6.[1],
              parsePair (md6.[2..3]),
              parseDigit md6.[4],
              parseDigit md6.[5] with
        | Some t, Some s, Some f, Some l, Some d
            when d = 1 || d = 2 || d = 3 || d = 9 ->
            Some { TextNo      = textNo
                   Side        = s
                   LineNo      = l
                   ObjectType  = t
                   FieldSymbol = f
                   Direction   = d }
        | _ -> None

let parseTexts (lines: string seq) : TextLine list =
    let folder (state: bool * TextLine list) (line: string) : bool * TextLine list =
        let (inTexts, acc) = state
        let trimmed = line.Trim()
        let nowInTexts =
            if trimmed.Contains(textsHeader) then true
            elif endOfTextsHints |> Array.exists (fun h -> trimmed.Contains h) then false
            else inTexts
        if not nowInTexts then (nowInTexts, acc)
        else
            let m = fullEntry.Match(trimmed)
            if not m.Success then (nowInTexts, acc)
            else
                let textNo = Int32.Parse m.Groups.[1].Value
                let metadata = m.Groups.[2].Value
                // M77 text numbers run 1001..9999 (4-digit range).
                // Reject 4-digit numbers outside this range (likely OCR garbage).
                if textNo < 1001 || textNo > 9999 then (nowInTexts, acc)
                else
                    match decodeMetadata textNo metadata with
                    | Some tl -> (nowInTexts, tl :: acc)
                    | None    -> (nowInTexts, acc)
    let (_, accReversed) = lines |> Seq.fold folder (false, [])
    accReversed |> List.rev

printfn "Reading %s ..." m77TxtPath
let allLines = File.ReadAllLines m77TxtPath
printfn "  %d OCR lines" allLines.Length

let parsed = parseTexts allLines
printfn "  %d text-line entries parsed" (List.length parsed)

// Deduplicate by (text_no, side, line_no) — OCR can echo entries when the
// section header appears multiple times (page breaks).
let unique =
    parsed
    |> List.groupBy (fun t -> (t.TextNo, t.Side, t.LineNo))
    |> List.map (fun (_, group) -> List.head group)

printfn "  %d unique (text_no, side, line_no) keys after dedup" (List.length unique)

// Summary stats (for sanity check vs M77 §13.1 numbers).
let directionHistogram =
    unique
    |> List.countBy (fun t -> t.Direction)
    |> List.sortBy fst
printfn "  Direction histogram (vs M77 §10: 1=2974 2=235 3=190 9=174+):"
for (code, count) in directionHistogram do
    printfn "    code %d: %d" code count

let typeHistogram =
    unique
    |> List.countBy (fun t -> t.ObjectType)
    |> List.sortBy fst
printfn "  Object-type histogram (vs M77 §Code 2, types 1-7, 9):"
for (code, count) in typeHistogram do
    printfn "    type %d: %d" code count

let distinctTexts = unique |> List.map (fun t -> t.TextNo) |> List.distinct |> List.length
printfn "  Distinct text numbers: %d (M77 §13.1 says 2906 texts; parser undercounts due to OCR noise + continuation lines)" distinctTexts

// === SCHEMA: defensive migration =============================================

let migrations = [
    """
    CREATE TABLE IF NOT EXISTS mahadevan_text_line (
        source_code   TEXT    NOT NULL REFERENCES source(code),
        text_no       INTEGER NOT NULL,
        side          INTEGER NOT NULL,
        line_no       INTEGER NOT NULL,
        object_type   INTEGER,
        field_symbol  INTEGER,
        direction     INTEGER NOT NULL CHECK(direction IN (1,2,3,9)),
        PRIMARY KEY (source_code, text_no, side, line_no)
    ) STRICT;
    """
    """
    CREATE INDEX IF NOT EXISTS idx_mahadevan_text_line_by_type
        ON mahadevan_text_line(source_code, object_type);
    """
    """
    CREATE INDEX IF NOT EXISTS idx_mahadevan_text_line_by_direction
        ON mahadevan_text_line(source_code, direction);
    """ ]

// === EXEC ====================================================================

let conn = new SqliteConnection($"Data Source={dbPath}")
conn.Open()

let txn = conn.BeginTransaction()

try
    // 1. Schema migrations (idempotent).
    for sql in migrations do
        use cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <- sql
        cmd.ExecuteNonQuery() |> ignore

    // 2. Per-text-line metadata UPSERT.
    let upsertSql =
        "INSERT INTO mahadevan_text_line " +
        "(source_code, text_no, side, line_no, object_type, field_symbol, direction) " +
        "VALUES ($src, $t, $s, $l, $ot, $fs, $d) " +
        "ON CONFLICT(source_code, text_no, side, line_no) DO UPDATE SET " +
        "object_type=excluded.object_type, field_symbol=excluded.field_symbol, " +
        "direction=excluded.direction"
    for t in unique do
        use cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <- upsertSql
        cmd.Parameters.AddWithValue("$src", sourceCode)      |> ignore
        cmd.Parameters.AddWithValue("$t",   t.TextNo)        |> ignore
        cmd.Parameters.AddWithValue("$s",   t.Side)          |> ignore
        cmd.Parameters.AddWithValue("$l",   t.LineNo)        |> ignore
        cmd.Parameters.AddWithValue("$ot",  t.ObjectType)    |> ignore
        cmd.Parameters.AddWithValue("$fs",  t.FieldSymbol)   |> ignore
        cmd.Parameters.AddWithValue("$d",   t.Direction)     |> ignore
        cmd.ExecuteNonQuery() |> ignore

    // 3. corpus_stat correction (per M77 §13.1 verified).
    let updateStat = conn.CreateCommand()
    updateStat.Transaction <- txn
    updateStat.CommandText <-
        "UPDATE corpus_stat SET " +
        "n_texts = 2906, " +                          // was 3548 — paper was wrong
        "n_sign_occurrences = 13372, " +              // was 0 sentinel
        "note = $note " +
        "WHERE source_code = $src"
    let newNote =
        "Verified from M77 §13.1 (line 2114): '2906 texts in 3573 lines with 13372 legible " +
        "sign occurrences'. n_artefacts = n_texts = 2906 (one text per inscribed object in M77 " +
        "vocabulary; the paper's earlier 3548 was a line-count misattribution). n_lines (3573) " +
        "is stored in reading_direction_stat aggregates per Phase 2."
    updateStat.Parameters.AddWithValue("$note", newNote)   |> ignore
    updateStat.Parameters.AddWithValue("$src",  sourceCode) |> ignore
    let affected = updateStat.ExecuteNonQuery()
    if affected <> 1 then
        failwithf "corpus_stat UPDATE affected %d rows (expected 1) — Phase 1 not run?" affected

    txn.Commit()

    printfn ""
    printfn "OK: ingested Mahadevan 1977 metadata (Phase 3)"
    printfn "  mahadevan_text_line rows : %d" (List.length unique)
    printfn "  corpus_stat updated     : n_texts 3548 -> 2906, n_sign_occurrences 0 -> 13372"
with
| ex ->
    txn.Rollback()
    eprintfn "FAIL: %s" ex.Message
    eprintfn "%s" ex.StackTrace
    exit 1
