#!/usr/bin/env -S dotnet fsi
// SPDX-License-Identifier: BSD-2-Clause
// Implements: Ledger of Meluhha §The Null Model — permutation test of the codebook
// Coding standard: spec/fsharp/reference/fsharp_coding_standard.tex
//
// indus_null_test.fsx — Null-model test for the cargo-tag codebook.
//
// Reads: indus_corpus.db  cisi_inscription, sign_concordance
//        indus_codebook.db sign_role
// No database written. Fixed RNG seed: output is deterministic.
//
// Question: does the real codebook do anything a random codebook of the
// same shape would not?
//
//   T1  Reproduce the published mass decode (117 / 37 / 28 of 179).
//   T2  Coverage vs UNIFORM random codebooks (same #commodity, #route signs).
//   T3  Coverage vs FREQUENCY-MATCHED random codebooks.
//   T4  Position: are route (F5 "terminal") signs at text edges more than
//       frequency-matched random signs? Where does M342 ("jar") sit?
//   T5  Commodity+route co-occurrence vs independence expectation.
//
// Usage: dotnet fsi indus_null_test.fsx <indus_corpus.db> <indus_codebook.db>

#r "nuget: Microsoft.Data.Sqlite, 8.0.13"
open System
open Microsoft.Data.Sqlite

let corpusDb, codebookDb =
    match fsi.CommandLineArgs |> Array.tail with
    | [| c; k |] -> c, k
    | _ ->
        eprintfn "Usage: dotnet fsi indus_null_test.fsx <corpus-db> <codebook-db>"
        exit 1

