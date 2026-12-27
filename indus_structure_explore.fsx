#!/usr/bin/env -S dotnet fsi
// SPDX-License-Identifier: BSD-2-Clause
// Implements: Ledger of Meluhha §What a Decode Would Require — 4. Structure before meaning
// Coding standard: spec/fsharp/reference/fsharp_coding_standard.tex
//
// indus_structure_explore.fsx — Exploratory structure scan of the CISI
// Mohenjo-daro texts (Parpola IDs, no codebook).
//
// Reads: indus_corpus.db cisi_inscription. No database written.
// Fixed RNG seed: output is deterministic.
//
// Hypothesis-GENERATING, not confirming. Every candidate is found on a random half
// of the texts and must replicate on the other half to be reported as a candidate.
//
//   A  Positional enrichment: signs that sit at the stored-first / stored-last edge
//      more than a within-text shuffle (same signs, same length) would put them.
//   B  Adjacent-pair binding: ordered pairs that occur adjacently more than shuffle.
//   C  Medial signs: signs that never occur at either edge despite high frequency.
//
// Usage: dotnet fsi indus_structure_explore.fsx <indus_corpus.db>

#r "nuget: Microsoft.Data.Sqlite, 8.0.13"
open System
open Microsoft.Data.Sqlite

let corpusDb =
    match fsi.CommandLineArgs |> Array.tail with
    | [| c |] -> c
    | _ -> eprintfn "Usage: dotnet fsi indus_structure_explore.fsx <corpus-db>"; exit 1

let texts =
    use con = new SqliteConnection(sprintf "Data Source=%s;Mode=ReadOnly" corpusDb)
    con.Open()
    use cmd = con.CreateCommand()
    cmd.CommandText <- "SELECT signs FROM cisi_inscription"
    use r = cmd.ExecuteReader()
    [| while r.Read() do
         yield r.GetString(0).Split(',') |> Array.map (fun s -> s.Trim()) |> Array.filter (fun s -> s <> "" && s <> "P000") |]
    |> Array.filter (fun t -> t.Length >= 2)

