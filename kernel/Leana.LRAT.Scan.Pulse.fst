/// Read-only scans over runs of words of the LRAT section.
module Leana.LRAT.Scan.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Spec.Wire { bytes }
open Leana.Spec.Aux { words, at }
open Leana.Spec.LRAT
open Leana.LRAT.Unfold
open Leana.Memory.Pulse
open FStar.UInt32 { (+), (-), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// The LRAT section lies at word `base` of the input and has `len` words.
let lrat_section (s: bytes) (base len: U32.t) : prop =
  in_bounds s base len /\ U32.v len <= U32.v max_lrat_words

inline_for_extraction
fn read_at (input: A.array U8.t) (base p: U32.t) (#len: erased U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (lrat_section s base len /\ U32.v p < U32.v len)
  returns r: U32.t
  ensures pure (r == at (view s base len) (U32.v p))
{
  read_view input base p #len
}

fn check_literals (input: A.array U8.t) (base max_var p e: U32.t) (#len: erased U32.t)
    (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (lrat_section s base len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len)
  returns r: bool
  ensures pure (r == literals_ok (view s base len) max_var (U32.v p) (U32.v e))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq. q |-> vq **
      pure (U32.v vq <= U32.v e /\
            literals_ok (view s base len) max_var (U32.v vq) (U32.v e) ==
            literals_ok (view s base len) max_var (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    literals_ok_unfold (view s base len) max_var (U32.v vq) (U32.v e);
    let l = read_at input base vq #len;
    if (not (literal_ok max_var l)) {
      return false;
    };
    q := vq + 1ul;
  };
  literals_ok_unfold (view s base len) max_var (U32.v e) (U32.v e);
  true
}

fn check_occurs (input: A.array U8.t) (base l p e: U32.t) (#len: erased U32.t)
    (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (lrat_section s base len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len)
  returns r: bool
  ensures pure (r == occurs (view s base len) l (U32.v p) (U32.v e))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq. q |-> vq **
      pure (U32.v vq <= U32.v e /\
            occurs (view s base len) l (U32.v vq) (U32.v e) ==
            occurs (view s base len) l (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    occurs_unfold (view s base len) l (U32.v vq) (U32.v e);
    let x = read_at input base vq #len;
    if (x = l) {
      return true;
    };
    q := vq + 1ul;
  };
  occurs_unfold (view s base len) l (U32.v e) (U32.v e);
  false
}

fn find_marker (input: A.array U8.t) (base p e: U32.t) (#len: erased U32.t)
    (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (lrat_section s base len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len)
  returns r: U32.t
  ensures pure (U32.v r == next_marker (view s base len) (U32.v p) (U32.v e) /\
                U32.v p <= U32.v r /\ U32.v r <= U32.v e)
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq. q |-> vq **
      pure (U32.v p <= U32.v vq /\ U32.v vq <= U32.v e /\
            next_marker (view s base len) (U32.v vq) (U32.v e) ==
            next_marker (view s base len) (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    next_marker_unfold (view s base len) (U32.v vq) (U32.v e);
    let hint = read_at input base vq #len;
    if (is_marker hint) {
      return vq;
    };
    q := vq + 1ul;
  };
  next_marker_unfold (view s base len) (U32.v e) (U32.v e);
  e
}

fn check_marker_names (input: A.array U8.t) (base id p e: U32.t) (#len: erased U32.t)
    (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (lrat_section s base len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len)
  returns r: bool
  ensures pure (r == marker_names (view s base len) (U32.v id) (U32.v p) (U32.v e))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq. q |-> vq **
      pure (U32.v vq <= U32.v e /\
            marker_names (view s base len) (U32.v id) (U32.v vq) (U32.v e) ==
            marker_names (view s base len) (U32.v id) (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    marker_names_unfold (view s base len) (U32.v id) (U32.v vq) (U32.v e);
    let hint = read_at input base vq #len;
    if (is_marker hint && hint_id hint = id) {
      return true;
    };
    q := vq + 1ul;
  };
  marker_names_unfold (view s base len) (U32.v id) (U32.v e) (U32.v e);
  false
}
