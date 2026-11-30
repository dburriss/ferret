module Ferret.Tests.FuzzyTests

open System.IO
open Xunit
open Ferret
open Ferret.Domain
open Ferret.FileSource
open Ferret.Index

let private disk = DiskFileSource() :> IFileSource

/// Creates the files, runs `body` with the root, then cleans up.
let private withTree (files: (string * string) list) (body: string -> unit) =
    let dir = Directory.CreateTempSubdirectory "ferret-fuzzy-tests-"
    try
        for rel, content in files do
            let path = Path.Combine(dir.FullName, rel)
            Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
            File.WriteAllText(path, content)
        body dir.FullName
    finally
        dir.Delete true

let private entry (terms: string list) : Entry =
    { Stamp = ""
      Length = terms.Length
      TermFreq = terms |> List.countBy id |> Map.ofList
      FieldTerms = Map.empty }

let private vocabOf (terms: string list) = Fuzzy.vocabulary [ entry terms ]

let private matched (expansions: Expansion list) = expansions |> List.map (fun e -> e.Matched)

[<Fact>]
let ``distance counts substitutions, insertions, deletions and swaps as one edit`` () =
    Assert.Equal(Some 0, Fuzzy.distanceWithin 2 "payment" "payment")
    Assert.Equal(Some 1, Fuzzy.distanceWithin 2 "payment" "paymant")
    Assert.Equal(Some 1, Fuzzy.distanceWithin 2 "paymnt" "payment")
    Assert.Equal(Some 1, Fuzzy.distanceWithin 2 "paymentt" "payment")
    Assert.Equal(Some 1, Fuzzy.distanceWithin 2 "pyament" "payment")
    Assert.Equal(Some 2, Fuzzy.distanceWithin 2 "pymnt" "payment")

[<Fact>]
let ``distance beyond the limit is none`` () =
    Assert.Equal(None, Fuzzy.distanceWithin 1 "pymnt" "payment")
    Assert.Equal(None, Fuzzy.distanceWithin 2 "pay" "payment")
    Assert.Equal(None, Fuzzy.distanceWithin 2 "banana" "cherry")

[<Fact>]
let ``the edit budget grows with the length of the word`` () =
    Assert.Equal<int list>([ 0; 0; 1; 1; 2; 2 ], [ 2; 3; 4; 5; 6; 12 ] |> List.map Fuzzy.budget)

[<Fact>]
let ``a word in the index stands for itself`` () =
    let slots, expansions = Fuzzy.expand (vocabOf [ "payment"; "paymen" ]) false [ "payment" ]
    Assert.Equal<(string * float) list>([ "payment", 1.0 ], slots[0].Aliases)
    Assert.Empty expansions

[<Fact>]
let ``a word in no file stands for indexed words within its budget, nearest first`` () =
    // payment is in two files, the rest in one. Ties on distance go to the commoner word, then to the alphabet.
    let vocab = Fuzzy.vocabulary [ entry [ "payment" ]; entry [ "payment"; "paymant"; "payments"; "parent"; "invoice" ] ]
    let slots, expansions = Fuzzy.expand vocab false [ "paymnt" ]
    // paymnt -> payment and paymant are 1 edit; parent and payments are 2.
    Assert.Equal<string list>([ "payment"; "paymant"; "parent"; "payments" ], matched expansions)
    Assert.Equal<int list>([ 1; 1; 2; 2 ], expansions |> List.map _.Distance)
    Assert.All(expansions, fun e -> Assert.Equal(ExpansionKind.Edit, e.Kind))
    Assert.Equal(1, slots.Length)
    let weight term = slots[0].Aliases |> List.find (fst >> (=) term) |> snd
    Assert.True(weight "payment" > weight "payments")

[<Fact>]
let ``short words and words with digits are not expanded`` () =
    let vocab = vocabOf [ "cat"; "cut"; "h265"; "h264" ]
    Assert.Empty(snd (Fuzzy.expand vocab false [ "cap" ]))
    Assert.Empty(snd (Fuzzy.expand vocab false [ "h263" ]))

[<Fact>]
let ``expansions per word are capped`` () =
    let vocab = vocabOf [ for c in "abcdefghijklmnop" -> $"{c}ooking" ]
    let _, expansions = Fuzzy.expand vocab false [ "zooking" ]
    Assert.Equal(Fuzzy.MaxExpansions, expansions.Length)

[<Fact>]
let ``prefix matches only the last word and only when asked`` () =
    let vocab = vocabOf [ "payment"; "paymentsapi"; "invoice"; "invoiceline" ]
    Assert.Empty(snd (Fuzzy.expand vocab false [ "paym" ]))
    let _, expansions = Fuzzy.expand vocab true [ "invo"; "paym" ]
    Assert.Equal<string list>([ "payment"; "paymentsapi" ], matched expansions |> List.sort)
    Assert.All(expansions, fun e -> Assert.Equal(ExpansionKind.Prefix, e.Kind))

[<Fact>]
let ``prefix also expands a last word that is itself indexed, and keeps the exact word`` () =
    let vocab = vocabOf [ "pay"; "payment" ]
    let slots, expansions = Fuzzy.expand vocab true [ "pay" ]
    Assert.Equal<string list>([ "payment" ], matched expansions)
    Assert.Equal<(string * float) list>([ "pay", 1.0; "payment", Fuzzy.PrefixWeight ], slots[0].Aliases)

