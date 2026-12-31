namespace Leana.Evidence

open System
open System.IO
open System.Security.Cryptography
open System.Threading
open System.Threading.Tasks

/// A file identified by its content. The path is relative, with forward slashes.
type FileDigest =
    { Path: string
      Bytes: int64
      Sha256: string }

module Files =

    [<Literal>]
    let private MaxNameLength = 64

    let private isNameCharacter (character: char) : bool =
        Char.IsAsciiLetterOrDigit character || character = '-' || character = '.' || character = '_'

    /// Gate, class and store names become path segments and release tags.
    let isName (name: string) : bool =
        name.Length > 0
        && name.Length <= MaxNameLength
        && Char.IsAsciiLetterOrDigit name[0]
        && Seq.forall isNameCharacter name

    /// True only for a relative path in normal form that cannot leave the directory it is joined to.
    let isSafeRelativePath (path: string) : bool =
        path.Length > 0
        && path |> Seq.forall (fun character -> not (Char.IsControl character) && character <> '\\')
        && path.Split '/'
           |> Array.forall (fun segment -> segment <> "" && segment <> "." && segment <> "..")

    let digestStream (path: string) (stream: Stream) (cancel: CancellationToken) : Task<FileDigest> =
        task {
            use hash = IncrementalHash.CreateHash HashAlgorithmName.SHA256
            let buffer = Array.zeroCreate<byte> Environment.SystemPageSize
            let mutable total = 0L
            let! first = stream.ReadAsync(buffer.AsMemory(), cancel)
            let mutable count = first

            while count > 0 do
                hash.AppendData(buffer, 0, count)
                total <- total + int64 count
                let! next = stream.ReadAsync(buffer.AsMemory(), cancel)
                count <- next

            return
                { Path = path
                  Bytes = total
                  Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()) }
        }

    let digestBytes (path: string) (bytes: byte[]) : FileDigest =
        { Path = path
          Bytes = bytes.LongLength
          Sha256 = Convert.ToHexStringLower(SHA256.HashData bytes) }

    /// Digests a file and records it under the given relative path.
    let digestAs (path: string) (file: string) (cancel: CancellationToken) : Task<FileDigest> =
        task {
            use stream = File.OpenRead file
            return! digestStream path stream cancel
        }

    let isLink (path: string) : bool =
        File.GetAttributes(path).HasFlag FileAttributes.ReparsePoint

    /// Files and links below a directory. A link is listed, never followed.
    let rec private walk (directory: string) : string seq =
        seq {
            for path in Directory.EnumerateFileSystemEntries directory do
                if not (isLink path) && Directory.Exists path then
                    yield! walk path
                else
                    yield path
        }

    /// Every file and link below a directory as sorted relative paths; none when it does not exist.
    let listRelative (directory: string) : string list =
        if Directory.Exists directory then
            walk directory
            |> Seq.map (fun file -> Path.GetRelativePath(directory, file))
            |> Seq.sortWith (fun left right -> String.CompareOrdinal(left, right))
            |> List.ofSeq
        else
            []

    /// A tracked path must stay below the repository without traversing a symbolic link.
    let hasLinkedParent (root: string) (path: string) : bool =
        let segments = path.Split('/')

        seq { 1 .. segments.Length - 1 }
        |> Seq.map (fun length -> Path.Combine([| root; yield! segments[.. length - 1] |]))
        |> Seq.exists isLink

    /// Runs work with a private temporary directory that is removed afterwards.
    let withTemporaryDirectory (work: string -> Task<'T>) : Task<'T> =
        task {
            let directory = Directory.CreateTempSubdirectory "leana-evidence-"

            try
                return! work directory.FullName
            finally
                directory.Delete true
        }

    /// Writes a new file; an existing one is never replaced.
    let writeNew (path: string) (bytes: byte[]) (cancel: CancellationToken) : TaskResult<unit> =
        task {
            try
                use stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)
                do! stream.WriteAsync(bytes.AsMemory(), cancel)
                return Ok()
            with :? IOException when File.Exists path ->
                return Error(AlreadyExists path)
        }
