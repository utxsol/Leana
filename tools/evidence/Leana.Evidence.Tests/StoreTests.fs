module Leana.Evidence.Tests.StoreTests

open System
open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Stores
open Xunit

let private withScratch (work: string -> Task<unit>) : Task<unit> = Files.withTemporaryDirectory work

let private key: BundleKey =
    { Gate = "gate"
      Commit = "abc"
      File = "bundle.tar.gz" }

let private filesystem (name: string) (directory: string) : IEvidenceStore =
    FilesystemStore { Name = name; Directory = directory }

/// A store backed by a private copy of fake-gh.sh, whose state lives beside it.
let private github (directory: string) (visibility: string) : IEvidenceStore =
    let executable = Path.Combine(directory, "gh")
    File.Copy(Path.Combine(AppContext.BaseDirectory, "fake-gh.sh"), executable)
    File.SetUnixFileMode(executable, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)
    File.WriteAllText(Path.Combine(directory, "visibility"), visibility)

    GitHubReleaseStore
        { Name = "remote"
          Repository = "someone/evidence"
          Executable = executable }

let private publish (store: IEvidenceStore) (directory: string) (content: string) : TaskResult<unit> =
    let source = Path.Combine(directory, key.File)
    File.WriteAllText(source, content)
    store.Publish(key, source, Sample.none)

/// Publishing works once, never overwrites, and fetching gives the first content back.
let private roundTrips (store: IEvidenceStore) (directory: string) : Task<unit> =
    task {
        do! publish store directory "first" |> Expect.ok
        let! refused = publish store directory "second" |> Expect.error
        Assert.True refused.IsAlreadyExists
        let destination = Path.Combine(directory, "fetched")
        do! store.Fetch(key, destination, Sample.none) |> Expect.ok
        Assert.Equal("first", File.ReadAllText destination)
    }

[<Fact>]
let ``the filesystem store round-trips and refuses to overwrite`` () =
    withScratch (fun directory ->
        task {
            let root = Directory.CreateDirectory(Path.Combine(directory, "store")).FullName
            do! roundTrips (filesystem "local" root) directory
            Assert.Equal(1, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length)
        })

[<Fact>]
let ``the GitHub store round-trips and refuses to overwrite`` () =
    withScratch (fun directory -> roundTrips (github directory "PRIVATE") directory)

[<Theory>]
[<InlineData("PUBLIC")>]
[<InlineData("INTERNAL")>]
[<InlineData("")>]
let ``the GitHub store publishes only to a private repository`` (visibility: string) =
    withScratch (fun directory ->
        task {
            let! error = publish (github directory visibility) directory "x" |> Expect.error
            Assert.True error.IsStoreUnavailable
            Assert.False(Directory.Exists(Path.Combine(directory, "releases")))
        })

[<Fact>]
let ``a store that is down or lacks the bundle reports itself unavailable`` () =
    withScratch (fun directory ->
        task {
            let fetch (store: IEvidenceStore) =
                store.Fetch(key, Path.Combine(directory, "fetched"), Sample.none) |> Expect.error

            let unmounted = filesystem "local" (Path.Combine(directory, "absent"))
            let! unmountedPublish = publish unmounted directory "x" |> Expect.error
            Assert.True unmountedPublish.IsStoreUnavailable
            let! unmountedFetch = fetch unmounted
            Assert.True unmountedFetch.IsStoreUnavailable
            let remote = github directory "PRIVATE"
            let! absent = fetch remote
            Assert.Equal(StoreUnavailable("remote", "release not found"), absent)
            File.WriteAllText(Path.Combine(directory, "failure"), "HTTP 401: Bad credentials")
            let! denied = publish remote directory "x" |> Expect.error
            Assert.Equal(StoreUnavailable("remote", "HTTP 401: Bad credentials"), denied)
        })

[<Fact>]
let ``a missing gh is reported as an unavailable command`` () =
    withScratch (fun directory ->
        task {
            let store: IEvidenceStore =
                GitHubReleaseStore
                    { Name = "remote"
                      Repository = "someone/evidence"
                      Executable = Path.Combine(directory, "no-gh") }

            let! error = publish store directory "x" |> Expect.error
            Assert.True error.IsCommandUnavailable
        })

let private settings (directories: (string * string) list) (repositories: (string * string) list) : StoreSettings =
    { SchemaVersion = Schema.Version
      Filesystem = directories |> List.map (fun (name, path) -> { Name = name; Directory = path })
      GithubRelease =
        repositories
        |> List.map (fun (name, repository) ->
            { Name = name
              Repository = repository
              Executable = "gh" }) }

[<Fact>]
let ``a configuration that names one location twice, or an unsafe one, is refused`` () =
    withScratch (fun directory ->
        task {
            let real = Directory.CreateDirectory(Path.Combine(directory, "real")).FullName
            let link = Path.Combine(directory, "link")
            Directory.CreateSymbolicLink(link, real) |> ignore
            let path = Path.Combine(directory, "stores.json")

            let load (candidate: StoreSettings) =
                File.WriteAllBytes(path, Json.serialize candidate)
                Stores.load path Sample.none

            let refused =
                [ settings [ "a", "/x"; "b", "/x" ] []
                  settings [ "a", "/x"; "b", "/x/y" ] []
                  settings [ "a", "/x/y"; "b", "/x/" ] []
                  settings [ "a", real; "b", link ] []
                  settings [] [ "a", "o/r"; "b", "O/R" ]
                  settings [ "a", "/x"; "a", "/y" ] []
                  settings [ "a b", "/x" ] []
                  settings [ "a", "relative" ] []
                  settings [] [ "a", "--flag" ]
                  settings [] [ "a", "o/r/x" ]
                  { settings [] [] with SchemaVersion = Schema.Version + 1 } ]

            for candidate in refused do
                let! error = load candidate |> Expect.error
                Assert.True error.IsInvalidDocument

            let! stores = load (settings [ "a", "/x"; "b", "/xy" ] [ "c", "o/r" ]) |> Expect.ok
            Assert.Equal<string list>([ "a"; "b"; "c" ], stores |> List.map _.Name)
        })

[<Fact>]
let ``the example configuration is valid`` () =
    task {
        let example = Path.Combine(__SOURCE_DIRECTORY__, "..", "stores.example.json")
        let! stores = Stores.load example Sample.none |> Expect.ok
        Assert.Equal(2, stores.Length)
    }
