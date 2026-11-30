module Ferret.Tests.TextTests

open Xunit
open Ferret

[<Fact>]
let ``lowercases and splits on non-alphanumerics`` () =
    Assert.Equal<string list>([ "hello"; "world"; "42"; "foo"; "bar" ], Text.tokenize "Hello, WORLD! 42 foo_bar")

[<Fact>]
let ``unicode letters stay in the token`` () =
    Assert.Equal<string list>([ "café"; "naïve" ], Text.tokenize "Café, naïve")

[<Fact>]
let ``empty and punctuation-only input has no tokens`` () =
    Assert.Empty(Text.tokenize "")
    Assert.Empty(Text.tokenize " .,;-- ")

[<Fact>]
let ``stop words are dropped`` () =
    Assert.Equal<string list>([ "quick"; "fox" ], Text.tokenize "The quick fox of the")
    Assert.Empty(Text.tokenize "to in on")

[<Fact>]
let ``suffix variants stem to the same token`` () =
    for word in [ "mock"; "mocked"; "mocking"; "mocks" ] do
        Assert.Equal<string list>([ "mock" ], Text.tokenize word)
    Assert.Equal<string list>([ "run" ], Text.tokenize "running")
    Assert.Equal<string list>([ "match" ], Text.tokenize "matches")
    Assert.Equal<string list>([ "file" ], Text.tokenize "files")

[<Fact>]
let ``stemmer leaves short, digit and -ss -us -is tokens alone`` () =
    for word in [ "class"; "status"; "analysis"; "string"; "add"; "v2s"; "bus"; "ing" ] do
        Assert.Equal<string list>([ word ], Text.tokenize word)

[<Fact>]
let ``camelCase and PascalCase give the whole token then its pieces`` () =
    Assert.Equal<string list>([ "paymentsapi"; "payment"; "api" ], Text.tokenize "PaymentsApi")
    Assert.Equal<string list>([ "paymentservice"; "payment"; "service" ], Text.tokenize "paymentService")

[<Fact>]
let ``acronyms split where the next word starts`` () =
    Assert.Equal<string list>([ "skulookup"; "sku"; "lookup" ], Text.tokenize "SKULookup")
    Assert.Equal<string list>([ "oauthproxy"; "auth"; "proxy" ], Text.tokenize "OAuthProxy")

[<Fact>]
let ``digits before an upper-case letter split`` () =
    Assert.Equal<string list>([ "sha256hash"; "sha256"; "hash" ], Text.tokenize "Sha256Hash")

[<Fact>]
let ``words without a case boundary are not split`` () =
    Assert.Equal<string list>([ "hello"; "http"; "v2" ], Text.tokenize "Hello HTTP v2")

[<Fact>]
let ``pieces are stemmed and stop words and single letters dropped`` () =
    Assert.Equal<string list>([ "isadmin"; "admin" ], Text.tokenize "isAdmin")
    Assert.Equal<string list>([ "iphone"; "phone" ], Text.tokenize "iPhone")
    Assert.Equal<string list>([ "orderitem"; "order"; "item" ], Text.tokenize "OrderItems")

[<Fact>]
let ``snake and kebab case split on the separator only`` () =
    Assert.Equal<string list>([ "foo"; "bar"; "baz" ], Text.tokenize "foo_bar-baz")