let query (db: string) (sql: string) (f: SqliteDataReader -> 'a) =
    use con = new SqliteConnection(sprintf "Data Source=%s;Mode=ReadOnly" db)
    con.Open()
    use cmd = con.CreateCommand()
    cmd.CommandText <- sql
    use r = cmd.ExecuteReader()
    [| while r.Read() do yield f r |]

let splitIds (s: string) =
    s.Trim('[', ']').Split(',')
    |> Array.map (fun x -> x.Trim().Trim('"'))
    |> Array.filter (fun x -> x.Length > 0)

// --- Data, exactly as indus_tn_decoder.fsx resolves it -----------------------
let inscriptions =
    query corpusDb "SELECT id, signs FROM cisi_inscription" (fun r -> r.GetString 0, splitIds (r.GetString 1))

let concordance =
    query corpusDb "SELECT parpola_id, mahadevan_ids FROM sign_concordance WHERE mahadevan_ids IS NOT NULL"
        (fun r -> r.GetString 0, splitIds (r.GetString 1))
    |> Array.filter (fun (_, m) -> m.Length > 0)
    |> Array.map (fun (p, m) -> p, m.[0])
    |> Map.ofArray

let mNum (mid: string) =
    match Int32.TryParse(mid.TrimStart('M', '0')) with
    | true, n -> Some n
    | _ -> None

// Each inscription as a sequence of Mahadevan numbers (None = no mapping).
let texts : int option[][] =
    inscriptions |> Array.map (fun (_, ps) ->
        ps |> Array.map (fun p -> Map.tryFind p concordance |> Option.bind mNum))

let roles = query codebookDb "SELECT sign_id, role FROM sign_role" (fun r -> r.GetInt32 0, r.GetString 1)
let realCommodity = roles |> Array.filter (fun (_, r) -> r = "commodity") |> Array.map fst |> Set.ofArray
let realRoute     = roles |> Array.filter (fun (_, r) -> r = "terminal")  |> Array.map fst |> Set.ofArray

// Sign frequency in this corpus (mapped signs only).
let freq =
    texts |> Array.collect (Array.choose id) |> Array.countBy id |> Map.ofArray
let pool = freq |> Map.toArray |> Array.map fst          // signs that actually occur

let n = float texts.Length
let coverage (s: Set<int>) =
    texts |> Array.filter (Array.exists (function Some m -> s.Contains m | None -> false)) |> Array.length

let both (c: Set<int>) (r: Set<int>) =
    texts |> Array.filter (fun t ->
        let has (s: Set<int>) = t |> Array.exists (function Some m -> s.Contains m | None -> false)
        has c && has r) |> Array.length

// Edge share: fraction of a sign-set's tokens sitting at stored-first / stored-last position.
let edgeShare (s: Set<int>) =
    let hits =
        texts |> Array.collect (fun t ->
            t |> Array.mapi (fun i m ->
                match m with
                | Some x when s.Contains x -> let isFirst, isLast = (i = 0), (i = t.Length - 1) in Some (isFirst, isLast)
                | _ -> None)
            |> Array.choose id)
    let tok = hits.Length
    let share pred = if tok = 0 then 0.0 else float (hits |> Array.filter pred |> Array.length) / float tok
    tok, share fst, share snd

let rng = Random(20261227)
let N = 10_000

let pickUniform k (exclude: Set<int>) =
    pool |> Array.filter (exclude.Contains >> not) |> Array.sortBy (fun _ -> rng.Next()) |> Array.truncate k |> Set.ofArray

// Frequency-matched: replace each real sign by a random occurring sign of similar frequency
// (nearest 6 by rank, excluding itself). Unoccurring real signs map to unoccurring (no-op).
let byRank = pool |> Array.sortByDescending (fun m -> freq.[m])
let rankOf = byRank |> Array.mapi (fun i m -> m, i) |> Map.ofArray
let pickMatched (real: Set<int>) (exclude: Set<int>) =
    real |> Seq.choose (fun m ->
        match Map.tryFind m rankOf with
        | None -> None
        | Some r ->
            let cands =
                [| max 0 (r - 6) .. min (byRank.Length - 1) (r + 6) |]
                |> Array.map (fun i -> byRank.[i])
                |> Array.filter (fun x -> x <> m && not (exclude.Contains x))
            if cands.Length = 0 then Some m else Some cands.[rng.Next cands.Length])
    |> Set.ofSeq

let pctGE (xs: float[]) (v: float) = float (xs |> Array.filter (fun x -> x >= v) |> Array.length) / float xs.Length

// --- T1 -----------------------------------------------------------------------
let cReal, rReal, bReal = coverage realCommodity, coverage realRoute, both realCommodity realRoute
printfn "\n== T1  Reproduce published mass decode =="
printfn "  inscriptions %d | commodity %d (%.0f%%) | route %d (%.0f%%) | both %d" texts.Length cReal (100.0*float cReal/n) rReal (100.0*float rReal/n) bReal
printfn "  codebook: %d commodity signs (%d occur here), %d route signs (%d occur here)"
    realCommodity.Count (realCommodity |> Set.filter freq.ContainsKey).Count realRoute.Count (realRoute |> Set.filter freq.ContainsKey).Count
printfn "  occurring commodity signs: %s" (realCommodity |> Set.filter freq.ContainsKey |> Seq.map (fun m -> sprintf "M%03d(n=%d)" m freq.[m]) |> String.concat " ")
printfn "  occurring route signs:     %s" (realRoute |> Set.filter freq.ContainsKey |> Seq.map (fun m -> sprintf "M%03d(n=%d)" m freq.[m]) |> String.concat " ")
let jarCov = coverage (Set.singleton 342)
printfn "  M342 alone covers %d inscriptions (%.0f%%) -> %.0f%% of all commodity hits" jarCov (100.0*float jarCov/n) (100.0*float jarCov/float cReal)

// --- T2 / T3 --------------------------------------------------------------------
let kC, kR = (realCommodity |> Set.filter freq.ContainsKey).Count, (realRoute |> Set.filter freq.ContainsKey).Count
let uni = Array.init N (fun _ ->
    let c = pickUniform kC Set.empty
    let r = pickUniform kR c
    float (coverage c), float (coverage r))
type NullDraw = { CommCov: float; RouteCov: float; Both: float; Route: Set<int> }

let mat = Array.init N (fun _ ->
    let c = pickMatched realCommodity Set.empty
    let r = pickMatched realRoute c
    { CommCov = float (coverage c); RouteCov = float (coverage r); Both = float (both c r); Route = r })

let summarize name (xs: float[]) v =
    let s = Array.sort xs
    printfn "  %-30s real %3.0f | null median %5.1f  [2.5%%..97.5%%: %3.0f..%3.0f] | P(null >= real) = %.4f"
        name v s.[N/2] s.[N*25/1000] s.[N*975/1000] (pctGE xs v)

printfn "\n== T2  Coverage vs UNIFORM random codebooks (N=%d) ==" N
summarize "commodity coverage" (uni |> Array.map fst) (float cReal)
summarize "route coverage"     (uni |> Array.map snd) (float rReal)

printfn "\n== T3  Coverage vs FREQUENCY-MATCHED random codebooks (N=%d) ==" N
summarize "commodity coverage" (mat |> Array.map (fun d -> d.CommCov)) (float cReal)
summarize "route coverage"     (mat |> Array.map (fun d -> d.RouteCov)) (float rReal)
summarize "commodity AND route"(mat |> Array.map (fun d -> d.Both)) (float bReal)

// --- T4 -------------------------------------------------------------------------
printfn "\n== T4  Position (stored order; mayig stores the seal-impression order) =="
let showEdge name s =
    let tok, f, l = edgeShare s
    printfn "  %-22s tokens %4d | stored-first %5.1f%% | stored-last %5.1f%%" name tok (100.0*f) (100.0*l)
showEdge "M342 'jar' (commodity)" (Set.singleton 342)
showEdge "all commodity signs" realCommodity
showEdge "all route signs (F5)" realRoute
let _, rf, rl = edgeShare realRoute
let edgeR = max rf rl
let nullEdge = mat |> Array.map (fun d -> let _, f, l = edgeShare d.Route in max f l)
summarize "route max-edge share x100" (nullEdge |> Array.map ((*) 100.0)) (100.0 * edgeR)
let _, af, al = edgeShare (Set.ofArray pool)
printfn "  baseline (every mapped sign): first %.1f%% | last %.1f%%" (100.0*af) (100.0*al)

// --- T5 -------------------------------------------------------------------------
printfn "\n== T5  Commodity+route co-occurrence =="
let expected = float cReal * float rReal / n
printfn "  observed both = %d | expected if independent = %.1f | ratio %.2f" bReal expected (float bReal / expected)

// --- T3b: fair null for commodity — any random codebook that also contains the top sign ----
printfn "\n== T3b  Commodity coverage: random codebooks that ALSO include the most frequent sign =="
let top = byRank.[0]
printfn "  most frequent sign: M%03d (n=%d); runner-up M%03d (n=%d)" top freq.[top] byRank.[1] freq.[byRank.[1]]
let withTop = Array.init N (fun _ -> float (coverage (Set.add top (pickUniform (kC - 1) (Set.singleton top)))))
summarize "commodity coverage" withTop (float cReal)
let matchedTop = Array.init N (fun _ ->
    float (coverage (Set.add top (pickMatched (Set.remove top realCommodity) (Set.singleton top)))))
summarize "  ...freq-matched others" matchedTop (float cReal)
