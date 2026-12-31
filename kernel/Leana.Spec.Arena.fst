/// Stage 3 of `.kcert` v1.0: the Arena structural pass (docs/.kcert.md sections 3 and 8).
module Leana.Spec.Arena

open Leana.Types
open Leana.Spec.Aux
module U32 = FStar.UInt32
module Seq = FStar.Seq

(* Word 0 fields. *)
let node_tag (w0: U32.t) : U32.t = U32.rem w0 256ul
let multiplicity (w0: U32.t) : U32.t = U32.rem (U32.div w0 256ul) 8ul
let reserved_flags (w0: U32.t) : U32.t = U32.rem (U32.div w0 8192ul) 8ul
let aux16 (w0: U32.t) : U32.t = U32.div w0 65536ul

let tag_allowed (flags tag: U32.t) : bool =
  if tag = tag_lrat_discharge then has_flag flags has_lrat
  else if tag = tag_sbpf_anchor then has_flag flags has_sbpf_v3
  else U32.gte tag tag_universe && U32.lt tag tag_lrat_discharge

/// The fields that the node-tag table fixes at zero.
let fixed_fields_zero (tag w0 a b: U32.t) : bool =
  if tag = tag_universe then multiplicity w0 = 0ul && aux16 w0 = 0ul && b = 0ul
  else if tag = tag_var then aux16 w0 = 0ul && b = 0ul
  else if tag = tag_bitvec_type then a = 0ul && b = 0ul
  else if tag = tag_bitvec_literal then b = 0ul
  else if tag = tag_bitvec_op || tag = tag_linear_region || tag = tag_inductive then true
  else aux16 w0 = 0ul

let reserved_bits_ok (tag w0 a b: U32.t) : bool =
  U32.lte (multiplicity w0) max_multiplicity && reserved_flags w0 = 0ul && fixed_fields_zero tag w0 a b

let binary_children (tag: U32.t) : bool =
  (U32.gte tag tag_pi && U32.lte tag tag_let) || tag = tag_bitvec_op

let first_is_child (tag: U32.t) : bool =
  binary_children tag || U32.gte tag tag_inductive

let second_is_child (tag: U32.t) : bool =
  binary_children tag || tag = tag_linear_region

let children_below (tag i a b: U32.t) : bool =
  (not (first_is_child tag) || U32.lt a i) && (not (second_is_child tag) || U32.lt b i)

/// A 64-bit literal `hi:lo` fits its width. Widths outside 1..64 are left to Stage 5.
let literal_canonical (width lo hi: U32.t) : bool =
  width = 0ul || U32.gt width max_bitvec_width ||
  U32.v lo + U32.v hi * pow2 32 < pow2 (U32.v width)

/// Words of an IND_DESC record that starts at `p`.
let arm_count_word (p: nat) : nat = p + 2
let first_arm_word (p: nat) : nat = p + 3

/// The words `p .. e` of the pool are all term ids below `i`.
let rec arms_below (aux: words) (p e: nat) (i: U32.t) : Tot bool (decreases (if p < e then e - p else 0)) =
  if p >= e then true
  else if U32.lt (at aux p) i then arms_below aux (p + 1) e i
  else false

let literal_status (flags: U32.t) (aux: words) (width offset: U32.t) : U32.t =
  let p = U32.v offset in
  if kind_at flags aux p <> kind_bv64_lit then err_aux_bad_offset
  else if literal_canonical width (at aux (p + 1)) (at aux (p + 2)) then ok
  else err_aux_noncanonical_literal

let inductive_status (flags: U32.t) (aux: words) (i offset: U32.t) : U32.t =
  let p = U32.v offset in
  if kind_at flags aux p <> kind_ind_desc then err_aux_bad_offset
  else if arms_below aux (first_arm_word p) (first_arm_word p + U32.v (at aux (arm_count_word p))) i then ok
  else err_arena_acyclicity_violation

