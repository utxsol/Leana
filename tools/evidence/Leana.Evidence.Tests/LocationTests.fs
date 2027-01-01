/// Nothing may depend on where a checkout, a store, the home or the temporary directory happens
/// to be, and no record may say where they are. These tests choose the places themselves.
module Leana.Evidence.Tests.LocationTests

open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Approval
open Leana.Evidence.Tests.ApprovalTests
open Xunit

/// A trusted branch whose stores lie below a directory that looks like someone's home.
let private createWithStoresAtHome () : Task<Sample.Repository * string> =
    task {
        let! original = Sample.create ()
        let home = Path.Combine(original.Scratch, "home", "someone")
        Sample.filesystemStore home "backup" |> ignore
        let gh = Sample.installGh (Path.Combine(home, "primary"))

        Sample.writeStores
            original.Root
            { Sample.storeSettings home with GithubRelease = [ Sample.githubSettings "primary" gh ] }

        let! repository = Sample.commitAll original "Keep the stores at home"
        do! Sample.publishMain repository
        return repository, home
    }

[<Fact>]
let ``stores below a home directory pass the whole way, and no record says where anything is`` () =
    task {
        let! repository, home = createWithStoresAtHome ()
        use _ = repository
        do! Sample.recordAll repository
        let! collected = Sample.collectAs repository "gate" "collected" |> Expect.ok
        let case = openCase repository collected
        do! uploadAll case
        do! validateAll case
        do! recordUserApproval case
        do! publishAll case
        let! destination = approve case.Session Sample.none |> Expect.ok
        let! copies = audit { case.Session with Directory = destination } Sample.none |> Expect.ok
        Assert.Equal(2, copies.Length)
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(home, "backup", "accepted"), "*", SearchOption.AllDirectories))

        for file in Directory.GetFiles destination do
            let text = File.ReadAllText file
            Assert.DoesNotContain(repository.Scratch, text)
            Assert.DoesNotContain("/home/", text)
    }

/// `log.showSignature` is an ordinary account setting, and merge commits are often signed.
[<Fact>]
let ``a setting that shows signatures does not disturb the reading of a signed commit`` () =
    task {
        use! original = Sample.create ()
        let gpg = Path.Combine(original.Scratch, "gpg")
        File.Copy(Path.Combine(System.AppContext.BaseDirectory, "fake-gpg.sh"), gpg)
        File.SetUnixFileMode(gpg, UnixFileMode.UserRead ||| UnixFileMode.UserExecute)
        do! Sample.git original.Root [ "config"; "gpg.program"; gpg ]
        do! Sample.git original.Root [ "config"; "log.showSignature"; "true" ]
        Sample.writeFile original.Root "docs/readme.txt" "Signed work.\n"
        do! Sample.git original.Root [ "add"; "--all" ]
        do! Sample.git original.Root [ "commit"; "--quiet"; "--gpg-sign"; "--message"; "Signed" ]
        let! head = Git.head original.Root Sample.none |> Expect.ok
        let repository = { original with Commit = head }
        do! Sample.publishMain repository
        do! Sample.recordAll repository
        let! _ = Sample.collectAs repository "gate" "collected" |> Expect.ok
        return ()
    }

/// An account's or a clone's own exclude list must not decide whether the tree is clean.
[<Theory>]
[<InlineData("the clone's exclude file")>]
[<InlineData("a configured exclude file")>]
let ``a stray file cannot hide behind a local exclude list`` (hiding: string) =
    task {
        use! repository = Sample.create ()
        do! Sample.recordAll repository

        let configured = Path.Combine(repository.Scratch, "my-excludes")

        if hiding = "a configured exclude file" then
            do! Sample.git repository.Root [ "config"; "core.excludesFile"; configured ]

        let list =
            if hiding = "the clone's exclude file" then
                Path.Combine(repository.Root, ".git", "info", "exclude")
            else
                configured

        File.WriteAllText(list, "stray.txt\n")
        Sample.writeFile repository.Root "stray.txt" "not part of the commit\n"
        let! error = Sample.collectAs repository "gate" "collected" |> Expect.error
        Assert.Equal(DirtyTree [ "?? stray.txt" ], error)
    }
