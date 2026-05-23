#!/usr/bin/env -S dotnet fsi
// SPDX-License-Identifier: BSD-2-Clause
// Implements: Ledger of Meluhha §Sources — Mahadevan 1977 Phase 2 (sites, types, reading direction)
// Coding standard: spec/fsharp/reference/fsharp_coding_standard.tex
//
// Ingest Mahadevan 1977 — The Indus Script: Texts, Concordance and Tables
// (ASI Memoir No. 77) — site list, object typology, and reading-direction
// codes/stats into indus_corpus.db.
//
// Source: archive.org, identifier
//   TheIndusScript.TextConcordanceAndTablesIravathanMahadevan
// DjVuTXT OCR cached locally at data/m77-archive/m77_djvu.txt.
//
// Phase 2 (this script) is purely additive to Phase 1
// (indus_ingest_mahadevan.fsx). It does NOT modify corpus_stat or
// bibliography_reference rows. It does NOT touch the source row.
//
// What Phase 2 adds:
//
//   1. SITES — 24 rows per M77 §4 "SITES" (p.5-6):
//        5 Major Harappan: Mohenjo-daro, Harappa, Chanhu-daro,
//                          Lothal, Kalibangan
//       14 Other Harappan: Alamgirpur, Amri, Banawali, Chandigarh,
//                          Desalpar, Dholavira, Jhukar, Kot Diji,
//                          Lohumjo-daro, Rakhigadhi, Rojdi, Rupar,
//                          Surkotada, Tarkhanawala Dera
//        5 West Asian:     Djoka (Umma), Kish, Susa, Telloh, Ur
//      This RESTORES IVC_DHOLAVIRA and IVC_ROJDI which the Phase 1
//      commit message wrongly described as "post-publication" and
//      deleted in 298333a. M77 §4 lists Dholavira (1 obj) and Rojdi
//      (2 obj) — discovered pre-1977 as surface finds before formal
//      excavation. Their text counts are tiny but real.
//
//   2. ARTEFACT TYPES — 8 rows per M77 §Code 2 (p.30):
//        codes 1..7, 9. (Code 8 unused in M77.)
//
//   3. READING DIRECTION CODES — 4 rows per M77 §Code 1 (p.20):
//        1 = right-to-left, 2 = left-to-right,
//        3 = single-sign line, 9 = doubtful.
//
//   4. READING DIRECTION STATS — 4 rows per M77 §10 (p.~17-18):
//        RTL=2974, LTR=235, single-sign=190, doubtful=174
//        (= 155 truly-doubtful + 7 top-to-bottom + 12 symmetrical;
//         M77's §10 analytical breakdown rolls back into code 9 in
//         the canonical Code Key). Total: 3573 lines (= M77 Table VI
//         row totals). Note that 3573 is M77's *line* count, not its
//         *text* count (3548) — one text can carry multiple lines in
//         different directions.
//
// What Phase 2 does NOT add (still deferred-by-design):
//
//   - Per-text sign sequences: the M77 archive.org DjVuTXT renders
//     the signs as image-glyph OCR garbage (e.g. "BD*1B**"), not
//     transcribed sign IDs. The per-text metadata strings (object
//     type, side, field symbol, line, direction — the 6-digit codes
//     in the Texts section) are extractable but the sign sequences
//     themselves require either the JP2 images + glyph segmentation
//     or a published digital concordance (IDF80 hosted by Roja
//     Muthiah Research Library, not yet pulled). corpus_stat.n_sign_
//     occurrences stays at the Phase-1 sentinel 0.
//
//   - Per-text metadata table (text_no, type, side, field_symbol,
//     line, direction): worth ingesting in its own pass (~3573 rows
//     parseable from the OCR), but needs a new schema table and is
//     out of scope for this commit.
//
// Usage:
//   dotnet fsi indus_ingest_mahadevan_phase2.fsx <output-db>
//   dotnet fsi indus_ingest_mahadevan_phase2.fsx indus_corpus.db

