/// SHA-256 as defined by FIPS 180-4, over a sequence of bytes.
module Leana.Spec.SHA256

module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Cast = FStar.Int.Cast
module Seq = FStar.Seq

type bytes = Seq.seq U8.t

/// Big-endian 32-bit word.
[@@"opaque_to_smt"]
let be32 (b0 b1 b2 b3: U8.t) : U32.t =
  let open FStar.UInt32 in
  Cast.uint8_to_uint32 b0 * 16777216ul + Cast.uint8_to_uint32 b1 * 65536ul +
  Cast.uint8_to_uint32 b2 * 256ul + Cast.uint8_to_uint32 b3

(* Section 4.1.2: logical functions. *)
let rotr (x: U32.t) (n: U32.t{0 < U32.v n /\ U32.v n < 32}) : U32.t =
  U32.logor (U32.shift_right x n) (U32.shift_left x (U32.sub 32ul n))
let ch (x y z: U32.t) : U32.t = U32.logxor (U32.logand x y) (U32.logand (U32.lognot x) z)
let maj (x y z: U32.t) : U32.t =
  U32.logxor (U32.logand x y) (U32.logxor (U32.logand x z) (U32.logand y z))
let big_sigma0 (x: U32.t) : U32.t = U32.logxor (rotr x 2ul) (U32.logxor (rotr x 13ul) (rotr x 22ul))
let big_sigma1 (x: U32.t) : U32.t = U32.logxor (rotr x 6ul) (U32.logxor (rotr x 11ul) (rotr x 25ul))
[@@"opaque_to_smt"]
let small_sigma0 (x: U32.t) : U32.t =
  U32.logxor (rotr x 7ul) (U32.logxor (rotr x 18ul) (U32.shift_right x 3ul))
[@@"opaque_to_smt"]
let small_sigma1 (x: U32.t) : U32.t =
  U32.logxor (rotr x 17ul) (U32.logxor (rotr x 19ul) (U32.shift_right x 10ul))

/// The `j`-th of eight values.
let select8 (j x0 x1 x2 x3 x4 x5 x6 x7: U32.t) : U32.t =
  if j = 0ul then x0 else if j = 1ul then x1 else if j = 2ul then x2 else if j = 3ul then x3
  else if j = 4ul then x4 else if j = 5ul then x5 else if j = 6ul then x6 else x7

(* Section 4.2.2: the sixty-four round constants, eight per row. *)
[@@"opaque_to_smt"]
let round_constant (t: U32.t) : U32.t =
  let row = U32.div t 8ul in
  let j = U32.rem t 8ul in
  if row = 0ul then select8 j 0x428a2f98ul 0x71374491ul 0xb5c0fbcful 0xe9b5dba5ul
                              0x3956c25bul 0x59f111f1ul 0x923f82a4ul 0xab1c5ed5ul
  else if row = 1ul then select8 j 0xd807aa98ul 0x12835b01ul 0x243185beul 0x550c7dc3ul
                                   0x72be5d74ul 0x80deb1feul 0x9bdc06a7ul 0xc19bf174ul
  else if row = 2ul then select8 j 0xe49b69c1ul 0xefbe4786ul 0x0fc19dc6ul 0x240ca1ccul
                                   0x2de92c6ful 0x4a7484aaul 0x5cb0a9dcul 0x76f988daul
  else if row = 3ul then select8 j 0x983e5152ul 0xa831c66dul 0xb00327c8ul 0xbf597fc7ul
                                   0xc6e00bf3ul 0xd5a79147ul 0x06ca6351ul 0x14292967ul
  else if row = 4ul then select8 j 0x27b70a85ul 0x2e1b2138ul 0x4d2c6dfcul 0x53380d13ul
                                   0x650a7354ul 0x766a0abbul 0x81c2c92eul 0x92722c85ul
  else if row = 5ul then select8 j 0xa2bfe8a1ul 0xa81a664bul 0xc24b8b70ul 0xc76c51a3ul
                                   0xd192e819ul 0xd6990624ul 0xf40e3585ul 0x106aa070ul
  else if row = 6ul then select8 j 0x19a4c116ul 0x1e376c08ul 0x2748774cul 0x34b0bcb5ul
                                   0x391c0cb3ul 0x4ed8aa4aul 0x5b9cca4ful 0x682e6ff3ul
  else select8 j 0x748f82eeul 0x78a5636ful 0x84c87814ul 0x8cc70208ul
                 0x90befffaul 0xa4506cebul 0xbef9a3f7ul 0xc67178f2ul

type state = {
  a: U32.t; b: U32.t; c: U32.t; d: U32.t;
  e: U32.t; f: U32.t; g: U32.t; h: U32.t;
}

(* Section 5.3.3: initial hash value. *)
inline_for_extraction
let initial_state : state = {
  a = 0x6a09e667ul; b = 0xbb67ae85ul; c = 0x3c6ef372ul; d = 0xa54ff53aul;
  e = 0x510e527ful; f = 0x9b05688cul; g = 0x1f83d9abul; h = 0x5be0cd19ul;
}

