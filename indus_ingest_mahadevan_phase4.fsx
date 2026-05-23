#!/usr/bin/env -S dotnet fsi
// SPDX-License-Identifier: BSD-2-Clause
// Implements: Ledger of Meluhha §Sources — Mahadevan 1977 Phase 4 (field symbols) + CISI Vol. 1/2 bibliography
// Coding standard: spec/fsharp/reference/fsharp_coding_standard.tex
//
// Two M77-archive-derived ingests bundled here because both are
// small and both come from the same archive.org pull as Phase 2/3:
//
//   1. NEW TABLE field_symbol — Mahadevan 1977 Appendix II (p.793),
//      the 99-entry catalog of pictorial field symbols (Code 4)
//      that accompany the inscribed texts. Each row: code 1..99,
//      label (one-line description), frequency (corpus occurrence
//      count from M77's own tally), category (A. ANIMALS, B. REPTILES
//      etc. — Appendix II section header carried down).
//
//   2. bibliography_reference rows for the two CISI volumes whose
//      OCR is now in data/m77-archive/. Both 1987, archived at
//      archive.org under the same identifier as M77.
//
// Sources cached locally:
//   data/m77-archive/m77_djvu.txt           (Phase 4.1, Appendix II)
//   data/m77-archive/cisi_india_djvu.txt    (Phase 4.2, Vol. 1)
//   data/m77-archive/cisi_pakistan_djvu.txt (Phase 4.2, Vol. 2)
//
// Usage:
//   dotnet fsi indus_ingest_mahadevan_phase4.fsx <output-db>
//   dotnet fsi indus_ingest_mahadevan_phase4.fsx indus_corpus.db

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
        eprintfn "Usage: dotnet fsi indus_ingest_mahadevan_phase4.fsx <output-db>"
        exit 1

if not (File.Exists dbPath) then
    eprintfn "ERROR: database not found: %s" dbPath
    exit 1

let archiveDir = Path.Combine(__SOURCE_DIRECTORY__, "data", "m77-archive")
let m77TxtPath = Path.Combine(archiveDir, "m77_djvu.txt")

if not (File.Exists m77TxtPath) then
    eprintfn "ERROR: M77 OCR text not found: %s" m77TxtPath
    exit 1

// === PARSE Appendix II — Field Symbols =======================================

type FieldSymbol =
    { Code: int
      Label: string
      Frequency: int option
      Category: string option }

let appendixIIStartMarkers =
    [| "APPENDIX II: UST OF FIELD SYMBOLS"
       "APPENDIX II: LIST OF FIELD SYMBOLS"
       "APPENDIX II LIST OF FIELD SYMBOLS"
       "APPENDIX II" |]

let appendixIIEndMarkers =
    [| "APPENDIX III"
       "APPENDIX IV"
       "Ell usi rations; of Field Symbols" |]

// Category header — single capital letter followed by ". " and some text.
// Permissive: M77's OCR has F. ANTHROPOMORPHIC (DIVINE, ...), O. SCENES'
// WITH ..., H. various SYMBOLS — punctuation and case vary.
let categoryHeader = Regex(@"^([A-Z])\.\s+([A-Za-z][A-Za-z ,.'&()\-]{3,60}?)\.?$", RegexOptions.Compiled)
let codeOnly       = Regex(@"^([0-9]{1,2})$", RegexOptions.Compiled)
let numericOnly    = Regex(@"^([0-9]{1,4})$", RegexOptions.Compiled)
let plateRef       = Regex(@"^[0-9]+\s*-\s*[0-9]+$", RegexOptions.Compiled)