#r "nuget: Microsoft.Data.Sqlite, 8.0.13"

open System
open System.IO
open Microsoft.Data.Sqlite

let args = fsi.CommandLineArgs |> Array.tail

let dbPath =
    match args with
    | [| db |] -> db
    | _ ->
        eprintfn "Usage: dotnet fsi indus_ingest_mahadevan_phase2.fsx <output-db>"
        exit 1

if not (File.Exists dbPath) then
    eprintfn "ERROR: database not found: %s" dbPath
    exit 1

let sourceCode = "MAHADEVAN"

// === DATA: M77 §4 sites (p.5-6) ==============================================
//
// Text count = "number of inscribed objects from each site" per M77 p.5.
// Region inferred: Indus core = present-day Pakistan & western India;
// Indian core = Gujarat/Rajasthan/Punjab/Haryana east of the border;
// West Asian = Mesopotamia & Elam.

type M77Site =
    { Id: string
      Name: string
      Region: string
      TextCount: int }

let m77Sites : M77Site list = [
    // Major Harappan (5)
    { Id="IVC_MOHENJODARO";       Name="Mohenjo-daro";          Region="Sindh";              TextCount=1540 }
    { Id="IVC_HARAPPA";           Name="Harappa";               Region="Punjab Pakistan";    TextCount=985  }
    { Id="IVC_CHANHUDARO";        Name="Chanhu-daro";           Region="Sindh";              TextCount=66   }
    { Id="IVC_LOTHAL";            Name="Lothal";                Region="Gujarat";            TextCount=165  }
    { Id="IVC_KALIBANGAN";        Name="Kalibangan";            Region="Rajasthan";          TextCount=99   }

    // Other Harappan (14)
    { Id="IVC_ALAMGIRPUR";        Name="Alamgirpur";            Region="Uttar Pradesh";      TextCount=3    }
    { Id="IVC_AMRI";              Name="Amri";                  Region="Sindh";              TextCount=2    }
    { Id="IVC_BANAWALI";          Name="Banawali";              Region="Haryana";            TextCount=7    }
    { Id="IVC_CHANDIGARH";        Name="Chandigarh";            Region="Punjab India";       TextCount=4    }
    { Id="IVC_DESALPAR";          Name="Desalpar";              Region="Gujarat";            TextCount=2    }
    { Id="IVC_DHOLAVIRA";         Name="Dholavira";             Region="Gujarat";            TextCount=1    }
    { Id="IVC_JHUKAR";            Name="Jhukar";                Region="Sindh";              TextCount=1    }
    { Id="IVC_KOT_DIJI";          Name="Kot Diji";              Region="Sindh";              TextCount=1    }
    { Id="IVC_LOHUMJODARO";       Name="Lohumjo-daro";          Region="Sindh";              TextCount=1    }
    { Id="IVC_RAKHIGADHI";        Name="Rakhigadhi";            Region="Haryana";            TextCount=1    }
    { Id="IVC_ROJDI";             Name="Rojdi";                 Region="Gujarat";            TextCount=2    }
    { Id="IVC_RUPAR";             Name="Rupar";                 Region="Punjab India";       TextCount=2    }
    { Id="IVC_SURKOTADA";         Name="Surkotada";             Region="Gujarat";            TextCount=5    }
    { Id="IVC_TARKHANAWALA_DERA"; Name="Tarkhanawala Dera";     Region="Punjab Pakistan";    TextCount=1    }

    // West Asian (5)
    { Id="WA_DJOKA_UMMA";         Name="Djoka (Umma)";          Region="Mesopotamia";        TextCount=1    }
    { Id="WA_KISH";               Name="Kish";                  Region="Mesopotamia";        TextCount=2    }
    { Id="WA_SUSA";               Name="Susa";                  Region="Iran";               TextCount=1    }
    { Id="WA_TELLOH";             Name="Telloh";                Region="Mesopotamia";        TextCount=2    }
    { Id="WA_UR";                 Name="Ur";                    Region="Mesopotamia";        TextCount=6    } ]

