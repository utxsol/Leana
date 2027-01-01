module Leana.Evidence.Tests.StoreTests

open System
open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Stores
open Xunit

let private key: BundleKey =
    { Identity = "gate-abc-r1"
      File = "gate-abc-r1.tar.gz" }

let private withScratch (work: string -> Task<unit>) : Task<unit> = Files.withTemporaryDirectory work

let private upload (store: IEvidenceStore) (directory: string) (content: string) : TaskResult<unit> =
    let source = Path.Combine(directory, key.File)
    File.WriteAllText(source, content)
    store.Upload(key, source, Sample.none)

let private requireState (store: IEvidenceStore) (expected: BundleState) : Task<unit> =
    task {
        let! state = store.State(key, Sample.none) |> Expect.ok
        Assert.Equal(expected, state)
    }

let private requireFetches (store: IEvidenceStore) (directory: string) (content: string) : Task<unit> =
    task {
        let destination = Path.Combine(directory, "fetched")
        do! store.Fetch(key, destination, Sample.none) |> Expect.ok
        Assert.Equal(content, File.ReadAllText destination)
        File.Delete destination
    }

/// Candidate, then accepted; readable in both states and replaceable in neither.
let private followsLifecycle (store: IEvidenceStore) (directory: string) : Task<unit> =
    task {
        do! requireState store Absent
        let! premature = store.Publish(key, Sample.none) |> Expect.error
        Assert.True premature.IsWrongBundleState
        do! upload store directory "first" |> Expect.ok
        do! requireState store Candidate
        do! requireFetches store directory "first"
        let! overCandidate = upload store directory "second" |> Expect.error
        Assert.True overCandidate.IsAlreadyExists
        do! store.Publish(key, Sample.none) |> Expect.ok
        do! requireState store Accepted
        do! requireFetches store directory "first"
        let! overAccepted = upload store directory "second" |> Expect.error
        Assert.True overAccepted.IsAlreadyExists
        let! again = store.Publish(key, Sample.none) |> Expect.error
        Assert.True again.IsAlreadyExists
    }

[<Fact>]
let ``the filesystem store keeps a candidate, then an immutable accepted bundle`` () =
    withScratch (fun directory -> followsLifecycle (Sample.filesystemStore directory "local") directory)

[<Fact>]
let ``the GitHub store keeps a draft, then an immutable release`` () =
    withScratch (fun directory -> followsLifecycle (Sample.githubStore directory) directory)

[<Theory>]
[<InlineData("visibility", "public")>]
[<InlineData("visibility", "internal")>]
[<InlineData("immutable", "false")>]
let ``the GitHub store refuses a repository that is not private and immutable`` (setting: string, value: string) =
    withScratch (fun directory ->
        task {
            let store = Sample.githubStore directory
            let file = Path.Combine(directory, setting)
            let good = File.ReadAllText file
            File.WriteAllText(file, value)
            let! refusedUpload = upload store directory "x" |> Expect.error
            Assert.True refusedUpload.IsStoreUnavailable
            Assert.False(Directory.Exists(Path.Combine(directory, "releases")))
            File.WriteAllText(file, good)
            do! upload store directory "x" |> Expect.ok
            File.WriteAllText(file, value)
            let! refusedPublish = store.Publish(key, Sample.none) |> Expect.error
            Assert.True refusedPublish.IsStoreUnavailable
            do! requireState store Candidate
        })

[<Fact>]
let ``a published release that is not immutable does not count as accepted`` () =
    withScratch (fun directory ->
        task {
            let store = Sample.githubStore directory
            do! upload store directory "x" |> Expect.ok
            do! store.Publish(key, Sample.none) |> Expect.ok
            File.WriteAllText(Path.Combine(directory, "immutable"), "false")
            do! requireState store Unlocked
        })

[<Fact>]
let ``a filesystem publish that cannot lock fails, and can be completed later`` () =
    withScratch (fun directory ->
        task {
            let store = Sample.filesystemStore directory "local"
            let broken = Path.Combine(directory, "local-attributes", "broken")
            File.WriteAllText(broken, "")
            do! upload store directory "x" |> Expect.ok
            let! error = store.Publish(key, Sample.none) |> Expect.error
            Assert.True error.IsWrongBundleState
            do! requireState store Unlocked
            File.Delete broken
            do! store.Publish(key, Sample.none) |> Expect.ok
            do! requireState store Accepted
        })

[<Fact>]
let ``a store that is down, denied or lacks the bundle says so`` () =
    withScratch (fun directory ->
        task {
            let fetch (store: IEvidenceStore) =
                store.Fetch(key, Path.Combine(directory, "fetched"), Sample.none) |> Expect.error

            let local = Sample.filesystemStore directory "local"
            let! absent = fetch local
            Assert.True absent.IsStoreUnavailable
            Directory.Delete(Path.Combine(directory, "local"), true)
            let! unmounted = upload local directory "x" |> Expect.error
            Assert.True unmounted.IsStoreUnavailable
            let remote = Sample.githubStore directory
            let! missing = fetch remote
            Assert.Equal(StoreUnavailable("remote", "release not found"), missing)
            File.WriteAllText(Path.Combine(directory, "failure"), "HTTP 401: Bad credentials")
            let denied = StoreUnavailable("remote", "HTTP 401: Bad credentials")
            let! deniedUpload = upload remote directory "x" |> Expect.error
            Assert.Equal(denied, deniedUpload)
            let! deniedState = remote.State(key, Sample.none) |> Expect.error
            Assert.Equal(denied, deniedState)
        })

