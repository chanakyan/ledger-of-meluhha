#!/usr/bin/env -S dotnet fsi
// SPDX-License-Identifier: BSD-2-Clause
// Implements: Ledger of Meluhha §Sources — Mahadevan 1977 metadata scaffold
// Coding standard: spec/fsharp/reference/fsharp_coding_standard.tex
//
// Ingest Mahadevan 1977 — The Indus Script: Texts, Concordance and Tables
// (ASI Memoir No. 77) — corpus headline stats and bibliography reference
// into indus_corpus.db.
//
// Scope (Phase 1 — verifiable metadata only):
//   - corpus_stat row with the headline numbers cited in
//     ledger_of_meluhha.tex §Sources (lines 1832-1841):
//       2,906 inscribed objects, 3,548 lines of text, 419 sign IDs.
//   - bibliography_reference row for Mahadevan 1977 ASI Memoir No. 77.
//   - source row asserted via INSERT OR IGNORE (existing row preserved).
//
// Deliberately SKIPPED — Phase 1 will not fabricate:
//   - sites: Mahadevan 1977's Table I site list is not in this repo.
//     Existing MAHADEVAN sites (Harappa, Mohenjo-daro, Kalibangan,
//     Lothal) are correct but incomplete. Dholavira (excavated 1990)
//     and Rojdi (post-1977 publications) do NOT belong under MAHADEVAN
//     and are removed in a separate housekeeping step.
//   - artefact_type: Mahadevan 1977's typology not transcribed here.
//   - reading_direction_code / reading_direction_stat: the brief from
//     a previous session reported marginal totals (3214/73/198/88) as
//     "plausible but unverified"; their sum (3573) also contradicts the
//     paper's n_texts (3548). Not ingested without primary verification.
//
// n_sign_occurrences is set to 0 as a sentinel with a // FIXME marker
// in corpus_stat.note; Phase 2 (glyph segmentation) will compute and set
// the true value from per-text sign sequences.
//
// Usage:
//   dotnet fsi indus_ingest_mahadevan.fsx <output-db>
//   dotnet fsi indus_ingest_mahadevan.fsx indus_corpus.db

#r "nuget: Microsoft.Data.Sqlite, 8.0.13"

open System
open System.IO
open Microsoft.Data.Sqlite

let args = fsi.CommandLineArgs |> Array.tail

let dbPath =
    match args with
    | [| db |] -> db
    | _ ->
        eprintfn "Usage: dotnet fsi indus_ingest_mahadevan.fsx <output-db>"
        exit 1

if not (File.Exists dbPath) then
    eprintfn "ERROR: database not found: %s" dbPath
    exit 1

// === DATA: source row (assert; do not overwrite if present) ==================

let sourceCode = "MAHADEVAN"

let sourceRow =
    {| Code = sourceCode
       Name = "Mahadevan 1977 — The Indus Script: Texts, Concordance and Tables"
       Year = 1977
       Note = "Iravatham Mahadevan. ASI Memoir No. 77 (alt. ASI MASI 86, AASF B 239). 2,906 inscribed objects, 3,548 lines of text, 419 sign IDs. IDF80 digital update hosted by Roja Muthiah Research Library since 2021." |}

// === DATA: corpus headline stats =============================================
//
// Source: ledger_of_meluhha.tex §Sources, lines 1832-1841:
//   "The 1977 ASI Memoir No.~77 ... is the foundational digital-prior
//    corpus: 2{,}906 inscribed objects, 3{,}548 lines of text, 419 sign IDs."
//
// n_sign_occurrences = 0 is a Phase-1 sentinel. Phase 2 (per-text sign
// sequence ingest) will populate this from sign_occurrence aggregation.

let corpusStatNote =
    "FIXME: n_sign_occurrences = 0 is a Phase-1 sentinel. " +
    "Per-text sign sequences are not yet ingested for MAHADEVAN " +
    "(Phase 2 deferred-by-design — requires glyph segmentation of " +
    "M77 plates). Sign-ID range 1..419 covers Mahadevan's catalogued " +
    "signs. n_artefacts, n_texts, n_distinct_signs from " +
    "ledger_of_meluhha.tex §Sources."

let corpusStat =
    {| Artefacts          = 2906
       Texts              = 3548
       SignOccurrences    = 0      // Phase-1 sentinel; see note
       LegibleSigns       = 419    // all catalogued signs are legible by inclusion
       DistinctSigns      = 419
       SignIdRangeLow     = 1
       SignIdRangeHigh    = 419
       Note               = corpusStatNote |}

// === DATA: bibliography reference ============================================

let bibRow =
    {| CitationKey = "Mahadevan1977"
       Author      = "Mahadevan, Iravatham"
       Year        = Nullable 1977
       Title       = "The Indus Script: Texts, Concordance and Tables"
       Venue       = "Archaeological Survey of India, Memoir No. 77 (Memoirs of the Archaeological Survey of India 86)"
       Url         = "https://archive.org/details/IndusScriptTextsConcordanceAndTables" |}

// === SCHEMA: defensive idempotent migrations =================================
//
// These tables exist already from earlier ingests (see Fuls 2022 ingest);
// IF NOT EXISTS keeps this script self-contained.

