/// SHA-256 in Pulse, proved equal to `Leana.Spec.SHA256`. Working memory is 128 scratch words.
module Leana.SHA256.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Spec.SHA256
open Leana.Layout
open Leana.Memory.Pulse
open FStar.UInt32 { (+), (-), ( * ), (/), (<), (<=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

[@@CMacro] let rounds_per_block : U32.t = 64ul
[@@CMacro] let schedule_base : U32.t = 0ul
[@@CMacro] let constants_base : U32.t = 64ul
/// Messages up to this many bytes have a bit length that fits one word.
[@@CMacro] let max_message_bytes : U32.t = 0x1FFFFFFFul

let message (s: bytes) (off len: U32.t) : GTot bytes =
  if U32.v off + U32.v len <= Seq.length s
  then Seq.slice s (U32.v off) (U32.v off + U32.v len)
  else Seq.empty

let in_range (s: bytes) (off len: U32.t) : prop =
  U32.v off + U32.v len <= Seq.length s /\ Seq.length s < pow2 32 /\
  U32.v len <= U32.v max_message_bytes

let blocks (len: U32.t{U32.v len <= U32.v max_message_bytes}) : U32.t = (len + 8ul) / 64ul + 1ul

fn read_padded_byte (input: A.array U8.t) (off len p: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (in_range s off len)
  returns r: U8.t
  ensures pure (r == padded_byte (message s off len) (U32.v p))
{
  if (p < len) {
    read_byte input (off + p)
  } else if (p = len) {
    0x80uy
  } else {
    0uy
  }
}

fn read_padded_word (input: A.array U8.t) (off len i: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (in_range s off len /\ U32.v i < 16 * block_count (U32.v len))
  returns r: U32.t
  ensures pure (in_range s off len /\ U32.v i < 16 * block_count (U32.v len) /\
                r == padded_word (message s off len) (U32.v i))
{
  let last = 16ul * blocks len - 1ul;
  if (i = last - 1ul) {
    0ul
  } else if (i = last) {
    8ul * len
  } else {
    let p = 4ul * i;
    let b0 = read_padded_byte input off len p;
    let b1 = read_padded_byte input off len (p + 1ul);
    let b2 = read_padded_byte input off len (p + 2ul);
    let b3 = read_padded_byte input off len (p + 3ul);
    be32 b0 b1 b2 b3
  }
}

let constants_upto (k: Seq.seq U32.t) (n: nat) : prop =
  Seq.length k == 64 /\ n <= 64 /\
  (forall (t: nat). t < n ==> Seq.index k t == round_constant (U32.uint_to_t t))

fn load_constants (scratch: A.array U32.t) (#k0: erased (Seq.seq U32.t))
  requires region scratch constants_base rounds_per_block k0
  ensures exists* k. region scratch constants_base rounds_per_block k ** pure (constants_upto k 64)
{
  region_length scratch constants_base rounds_per_block;
  let mut t = 0ul;
  while (!t < rounds_per_block)
    invariant exists* vt k. t |-> vt ** region scratch constants_base rounds_per_block k **
      pure (constants_upto k (U32.v vt))
    decreases (64 - U32.v !t)
  {
    let vt = !t;
    write_region scratch constants_base vt (round_constant vt);
    t := vt + 1ul;
  }
}

let schedule_upto (w: Seq.seq U32.t) (m: bytes) (j n: nat) : prop =
  Seq.length w == 64 /\ n <= 64 /\ j < block_count (Seq.length m) /\
  (forall (t: nat). t < n ==> Seq.index w t == schedule m j t)

fn extend_schedule (scratch: A.array U32.t) (t: U32.t) (#w0: erased (Seq.seq U32.t))
    (#m: erased bytes) (#j: erased nat)
  preserves region scratch schedule_base rounds_per_block w0
  requires pure (schedule_upto w0 m j (U32.v t) /\ 16 <= U32.v t /\ U32.v t < 64)
  returns r: U32.t
  ensures pure (schedule_upto w0 m j (U32.v t) /\ U32.v t < 64 /\ r == schedule m j (U32.v t))
{
  let w2 = read_region scratch schedule_base (t - 2ul);
  let w7 = read_region scratch schedule_base (t - 7ul);
  let w15 = read_region scratch schedule_base (t - 15ul);
  let w16 = read_region scratch schedule_base (t - 16ul);
  schedule_unfold m j (U32.v t);
  U32.add_mod (U32.add_mod (small_sigma1 w2) w7) (U32.add_mod (small_sigma0 w15) w16)
}

fn load_schedule (input: A.array U8.t) (off len: U32.t) (scratch: A.array U32.t) (j: U32.t)
    (#pm: perm) (#s: erased bytes) (#w0: erased (Seq.seq U32.t))
  preserves A.pts_to input #pm s
  requires region scratch schedule_base rounds_per_block w0
  requires pure (in_range s off len /\ U32.v j < block_count (U32.v len))
  ensures exists* w. region scratch schedule_base rounds_per_block w **
    pure (schedule_upto w (message s off len) (U32.v j) 64)
{
  region_length scratch schedule_base rounds_per_block;
  let mut t = 0ul;
  while (!t < rounds_per_block)
    invariant exists* vt w. t |-> vt ** region scratch schedule_base rounds_per_block w **
      pure (schedule_upto w (message s off len) (U32.v j) (U32.v vt))
    decreases (64 - U32.v !t)
  {
    let vt = !t;
    if (vt < 16ul)
      ensures exists* w. A.pts_to input #pm s ** t |-> vt ** region scratch schedule_base rounds_per_block w **
        pure (schedule_upto w (message s off len) (U32.v j) (U32.v vt + 1))
    {
      schedule_unfold (message s off len) (U32.v j) (U32.v vt);
      let x = read_padded_word input off len (16ul * j + vt);
      write_region scratch schedule_base vt x;
    } else {
      let x = extend_schedule scratch vt #_ #(message s off len) #(U32.v j);
      write_region scratch schedule_base vt x;
    };
    t := vt + 1ul;
  }
}

let make_state (a b c d e f g h: U32.t) : state = { a; b; c; d; e; f; g; h }

fn compress (scratch: A.array U32.t) (s0: state) (#w #k: erased (Seq.seq U32.t))
    (#m: erased bytes) (#j: erased nat)
  preserves region scratch schedule_base rounds_per_block w
  preserves region scratch constants_base rounds_per_block k
  requires pure (schedule_upto w m j 64 /\ constants_upto k 64)
  returns r: state
  ensures pure (schedule_upto w m j 64 /\ r == add_state s0 (rounds s0 m j 64))
{
  let mut a = s0.a; let mut b = s0.b; let mut c = s0.c; let mut d = s0.d;
  let mut e = s0.e; let mut f = s0.f; let mut g = s0.g; let mut h = s0.h;
  let mut t = 0ul;
  rounds_unfold s0 m j 0;
  while (!t < rounds_per_block)
    invariant exists* vt va vb vc vd ve vf vg vh.
      t |-> vt ** a |-> va ** b |-> vb ** c |-> vc ** d |-> vd **
      e |-> ve ** f |-> vf ** g |-> vg ** h |-> vh **
      pure (U32.v vt <= 64 /\ schedule_upto w m j 64 /\
            make_state va vb vc vd ve vf vg vh
              == rounds s0 m j (U32.v vt))
    decreases (64 - U32.v !t)
  {
    let vt = !t;
    let wt = read_region scratch schedule_base vt;
    let kt = read_region scratch constants_base vt;
    rounds_unfold s0 m j (U32.v vt + 1);
    let t1 = temp1 !e !f !g !h kt wt;
    let t2 = temp2 !a !b !c;
    h := !g; g := !f; f := !e;
    e := U32.add_mod !d t1;
    d := !c; c := !b; b := !a;
    a := U32.add_mod t1 t2;
    t := vt + 1ul;
  };
  add_state s0 (make_state !a !b !c !d !e !f !g !h)
}

/// SHA-256 of the `len` bytes of `input` that start at `off`.
fn digest (input: A.array U8.t) (off len: U32.t) (scratch: A.array U32.t)
    (#pm: perm) (#s: erased bytes) (#t0: erased (Seq.seq U32.t))
  preserves A.pts_to input #pm s
  requires region scratch 0ul sha256_words t0
  requires pure (in_range s off len)
  returns r: state
  ensures exists* t. region scratch 0ul sha256_words t
  ensures pure (r == sha256 (message s off len))
{
  region_split scratch 0ul rounds_per_block sha256_words;
  with s1. assert (region scratch 0ul rounds_per_block s1);
  with b l s2. assert (region scratch 0ul rounds_per_block s1 ** region scratch b l s2);
  rewrite (region scratch 0ul rounds_per_block s1) as (region scratch schedule_base rounds_per_block s1);
  rewrite (region scratch b l s2) as (region scratch constants_base rounds_per_block s2);
  load_constants scratch;
  let n = blocks len;
  let mut j = 0ul;
  let mut acc = initial_state;
  hash_blocks_unfold (message s off len) 0;
  while (!j < n)
    invariant exists* vj vs w. j |-> vj ** acc |-> vs **
      region scratch schedule_base rounds_per_block w **
      pure (U32.v vj <= U32.v n /\ vs == hash_blocks (message s off len) (U32.v vj))
    decreases (U32.v n - U32.v !j)
  {
    let vj = !j;
    load_schedule input off len scratch vj;
    let vs = !acc;
    let r = compress scratch vs #_ #_ #(message s off len) #(U32.v vj);
    hash_blocks_unfold (message s off len) (U32.v vj + 1);
    acc := r;
    j := vj + 1ul;
  };
  with w. assert (region scratch schedule_base rounds_per_block w);
  rewrite (region scratch schedule_base rounds_per_block w) as (region scratch 0ul rounds_per_block w);
  with k. assert (region scratch constants_base rounds_per_block k);
  rewrite (region scratch constants_base rounds_per_block k)
    as (region scratch (U32.add 0ul rounds_per_block) (U32.sub sha256_words rounds_per_block) k);
  region_join scratch 0ul rounds_per_block sha256_words;
  !acc
}
