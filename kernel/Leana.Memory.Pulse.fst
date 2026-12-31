/// Bounds-checked access to the read-only input bytes and to regions of the scratch buffer.
module Leana.Memory.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Spec.Wire
module A = Pulse.Lib.Array
module R = Pulse.Lib.Array.PtsToRange
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module SZ = FStar.SizeT
module Seq = FStar.Seq

/// `region a base len s`: words `base .. base + len` of `a` are owned and hold `s`.
let region (a: A.array U32.t) (base len: U32.t) (s: Seq.seq U32.t) : slprop =
  R.pts_to_range a (U32.v base) (U32.v base + U32.v len) s

inline_for_extraction
fn read_byte (b: A.array U8.t) (i: U32.t) (#p: perm) (#s: erased bytes)
  preserves A.pts_to b #p s
  requires pure (U32.v i < Seq.length s)
  returns r: U8.t
  ensures pure (U32.v i < Seq.length s /\ r == Seq.index s (U32.v i))
{
  A.pts_to_len b;
  b.(SZ.uint32_to_sizet i)
}

/// Reads the little-endian word at word index `base + i`.
fn read_word (b: A.array U8.t) (base i: U32.t) (#p: perm) (#s: erased bytes)
  preserves A.pts_to b #p s
  requires pure (4 * (U32.v base + U32.v i) + 4 <= Seq.length s /\ 4 * (U32.v base + U32.v i) + 4 < pow2 32)
  returns r: U32.t
  ensures pure (4 * (U32.v base + U32.v i) + 4 <= Seq.length s /\
                r == word s (U32.v base + U32.v i))
{
  let o = U32.mul 4ul (U32.add base i);
  let b0 = read_byte b o;
  let b1 = read_byte b (U32.add o 1ul);
  let b2 = read_byte b (U32.add o 2ul);
  let b3 = read_byte b (U32.add o 3ul);
  le32 b0 b1 b2 b3
}

inline_for_extraction
fn read_region (a: A.array U32.t) (base i: U32.t) (#len: erased U32.t) (#s: erased words)
  preserves region a base len s
  requires pure (U32.v i < U32.v len /\ U32.v base + U32.v len < pow2 32)
  returns r: U32.t
  ensures pure (Seq.length s == U32.v len /\ U32.v i < Seq.length s /\ r == Seq.index s (U32.v i))
{
  unfold (region a base len s);
  R.pts_to_range_prop a;
  let r = R.pts_to_range_index a (SZ.uint32_to_sizet (U32.add base i));
  fold (region a base len s);
  r
}

inline_for_extraction
fn write_region (a: A.array U32.t) (base i v: U32.t) (#len: erased U32.t) (#s: erased words)
  requires region a base len s
  requires pure (U32.v i < U32.v len /\ U32.v base + U32.v len < pow2 32)
  ensures exists* s'. region a base len s' **
    pure (Seq.length s == U32.v len /\ U32.v i < Seq.length s /\ s' == Seq.upd s (U32.v i) v)
{
  unfold (region a base len s);
  R.pts_to_range_prop a;
  R.pts_to_range_upd a (SZ.uint32_to_sizet (U32.add base i)) v;
  with s'. assert (R.pts_to_range a (U32.v base) (U32.v base + U32.v len) s');
  fold (region a base len s');
}

ghost
fn region_length (a: A.array U32.t) (base len: U32.t) (#s: erased words)
  preserves region a base len s
  ensures pure (Seq.length s == U32.v len)
{
  unfold (region a base len s);
  R.pts_to_range_prop a;
  fold (region a base len s);
}

/// Splits a region at word `n`.
ghost
fn region_split (a: A.array U32.t) (base n len: U32.t) (#s: erased words)
  requires region a base len s
  requires pure (U32.v n <= U32.v len /\ U32.v base + U32.v len < pow2 32)
  returns _: squash (U32.v n <= U32.v len /\ U32.v base + U32.v len < pow2 32)
  ensures exists* s1 s2.
    region a base n s1 ** region a (U32.add base n) (U32.sub len n) s2
{
  unfold (region a base len s);
  R.pts_to_range_split a (U32.v base) (U32.v base + U32.v n) (U32.v base + U32.v len);
  with s1. assert (R.pts_to_range a (U32.v base) (U32.v base + U32.v n) s1);
  with s2. assert (R.pts_to_range a (U32.v base + U32.v n) (U32.v base + U32.v len) s2);
  rewrite (R.pts_to_range a (U32.v base + U32.v n) (U32.v base + U32.v len) s2)
    as (R.pts_to_range a (U32.v (U32.add base n))
          (U32.v (U32.add base n) + U32.v (U32.sub len n)) s2);
  fold (region a base n s1);
  fold (region a (U32.add base n) (U32.sub len n) s2);
}

/// Inverse of `region_split`.
ghost
fn region_join (a: A.array U32.t) (base n: U32.t)
    (len: U32.t{U32.v n <= U32.v len /\ U32.v base + U32.v len < pow2 32}) (#s1 #s2: erased words)
  requires region a base n s1
  requires region a (U32.add base n) (U32.sub len n) s2
  ensures exists* s. region a base len s
{
  unfold (region a base n s1);
  unfold (region a (U32.add base n) (U32.sub len n) s2);
  rewrite (R.pts_to_range a (U32.v (U32.add base n)) (U32.v (U32.add base n) + U32.v (U32.sub len n)) s2)
    as (R.pts_to_range a (U32.v base + U32.v n) (U32.v base + U32.v len) s2);
  R.pts_to_range_join a (U32.v base) (U32.v base + U32.v n) (U32.v base + U32.v len);
  fold (region a base len (Seq.append s1 s2));
}

/// Everything in `a` after its first `n` words.
let beyond (a: A.array U32.t) (n: U32.t) : slprop =
  exists* s. R.pts_to_range a (U32.v n) (A.length a) s

/// Narrows a whole scratch buffer to its first `n` words.
ghost
fn open_prefix (a: A.array U32.t) (n: U32.t) (#s: erased words)
  requires A.pts_to a s
  requires pure (U32.v n <= Seq.length s)
  ensures beyond a n
  ensures exists* s1. region a 0ul n s1
{
  A.pts_to_len a;
  R.pts_to_range_intro a 1.0R s;
  R.pts_to_range_split a 0 (U32.v n) (A.length a);
  with s1. assert (R.pts_to_range a 0 (U32.v n) s1);
  fold (beyond a n);
  fold (region a 0ul n s1);
}

/// Inverse of `open_prefix`. The length is unchanged; the contents may differ.
ghost
fn close_prefix (a: A.array U32.t) (n: U32.t) (#s1: erased words)
  requires region a 0ul n s1
  requires beyond a n
  ensures exists* s. A.pts_to a s ** pure (Seq.length s == A.length a)
{
  unfold (region a 0ul n s1);
  unfold (beyond a n);
  R.pts_to_range_join a 0 (U32.v n) (A.length a);
  R.pts_to_range_elim a 1.0R _;
  A.pts_to_len a;
}

/// The words of a payload section, for use where its bounds are a separate fact.
let view (s: bytes) (base len: U32.t) : GTot words =
  if 4 * (U32.v base + U32.v len) <= Seq.length s then section s (U32.v base) (U32.v len) else Seq.empty

/// A section that lies inside an input whose byte offsets all fit 32 bits.
let in_bounds (s: bytes) (base len: U32.t) : prop =
  4 * (U32.v base + U32.v len) <= Seq.length s /\ Seq.length s < pow2 32

/// Reads word `i` of a section.
inline_for_extraction
fn read_view (b: A.array U8.t) (base i: U32.t) (#len: erased U32.t) (#p: perm) (#s: erased bytes)
  preserves A.pts_to b #p s
  requires pure (in_bounds s base len /\ U32.v i < U32.v len)
  returns r: U32.t
  ensures pure (Seq.length (view s base len) == U32.v len /\ U32.v i < U32.v len /\
                r == Seq.index (view s base len) (U32.v i))
{
  read_word b base i
}
