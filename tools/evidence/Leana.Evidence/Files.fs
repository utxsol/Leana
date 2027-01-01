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

    /// As many links as Linux itself follows in one path.
    [<Literal>]
    let private MaxLinkHops = 40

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

    /// The digest of a text, to name it without repeating it.
    let digestText (text: string) : string =
        (digestBytes "" (Text.Encoding.UTF8.GetBytes text)).Sha256

    /// Digests a file and records it under the given relative path.
    let digestAs (path: string) (file: string) (cancel: CancellationToken) : Task<FileDigest> =
        task {
            use stream = File.OpenRead file
            return! digestStream path stream cancel
        }

    let isLink (path: string) : bool =
        File.GetAttributes(path).HasFlag FileAttributes.ReparsePoint

    let private segments (path: string) : string list =
        path.Split('/', StringSplitOptions.RemoveEmptyEntries) |> List.ofArray

    let private parentOf (path: string) : string =
        Path.GetDirectoryName path |> Option.ofObj |> Option.defaultValue path

    /// The one name of a place: every link along the path is followed, not only the last one.
    let canonicalPath (path: string) : string =
        let rec follow (hops: int) (current: string) (rest: string list) : string =
            match rest with
            | [] -> current
            | "." :: tail -> follow hops current tail
            | ".." :: tail -> follow hops (parentOf current) tail
            | segment :: tail ->
                let candidate = Path.Combine(current, segment)

                match DirectoryInfo(candidate).LinkTarget |> Option.ofObj with
                | Some target when hops < MaxLinkHops ->
                    let start = if Path.IsPathRooted target then "/" else current
                    follow (hops + 1) start (segments target @ tail)
                | Some _
                | None -> follow hops candidate tail

        let absolute = if Path.IsPathFullyQualified path then path else Path.GetFullPath path
        follow 0 "/" (segments absolute)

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

    /// Runs work with a private temporary directory that is removed afterwards.
    let withTemporaryDirectory (work: string -> Task<'T>) : Task<'T> =
        task {
            let directory = Directory.CreateTempSubdirectory "leana-evidence-"

            try
                return! work directory.FullName
            finally
                directory.Delete true
        }

    let private openNew (path: string) : Result<FileStream, EvidenceError> =
        try
            Ok(new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        with :? IOException when File.Exists path ->
            Error(AlreadyExists path)

    /// Creates a file that must not exist and fills it. A failed or cancelled write is reported as
    /// itself and leaves nothing behind.
    let createNew (path: string) (fill: Stream -> Task) : TaskResult<unit> =
        task {
            match openNew path with
            | Error error -> return Error error
            | Ok created ->
                let mutable complete = false

                try
                    use stream = created
                    do! fill stream
                    do! stream.FlushAsync()
                    complete <- true
                finally
                    if not complete then
                        File.Delete path

                return Ok()
        }

    /// Writes a new file; an existing one is never replaced.
    let writeNew (path: string) (bytes: byte[]) (cancel: CancellationToken) : TaskResult<unit> =
        createNew path (fun stream -> stream.WriteAsync(bytes.AsMemory(), cancel).AsTask())

    /// Fills a sibling of the destination and renames it into place only when the work succeeded,
    /// so a failed or cancelled operation leaves nothing and can be repeated.
    let createDirectory (destination: string) (fill: string -> TaskResult<'T>) : TaskResult<'T> =
        task {
            if Directory.Exists destination || File.Exists destination then
                return Error(AlreadyExists destination)
            else
                let staging = $"{destination}.{Guid.NewGuid():N}.partial"
                Directory.CreateDirectory staging |> ignore

                try
                    let! result = fill staging

                    if Result.isOk result then
                        Directory.Move(staging, destination)

                    return result
                finally
                    if Directory.Exists staging then
                        Directory.Delete(staging, true)
        }

    /// A new directory that holds exactly these files, or does not exist at all.
    let writeDirectory
        (destination: string)
        (files: (string * byte[]) list)
        (cancel: CancellationToken)
        : TaskResult<string> =
        createDirectory destination (fun staging ->
            taskResult {
                for name, bytes in files do
                    do! writeNew (Path.Combine(staging, name)) bytes cancel

                return destination
            })