[<Fact>]
let ``the upload lock is where the configuration puts it, not in this shell's temporary directory`` () =
    withScratch (fun directory ->
        task {
            let store = Sample.githubStore directory
            // A name of its own, so that no lock of another test or an earlier run can be mistaken for it.
            let identity = $"gate-{Guid.NewGuid():N}"
            let unique = { Identity = identity; File = $"{identity}.tar.gz" }
            let source = Path.Combine(directory, unique.File)
            File.WriteAllText(source, "x")
            do! store.Upload(unique, source, Sample.none) |> Expect.ok
            let pattern = $"*{identity}.lock"
            Assert.Single(Directory.GetFiles(Path.Combine(directory, "locks"), pattern)) |> ignore
            Assert.Empty(Directory.GetFiles(Path.GetTempPath(), pattern))
        })

[<Fact>]
let ``concurrent uploads make one draft`` () =
    withScratch (fun directory ->
        task {
            let first = Sample.githubStore directory
            let settings = Sample.githubSettings "remote" (Path.Combine(directory, "gh"))
            let second: IEvidenceStore = GitHubReleaseStore settings
            File.WriteAllText(Path.Combine(directory, "delay"), "")
            let source = Path.Combine(directory, key.File)
            File.WriteAllText(source, "x")

            let! outcomes =
                Task.WhenAll(
                    first.Upload(key, source, Sample.none),
                    Task.Run<Result<unit, EvidenceError>>(fun () -> second.Upload(key, source, Sample.none))
                )

            Assert.Single(outcomes, Result.isOk) |> ignore
            Assert.Single(Directory.GetDirectories(Path.Combine(directory, "releases"))) |> ignore
        })

[<Fact>]
let ``a tag that several releases carry is neither read nor published`` () =
    withScratch (fun directory ->
        task {
            let store = Sample.githubStore directory
            do! upload store directory "x" |> Expect.ok
            Directory.CreateDirectory(Path.Combine(directory, "releases", $"{key.Identity}.dup-other")) |> ignore
            let! state = store.State(key, Sample.none) |> Expect.error
            Assert.True state.IsWrongBundleState
            let! published = store.Publish(key, Sample.none) |> Expect.error
            Assert.True published.IsWrongBundleState
            let! fetched = store.Fetch(key, Path.Combine(directory, "fetched"), Sample.none) |> Expect.error
            Assert.True fetched.IsWrongBundleState
        })

[<Fact>]
let ``a missing gh is reported as an unavailable command`` () =
    withScratch (fun directory ->
        task {
            let settings = Sample.githubSettings "remote" (Path.Combine(directory, "no-gh"))
            let store: IEvidenceStore = GitHubReleaseStore settings
            let! error = upload store directory "x" |> Expect.error
            Assert.True error.IsCommandUnavailable
        })

let private settings (directories: (string * string) list) (repositories: (string * string) list) : StoreSettings =
    { SchemaVersion = Schema.Version
      AcceptsRehearsals = false
      Filesystem =
        directories
        |> List.map (fun (name, path) ->
            { Name = name
              Directory = path
              Lock = [ "lock" ]
              Inspect = [ "inspect" ] })
      GithubRelease =
        repositories
        |> List.map (fun (name, repository) ->
            { Name = name
              Repository = repository
              Executable = "gh"
              LockDirectory = "/locks" }) }

[<Fact>]
let ``a configuration that names one location twice, or an unsafe one, is refused`` () =
    withScratch (fun directory ->
        task {
            let real = Directory.CreateDirectory(Path.Combine(directory, "real")).FullName
            let link = Path.Combine(directory, "link")
            Directory.CreateSymbolicLink(link, real) |> ignore
            let path = Path.Combine(directory, "stores.json")
            Directory.CreateDirectory(Path.Combine(real, "store")) |> ignore

            let load (candidate: StoreSettings) =
                File.WriteAllBytes(path, Json.serialize candidate)
                Stores.load path Sample.none

            let refused =
                [ settings [ "a", "/x"; "b", "/x" ] []
                  settings [ "a", "/x"; "b", "/x/y" ] []
                  settings [ "a", "/x/y"; "b", "/x/" ] []
                  settings [ "a", real; "b", link ] []
                  settings [ "a", Path.Combine(real, "store"); "b", Path.Combine(link, "store") ] []
                  settings [ "a", Path.Combine(link, "new"); "b", Path.Combine(real, "new") ] []
                  settings [] [ "a", "o/r"; "b", "O/R" ]
                  settings [ "a", "/x"; "a", "/y" ] []
                  settings [ "a b", "/x" ] []
                  settings [ "a", "relative" ] []
                  settings [] [ "a", "--flag" ]
                  settings [] [ "a", "o/r/x" ]
                  { settings [] [ "a", "o/r" ] with
                      GithubRelease = [ Sample.githubSettings "a" (Path.Combine("relative", "gh")) ] }
                  { settings [] [] with SchemaVersion = Schema.Version + 1 } ]

            for candidate in refused do
                let! error = load candidate |> Expect.error
                Assert.True error.IsInvalidDocument

            let! loaded = load (settings [ "a", "/x"; "b", "/xy" ] [ "c", "o/r" ]) |> Expect.ok
            Assert.Equal<string list>([ "a"; "b"; "c" ], loaded.Stores |> List.map _.Name)
        })

[<Fact>]
let ``the committed configuration has every store the policy requires and takes no rehearsals`` () =
    task {
        let directory = Path.Combine(__SOURCE_DIRECTORY__, "..")
        let! loaded = Stores.load (Path.Combine(directory, "stores.json")) Sample.none |> Expect.ok
        let! policy = Policy.read (Path.Combine(directory, "policy.json")) Sample.none |> Expect.ok
        Assert.False loaded.AcceptsRehearsals
        Assert.Empty(policy.RequiredStores |> List.except (loaded.Stores |> List.map _.Name))
    }
