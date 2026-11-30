module Ferret.Fuzzy

open System
open System.Collections.Generic
open Ferret.Domain

/// Edits allowed for a query term of `length` characters (as Lucene's AUTO).
let budget (length: int) : int =
    if length <= 3 then 0
    elif length <= 5 then 1
    else 2

/// Expansions kept per query term.
[<Literal>]
let MaxExpansions = 10

/// Shortest last term that `--prefix` expands.
[<Literal>]
let MinPrefixLength = 3

/// Weight of a prefix match; an exact match weighs 1.
[<Literal>]
let PrefixWeight = 0.25

/// Optimal string alignment distance (an adjacent swap counts as one edit) between `a` and `b`, or
/// `None` when it is more than `limit`. Stops as soon as a whole row exceeds the limit.
let distanceWithin (limit: int) (a: string) (b: string) : int option =
    if abs (a.Length - b.Length) > limit then
        None
    else
        let mutable beforePrev = Array.zeroCreate<int> (b.Length + 1)
        let mutable prev = Array.init (b.Length + 1) id
        let mutable current = Array.zeroCreate<int> (b.Length + 1)
        let mutable within = true
        let mutable i = 1
        while within && i <= a.Length do
            current[0] <- i
            let mutable rowMin = i
            for j in 1 .. b.Length do
                let cost = if a[i - 1] = b[j - 1] then 0 else 1
                let mutable d = min (min (prev[j] + 1) (current[j - 1] + 1)) (prev[j - 1] + cost)
                if i > 1 && j > 1 && a[i - 1] = b[j - 2] && a[i - 2] = b[j - 1] then
                    d <- min d (beforePrev[j - 2] + 1)
                current[j] <- d
                rowMin <- min rowMin d
            if rowMin > limit then
                within <- false
            else
                let spare = beforePrev
                beforePrev <- prev
                prev <- current
                current <- spare
                i <- i + 1
        if within && prev[b.Length] <= limit then Some prev[b.Length] else None

/// Document frequency of every term in `entries`.
let vocabulary (entries: seq<Index.Entry>) : Dictionary<string, int> =
    let df = Dictionary<string, int>()
    for entry in entries do
        for KeyValue(term, _) in entry.TermFreq do
            df[term] <- (match df.TryGetValue term with | true, n -> n + 1 | _ -> 1)
    df

/// A query word and the indexed terms that stand for it, each with a weight in (0, 1].
type Slot =
    { Word: string
      Aliases: (string * float) list }

let private edits (vocab: Dictionary<string, int>) (word: string) : (string * int) list =
    let allowed = if Seq.exists Char.IsDigit word then 0 else budget word.Length
    if allowed = 0 then
        []
    else
        [ for KeyValue(term, df) in vocab do
              match distanceWithin allowed word term with
              | Some d when d > 0 -> yield term, d, df
              | _ -> () ]
        |> List.sortBy (fun (term, d, df) -> d, -df, term)
        |> List.truncate MaxExpansions
        |> List.map (fun (term, d, _) -> term, d)

let private prefixes (vocab: Dictionary<string, int>) (word: string) : string list =
    [ for KeyValue(term, df) in vocab do
          if term.Length > word.Length && term.StartsWith(word, StringComparison.Ordinal) then
              yield term, df ]
    |> List.sortBy (fun (term, df) -> -df, term)
    |> List.truncate MaxExpansions
    |> List.map fst

/// The slots for `tokens` (a tokenized query) and the expansions made. A word in the index stands
/// for itself; one that is not stands for the indexed words within its edit budget. With `prefix`,
/// the last token also stands for the indexed words that start with it.
let expand (vocab: Dictionary<string, int>) (prefix: bool) (tokens: string list) : Slot list * Expansion list =
    let last = List.tryLast tokens
    let made =
        tokens
        |> List.distinct
        |> List.map (fun word ->
            let exact = if vocab.ContainsKey word then [ word, 1.0 ] else []
            let edited =
                if exact.IsEmpty then
                    edits vocab word
                else
                    []
            let byPrefix =
                if prefix && Some word = last && word.Length >= MinPrefixLength then prefixes vocab word else []
            let expansions =
                [ for term, d in edited ->
                      { Term = word; Matched = term; Distance = d; Kind = ExpansionKind.Edit }
                  for term in byPrefix ->
                      { Term = word; Matched = term; Distance = 0; Kind = ExpansionKind.Prefix } ]
            let weight (e: Expansion) =
                match e.Kind with
                | ExpansionKind.Edit -> 1.0 - float e.Distance / float word.Length
                | ExpansionKind.Prefix -> PrefixWeight
            let aliases =
                exact @ [ for e in expansions -> e.Matched, weight e ]
                |> List.groupBy fst
                |> List.map (fun (term, ws) -> term, ws |> List.map snd |> List.max)
            { Word = word; Aliases = aliases }, expansions)
    made |> List.map fst, made |> List.collect snd

/// Every indexed term the slots stand for.
let terms (slots: Slot list) : Set<string> =
    slots |> List.collect (fun s -> s.Aliases |> List.map fst) |> Set.ofList

/// BM25 over `docs` (path and entry) with OR semantics: a slot scores as its best alias, the
/// alias's BM25 times its weight, and the slots add up. Boosted for matches in the path, headings
/// and frontmatter as `Ranking.bm25` is, so a query whose words are all in the index scores and
/// ranks exactly as it does there. Best first; equal scores sort by ordinal path; no excerpts.
let rank (vocab: Dictionary<string, int>) (slots: Slot list) (docs: (string * Index.Entry) list) : ScoredDoc list =
    if slots.IsEmpty || docs.IsEmpty then
        []
    else
        let stats: Bm25.CorpusStats =
            { DocCount = docs.Length
              AvgLength = docs |> List.averageBy (fun (_, e) -> float e.Length)
              DocFreq = terms slots |> Seq.map (fun t -> t, vocab[t]) |> Map.ofSeq }
        let words = slots |> List.map (fun s -> s.Word)
        docs
        |> List.choose (fun (path, entry) ->
            let slotScore (slot: Slot) =
                slot.Aliases
                |> List.map (fun (alias, weight) -> weight * Bm25.score stats [ alias ] entry.TermFreq entry.Length)
                |> List.fold max 0.0
            let total = slots |> List.sumBy slotScore
            if total <= 0.0 then
                None
            else
                let found =
                    entry.FieldTerms
                    |> Map.map (fun _ present ->
                        slots
                        |> List.filter (fun s -> s.Aliases |> List.exists (fun (a, _) -> present.Contains a))
                        |> List.map (fun s -> s.Word)
                        |> Set.ofList)
                Some
                    { File = path
                      Score = total * Bm25.boost words found
                      Excerpts = [] })
        |> List.sortWith (fun a b ->
            match compare b.Score a.Score with
            | 0 -> String.CompareOrdinal(a.File, b.File)
            | c -> c)
