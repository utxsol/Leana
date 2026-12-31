/// Stage 3 in Pulse: one ascending pass over the Arena, plus the Stage 4 check of LRAT Discharge nodes.
module Leana.Arena.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Spec.Wire { bytes }
open Leana.Spec.Aux
open Leana.Spec.Arena
open Leana.Layout
open Leana.Memory.Pulse
open Leana.Aux.Pulse
open FStar.UInt32 { (+), (-), ( * ), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// `x` has no bit set at or above position `width`.
let fits_width (x width: U32.t) : bool =
  width >= 32ul || U32.shift_right x width = 0ul

let fits_width_correct (x width: U32.t)
  : Lemma (requires U32.v width <= 32)
          (ensures fits_width x width == (U32.v x < pow2 (U32.v width)))
  = if U32.v width < 32 then begin
      FStar.UInt.shift_right_value_lemma (U32.v x) (U32.v width);
      if U32.v x < pow2 (U32.v width) then FStar.Math.Lemmas.small_div (U32.v x) (pow2 (U32.v width))
      else FStar.Math.Lemmas.lemma_div_le (pow2 (U32.v width)) (U32.v x) (pow2 (U32.v width))
    end

/// Machine-word form of `literal_canonical`.
let literal_fits (width lo hi: U32.t) : bool =
  if width = 0ul || width > max_bitvec_width then true
  else if width <= 32ul then hi = 0ul && fits_width lo width
  else fits_width hi (width - 32ul)

let literal_fits_correct (width lo hi: U32.t)
  : Lemma (literal_fits width lo hi == literal_canonical width lo hi)
  = let w = U32.v width in
    if w = 0 || w > 64 then ()
    else if w <= 32 then begin
      fits_width_correct lo width;
      FStar.Math.Lemmas.pow2_le_compat 32 w
    end else begin
      fits_width_correct hi (width - 32ul);
      FStar.Math.Lemmas.pow2_plus (w - 32) 32
    end

/// Kind of the record that starts at pool word `offset`, or `kind_none`.
fn lookup_kind (scratch: A.array U32.t) (len offset: U32.t) (#flags: erased U32.t)
    (#aux #kinds: erased words)
  preserves region scratch kinds_base len kinds
  requires pure (Seq.length aux == U32.v len /\ classified flags aux kinds (U32.v len))
  returns r: U32.t
  ensures pure (r == kind_at flags aux (U32.v offset))
{
  if (offset < len) {
    read_region scratch kinds_base offset
  } else {
    kind_none
  }
}

fn check_arms (input: A.array U8.t) (base len first count i: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (in_bounds s base len /\ U32.v first + U32.v count <= U32.v len)
  returns r: bool
  ensures pure (r == arms_below (view s base len) (U32.v first) (U32.v first + U32.v count) i)
{
  let e = first + count;
  let mut p = first;
  while (!p < e)
    invariant exists* vp. p |-> vp **
      pure (U32.v vp <= U32.v e /\
            arms_below (view s base len) (U32.v vp) (U32.v e) i ==
            arms_below (view s base len) (U32.v first) (U32.v e) i)
    decreases (U32.v e - U32.v !p)
  {
    let vp = !p;
    arms_below_unfold (view s base len) (U32.v vp) (U32.v e) i;
    let arm = read_view input base vp #len;
    if (arm >= i) {
      return false;
    };
    p := vp + 1ul;
  };
  arms_below_unfold (view s base len) (U32.v e) (U32.v e) i;
  true
}

/// The checks of a node that points into the auxiliary pool.
fn check_reference (input: A.array U8.t) (base len flags: U32.t) (scratch: A.array U32.t)
    (i w0 a b: U32.t) (#pm: perm) (#s: erased bytes) (#kinds: erased words)
  preserves A.pts_to input #pm s
  preserves region scratch kinds_base len kinds
  requires pure (in_bounds s base len /\ U32.v len <= U32.v max_aux_pool_words /\
                 classified flags (view s base len) kinds (U32.v len))
  returns r: U32.t
  ensures pure (r == aux_status flags (view s base len) i w0 a b)
{
  let tag = node_tag w0;
  if (tag = tag_bitvec_literal) {
    let kind = lookup_kind scratch len a #flags #(view s base len);
    if (kind <> kind_bv64_lit) {
      err_aux_bad_offset
    } else {
      let lo = read_view input base (a + 1ul) #len;
      let hi = read_view input base (a + 2ul) #len;
      literal_fits_correct (aux16 w0) lo hi;
      if (literal_fits (aux16 w0) lo hi) { ok } else { err_aux_noncanonical_literal }
    }
  } else if (tag = tag_inductive) {
    let kind = lookup_kind scratch len b #flags #(view s base len);
    if (kind <> kind_ind_desc) {
      err_aux_bad_offset
    } else {
      let count = read_view input base (b + 2ul) #len;
      let below = check_arms input base len (b + 3ul) count i;
      if (below) { ok } else { err_arena_acyclicity_violation }
    }
  } else if (tag = tag_sbpf_anchor) {
    let kind = lookup_kind scratch len b #flags #(view s base len);
    if (kind <> kind_sbpf_lower_map) { err_aux_bad_offset } else { ok }
  } else {
    ok
  }
}

/// The checks of a node's own four words.
let own_status (flags i w0 a b hash: U32.t) : U32.t =
  let tag = node_tag w0 in
  if not (tag_allowed flags tag) then err_arena_unknown_tag
  else if not (reserved_bits_ok tag w0 a b) then err_arena_reserved_node_bits
  else if not (children_below tag i a b) then err_arena_acyclicity_violation
  else if hash <> Leana.FNV1a.hash_node w0 a b then err_arena_hash32_mismatch
  else ok

/// Where the Arena and the auxiliary pool lie in the input.
let arena_context (s: bytes) (arena_base n base len: U32.t) : prop =
  U32.v n <= U32.v max_node_count /\ U32.v len <= U32.v max_aux_pool_words /\
  in_bounds s arena_base (4ul * n) /\ in_bounds s base len

fn check_node (input: A.array U8.t) (arena_base n base len flags: U32.t) (scratch: A.array U32.t)
    (i: U32.t) (#pm: perm) (#s: erased bytes) (#kinds: erased words)
  preserves A.pts_to input #pm s
  preserves region scratch kinds_base len kinds
  requires pure (U32.v n <= U32.v max_node_count /\ arena_context s arena_base n base len /\
                 classified flags (view s base len) kinds (U32.v len) /\ U32.v i < U32.v n)
  returns r: U32.t
  ensures pure (U32.v n <= U32.v max_node_count /\
    (let arena = view s arena_base (4ul * n) in
     r == node_status flags (view s base len) i
            (node_word arena (U32.v i) 0) (node_word arena (U32.v i) 1)
            (node_word arena (U32.v i) 2) (node_word arena (U32.v i) 3)))
{
  let o = 4ul * i;
  let w0 = read_view input arena_base o #(4ul * n);
  let a = read_view input arena_base (o + 1ul) #(4ul * n);
  let b = read_view input arena_base (o + 2ul) #(4ul * n);
  let hash = read_view input arena_base (o + 3ul) #(4ul * n);
  let own = own_status flags i w0 a b hash;
  if (own <> ok) {
    own
  } else {
    check_reference input base len flags scratch i w0 a b
  }
}

/// Stage 3.
fn check_arena (input: A.array U8.t) (arena_base n base len flags root: U32.t) (scratch: A.array U32.t)
    (#pm: perm) (#s: erased bytes) (#kinds: erased words)
  preserves A.pts_to input #pm s
  preserves region scratch kinds_base len kinds
  requires pure (U32.v n <= U32.v max_node_count /\ arena_context s arena_base n base len /\
                 classified flags (view s base len) kinds (U32.v len))
  returns r: U32.t
  ensures pure (U32.v n <= U32.v max_node_count /\
                r == stage3 flags root n (view s arena_base (4ul * n)) (view s base len))
{
  if (n = 0ul || root >= n) {
    return err_arena_empty_or_bad_root;
  };
  let mut i = 0ul;
  while (!i < n)
    invariant exists* vi. i |-> vi **
      pure (U32.v vi <= U32.v n /\
            check_nodes flags (view s arena_base (4ul * n)) (view s base len) n (U32.v vi) ==
            check_nodes flags (view s arena_base (4ul * n)) (view s base len) n 0)
    decreases (U32.v n - U32.v !i)
  {
    let vi = !i;
    check_nodes_unfold flags (view s arena_base (4ul * n)) (view s base len) n (U32.v vi);
    let status = check_node input arena_base n base len flags scratch vi;
    if (status <> ok) {
      return status;
    };
    i := vi + 1ul;
  };
  check_nodes_unfold flags (view s arena_base (4ul * n)) (view s base len) n (U32.v n);
  ok
}

/// The final check of Stage 4: LRAT Discharge nodes name existing obligations.
fn check_discharge_nodes (input: A.array U8.t) (arena_base n count: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (U32.v n <= U32.v max_node_count /\ in_bounds s arena_base (4ul * n))
  returns r: U32.t
  ensures pure (U32.v n <= U32.v max_node_count /\
                r == check_discharges (view s arena_base (4ul * n)) n count 0)
{
  let mut i = 0ul;
  while (!i < n)
    invariant exists* vi. i |-> vi **
      pure (U32.v vi <= U32.v n /\
            check_discharges (view s arena_base (4ul * n)) n count (U32.v vi) ==
            check_discharges (view s arena_base (4ul * n)) n count 0)
    decreases (U32.v n - U32.v !i)
  {
    let vi = !i;
    check_discharges_unfold (view s arena_base (4ul * n)) n count (U32.v vi);
    let w0 = read_view input arena_base (4ul * vi) #(4ul * n);
    let obligation = read_view input arena_base (4ul * vi + 2ul) #(4ul * n);
    if (node_tag w0 = tag_lrat_discharge && obligation >= count) {
      return err_lrat_bad_obligation_id;
    };
    i := vi + 1ul;
  };
  check_discharges_unfold (view s arena_base (4ul * n)) n count (U32.v n);
  ok
}
