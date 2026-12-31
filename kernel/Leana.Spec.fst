/// The kernel's verdict on a `.kcert` buffer, Stages 1-4 (docs/.kcert.md section 8).
///
/// This is the statement that the Pulse kernel is proved to implement. It does not cover
/// typechecking (Stage 5) or sBPF (Stage 6).
module Leana.Spec

open Leana.Types
open Leana.Spec.Wire
module U32 = FStar.UInt32
module Seq = FStar.Seq
module Aux = Leana.Spec.Aux
module Arena = Leana.Spec.Arena
module Stage4 = Leana.Spec.Stage4

let arena_section (b: bytes{sized b}) : GTot words =
  section b (U32.v header_words) (4 * U32.v (parse_header b).node_count)
let aux_section (b: bytes{sized b}) : GTot words =
  section b (aux_offset (parse_header b)) (U32.v (parse_header b).aux_words)
let lrat_section (b: bytes{sized b}) : GTot (s: words{Seq.length s <= U32.v max_lrat_words}) =
  section b (lrat_offset (parse_header b)) (U32.v (parse_header b).lrat_words)

/// Stages 2-4, for a buffer that passed Stage 1.
let verify_payload (b: bytes{sized b}) : GTot U32.t =
  let h = parse_header b in
  let aux_result = Aux.stage2 h.flags (aux_section b) in
  if aux_result <> ok then aux_result
  else
    let arena_result = Arena.stage3 h.flags h.root h.node_count (arena_section b) (aux_section b) in
    if arena_result <> ok then arena_result
    else Stage4.stage4 h.node_count (arena_section b) (lrat_section b)

/// The verdict: the status of the first check that fails, or `ok`. It depends on the input bytes and
/// on how much scratch is supplied, and on nothing else.
let verify (b: bytes) (scratch_len: nat) : GTot U32.t =
  let framing = stage1 b scratch_len in
  if framing <> ok then framing
  else (header_status_sized b scratch_len; verify_payload b)