[<Fact>]
let ``prefix needs at least three characters`` () =
    let vocab = vocabOf [ "payment" ]
    Assert.Empty(snd (Fuzzy.expand vocab true [ "pa" ]))
    Assert.NotEmpty(snd (Fuzzy.expand vocab true [ "pay" ]))

let private docs =
    [ "payments.txt", "payment requests are accepted here\n"
      "gateway.txt", "card payments are captured\n"
      "other.txt", "invoice generator\n" ]

let private files (found: ScoredDoc list) = found |> List.map (fun d -> Path.GetFileName d.File)

[<Fact>]
let ``a typo finds the files with the corrected word`` () =
    withTree docs (fun root ->
        let found, expansions = Search.searchFuzzy disk [ root ] "paymnt" false 100
        Assert.Equal<string list>([ "gateway.txt"; "payments.txt" ], files found |> List.sort)
        Assert.Equal<string list>([ "payment" ], matched expansions)
        Assert.All(found, fun d -> Assert.NotEmpty d.Excerpts))

[<Fact>]
let ``a word with nothing close finds nothing`` () =
    withTree docs (fun root ->
        let found, expansions = Search.searchFuzzy disk [ root ] "xyzzy" false 100
        Assert.Empty found
        Assert.Empty expansions
        let found, _ = Search.searchFuzzy disk [ root ] "xyzzy qwertyuiop" true 100
        Assert.Empty found)

[<Fact>]
let ``a query of only indexed words scores and ranks exactly as lexical`` () =
    withTree docs (fun root ->
        for query in [ "payment"; "card payments captured"; "invoice generator payment" ] do
            let lexical = Search.search Ranking.bm25 disk [ root ] query 100
            let fuzzy, expansions = Search.searchFuzzy disk [ root ] query false 100
            Assert.Equal<ScoredDoc list>(lexical, fuzzy)
            Assert.Empty expansions)

[<Fact>]
let ``fields boost through a corrected word`` () =
    withTree [ "a.md", "---\ntitle: Payment\n---\npayment\n"; "b.md", "payment\n" ] (fun root ->
        let found, _ = Search.searchFuzzy disk [ root ] "paymnt" false 100
        Assert.Equal<string list>([ "a.md"; "b.md" ], files found))

[<Fact>]
let ``a corrected word still matches when the other words are exact`` () =
    withTree docs (fun root ->
        let found, _ = Search.searchFuzzy disk [ root ] "paymnt invoice" false 100
        Assert.Equal<string list>([ "gateway.txt"; "other.txt"; "payments.txt" ], files found |> List.sort))

[<Fact>]
let ``prefix finds a half-typed word that plain fuzzy does not`` () =
    withTree docs (fun root ->
        let plain, _ = Search.searchFuzzy disk [ root ] "invo" false 100
        Assert.Empty plain
        let found, expansions = Search.searchFuzzy disk [ root ] "invo" true 100
        Assert.Equal<string list>([ "other.txt" ], files found)
        Assert.Equal<string list>([ "invoice" ], matched expansions))

[<Fact>]
let ``an exact match outranks a prefix match`` () =
    withTree [ "exact.txt", "pay\n"; "longer.txt", "payment\n" ] (fun root ->
        let found, _ = Search.searchFuzzy disk [ root ] "pay" true 100
        Assert.Equal<string list>([ "exact.txt"; "longer.txt" ], files found))

[<Fact>]
let ``indexed fuzzy search gives the same result as the per-run one`` () =
    withTree docs (fun root ->
        for query, prefix in [ "paymnt", false; "paym", true; "invoice generater", false; "zzzzz", true ] do
            let perRun = Search.searchFuzzy disk [ root ] query prefix 100
            let store = MemoryIndexStore()
            let cold = Search.searchFuzzyIndexed store disk [ root ] query prefix 100
            let warm = Search.searchFuzzyIndexed store disk [ root ] query prefix 100
            Assert.Equal(perRun, cold)
            Assert.Equal(perRun, warm))

[<Fact>]
let ``the facade reports the corrections and fuzzy mode returns the same files`` () =
    withTree docs (fun root ->
        let cache = Path.Combine(root, "..", "cache-" + Path.GetFileName root)
        use ferret = new FerretClient(FerretOptions(Roots = [| root |], CacheDir = cache))
        let result = ferret.SearchFuzzy("paymnt", 10, false)
        Assert.Equal(2, result.Result.Docs.Length)
        Assert.Equal<string list>([ "payment" ], matched result.Expansions)
        let viaMode = ferret.Search("paymnt", 10, Fuzzy)
        Assert.Equal<string list>(result.Result.Docs |> Array.map _.File |> List.ofArray, viaMode.Docs |> Array.map _.File |> List.ofArray)
        Assert.Throws<System.ArgumentException>(fun () -> ferret.SearchFuzzy("paymnt", 0, false) |> ignore) |> ignore
        // The mode never prefix-matches; the method does when asked.
        Assert.Empty (ferret.Search("invo", 10, Fuzzy)).Docs
        Assert.Single((ferret.SearchFuzzy("invo", 10, true)).Result.Docs) |> ignore
        if Directory.Exists cache then Directory.Delete(cache, true))
