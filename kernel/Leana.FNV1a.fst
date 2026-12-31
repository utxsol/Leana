/// 32-bit FNV-1a over the twelve little-endian bytes of three words (docs/.kcert.md section 3, Word 3).
module Leana.FNV1a

module U32 = FStar.UInt32

[@@CMacro] let offset_basis : U32.t = 0x811C9DC5ul
[@@CMacro] let prime : U32.t = 0x01000193ul

let absorb_byte (h b: U32.t) : U32.t = U32.mul_mod (U32.logxor h b) prime

/// Absorbs the four bytes of `w`, least significant first.
let absorb_word (h w: U32.t) : U32.t =
  let h = absorb_byte h (U32.rem w 256ul) in
  let h = absorb_byte h (U32.rem (U32.div w 256ul) 256ul) in
  let h = absorb_byte h (U32.rem (U32.div w 65536ul) 256ul) in
  absorb_byte h (U32.div w 16777216ul)

[@@"opaque_to_smt"]
let hash_node (w0 w1 w2: U32.t) : U32.t =
  absorb_word (absorb_word (absorb_word offset_basis w0) w1) w2