let migrations = [
    """
    CREATE TABLE IF NOT EXISTS source (
        code    TEXT PRIMARY KEY,
        name    TEXT NOT NULL,
        year    INTEGER,
        note    TEXT
    ) STRICT;
    """
    """
    CREATE TABLE IF NOT EXISTS corpus_stat (
        source_code           TEXT PRIMARY KEY REFERENCES source(code),
        n_artefacts           INTEGER NOT NULL,
        n_texts               INTEGER NOT NULL,
        n_sign_occurrences    INTEGER NOT NULL,
        n_legible_signs       INTEGER NOT NULL,
        n_distinct_signs      INTEGER NOT NULL,
        sign_id_range_low     INTEGER,
        sign_id_range_high    INTEGER,
        note                  TEXT
    ) STRICT;
    """
    """
    CREATE TABLE IF NOT EXISTS bibliography_reference (
        citation_key  TEXT NOT NULL,
        source_code   TEXT NOT NULL REFERENCES source(code),
        author        TEXT NOT NULL,
        year          INTEGER,
        title         TEXT NOT NULL,
        venue         TEXT,
        url           TEXT,
        PRIMARY KEY (source_code, citation_key)
    ) STRICT;
    """ ]

// === EXEC ====================================================================

let conn = new SqliteConnection($"Data Source={dbPath}")
conn.Open()

let txn = conn.BeginTransaction()

try
    // 1. Schema migrations (idempotent)
    for sql in migrations do
        use cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <- sql
        cmd.ExecuteNonQuery() |> ignore

    // 2. Source row — INSERT OR IGNORE preserves any existing curated values.
    let cmdSource = conn.CreateCommand()
    cmdSource.Transaction <- txn
    cmdSource.CommandText <-
        "INSERT INTO source (code, name, year, note) " +
        "VALUES ($code, $name, $year, $note) " +
        "ON CONFLICT(code) DO NOTHING"
    cmdSource.Parameters.AddWithValue("$code", sourceRow.Code) |> ignore
    cmdSource.Parameters.AddWithValue("$name", sourceRow.Name) |> ignore
    cmdSource.Parameters.AddWithValue("$year", sourceRow.Year) |> ignore
    cmdSource.Parameters.AddWithValue("$note", sourceRow.Note) |> ignore
    cmdSource.ExecuteNonQuery() |> ignore

    // 3. Corpus headline stats — UPSERT (we trust the paper numbers).
    let cmdStat = conn.CreateCommand()
    cmdStat.Transaction <- txn
    cmdStat.CommandText <-
        "INSERT INTO corpus_stat (source_code, n_artefacts, n_texts, n_sign_occurrences, n_legible_signs, n_distinct_signs, sign_id_range_low, sign_id_range_high, note) " +
        "VALUES ($src, $a, $t, $so, $ls, $ds, $lo, $hi, $note) " +
        "ON CONFLICT(source_code) DO UPDATE SET " +
        "n_artefacts=excluded.n_artefacts, n_texts=excluded.n_texts, " +
        "n_sign_occurrences=excluded.n_sign_occurrences, n_legible_signs=excluded.n_legible_signs, " +
        "n_distinct_signs=excluded.n_distinct_signs, sign_id_range_low=excluded.sign_id_range_low, " +
        "sign_id_range_high=excluded.sign_id_range_high, note=excluded.note"
    cmdStat.Parameters.AddWithValue("$src",  sourceCode)                  |> ignore
    cmdStat.Parameters.AddWithValue("$a",    corpusStat.Artefacts)        |> ignore
    cmdStat.Parameters.AddWithValue("$t",    corpusStat.Texts)            |> ignore
    cmdStat.Parameters.AddWithValue("$so",   corpusStat.SignOccurrences)  |> ignore
    cmdStat.Parameters.AddWithValue("$ls",   corpusStat.LegibleSigns)     |> ignore
    cmdStat.Parameters.AddWithValue("$ds",   corpusStat.DistinctSigns)    |> ignore
    cmdStat.Parameters.AddWithValue("$lo",   corpusStat.SignIdRangeLow)   |> ignore
    cmdStat.Parameters.AddWithValue("$hi",   corpusStat.SignIdRangeHigh)  |> ignore
    cmdStat.Parameters.AddWithValue("$note", corpusStat.Note)             |> ignore
    cmdStat.ExecuteNonQuery() |> ignore

    // 4. Bibliography reference — UPSERT.
    let cmdBib = conn.CreateCommand()
    cmdBib.Transaction <- txn
    cmdBib.CommandText <-
        "INSERT INTO bibliography_reference (source_code, citation_key, author, year, title, venue, url) " +
        "VALUES ($src, $ck, $author, $year, $title, $venue, $url) " +
        "ON CONFLICT(source_code, citation_key) DO UPDATE SET " +
        "author=excluded.author, year=excluded.year, title=excluded.title, " +
        "venue=excluded.venue, url=excluded.url"
    cmdBib.Parameters.AddWithValue("$src",    sourceCode)       |> ignore
    cmdBib.Parameters.AddWithValue("$ck",     bibRow.CitationKey) |> ignore
    cmdBib.Parameters.AddWithValue("$author", bibRow.Author)    |> ignore
    cmdBib.Parameters.AddWithValue("$year",   bibRow.Year)      |> ignore
    cmdBib.Parameters.AddWithValue("$title",  bibRow.Title)     |> ignore
    cmdBib.Parameters.AddWithValue("$venue",  bibRow.Venue)     |> ignore
    cmdBib.Parameters.AddWithValue("$url",    bibRow.Url)       |> ignore
    cmdBib.ExecuteNonQuery() |> ignore

    txn.Commit()

    printfn "OK: ingested Mahadevan 1977 metadata (Phase 1)"
    printfn "  source             : %s (preserved if present)" sourceCode
    printfn "  corpus_stat rows   : 1  (2906 art / 3548 txt / 0 occ / 419 signs)"
    printfn "  bibliography rows  : 1  (%s)" bibRow.CitationKey
    printfn ""
    printfn "  SKIPPED (Phase 1): sites, artefact_type, reading_direction_*"
    printfn "  See script header for why; see commit message for follow-up."
with
| ex ->
    txn.Rollback()
    eprintfn "FAIL: %s" ex.Message
    eprintfn "%s" ex.StackTrace
    exit 1
