module Ferret.Search

open System
open System.Diagnostics
open System.Threading
open Ferret.Domain
open Ferret.FileSource

/// Phase timing. Listeners attach to the source named "Ferret"; with none, `StartActivity` returns
/// null and a phase costs nothing. One activity per phase, never per file.
[<Literal>]
let ActivitySourceName = "Ferret"

let private activitySource = new ActivitySource(ActivitySourceName)

/// Runs `body` inside an activity called `name`.
let private phase (name: string) (body: Activity -> 'a) : 'a =
    use activity = activitySource.StartActivity name
    body activity

let private tag (activity: Activity) (key: string) (value: obj) =
    if not (isNull activity) then activity.SetTag(key, value) |> ignore

/// Excerpt lines shown per file.
let maxExcerpts = 3

/// The tokens of the path (extension excluded) and, for Markdown, of headings and the
/// frontmatter title, description and tags, per field. Fields without tokens are left out.
let private fieldTokens (path: string) (lines: seq<string>) : Map<Field, Set<string>> =
    let markdown = if Markdown.isMarkdown path then Markdown.fieldText lines else []
    (Field.Path, IO.Path.ChangeExtension(path, null)) :: markdown
    |> List.groupBy fst
    |> List.map (fun (field, texts) -> field, texts |> List.collect (snd >> Text.tokenize) |> Set.ofList)
    |> List.filter (fun (_, found) -> not found.IsEmpty)
    |> Map.ofList

/// Which query terms appear in each field. Fields without a match are left out.
let private onlyTerms (terms: Set<string>) (fields: Map<Field, Set<string>>) : Map<Field, Set<string>> =
    fields
    |> Map.map (fun _ found -> Set.intersect found terms)
    |> Map.filter (fun _ found -> not found.IsEmpty)

let private readCandidate (files: IFileSource) (terms: Set<string>) (path: string) : Candidate option =
    files.ReadLines path
    |> Option.map (fun lines ->
        // Markdown is read twice (body, then fields); cache so the file is read once.
        let lines = if Markdown.isMarkdown path then Seq.cache lines else lines
        let mutable length = 0
        let counts = Collections.Generic.Dictionary<string, int>()
        for line in lines do
            for token in Text.tokenize line do
                length <- length + 1
                if terms.Contains token then
                    counts[token] <- (match counts.TryGetValue token with | true, n -> n + 1 | _ -> 1)
        { Path = path
          Length = length
          TermFreq = counts |> Seq.map (fun kv -> kv.Key, kv.Value) |> Map.ofSeq
          FieldTerms = fieldTokens path lines |> onlyTerms terms })

let private excerpts (files: IFileSource) (terms: Set<string>) (path: string) : Hit list =
    match files.ReadLines path with
    | None -> []
    | Some lines ->
        lines
        |> Seq.indexed
        |> Seq.filter (fun (_, line) -> Text.tokenize line |> List.exists terms.Contains)
        |> Seq.truncate maxExcerpts
        |> Seq.map (fun (i, line) -> { Path = path; LineNumber = i + 1; Line = line })
        |> List.ofSeq

let private rank
    (ranker: Ranking.Ranker)
    (files: IFileSource)
    (query: string)
    (terms: string list)
    (limit: int)
    (candidates: Candidate list)
    : ScoredDoc list =
    let termSet = Set.ofList terms
    let top =
        phase "ferret.rank" (fun a ->
            tag a "candidates" candidates.Length
            ranker { Text = query; Terms = terms } candidates |> List.truncate limit)
    phase "ferret.excerpts" (fun a ->
        tag a "files" top.Length
        top |> List.map (fun doc -> { doc with Excerpts = excerpts files termSet doc.File }))

/// `search`, abandoning the work with `OperationCanceledException` when `ct` is cancelled.
let searchWith
    (ct: CancellationToken)
    (ranker: Ranking.Ranker)
    (files: IFileSource)
    (roots: string list)
    (query: string)
    (limit: int)
    : ScoredDoc list =
    let terms = Text.tokenize query |> List.distinct
    if terms.IsEmpty then
        []
    else
        let termSet = Set.ofList terms
        let paths =
            phase "ferret.enumerate" (fun a ->
                let paths = roots |> Seq.collect files.Enumerate |> Seq.distinct |> List.ofSeq
                tag a "files" paths.Length
                paths)
        let candidates =
            phase "ferret.read" (fun a ->
                let candidates =
                    paths
                    |> List.choose (fun path ->
                        ct.ThrowIfCancellationRequested()
                        readCandidate files termSet path)
                tag a "files" candidates.Length
                candidates)
        ct.ThrowIfCancellationRequested()
        rank ranker files query terms limit candidates

/// Ranks the files under `roots` against `query` with `ranker` and returns the best `limit`, each
/// with excerpts of the lines that contain a query term. Reads every file on every call.
let search (ranker: Ranking.Ranker) (files: IFileSource) (roots: string list) (query: string) (limit: int) : ScoredDoc list =
    searchWith CancellationToken.None ranker files roots query limit

/// Everything about a file that does not depend on the query.
let private buildEntry (files: IFileSource) (path: string) (stamp: string) : Index.Entry option =
    files.ReadLines path
    |> Option.map (fun lines ->
        let lines = if Markdown.isMarkdown path then Seq.cache lines else lines
        let mutable length = 0
        let counts = Collections.Generic.Dictionary<string, int>()
        for line in lines do
            for token in Text.tokenize line do
                length <- length + 1
                counts[token] <- (match counts.TryGetValue token with | true, n -> n + 1 | _ -> 1)
        { Stamp = stamp
          Length = length
          TermFreq = counts |> Seq.map (fun kv -> kv.Key, kv.Value) |> Map.ofSeq
          FieldTerms = fieldTokens path lines })

let private candidateOf (terms: string list) (termSet: Set<string>) (path: string) (entry: Index.Entry) : Candidate =
    { Path = path
      Length = entry.Length
      TermFreq =
        terms
        |> List.choose (fun t -> Map.tryFind t entry.TermFreq |> Option.map (fun n -> t, n))
        |> Map.ofList
      FieldTerms = onlyTerms termSet entry.FieldTerms }

/// The full path an entry is stored under, so one cache serves every way of naming a root.
let private entryKey (path: string) = IO.Path.GetFullPath path

/// Whether the entry at `key` lies under a searched root (a file root is just that file).
let private isUnder (roots: (string * bool) list) (key: string) =
    roots
    |> List.exists (fun (root, isDir) ->
        if isDir then key.StartsWith(root.TrimEnd IO.Path.DirectorySeparatorChar + string IO.Path.DirectorySeparatorChar)
        else key = root)

/// Brings `store` up to date with the files under `roots`: reads only files that are new or changed
/// since the last run. Entries for files that have gone from the searched roots are dropped;
/// entries elsewhere are kept. A snapshot from other code (`Index.version`) is ignored. Returns
/// `project path entry` for every indexed file. With `terms`, a store that can load per query gives
/// entries trimmed to those terms, which is enough to project from.
let private sync
    (ct: CancellationToken)
    (store: Index.IIndexStore)
    (files: IFileSource)
    (roots: string list)
    (terms: string list option)
    (project: string -> Index.Entry -> 'a)
    : 'a list =
    // A trimmed load is enough to rank, not to save. Changes are tracked so a save can apply them
    // to the full snapshot.
    let trimmed = ref false
    let entries =
        phase "ferret.index.load" (fun a ->
            let loaded =
                match store, terms with
                | (:? Index.IQueryIndexStore as q), Some terms ->
                    let loaded = q.LoadFor terms
                    trimmed.Value <- loaded.IsSome
                    loaded
                | _ -> store.Load()
            let loaded = loaded |> Option.filter (fun s -> s.Version = Index.version)
            tag a "loaded" loaded.IsSome
            match loaded with
            | Some s ->
                tag a "entries" s.Entries.Count
                Collections.Generic.Dictionary<string, Index.Entry>(s.Entries)
            | None -> Collections.Generic.Dictionary<string, Index.Entry>())
    // Stamp first, then read: a file changed while being read then looks stale on the next run.
    let paths =
        phase "ferret.enumerate" (fun a ->
            let paths = roots |> Seq.collect files.Enumerate |> Seq.distinct |> List.ofSeq
            tag a "files" paths.Length
            paths)
    let walked =
        phase "ferret.stamp" (fun a ->
            let walked = paths |> List.map (fun path -> path, entryKey path, files.Stamp path)
            tag a "files" walked.Length
            walked)
    let seen = Collections.Generic.HashSet<string>()
    let fresh = Collections.Generic.Dictionary<string, Index.Entry>()
    let dropped = Collections.Generic.HashSet<string>()
    let mutable changed = false
    let mutable reused = 0
    let mutable built = 0
    let projected =
        phase "ferret.index.build" (fun a ->
            let projected =
                walked
                |> List.choose (fun (path, key, stamp) ->
                    ct.ThrowIfCancellationRequested()
                    match entries.TryGetValue key with
                    | true, entry when stamp = Some entry.Stamp ->
                        seen.Add key |> ignore
                        reused <- reused + 1
                        Some(project path entry)
                    | cached, _ ->
                        match stamp |> Option.bind (buildEntry files path) with
                        | Some entry ->
                            seen.Add key |> ignore
                            entries[key] <- entry
                            fresh[key] <- entry
                            changed <- true
                            built <- built + 1
                            Some(project path entry)
                        | None ->
                            // A file that cannot be read and has no entry changes nothing.
                            if cached then
                                entries.Remove key |> ignore
                                fresh.Remove key |> ignore
                                dropped.Add key |> ignore
                                changed <- true
                            None)
            tag a "files.total" walked.Length
            tag a "files.reused" reused
            tag a "files.built" built
            projected)
    ct.ThrowIfCancellationRequested()
    let searched =
        roots |> List.map (fun r -> entryKey (if r = "" then "." else r), files.Kind r = IsDirectory)
    let gone = entries.Keys |> Seq.filter (fun k -> not (seen.Contains k) && isUnder searched k) |> List.ofSeq
    for key in gone do
        entries.Remove key |> ignore
        dropped.Add key |> ignore
    phase "ferret.index.save" (fun a ->
        let save = changed || not gone.IsEmpty
        tag a "saved" save
        tag a "entries" entries.Count
        tag a "files.removed" gone.Length
        if save then
            if not trimmed.Value then
                store.Save { Version = Index.version; Entries = entries }
            else
                // Only a full snapshot can be saved: load it and apply what this run changed.
                match store.Load() |> Option.filter (fun s -> s.Version = Index.version) with
                | Some full ->
                    for key in dropped do
                        full.Entries.Remove key |> ignore
                    for KeyValue(key, entry) in fresh do
                        full.Entries[key] <- entry
                    store.Save full
                | None -> ())
    projected

/// `searchIndexed`, abandoning the work with `OperationCanceledException` when `ct` is cancelled. A
/// cancelled run does not touch the saved index.
let searchIndexedWith
    (ct: CancellationToken)
    (store: Index.IIndexStore)
    (ranker: Ranking.Ranker)
    (files: IFileSource)
    (roots: string list)
    (query: string)
    (limit: int)
    : ScoredDoc list =
    let terms = Text.tokenize query |> List.distinct
    if terms.IsEmpty then
        []
    else
        let termSet = Set.ofList terms
        let candidates = sync ct store files roots (Some terms) (candidateOf terms termSet)
        ct.ThrowIfCancellationRequested()
        rank ranker files query terms limit candidates

/// Same results as `search`, but reads only files that are new or changed since the last run and
/// keeps what it learned in `store` (see `sync`).
let searchIndexed (store: Index.IIndexStore) (ranker: Ranking.Ranker) (files: IFileSource) (roots: string list) (query: string) (limit: int) : ScoredDoc list =
    searchIndexedWith CancellationToken.None store ranker files roots query limit

/// Builds or updates `store` for the files under `roots` without ranking anything, so a later
/// `searchIndexed` finds a warm cache. Returns the number of files indexed.
let buildIndex (store: Index.IIndexStore) (files: IFileSource) (roots: string list) : int =
    sync CancellationToken.None store files roots None (fun _ _ -> ()) |> List.length

/// `buildIndex`, abandoning the work with `OperationCanceledException` when `ct` is cancelled. A
/// cancelled run does not touch the saved index.
let buildIndexWith (ct: CancellationToken) (store: Index.IIndexStore) (files: IFileSource) (roots: string list) : int =
    sync ct store files roots None (fun _ _ -> ()) |> List.length

/// Fuzzy search over every file's entry: expands the query against their vocabulary (see `Fuzzy`),
/// ranks, and adds excerpts of the lines with any term a query word stands for. Returns the best
/// `limit` files and the expansions made.
let private fuzzyOver
    (files: IFileSource)
    (query: string)
    (prefix: bool)
    (limit: int)
    (entries: (string * Index.Entry) list)
    : ScoredDoc list * Expansion list =
    let tokens = Text.tokenize query
    if tokens.IsEmpty then
        [], []
    else
        let vocab = phase "ferret.fuzzy.vocabulary" (fun a ->
            let vocab = Fuzzy.vocabulary (entries |> Seq.map snd)
            tag a "terms" vocab.Count
            vocab)
        let slots, expansions =
            phase "ferret.fuzzy.expand" (fun a ->
                let slots, expansions = Fuzzy.expand vocab prefix tokens
                tag a "expansions" expansions.Length
                slots, expansions)
        let top =
            phase "ferret.rank" (fun a ->
                tag a "candidates" entries.Length
                Fuzzy.rank vocab slots entries |> List.truncate limit)
        let termSet = Fuzzy.terms slots
        let docs =
            phase "ferret.excerpts" (fun a ->
                tag a "files" top.Length
                top |> List.map (fun doc -> { doc with Excerpts = excerpts files termSet doc.File }))
        docs, expansions

/// `searchFuzzy`, abandoning the work with `OperationCanceledException` when `ct` is cancelled.
let searchFuzzyWith
    (ct: CancellationToken)
    (files: IFileSource)
    (roots: string list)
    (query: string)
    (prefix: bool)
    (limit: int)
    : ScoredDoc list * Expansion list =
    let paths =
        phase "ferret.enumerate" (fun a ->
            let paths = roots |> Seq.collect files.Enumerate |> Seq.distinct |> List.ofSeq
            tag a "files" paths.Length
            paths)
    let entries =
        phase "ferret.read" (fun a ->
            let entries =
                paths
                |> List.choose (fun path ->
                    ct.ThrowIfCancellationRequested()
                    buildEntry files path "" |> Option.map (fun entry -> path, entry))
            tag a "files" entries.Length
            entries)
    ct.ThrowIfCancellationRequested()
    fuzzyOver files query prefix limit entries

/// Ranks the files under `roots` against `query` like `search`, but a query word that no file
/// contains stands for the indexed words within its edit budget and, with `prefix`, the last word
/// also for the words that start with it. Returns the best `limit` files with excerpts and the
/// expansions made. Reads every file on every call.
let searchFuzzy (files: IFileSource) (roots: string list) (query: string) (prefix: bool) (limit: int) : ScoredDoc list * Expansion list =
    searchFuzzyWith CancellationToken.None files roots query prefix limit

/// `searchFuzzyIndexed`, abandoning the work with `OperationCanceledException` when `ct` is
/// cancelled. A cancelled run does not touch the saved index.
let searchFuzzyIndexedWith
    (ct: CancellationToken)
    (store: Index.IIndexStore)
    (files: IFileSource)
    (roots: string list)
    (query: string)
    (prefix: bool)
    (limit: int)
    : ScoredDoc list * Expansion list =
    // The whole vocabulary is needed, so every entry is loaded, not just the query's terms.
    let entries = sync ct store files roots None (fun path entry -> path, entry)
    ct.ThrowIfCancellationRequested()
    fuzzyOver files query prefix limit entries

/// Same results as `searchFuzzy`, but reads only files that are new or changed since the last run
/// and keeps what it learned in `store` (see `sync`).
let searchFuzzyIndexed (store: Index.IIndexStore) (files: IFileSource) (roots: string list) (query: string) (prefix: bool) (limit: int) : ScoredDoc list * Expansion list =
    searchFuzzyIndexedWith CancellationToken.None store files roots query prefix limit