let parseAppendixII (lines: string seq) : FieldSymbol list =
    // State: (insideAppendix, currentCategory, currentField, currentDescParts, accumulator)
    let mutable inside = false
    let mutable category : string option = None
    let mutable current : (int * string list * int option) option = None
    let mutable acc : FieldSymbol list = []

    let flushCurrent () =
        match current with
        | Some (code, descParts, freq) ->
            let label = String.concat " " (List.rev descParts) |> fun s -> s.Trim()
            acc <- { Code      = code
                     Label     = label
                     Frequency = freq
                     Category  = category } :: acc
        | None -> ()

    for raw in lines do
        let line = raw.Trim()
        if line.Length = 0 then () else
        if not inside then
            if appendixIIStartMarkers |> Array.exists (fun m -> line.Contains m) then
                inside <- true
        else
            if appendixIIEndMarkers |> Array.exists (fun m -> line.Contains m) then
                flushCurrent ()
                current <- None
                inside <- false
            else
                let mCat = categoryHeader.Match(line)
                let mCode = codeOnly.Match(line)
                let mNum = numericOnly.Match(line)
                if mCat.Success && line.Length <= 70 then
                    // Category header (A. ANIMALS, B. REPTILES etc.)
                    category <- Some (mCat.Groups.[2].Value.Trim())
                elif mCode.Success then
                    let code = Int32.Parse mCode.Groups.[1].Value
                    if code >= 1 && code <= 99 then
                        flushCurrent ()
                        current <- Some (code, [], None)
                    else
                        // Numeric line that isn't a code — maybe a frequency for current
                        match current with
                        | Some (c, d, None) -> current <- Some (c, d, Some code)
                        | _ -> ()
                elif plateRef.IsMatch line then
                    () // ignore plate references like "1-7" / "63-67"
                elif mNum.Success then
                    let n = Int32.Parse mNum.Groups.[1].Value
                    // First standalone number after description = frequency
                    match current with
                    | Some (c, d, None) -> current <- Some (c, d, Some n)
                    | _ -> ()
                else
                    // Description text
                    match current with
                    | Some (c, d, freq) -> current <- Some (c, line :: d, freq)
                    | None -> ()
    flushCurrent ()
    List.rev acc

// Canonical category by code range, from M77 §3 Code 4 (p.30).
// The OCR-parsed "category" from Appendix II is unreliable because the
// appendix has sub-headings (e.g. "B. GROUPS OF ANIMALS" within A.
// ANIMALS) that aren't primary categories — the real categories are
// strict code ranges per Code 4.
let canonicalCategory (code: int) : string =
    match code with
    | c when c >= 1  && c <= 35 -> "A. Animals"
    | c when c >= 36 && c <= 42 -> "D. Reptiles, fish, birds, etc."
    | c when c >= 43 && c <= 46 -> "E. Trees and leaves"
    | c when c >= 47 && c <= 59 -> "F. Anthropomorphic (divine, semi-divine or human) forms"
    | c when c >= 60 && c <= 81 -> "G. Scenes with anthropomorphic and animal figures, trees and other objects"
    | c when c >= 82 && c <= 98 -> "H. Various symbols, motifs and geometrical patterns"
    | 99                        -> "I. Damaged or illegible field symbol"
    | _                         -> "Unknown"

printfn "Parsing %s ..." m77TxtPath
let m77Lines = File.ReadAllLines m77TxtPath
let parsedFromOcr = parseAppendixII m77Lines
// Override OCR-parsed category with canonical range-based category.
let fieldSymbols =
    parsedFromOcr
    |> List.map (fun fs -> { fs with Category = Some (canonicalCategory fs.Code) })
printfn "  %d field-symbol rows parsed" (List.length fieldSymbols)
printfn "  Code range: %d..%d"
    (if List.isEmpty fieldSymbols then 0 else (fieldSymbols |> List.map (fun f -> f.Code) |> List.min))
    (if List.isEmpty fieldSymbols then 0 else (fieldSymbols |> List.map (fun f -> f.Code) |> List.max))
printfn "  Categories: %s"
    (fieldSymbols
     |> List.choose (fun f -> f.Category)
     |> List.distinct
     |> String.concat "; ")
printfn "  With frequency: %d / %d"
    (fieldSymbols |> List.filter (fun f -> f.Frequency.IsSome) |> List.length)
    (List.length fieldSymbols)

// === DATA: CISI bibliography references ======================================
//
// Both volumes published 1987 in two-fold series:
//   - Annales Academiae Scientiarum Fennicae, Series B
//   - Memoirs of the relevant national archaeology survey
// Both archived at archive.org under the same identifier as M77.

type BibRow =
    { CitationKey: string
      SourceCode:  string
      Author:      string
      Year:        int
      Title:       string
      Venue:       string
      Url:         string }

let cisiBibs : BibRow list = [
    { CitationKey = "JoshiParpola1987"
      SourceCode  = "CISI_JP1987"
      Author      = "Joshi, Jagat Pati and Parpola, Asko (eds.)"
      Year        = 1987
      Title       = "Corpus of Indus Seals and Inscriptions. Vol. 1: Collections in India"
      Venue       = "Annales Academiae Scientiarum Fennicae, Series B 239 / Memoirs of the Archaeological Survey of India 86. Helsinki."
      Url         = "https://archive.org/details/TheIndusScript.TextConcordanceAndTablesIravathanMahadevan" }
    { CitationKey = "ShahParpola1991"
      SourceCode  = "CISI_JP1987"  // same source_code in this repo; volumes are subsumed
      Author      = "Shah, Sayid Ghulam Mustafa and Parpola, Asko (eds.)"
      Year        = 1991
      Title       = "Corpus of Indus Seals and Inscriptions. Vol. 2: Collections in Pakistan"
      Venue       = "Annales Academiae Scientiarum Fennicae, Series B 240 / Memoirs of the Department of Archaeology and Museums, Government of Pakistan, Vol. 5. Helsinki."
      Url         = "https://archive.org/details/TheIndusScript.TextConcordanceAndTablesIravathanMahadevan" } ]

