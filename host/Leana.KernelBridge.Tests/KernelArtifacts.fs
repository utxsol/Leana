/// The two real extractions of the verified kernel, as build artifacts next to this assembly:
/// the C11 shared library and the standalone leana-verify tool, both built by this project's
/// make targets from the read-only `artifacts/kernel/` extraction.
module Leana.KernelBridge.Tests.KernelArtifacts

open System
open System.IO
open Leana.KernelBridge

let nativeDirectory: string =
    Path.Combine(AppContext.BaseDirectory, "native")

/// `artifacts/kernel/c/kernel.c` built into `libleana_kernel.so`. The caller disposes the result.
let libraryPath: string =
    Path.Combine(nativeDirectory, "libleana_kernel.so")

/// `leana-verify` linked against the extracted C11 kernel.
let toolPath: string =
    Path.Combine(nativeDirectory, "leana-verify")

let loadKernel () : NativeKernel =
    match NativeKernel.load libraryPath with
    | Ok kernel -> kernel
    | Error error -> failwith $"cannot load the extracted C11 kernel: {error}"