let rng = Random(7)
let shuffle (a: 'T[]) =
    let b = Array.copy a
    for i in b.Length - 1 .. -1 .. 1 do
        let j = rng.Next(i + 1)
        let t = b.[i] in b.[i] <- b.[j]; b.[j] <- t
    b

let PERM = 2000

// --- statistics over a set of texts -------------------------------------------
let firstCounts (ts: string[][]) = ts |> Array.countBy (fun t -> t.[0]) |> Map.ofArray
let lastCounts  (ts: string[][]) = ts |> Array.countBy (fun t -> t.[t.Length - 1]) |> Map.ofArray
let pairCounts  (ts: string[][]) = ts |> Array.collect Array.pairwise |> Array.countBy id |> Map.ofArray
let get k m = Map.tryFind k m |> Option.defaultValue 0

/// Upper-tail permutation p-values for every key of `observed`, null = within-text shuffle.
let permTest (ts: string[][]) (stat: string[][] -> Map<'K,int>) (keys: 'K[]) =
    let obs = stat ts
    let ge = Collections.Generic.Dictionary<'K,int>()
    let nullSum = Collections.Generic.Dictionary<'K,float>()
    for k in keys do ge.[k] <- 0; nullSum.[k] <- 0.0
    for _ in 1 .. PERM do
        let s = stat (ts |> Array.map shuffle)
        for k in keys do
            let v = get k s
            nullSum.[k] <- nullSum.[k] + float v
            if v >= get k obs then ge.[k] <- ge.[k] + 1
    keys |> Array.map (fun k -> k, get k obs, nullSum.[k] / float PERM, float (ge.[k] + 1) / float (PERM + 1))

/// Benjamini-Hochberg: keep results with q <= alpha.
let bh alpha (rows: ('K * int * float * float)[]) =
    let sorted = rows |> Array.sortBy (fun (_,_,_,p) -> p)
    let m = float sorted.Length
    let cutoff =
        sorted |> Array.mapi (fun i (_,_,_,p) -> i, p)
        |> Array.filter (fun (i, p) -> p <= alpha * float (i + 1) / m)
        |> Array.tryLast |> Option.map snd
    match cutoff with
    | None -> [||]
    | Some c -> sorted |> Array.filter (fun (_,o,e,p) -> p <= c && float o > e)

// --- split halves ---------------------------------------------------------------
let order = Array.init texts.Length id |> shuffle
let halfA = order |> Array.take (texts.Length / 2) |> Array.map (fun i -> texts.[i])
let halfB = order |> Array.skip (texts.Length / 2) |> Array.map (fun i -> texts.[i])

let freq = texts |> Array.concat |> Array.countBy id |> Map.ofArray
let common = freq |> Map.filter (fun _ n -> n >= 8) |> Map.toArray |> Array.map fst

printfn "\n texts used: %d (len>=2) | tokens %d | distinct signs %d | signs with n>=8: %d"
    texts.Length (texts |> Array.sumBy Array.length) freq.Count common.Length
printfn " discovery half A: %d texts | replication half B: %d texts | %d shuffles each" halfA.Length halfB.Length PERM

let replicate name (stat: string[][] -> Map<'K,int>) (keys: 'K[]) (show: 'K -> string) =
    let foundA = permTest halfA stat keys |> bh 0.10
    printfn "\n== %s ==" name
    if foundA.Length = 0 then printfn "  discovery half: nothing survives FDR 10%%"
    else
        let candKeys = foundA |> Array.map (fun (k,_,_,_) -> k)
        let inB = permTest halfB stat candKeys |> Array.map (fun (k,o,e,p) -> k, (o,e,p)) |> Map.ofArray
        let inAll = permTest texts stat candKeys |> Array.map (fun (k,o,e,p) -> k, (o,e,p)) |> Map.ofArray
        printfn "  %-14s %-18s %-24s %-22s %s" "candidate" "half A obs/exp p" "half B obs/exp p" "all 179 obs/exp" "replicates?"
        for (k, oA, eA, pA) in foundA do
            let oB, eB, pB = inB.[k]
            let o, e, _ = inAll.[k]
            let rep = pB < 0.05 && float oB > eB
            printfn "  %-14s %3d/%5.1f p=%.4f  %3d/%5.1f p=%.4f      %3d/%5.1f (x%.1f)      %s"
                (show k) oA eA pA oB eB pB o e (float o / max e 0.01) (if rep then "YES" else "no")

replicate "A1  Stored-FIRST edge (= text-final if read right-to-left)" firstCounts common id
replicate "A2  Stored-LAST edge (= text-initial if read right-to-left)" lastCounts common id
let pairKeys = pairCounts texts |> Map.filter (fun _ n -> n >= 4) |> Map.toArray |> Array.map fst
replicate "B   Adjacent ordered pairs (stored order)" pairCounts pairKeys (fun (a, b) -> a + "->" + b)

// --- C: medial-only signs (descriptive) -------------------------------------------
printfn "\n== C   Frequent signs that never sit at either edge (all 179) =="
let fc, lc = firstCounts texts, lastCounts texts
for s in common |> Array.sortByDescending (fun s -> freq.[s]) do
    if get s fc = 0 && get s lc = 0 then
        // chance of never touching an edge under shuffle
        let pNone =
            let sims = Array.init PERM (fun _ ->
                let sh = texts |> Array.map shuffle
                (sh |> Array.exists (fun t -> t.[0] = s || t.[t.Length - 1] = s)) |> not)
            float ((sims |> Array.filter id |> Array.length) + 1) / float (PERM + 1)
        printfn "  %-6s n=%3d  never first, never last   (shuffle p = %.4f)" s freq.[s] pNone