// === SCHEMA: defensive migrations ============================================

let migrations = [
    """
    CREATE TABLE IF NOT EXISTS field_symbol (
        source_code  TEXT NOT NULL REFERENCES source(code),
        code         INTEGER NOT NULL,
        label        TEXT NOT NULL,
        frequency    INTEGER,
        category     TEXT,
        PRIMARY KEY (source_code, code)
    ) STRICT;
    """
    """
    CREATE INDEX IF NOT EXISTS idx_field_symbol_category
        ON field_symbol(source_code, category);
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

    // 2. Field symbols INSERT OR IGNORE (first-pass wins; the OCR repeats
    //    the appendix on later sub-pages with stale category state, so we
    //    intentionally take the first observation of each code).
    let fsCount =
        if List.length fieldSymbols >= 50 then
            // Wipe MAHADEVAN field_symbol rows before re-ingest so re-runs are
            // deterministic from current parser state, not the union of all
            // historical parser states.
            use clear = conn.CreateCommand()
            clear.Transaction <- txn
            clear.CommandText <- "DELETE FROM field_symbol WHERE source_code = 'MAHADEVAN'"
            clear.ExecuteNonQuery() |> ignore

            let insertSql =
                "INSERT OR IGNORE INTO field_symbol (source_code, code, label, frequency, category) " +
                "VALUES ($src, $c, $l, $f, $cat)"
            for fs in fieldSymbols do
                use cmd = conn.CreateCommand()
                cmd.Transaction <- txn
                cmd.CommandText <- insertSql
                cmd.Parameters.AddWithValue("$src", "MAHADEVAN")     |> ignore
                cmd.Parameters.AddWithValue("$c",   fs.Code)         |> ignore
                cmd.Parameters.AddWithValue("$l",   fs.Label)        |> ignore
                cmd.Parameters.AddWithValue("$f",
                    match fs.Frequency with
                    | Some n -> box n
                    | None   -> box DBNull.Value)                    |> ignore
                cmd.Parameters.AddWithValue("$cat",
                    match fs.Category with
                    | Some s -> box s
                    | None   -> box DBNull.Value)                    |> ignore
                cmd.ExecuteNonQuery() |> ignore
            List.length fieldSymbols
        else
            eprintfn "WARN: only %d field-symbol rows parsed (< 50 threshold); skipping insert" (List.length fieldSymbols)
            0

    // 3. CISI bibliography UPSERT.
    for b in cisiBibs do
        use cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <-
            "INSERT INTO bibliography_reference (source_code, citation_key, author, year, title, venue, url) " +
            "VALUES ($src, $ck, $author, $year, $title, $venue, $url) " +
            "ON CONFLICT(source_code, citation_key) DO UPDATE SET " +
            "author=excluded.author, year=excluded.year, title=excluded.title, " +
            "venue=excluded.venue, url=excluded.url"
        cmd.Parameters.AddWithValue("$src",    b.SourceCode)  |> ignore
        cmd.Parameters.AddWithValue("$ck",     b.CitationKey) |> ignore
        cmd.Parameters.AddWithValue("$author", b.Author)      |> ignore
        cmd.Parameters.AddWithValue("$year",   b.Year)        |> ignore
        cmd.Parameters.AddWithValue("$title",  b.Title)       |> ignore
        cmd.Parameters.AddWithValue("$venue",  b.Venue)       |> ignore
        cmd.Parameters.AddWithValue("$url",    b.Url)         |> ignore
        cmd.ExecuteNonQuery() |> ignore

    txn.Commit()

    printfn ""
    printfn "OK: ingested Mahadevan 1977 metadata (Phase 4)"
    printfn "  field_symbol rows           : %d  (M77 Appendix II, p.793)" fsCount
    printfn "  bibliography_reference rows : %d  (CISI Vol. 1 + 2)" (List.length cisiBibs)
with
| ex ->
    txn.Rollback()
    eprintfn "FAIL: %s" ex.Message
    eprintfn "%s" ex.StackTrace
    exit 1
