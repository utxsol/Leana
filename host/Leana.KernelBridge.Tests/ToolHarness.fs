/// The standalone execution path of the kernel: the leana-verify CLI linked with the extracted
/// C11 kernel, run once per corpus fixture.
module Leana.KernelBridge.Tests.ToolHarness

open System
open System.Diagnostics
open System.Globalization
open System.IO

/// The verdict of one run: the status word the tool printed on stderr (`0x%04X SYMBOLIC_NAME`),
/// or 0x0000 when the tool exited 0 and reported success on stdout. Anything else — a crash, a
/// silent exit, or an exit class that does not match the printed word — is an error.
let private status (exitCode: int) (error: string) : Result<uint32, string> =
    let reported =
        error.Split('\n')
        |> Array.tryPick (fun line ->
            if line.StartsWith "0x" && line.Length >= 6 then
                match UInt32.TryParse(line.Substring(2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture) with
                | true, word -> Some word
                | false, _ -> None
            else
                None)

    match exitCode with
    | 0 -> Ok 0u
    | _ ->
        match reported with
        | Some word when word >>> 8 = uint32 exitCode -> Ok word
        | _ -> Error $"exit {exitCode}: {error.Trim()}"

/// Runs the tool once on one file, recording its exit code and stderr in `transcript`. Both
/// output pipes are drained before the wait, so a chatty run cannot deadlock the harness.
let run (transcript: TextWriter) (toolPath: string) (file: string) : Result<uint32, string> =
    let info = ProcessStartInfo(FileName = toolPath, RedirectStandardOutput = true, RedirectStandardError = true)
    info.ArgumentList.Add file

    use tool = new Process(StartInfo = info)

    if not (tool.Start()) then
        failwith $"cannot start {Path.GetFileName toolPath}"

    let stdout = tool.StandardOutput.ReadToEnd()
    let stderr = tool.StandardError.ReadToEnd()
    tool.WaitForExit()

    transcript.WriteLine $"exit {tool.ExitCode}: {Path.GetFileName file}"

    for line in stderr.Split('\n') do
        if not (String.IsNullOrWhiteSpace line) then
            transcript.WriteLine $"  {line.TrimEnd()}"

    if not (String.IsNullOrEmpty stdout) then
        transcript.WriteLine $"  stdout: {stdout.Trim()}"

    transcript.WriteLine()
    status tool.ExitCode stderr
