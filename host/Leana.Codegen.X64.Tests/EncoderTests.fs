/// Every instruction form in every register, decoded again by LLVM's disassembler.
module Leana.Codegen.X64.Tests.EncoderTests

open System.IO
open Leana.LLIR
open Leana.Codegen.X64
open Leana.Codegen.X64.Tests.Scratch
open Xunit

let private registers =
    [ Rax; Rcx; Rdx; Rbx; Rsp; Rbp; Rsi; Rdi; R8; R9; R10; R11; R12; R13; R14; R15 ]

/// The register's name when 1, 2, 4 or 8 bytes of it are used.
let private nameAt (width: ScalarWidth) (register: Register) : string =
    let legacy stem byteName =
        match width with
        | Bits8 -> byteName
        | Bits16 -> stem
        | Bits32 -> $"e{stem}"
        | Bits64 -> $"r{stem}"

    match register with
    | Rax -> legacy "ax" "al"
    | Rcx -> legacy "cx" "cl"
    | Rdx -> legacy "dx" "dl"
    | Rbx -> legacy "bx" "bl"
    | Rsp -> legacy "sp" "spl"
    | Rbp -> legacy "bp" "bpl"
    | Rsi -> legacy "si" "sil"
    | Rdi -> legacy "di" "dil"
    | R8
    | R9
    | R10
    | R11
    | R12
    | R13
    | R14
    | R15 ->
        let suffix =
            match width with
            | Bits8 -> "b"
            | Bits16 -> "w"
            | Bits32 -> "d"
            | Bits64 -> ""

        $"r{Isa.number register}{suffix}"

let private at (width: AluWidth) register = nameAt (Widths.ofAlu width) register
let private pairs = List.allPairs registers registers
let private widths = [ Alu32; Alu64 ]

let private arithmetic =
    [ IntAdd, "add"; IntOr, "or"; IntAnd, "and"; IntSub, "sub"; IntXor, "xor"; IntCompare, "cmp"; IntTest, "test" ]

let private shifts = [ ShiftLeft, "shl"; ShiftRight, "shr"; ShiftRightSigned, "sar" ]
let private unary = [ IntNot, "not"; IntNegate, "neg"; IntDivide, "div" ]

let private twoRegisterForms =
    [ for width in widths do
          for destination, source in pairs do
              let d, s = at width destination, at width source
              MoveRegister(width, destination, source), $"mov {d}, {s}"
              Multiply(width, destination, Reg source), $"imul {d}, {s}"

              for operation, name in arithmetic do
                  Arithmetic(operation, width, destination, Reg source), $"{name} {d}, {s}" ]

let private oneRegisterForms =
    [ for width in widths do
          for register in registers do
              let r = at width register
              Multiply(width, register, Imm 1000), $"imul {r}, {r}, 1000"

              for operation, name in arithmetic do
                  Arithmetic(operation, width, register, Imm 0x12345678), $"{name} {r}, 305419896"

              for operation, name in shifts do
                  ShiftConstant(operation, width, register, 31uy), $"{name} {r}, 31"
                  ShiftVariable(operation, width, register), $"{name} {r}, cl"

              for operation, name in unary do
                  UnaryArithmetic(operation, width, register), $"{name} {r}" ]

let private constantForms =
    [ for register in registers do
          let wide, narrow = at Alu64 register, at Alu32 register
          MoveConstant(register, 0UL), $"mov {narrow}, 0"
          MoveConstant(register, 0x80000000UL), $"mov {narrow}, 2147483648"
          MoveConstant(register, 0xFFFFFFFF80000000UL), $"mov {wide}, -2147483648"
          MoveConstant(register, 0x100000000UL), $"movabs {wide}, 4294967296"
          SwapBytes(Swap16, register), $"rol {nameAt Bits16 register}, 8"
          SwapBytes(Swap32, register), $"bswap {narrow}"
          SwapBytes(Swap64, register), $"bswap {wide}" ]

let private memoryForms =
    [ for data, address in pairs do
          let place = $"ptr [{at Alu64 address} - 8]"
          Load(Bits8, data, address, -8), $"movzx {at Alu32 data}, byte {place}"
          Load(Bits16, data, address, -8), $"movzx {at Alu32 data}, word {place}"
          Load(Bits32, data, address, -8), $"mov {at Alu32 data}, dword {place}"
          Load(Bits64, data, address, -8), $"mov {at Alu64 data}, qword {place}"
          Store(Bits8, address, -8, data), $"mov byte {place}, {nameAt Bits8 data}"
          Store(Bits16, address, -8, data), $"mov word {place}, {nameAt Bits16 data}"
          Store(Bits32, address, -8, data), $"mov dword {place}, {nameAt Bits32 data}"
          Store(Bits64, address, -8, data), $"mov qword {place}, {nameAt Bits64 data}" ]

let private controlForms =
    let conditions =
        [ Equal, "je"; NotEqual, "jne"; Below, "jb"; BelowOrEqual, "jbe"; Above, "ja"; AboveOrEqual, "jae"
          Less, "jl"; LessOrEqual, "jle"; Greater, "jg"; GreaterOrEqual, "jge" ]

    [ for register in registers do
          LoadRodataAddress(register, RodataId 0, 0u), $"lea {at Alu64 register}, [rip]"
      for condition, name in conditions do
          JumpIf(condition, Epilogue), $"{name} 0"
      Jump Epilogue, "jmp 0"
      CallFunction(FunctionId 0), "call 0"
      CallExtern "x", "call 0"
      PushFramePointer, "push rbp"
      PopFramePointer, "pop rbp"
      ReturnToCaller, "ret"
      Trap, "ud2" ]

/// One instruction per input line, so one instruction per output line.
let private disassemble (instructions: Asm list) =
    withDirectory (fun directory ->
        task {
            let input = Path.Combine(directory, "code.txt")

            let lines =
                instructions
                |> List.map (fun item -> (Encoder.encode item).Bytes |> Array.map (sprintf "0x%02x") |> String.concat " ")

            do! File.WriteAllLinesAsync(input, lines)
            let! output = tool "llvm-mc" [ "--disassemble"; "-triple=x86_64"; "--output-asm-variant=1"; input ]

            return
                output.Split '\n'
                |> Array.map (fun line -> line.Trim().Replace("\t", " "))
                |> Array.filter (fun line -> line <> "" && line <> ".text")
                |> List.ofArray
        })

[<Fact>]
let ``LLVM decodes every encoded form as intended`` () =
    task {
        let forms =
            twoRegisterForms @ oneRegisterForms @ constantForms @ memoryForms @ controlForms

        let! decoded = disassemble (List.map fst forms)
        Assert.Equal(forms.Length, decoded.Length)

        for (_, expected), actual in List.zip forms decoded do
            Assert.Equal(expected, actual)
    }

[<Fact>]
let ``memory operands always use a 32-bit displacement`` () =
    // Opcode, one mode byte and four displacement bytes, after any Rex prefix.
    Assert.Equal(6, (Encoder.encode (Load(Bits32, Rax, Rdi, 0))).Bytes.Length)
    Assert.Equal(7, (Encoder.encode (Load(Bits64, Rax, Rdi, 0))).Bytes.Length)
