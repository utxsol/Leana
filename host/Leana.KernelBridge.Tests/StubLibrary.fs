/// The C stub kernel of `native/leana-verify/tests`, built next to this assembly.
module Leana.KernelBridge.Tests.StubLibrary

open System
open System.IO
open Leana.KernelBridge

let path: string =
    Path.Combine(AppContext.BaseDirectory, "native", "libleana_stub_kernel.so")

let load () : NativeKernel =
    match NativeKernel.load path with
    | Ok kernel -> kernel
    | Error error -> failwith $"cannot load the stub kernel: {error}"

/// A file that makes the stub return this status word.
let request (status: uint32) : byte[] =
    Array.append "STUB"B (BitConverter.GetBytes status)
