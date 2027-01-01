/// The audit must be able to fail. Each case is real machine code from LLVM's assembler with one
/// banned feature.
module Leana.Codegen.X64.Tests.AuditTests

open System.IO
open Leana.LLIR
open Leana.Codegen.X64
open Leana.Codegen.X64.Tests.Scratch
open Xunit

let private info frame : X64FunctionInfo =
    { Name = "f"
      Visibility = ExportedEntrypoint
      TextOffset = 0
      TextLength = 0
      FrameBytes = frame
      CanTrap = false
      CallsExtern = false }

/// A function with a 16-byte frame around `body`.
let private framed (body: string list) : string list =
    [ "push rbp"; "mov rbp, rsp"; "sub rsp, 16" ]
    @ body
    @ [ "add rsp, 16"; "pop rbp"; "ret" ]

let private source (extra: string list) (code: string list) : string =
    [ ".intel_syntax noprefix"; ".text"; ".p2align 4"; ".globl f"; ".type f, @function"; "f:"; ".Lf:" ]
    @ code
    @ [ ".size f, .-f" ]
    @ extra
    |> String.concat "\n"
    |> fun text -> text + "\n"

let private assembled (text: string) (inspect: string -> System.Threading.Tasks.Task<'T>) =
    withDirectory (fun directory ->
        task {
            let input, output = Path.Combine(directory, "f.s"), Path.Combine(directory, "f.o")
            do! File.WriteAllTextAsync(input, text)
            let! _ = tool "llvm-mc" [ "-triple=x86_64-linux-gnu"; "-filetype=obj"; "-o"; output; input ]
            // LLVM gives .eh_frame its own section type; the object ABI asks for SHT_PROGBITS.
            let! _ = tool "llvm-objcopy" [ "--set-section-type=.eh_frame=1"; output ]
            return! inspect output
        })

let private codeFaults frame code =
    assembled (source [] code) (fun path ->
        task {
            let! listing = tool "llvm-objdump" (CodeAudit.objdumpArguments @ [ path ])
            return CodeAudit.check (SharedLibrary ValueNone) [ info frame ] listing
        })

let private kindOf (fault: AuditFault) : string = (string fault).Split([| ' '; '\n' |])[0]

[<Theory>]
[<InlineData("mov byte ptr [rbp - 1], al")>]
[<InlineData("mov word ptr [rbp - 2], ax")>]
[<InlineData("mov dword ptr [rbp - 4], eax")>]
[<InlineData("mov qword ptr [rbp - 16], rax")>]
let ``an access that ends at or below the anchor is allowed`` (instruction: string) =
    task {
        let! faults = codeFaults 16u (framed [ instruction ])
        Assert.Empty faults
    }

[<Fact>]
let ``a call to an extern stub may not land inside text`` () =
    task {
        let caller = { info 16u with CallsExtern = true }

        let! faults =
            assembled (source [] (framed [ "call .Lf + 1" ])) (fun path ->
                task {
                    let! listing = tool "llvm-objdump" (CodeAudit.objdumpArguments @ [ path ])
                    return CodeAudit.check (SharedLibrary ValueNone) [ caller ] listing
                })

        Assert.Contains(nameof CallTargetNotAFunction, faults |> List.map kindOf)
    }

[<Fact>]
let ``a frame size held in a register is a bad prologue`` () =
    task {
        let! faults = codeFaults 16u [ "push rbp"; "mov rbp, rsp"; "sub rsp, rax"; "pop rbp"; "ret" ]
        Assert.Equal<AuditFault list>([ BadPrologue "f" ], faults)
    }

[<Fact>]
let ``a plain framed function has no faults`` () =
    task {
        let! faults =
            codeFaults 16u (framed [ "mov qword ptr [rbp - 8], rbx"; "lea rax, [rip]"; "mov rbx, qword ptr [rbp - 8]" ])

        Assert.Empty faults
    }

[<Theory>]
[<InlineData("call rax", nameof IndirectBranch)>]
[<InlineData("jmp rax", nameof IndirectBranch)>]
[<InlineData("call qword ptr [rax]", nameof IndirectBranch)>]
[<InlineData("jmp qword ptr [rax]", nameof IndirectBranch)>]
[<InlineData("syscall", nameof ForbiddenInstruction)>]
[<InlineData("sysenter", nameof ForbiddenInstruction)>]
[<InlineData("int 0x80", nameof ForbiddenInstruction)>]
[<InlineData("int3", nameof ForbiddenInstruction)>]
[<InlineData("hlt", nameof ForbiddenInstruction)>]
[<InlineData("rdtsc", nameof ForbiddenInstruction)>]
[<InlineData("idiv rbx", nameof ForbiddenInstruction)>]
[<InlineData("rep movsb", nameof ForbiddenInstruction)>]
[<InlineData("lock add qword ptr [rdi], 1", nameof ForbiddenInstruction)>]
[<InlineData("fld1", nameof ForbiddenInstruction)>]
[<InlineData("addsd xmm0, xmm1", nameof ForbiddenInstruction)>]
[<InlineData("vaddpd ymm0, ymm1, ymm2", nameof ForbiddenInstruction)>]
[<InlineData("nop", nameof ForbiddenInstruction)>]
[<InlineData("leave", nameof ForbiddenInstruction)>]
[<InlineData("push rbx", nameof ForbiddenInstruction)>]
[<InlineData("pop rbx", nameof ForbiddenInstruction)>]
[<InlineData("ret", nameof ForbiddenInstruction)>]
[<InlineData("mov rax, cr0", nameof ForbiddenOperand)>]
[<InlineData("mov rax, qword ptr fs:[0]", nameof ForbiddenOperand)>]
[<InlineData("sub rsp, 32", nameof StackMovedInBody)>]
[<InlineData("add rsp, 32", nameof StackMovedInBody)>]
[<InlineData("mov rsp, rax", nameof StackMovedInBody)>]
[<InlineData("mov rbp, rax", nameof StackMovedInBody)>]
[<InlineData("mov rax, qword ptr [rsp - 8]", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov rax, qword ptr [rsp]", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov rax, qword ptr [rbp + 8]", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov rax, qword ptr [rbp - 24]", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov qword ptr [rbp - 1], rax", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov dword ptr [rbp - 2], eax", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov word ptr [rbp - 1], ax", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov rax, qword ptr [rdi + 4*rsi]", nameof ForbiddenMemoryOperand)>]
[<InlineData("mov rax, qword ptr [rdi + rsi]", nameof ForbiddenMemoryOperand)>]
[<InlineData("ud2", nameof TrapNotExpected)>]
[<InlineData("jmp .Lf + 64", nameof BranchLeavesFunction)>]
[<InlineData("jne .Lf + 1000", nameof BranchLeavesFunction)>]
[<InlineData("jmp .Lf + 2", nameof BranchLeavesFunction)>]
[<InlineData("call .Lf + 1", nameof CallTargetNotAFunction)>]
let ``each banned instruction is caught`` (instruction: string, expected: string) =
    task {
        let! faults = codeFaults 16u (framed [ instruction ])
        Assert.Contains(expected, faults |> List.map kindOf)
    }

[<Fact>]
let ``broken frames are caught`` () =
    task {
        let! noAnchor = codeFaults 16u [ "sub rsp, 16"; "add rsp, 16"; "ret" ]
        Assert.Equal<AuditFault list>([ BadPrologue "f" ], noAnchor)

        let! leaks = codeFaults 16u [ "push rbp"; "mov rbp, rsp"; "sub rsp, 16"; "pop rbp"; "ret" ]
        Assert.Contains(BadEpilogue "f", leaks)

        let! misaligned = codeFaults 8u [ "push rbp"; "mov rbp, rsp"; "sub rsp, 8"; "add rsp, 8"; "pop rbp"; "ret" ]
        Assert.Equal<AuditFault list>([ FrameSizeMismatch("f", 8u, 8u) ], misaligned)

        let! understated = codeFaults 0u (framed [])
        Assert.Equal<AuditFault list>([ FrameSizeMismatch("f", 0u, 16u) ], understated)

        let! huge =
            codeFaults 8192u [ "push rbp"; "mov rbp, rsp"; "sub rsp, 8192"; "add rsp, 8192"; "pop rbp"; "ret" ]

        Assert.Equal<AuditFault list>([ FrameSizeMismatch("f", 8192u, 8192u) ], huge)
    }

[<Fact>]
let ``missing, extra and misplaced functions are caught`` () =
    let listing = "0000000000000008 <g>:\n       8: push\trbp\n       9: mov\trbp, rsp\n       c: pop\trbp\n       d: ret\n"
    let g = { info 0u with Name = "g" }
    Assert.Equal<AuditFault list>([ FunctionNotAligned "g" ], CodeAudit.check ObjectFile [ g ] listing)
    Assert.Contains(FunctionMissing "f", CodeAudit.check ObjectFile [ info 0u; g ] listing)
    Assert.Equal<AuditFault list>([ UnreadableLine "g" ], CodeAudit.check ObjectFile [] listing)

// ---- Whole files ----

let private goodSections =
    [ ".section .eh_frame,\"a\",@progbits"; ".p2align 3"; ".long 0"; ".long 0"
      ".section .note.GNU-stack,\"\",@progbits" ]

let private fileFaults extra code =
    assembled (source extra code) (fun path ->
        task {
            let! report = tool "llvm-readelf" (FileAudit.readelfArguments @ [ path ])
            return FileAudit.checkObject report
        })

[<Fact>]
let ``a minimal clean object has no faults`` () =
    task {
        let! faults = fileFaults goodSections (framed [])
        Assert.Empty faults
    }

[<Theory>]
[<InlineData(".section .data,\"aw\",@progbits", nameof ForbiddenSection)>]
[<InlineData(".section .bss,\"aw\",@nobits", nameof ForbiddenSection)>]
[<InlineData(".section .init_array,\"aw\",@init_array", nameof ForbiddenSection)>]
[<InlineData(".section .fini_array,\"aw\",@fini_array", nameof ForbiddenSection)>]
[<InlineData(".section .ctors,\"aw\",@progbits", nameof ForbiddenSection)>]
[<InlineData(".section .evil,\"awx\",@progbits", nameof WritableAndExecutable)>]
let ``each banned section is caught`` (directive: string, expected: string) =
    task {
        let! faults = fileFaults (goodSections @ [ directive; ".zero 8" ]) (framed [])
        Assert.Contains(expected, faults |> List.map kindOf)
    }

[<Theory>]
[<InlineData("movabs rax, offset outside", "R_X86_64_64")>]
[<InlineData("mov eax, offset outside", "R_X86_64_32")>]
[<InlineData("mov rax, qword ptr [outside]", "R_X86_64_32S")>]
[<InlineData("mov rax, qword ptr [rip + outside@GOTPCREL]", "R_X86_64_REX_GOTPCRELX")>]
let ``each banned relocation is caught`` (instruction: string, kind: string) =
    task {
        let! faults = fileFaults goodSections (framed [ instruction ])
        Assert.Equal<AuditFault list>([ ForbiddenRelocation kind ], faults)
    }

[<Fact>]
let ``a missing or executable stack marker is caught`` () =
    task {
        let! missing = fileFaults (List.take 4 goodSections) (framed [])
        Assert.Equal<AuditFault list>([ SectionMissing ".note.GNU-stack" ], missing)

        let executable = List.take 4 goodSections @ [ ".section .note.GNU-stack,\"x\",@progbits" ]
        let! faults = fileFaults executable (framed [])
        Assert.Equal<AuditFault list>([ WrongSection ".note.GNU-stack" ], faults)
    }

let private libraryFaults extra linkerFlags =
    assembled (source extra (framed [])) (fun path ->
        task {
            let library = path + ".so"
            let! _ = tool "ld.lld" ([ "-shared"; "-o"; library; path ] @ linkerFlags)
            let! report = tool "llvm-readelf" (FileAudit.readelfArguments @ [ library ])
            return FileAudit.checkLibrary false report
        })

[<Fact>]
let ``library faults are caught`` () =
    task {
        let! clean = libraryFaults goodSections []
        Assert.Empty clean

        let! executableStack = libraryFaults goodSections [ "-z"; "execstack" ]
        Assert.Equal<AuditFault list>([ WritableAndExecutable "GNU_STACK" ], executableStack)

        let! mutableState = libraryFaults (goodSections @ [ ".data"; ".quad 1" ]) []
        Assert.Contains(ForbiddenSection ".data", mutableState)

        let! merged = libraryFaults (goodSections @ [ ".data"; ".quad 1" ]) [ "-N" ]
        Assert.Contains("WritableAndExecutable", merged |> List.map kindOf)
    }

[<Theory>]
[<InlineData("-init=f", "INIT")>]
[<InlineData("-fini=f", "FINI")>]
[<InlineData("-soname=f", "SONAME")>]
let ``a library that registers more than symbols is refused`` (flag: string, entry: string) =
    task {
        let! faults = libraryFaults goodSections [ flag ]
        Assert.Equal<AuditFault list>([ ForbiddenDynamicEntry entry ], faults)
    }

// ---- Calls into a real linkage table ----

/// A function that calls `target`, linked into a library whose one import is `labs`.
let private linkedCallFaults (target: string) =
    assembled (source [] (framed [ $"call {target}" ])) (fun path ->
        task {
            let library = path + ".so"
            let! _ = tool "ld.lld" [ "-shared"; "-o"; library; path ]
            let! listing = tool "llvm-objdump" (CodeAudit.objdumpArguments @ [ library ])
            let! report = tool "llvm-readelf" (FileAudit.readelfArguments @ [ library ])
            let table = FileAudit.linkageTable report
            Assert.True table.IsSome
            return CodeAudit.check (SharedLibrary table) [ { info 16u with CallsExtern = true } ] listing
        })

[<Fact>]
let ``a call to an import's linkage entry is allowed`` () =
    task {
        let! faults = linkedCallFaults "labs@PLT"
        Assert.Empty faults
    }

/// The table has a 16-byte header and then one 16-byte entry.
[<Theory>]
[<InlineData("labs@PLT - 16")>] // the header
[<InlineData("labs@PLT - 8")>] // inside the header
[<InlineData("labs@PLT + 6")>] // inside the entry
[<InlineData("labs@PLT + 16")>] // past the table
let ``a call anywhere else around the linkage table is refused`` (target: string) =
    task {
        let! faults = linkedCallFaults target
        Assert.Equal<string list>([ nameof CallTargetNotAFunction ], faults |> List.map kindOf)
    }