let anchor_status (flags: U32.t) (aux: words) (offset: U32.t) : U32.t =
  if kind_at flags aux (U32.v offset) <> kind_sbpf_lower_map then err_aux_bad_offset else ok

let aux_status (flags: U32.t) (aux: words) (i w0 a b: U32.t) : U32.t =
  let tag = node_tag w0 in
  if tag = tag_bitvec_literal then literal_status flags aux (aux16 w0) a
  else if tag = tag_inductive then inductive_status flags aux i b
  else if tag = tag_sbpf_anchor then anchor_status flags aux b
  else ok

/// The checks of a node's own four words, in the order of section 8.
let own_status (flags i w0 a b hash: U32.t) : U32.t =
  let tag = node_tag w0 in
  if not (tag_allowed flags tag) then err_arena_unknown_tag
  else if not (reserved_bits_ok tag w0 a b) then err_arena_reserved_node_bits
  else if not (children_below tag i a b) then err_arena_acyclicity_violation
  else if hash <> Leana.FNV1a.hash_node w0 a b then err_arena_hash32_mismatch
  else ok

/// All checks of one node: its own words first, then what it points to in the auxiliary pool.
let node_status (flags: U32.t) (aux: words) (i w0 a b hash: U32.t) : U32.t =
  let own = own_status flags i w0 a b hash in
  if own <> ok then own else aux_status flags aux i w0 a b

let node_word (arena: words) (i j: nat) : U32.t = at arena (4 * i + j)

let rec check_nodes (flags: U32.t) (arena aux: words) (n: U32.t) (i: nat)
  : Tot U32.t (decreases (if i < U32.v n then U32.v n - i else 0)) =
  if i >= U32.v n then ok
  else
    let status = node_status flags aux (U32.uint_to_t i) (node_word arena i 0) (node_word arena i 1)
                             (node_word arena i 2) (node_word arena i 3) in
    if status <> ok then status else check_nodes flags arena aux n (i + 1)

let stage3 (flags root node_count: U32.t) (arena aux: words) : U32.t =
  if node_count = 0ul || U32.gte root node_count then err_arena_empty_or_bad_root
  else check_nodes flags arena aux node_count 0

/// Last check of Stage 4: every LRAT Discharge node from `i` on names one of the `count` obligations.
let rec check_discharges (arena: words) (n count: U32.t) (i: nat)
  : Tot U32.t (decreases (if i < U32.v n then U32.v n - i else 0)) =
  if i >= U32.v n then ok
  else if node_tag (node_word arena i 0) = tag_lrat_discharge && U32.gte (node_word arena i 2) count
  then err_lrat_bad_obligation_id
  else check_discharges arena n count (i + 1)

let arms_below_unfold (aux: words) (p e: nat) (i: U32.t)
  : Lemma (arms_below aux p e i ==
           (if p >= e then true
            else if U32.lt (at aux p) i then arms_below aux (p + 1) e i
            else false))
  = norm_spec [delta_once [`%arms_below]; zeta] (arms_below aux p e i)

let check_nodes_unfold (flags: U32.t) (arena aux: words) (n: U32.t) (i: nat)
  : Lemma (check_nodes flags arena aux n i ==
           (if i >= U32.v n then ok
            else
              let status = node_status flags aux (U32.uint_to_t i) (node_word arena i 0)
                             (node_word arena i 1) (node_word arena i 2) (node_word arena i 3) in
              if status <> ok then status else check_nodes flags arena aux n (i + 1)))
  = norm_spec [delta_once [`%check_nodes]; zeta] (check_nodes flags arena aux n i)

let check_discharges_unfold (arena: words) (n count: U32.t) (i: nat)
  : Lemma (check_discharges arena n count i ==
           (if i >= U32.v n then ok
            else if node_tag (node_word arena i 0) = tag_lrat_discharge &&
                    U32.gte (node_word arena i 2) count
            then err_lrat_bad_obligation_id
            else check_discharges arena n count (i + 1)))
  = norm_spec [delta_once [`%check_discharges]; zeta] (check_discharges arena n count i)
