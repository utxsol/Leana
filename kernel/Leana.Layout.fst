/// Layout of the caller's scratch buffer. This is the only place that decides its size.
module Leana.Layout

open Leana.Types
open FStar.UInt32 { (+), ( * ), (<) }
module U32 = FStar.UInt32

(* Stage 1: SHA-256 message schedule and round constants. *)
[@@CMacro] let sha256_words : U32.t = 128ul

(* Stages 2-3: one word per auxiliary pool word, from the start of scratch. *)
[@@CMacro] let kinds_base : U32.t = 0ul

(* Stage 4: one mark per literal code `0 .. 2 * max_var_ceiling + 1`, then three clause tables
   of one word per LRAT word: ids, literal offsets and literal counts. *)
[@@CMacro] let marks_base : U32.t = 0ul
[@@CMacro] let mark_words : U32.t = 524290ul
[@@CMacro] let clause_tables : U32.t = 3ul
[@@CMacro] let ids_base : U32.t = mark_words
let offsets_base (lrat_words: U32.t{U32.v lrat_words <= U32.v max_lrat_words}) : U32.t =
  ids_base + lrat_words
let counts_base (lrat_words: U32.t{U32.v lrat_words <= U32.v max_lrat_words}) : U32.t =
  ids_base + 2ul * lrat_words

/// Upper bound of `required_scratch_words` that every host may rely on.
[@@CMacro] let max_scratch_words : U32.t = 16777216ul

let minimum (x y: U32.t) : U32.t = if x < y then x else y
let maximum (x y: U32.t) : U32.t = if x < y then y else x

let lrat_scratch_words (lrat_words: U32.t{U32.v lrat_words <= U32.v max_lrat_words}) : U32.t =
  if lrat_words = 0ul then 0ul else mark_words + clause_tables * lrat_words

/// Scratch words needed by the verifier for a header with these counts. The stages run one after
/// another and reuse the buffer, so the need is the largest single-stage need. Stages 1-4 keep nothing
/// per Arena node or per sBPF word, so those two counts do not contribute yet.
let required_words (node_count aux_words lrat_words sbpf_words: U32.t)
  : r: U32.t{U32.v r <= U32.v max_scratch_words} =
  let aux = minimum aux_words max_aux_pool_words in
  let lrat = minimum lrat_words max_lrat_words in
  maximum sha256_words (maximum aux (lrat_scratch_words lrat))