// === DATA: M77 §Code 2 object types (p.30) ===================================

type ArtefactType = { Code: string; Label: string }

let m77ArtefactTypes : ArtefactType list = [
    { Code="SEAL";             Label="Seals (intaglio)" }
    { Code="SEALING";          Label="Sealings (clay impressions)" }
    { Code="MINI_TABLET";      Label="Miniature tablets (stone/terracotta/faience)" }
    { Code="POTTERY_GRAFFITI"; Label="Pottery graffiti" }
    { Code="COPPER_TABLET";    Label="Copper tablets" }
    { Code="BRONZE_IMPL";      Label="Bronze implements" }
    { Code="IVORY_BONE_ROD";   Label="Ivory or bone rods" }
    { Code="MISC";             Label="Miscellaneous inscribed objects" } ]

// === DATA: M77 §Code 1 direction codes (p.20) ================================

type ReadingDirCode = { Code: string; Label: string }

let m77DirCodes : ReadingDirCode list = [
    { Code="1"; Label="right-to-left" }
    { Code="2"; Label="left-to-right" }
    { Code="3"; Label="single-sign line" }
    { Code="9"; Label="doubtful (includes top-to-bottom and symmetrical sub-cases)" } ]

// === DATA: M77 §10 + Table VI reading-direction stats ========================
//
// n_lines is the verifiable number from M77 §10 / Table VI.
// n_texts is set to 0 as a sentinel: a single text can carry lines
// in multiple directions, so direction-by-text is not derivable from
// the line-direction breakdown without parsing per-text metadata.
// n_sign_occurrences and n_legible_signs are similarly 0 (sentinels)
// until per-text sign sequences are ingested.

type ReadingDirStat =
    { Direction: string
      Lines: int
      Texts: int        // sentinel 0 until per-text data parsed
      SignOcc: int      // sentinel 0
      LegibleSigns: int // sentinel 0
    }

let m77DirStats : ReadingDirStat list = [
    { Direction="right-to-left";    Lines=2974; Texts=0; SignOcc=0; LegibleSigns=0 }
    { Direction="left-to-right";    Lines=235;  Texts=0; SignOcc=0; LegibleSigns=0 }
    { Direction="single-sign line"; Lines=190;  Texts=0; SignOcc=0; LegibleSigns=0 }
    { Direction="doubtful";         Lines=174;  Texts=0; SignOcc=0; LegibleSigns=0 } ]

// Sanity check at parse time, not at run time, would be cleanest,
// but F# scripts execute top-to-bottom so this catches the error
// before any DB writes happen.

let dirLinesSum = m77DirStats |> List.sumBy (fun r -> r.Lines)
if dirLinesSum <> 3573 then
    eprintfn "FAIL: reading direction line sum is %d, M77 Table VI says 3573" dirLinesSum
    exit 1

let sitesTextSum = m77Sites |> List.sumBy (fun s -> s.TextCount)
// M77 §5.1 says 2906 inscribed objects; our site list sums close to but
// not exactly that due to OCR uncertainty in the smallest counts. Warn
// rather than fail.
if abs (sitesTextSum - 2906) > 20 then
    eprintfn "WARN: sum of site text counts is %d, M77 §5.1 says 2906" sitesTextSum

// === EXEC ====================================================================

let conn = new SqliteConnection($"Data Source={dbPath}")
conn.Open()

let txn = conn.BeginTransaction()

