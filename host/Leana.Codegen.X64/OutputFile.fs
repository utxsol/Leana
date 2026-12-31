namespace Leana.Codegen.X64

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR

/// Why a file may not be written.
type OutputFault =
    /// The name would not stay one file inside the output directory.
    | UnsafeOutputName of name: string
    /// A link or a directory is where the output belongs.
    | OutputIsNotAFile of path: string

/// Writes compiler outputs directly inside the chosen directory, never through a link.
module OutputFile =

    /// The path of `<prefix><name><suffix>` inside `directory`, free to be created. A file left by an
    /// earlier build is removed; a link or a directory is refused.
    let claim (directory: string) (prefix: string) (name: string) (suffix: string) : Result<string, OutputFault> =
        if not (Identifier.isModuleName name) then
            Error(UnsafeOutputName name)
        else
            let path = Path.Combine(directory, prefix + name + suffix)
            let file = FileInfo path

            if Option.isSome (Option.ofObj file.LinkTarget) || Directory.Exists path then
                Error(OutputIsNotAFile path)
            else
                file.Delete()
                Ok path

    /// Creates the file, and fails if anything has appeared there since it was claimed.
    let write (path: string) (bytes: byte array) (cancel: CancellationToken) : Task =
        task {
            use stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)
            do! stream.WriteAsync(ReadOnlyMemory bytes, cancel)
        }
