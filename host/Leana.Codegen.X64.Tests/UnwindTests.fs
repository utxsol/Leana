/// A native stack walker must get through our frames, with callee-saved registers restored.
module Leana.Codegen.X64.Tests.UnwindTests

open System.IO
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.X64
open Leana.Codegen.X64.Tests.Scratch
open Xunit

/// Calls `probe` in the middle, with five values live across the call.
let private walked: Module =
    let sums = List.init 5 (fun i -> Binary(v (100 + i), Alu64, Add, use' 0, lit (uint64 i)))

    let folds =
        List.init 5 (fun i ->
            let before = if i = 0 then use' 1 else use' (200 + i - 1)
            Binary(v (200 + i), Alu64, Add, before, use' (100 + i)))

    let call =
        ExternCCall
            { Result = v 1
              Symbol = "probe"
              Arguments = [ use' 0 ]
              Cu = cuFrom Cu 91 }

    let target = straight [ bv64 ] (Single bv64) (sums @ [ call ] @ folds) (Return([ use' 204 ], v 91))

    { moduleOf [ { target with Name = "walked" } ] with
        Profile = NativeX64Ext
        ExternSymbols = [ "probe" ] }

/// Exits 0 only if the walk from inside `probe` finds `walked` and then `main`, and the result shows
/// that no live value was lost.
let private host: string =
    """
#include <stdint.h>
#include <unwind.h>

uint64_t walked(uint64_t);
int main(void);

struct walk { int saw_walked; int saw_main; };
static struct walk seen;

static _Unwind_Reason_Code visit(struct _Unwind_Context *context, void *argument) {
    struct walk *walk = argument;
    void *start = _Unwind_FindEnclosingFunction((void *)_Unwind_GetIP(context));
    if (start == (void *)walked) walk->saw_walked = 1;
    if (start == (void *)main && walk->saw_walked) walk->saw_main = 1;
    return _URC_NO_REASON;
}

uint64_t probe(uint64_t value) {
    _Unwind_Backtrace(visit, &seen);
    return value * 2;
}

int main(void) {
    uint64_t result = walked(100);
    if (!seen.saw_walked) return 1;
    if (!seen.saw_main) return 2;
    return result == 100 * 2 + 5 * 100 + (0 + 1 + 2 + 3 + 4) ? 0 : 3;
}
"""

[<Fact>]
let ``a native unwinder walks from a callback through our frame to main`` () =
    withDirectory (fun directory ->
        task {
            let at name = Path.Combine(directory, name)
            do! File.WriteAllBytesAsync(at "walked.o", (compiled walked).Object)
            do! File.WriteAllTextAsync(at "host.c", host)
            let! _ = tool "clang" [ "-O1"; "-o"; at "host"; at "host.c"; at "walked.o" ]
            let! _ = tool (at "host") []
            return ()
        })

[<Fact>]
let ``the unwind table decodes without errors`` () =
    withDirectory (fun directory ->
        task {
            let path = Path.Combine(directory, "walked.o")
            do! File.WriteAllBytesAsync(path, (compiled walked).Object)
            let! table = tool "llvm-dwarfdump" [ "--eh-frame"; path ]
            Assert.Contains("CFA=RBP+16", table)
            Assert.Contains("RBX=[CFA-24]", table)
            Assert.DoesNotContain("error", table)
        })