try
    // 1. Sites — UPSERT (restores IVC_DHOLAVIRA + IVC_ROJDI deleted in 298333a;
    //    adds 18 new M77 sites; preserves the 4 existing ones).
    for s in m77Sites do
        let cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <-
            "INSERT INTO site (id, name, source_code, region, period) " +
            "VALUES ($id, $name, $src, $region, $period) " +
            "ON CONFLICT(id) DO UPDATE SET " +
            "name=excluded.name, source_code=excluded.source_code, region=excluded.region"
        cmd.Parameters.AddWithValue("$id",     s.Id)        |> ignore
        cmd.Parameters.AddWithValue("$name",   s.Name)      |> ignore
        cmd.Parameters.AddWithValue("$src",    sourceCode)  |> ignore
        cmd.Parameters.AddWithValue("$region", s.Region)    |> ignore
        cmd.Parameters.AddWithValue("$period", "Mature Harappan (c. 2600-1900 BCE)") |> ignore
        cmd.ExecuteNonQuery() |> ignore

    // 2. Artefact types — UPSERT.
    for t in m77ArtefactTypes do
        let cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <-
            "INSERT INTO artefact_type (source_code, code, parent_code, label) " +
            "VALUES ($src, $code, NULL, $label) " +
            "ON CONFLICT(source_code, code) DO UPDATE SET label=excluded.label"
        cmd.Parameters.AddWithValue("$src",   sourceCode) |> ignore
        cmd.Parameters.AddWithValue("$code",  t.Code)     |> ignore
        cmd.Parameters.AddWithValue("$label", t.Label)    |> ignore
        cmd.ExecuteNonQuery() |> ignore

    // 3. Reading direction codes — UPSERT.
    for c in m77DirCodes do
        let cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <-
            "INSERT INTO reading_direction_code (source_code, code, label) " +
            "VALUES ($src, $code, $label) " +
            "ON CONFLICT(source_code, code) DO UPDATE SET label=excluded.label"
        cmd.Parameters.AddWithValue("$src",   sourceCode) |> ignore
        cmd.Parameters.AddWithValue("$code",  c.Code)     |> ignore
        cmd.Parameters.AddWithValue("$label", c.Label)    |> ignore
        cmd.ExecuteNonQuery() |> ignore

    // 4. Reading direction stats — UPSERT.
    for r in m77DirStats do
        let cmd = conn.CreateCommand()
        cmd.Transaction <- txn
        cmd.CommandText <-
            "INSERT INTO reading_direction_stat (source_code, direction, n_texts, n_lines, n_sign_occurrences, n_legible_signs) " +
            "VALUES ($src, $dir, $t, $l, $so, $ls) " +
            "ON CONFLICT(source_code, direction) DO UPDATE SET " +
            "n_texts=excluded.n_texts, n_lines=excluded.n_lines, " +
            "n_sign_occurrences=excluded.n_sign_occurrences, n_legible_signs=excluded.n_legible_signs"
        cmd.Parameters.AddWithValue("$src", sourceCode)     |> ignore
        cmd.Parameters.AddWithValue("$dir", r.Direction)    |> ignore
        cmd.Parameters.AddWithValue("$t",   r.Texts)        |> ignore
        cmd.Parameters.AddWithValue("$l",   r.Lines)        |> ignore
        cmd.Parameters.AddWithValue("$so",  r.SignOcc)      |> ignore
        cmd.Parameters.AddWithValue("$ls",  r.LegibleSigns) |> ignore
        cmd.ExecuteNonQuery() |> ignore

    txn.Commit()

    printfn "OK: ingested Mahadevan 1977 metadata (Phase 2)"
    printfn "  sites                  : %d  (sum of text counts: %d, M77 §5.1 says 2906)"
        (List.length m77Sites) sitesTextSum
    printfn "  artefact_type rows     : %d" (List.length m77ArtefactTypes)
    printfn "  reading_direction_code : %d  (1, 2, 3, 9 per M77 §Code 1)" (List.length m77DirCodes)
    printfn "  reading_direction_stat : %d  (line totals sum to %d)"
        (List.length m77DirStats) dirLinesSum
    printfn ""
    printfn "  Still deferred: per-text sign sequences (n_sign_occurrences=0 sentinel)"
    printfn "  Still deferred: per-text metadata table (~3573 rows parseable from OCR)"
with
| ex ->
    txn.Rollback()
    eprintfn "FAIL: %s" ex.Message
    eprintfn "%s" ex.StackTrace
    exit 1