(* Section 5.1.1: padding. The padded message is addressed by 32-bit word. *)
let block_count (n: nat) : pos = (n + 8) / 64 + 1

let padded_byte (m: bytes) (i: nat) : U8.t =
  if i < Seq.length m then Seq.index m i
  else if i = Seq.length m then 0x80uy
  else 0uy

let padded_word (m: bytes) (i: nat{i < 16 * block_count (Seq.length m)}) : U32.t =
  let last = 16 * block_count (Seq.length m) - 1 in
  let bit_length = 8 * Seq.length m in
  if i = last - 1 then U32.uint_to_t (bit_length / 0x100000000 % 0x100000000)
  else if i = last then U32.uint_to_t (bit_length % 0x100000000)
  else be32 (padded_byte m (4 * i)) (padded_byte m (4 * i + 1))
            (padded_byte m (4 * i + 2)) (padded_byte m (4 * i + 3))

(* Section 6.2.2: the message schedule of block `j`, one round, and the block step. *)
let rec schedule (m: bytes) (j: nat{j < block_count (Seq.length m)}) (t: nat{t < 64})
  : Tot U32.t (decreases t) =
  if t < 16 then padded_word m (16 * j + t)
  else U32.add_mod
         (U32.add_mod (small_sigma1 (schedule m j (t - 2))) (schedule m j (t - 7)))
         (U32.add_mod (small_sigma0 (schedule m j (t - 15))) (schedule m j (t - 16)))

[@@"opaque_to_smt"]
let temp1 (e f g h k w: U32.t) : U32.t =
  U32.add_mod (U32.add_mod (U32.add_mod h (big_sigma1 e)) (U32.add_mod (ch e f g) k)) w

[@@"opaque_to_smt"]
let temp2 (a b c: U32.t) : U32.t = U32.add_mod (big_sigma0 a) (maj a b c)

let round (s: state) (k w: U32.t) : state =
  let t1 = temp1 s.e s.f s.g s.h k w in
  { a = U32.add_mod t1 (temp2 s.a s.b s.c); b = s.a; c = s.b; d = s.c;
    e = U32.add_mod s.d t1; f = s.e; g = s.f; h = s.g }

let rec rounds (s: state) (m: bytes) (j: nat{j < block_count (Seq.length m)}) (t: nat{t <= 64})
  : Tot state (decreases t) =
  if t = 0 then s
  else round (rounds s m j (t - 1)) (round_constant (U32.uint_to_t (t - 1))) (schedule m j (t - 1))

let add_state (s t: state) : state = {
  a = U32.add_mod s.a t.a; b = U32.add_mod s.b t.b;
  c = U32.add_mod s.c t.c; d = U32.add_mod s.d t.d;
  e = U32.add_mod s.e t.e; f = U32.add_mod s.f t.f;
  g = U32.add_mod s.g t.g; h = U32.add_mod s.h t.h;
}

let rec hash_blocks (m: bytes) (n: nat{n <= block_count (Seq.length m)}) : Tot state (decreases n) =
  if n = 0 then initial_state
  else let s = hash_blocks m (n - 1) in add_state s (rounds s m (n - 1) 64)

/// The digest, as the eight big-endian words H0..H7.
let sha256 (m: bytes) : state = hash_blocks m (block_count (Seq.length m))

let same_digest (s t: state) : bool =
  s.a = t.a && s.b = t.b && s.c = t.c && s.d = t.d &&
  s.e = t.e && s.f = t.f && s.g = t.g && s.h = t.h

(* One-step unfoldings, so that proofs need no recursion fuel. *)
let schedule_unfold (m: bytes) (j: nat{j < block_count (Seq.length m)}) (t: nat{t < 64})
  : Lemma (schedule m j t ==
           (if t < 16 then padded_word m (16 * j + t)
            else U32.add_mod
              (U32.add_mod (small_sigma1 (schedule m j (t - 2))) (schedule m j (t - 7)))
              (U32.add_mod (small_sigma0 (schedule m j (t - 15))) (schedule m j (t - 16)))))
  = norm_spec [delta_once [`%schedule]; zeta] (schedule m j t)

let rounds_unfold (s: state) (m: bytes) (j: nat{j < block_count (Seq.length m)}) (t: nat{t <= 64})
  : Lemma (rounds s m j t ==
           (if t = 0 then s
            else round (rounds s m j (t - 1)) (round_constant (U32.uint_to_t (t - 1)))
                       (schedule m j (t - 1))))
  = norm_spec [delta_once [`%rounds]; zeta] (rounds s m j t)

let hash_blocks_unfold (m: bytes) (n: nat{n <= block_count (Seq.length m)})
  : Lemma (hash_blocks m n ==
           (if n = 0 then initial_state
            else (let s = hash_blocks m (n - 1) in add_state s (rounds s m (n - 1) 64))))
  = norm_spec [delta_once [`%hash_blocks]; zeta] (hash_blocks m n)
