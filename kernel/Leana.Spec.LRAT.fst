/// Stage 4 of `.kcert` v1.0: the binary LRAT checker (docs/.kcert.md sections 5 and 8).
///
/// Every function reads the LRAT section `s` through `at`, by word position.
module Leana.Spec.LRAT

open Leana.Types
open Leana.Layout
open Leana.Spec.Aux { words, at, remaining }
module U32 = FStar.UInt32
module Seq = FStar.Seq

(* ---- Literals, hints and clauses ---- *)

/// Ruling R1: a literal word is `2 * var` or `2 * var + 1` with `1 <= var <= max_var`.
let literal_ok (max_var l: U32.t) : bool = U32.gte l 2ul && U32.lte (U32.div l 2ul) max_var

let negate (l: U32.t) : U32.t = if U32.rem l 2ul = 0ul then U32.add_mod l 1ul else U32.sub_mod l 1ul

let is_marker (hint: U32.t) : bool = U32.gte hint marker_bit
let hint_id (hint: U32.t) : U32.t = if is_marker hint then U32.sub hint marker_bit else hint

/// A clause is a run of literal words `first .. first + count` of the section.
type clause = { id: nat; first: nat; count: nat; live: bool }

/// The clauses added so far, in order of increasing id. Deleted clauses stay, with `live = false`.
type database = Seq.seq clause

let last_literal (c: clause) : nat = c.first + c.count

/// Whether the words `p .. e` are all valid literals.
let rec literals_ok (s: words) (max_var: U32.t) (p e: nat)
  : Tot bool (decreases (if p < e then e - p else 0)) =
  if p >= e then true
  else if literal_ok max_var (at s p) then literals_ok s max_var (p + 1) e
  else false

/// Whether literal `l` occurs in the words `p .. e`.
let rec occurs (s: words) (l: U32.t) (p e: nat)
  : Tot bool (decreases (if p < e then e - p else 0)) =
  if p >= e then false else if at s p = l then true else occurs s l (p + 1) e

/// Position of the clause with this id, from `k` on, or the length of the database.
let rec position (d: database) (id: nat) (k: nat{k <= Seq.length d})
  : Tot (r: nat{r <= Seq.length d}) (decreases Seq.length d - k) =
  if k = Seq.length d then k
  else if (Seq.index d k).id = id then k
  else position d id (k + 1)

/// Position of the active clause with this id, or the length of the database.
let find (d: database) (id: U32.t) : r: nat{r <= Seq.length d} =
  let k = position d (U32.v id) 0 in
  if k < Seq.length d && (Seq.index d k).live then k else Seq.length d

let is_active (d: database) (id: U32.t) : bool = find d id < Seq.length d

(* ---- Unit propagation ---- *)

/// The set of literals assumed or derived to be false, indexed by literal code.
type falsified = f: Seq.seq bool{Seq.length f == U32.v mark_words}

let none_falsified : falsified = Seq.create (U32.v mark_words) false

let is_false (f: falsified) (l: U32.t) : bool =
  if U32.lt l mark_words then Seq.index f (U32.v l) else false

let falsify (f: falsified) (l: U32.t) : falsified =
  if U32.lt l mark_words then Seq.upd f (U32.v l) true else f

/// Falsifies every literal in the words `p .. e` except `kept`.
let rec falsify_all (s: words) (f: falsified) (p e: nat) (kept: U32.t)
  : Tot falsified (decreases (if p < e then e - p else 0)) =
  if p >= e then f
  else falsify_all s (if at s p = kept then f else falsify f (at s p)) (p + 1) e kept

/// Literal words 0 and 1 are never valid, so they encode the two other outcomes of `unit_of`.
[@@CMacro] let no_literal : U32.t = 0ul
[@@CMacro] let not_unit : U32.t = 1ul

/// Classifies a clause: `no_literal` if all its literals are false, its literal if exactly one
/// is not false, and `not_unit` otherwise. `u` is the literal found before `p`.
let rec unit_of (s: words) (f: falsified) (p e: nat) (u: U32.t)
  : Tot U32.t (decreases (if p < e then e - p else 0)) =
  if p >= e then u
  else if is_false f (at s p) then unit_of s f (p + 1) e u
  else if u = no_literal || u = at s p then unit_of s f (p + 1) e (at s p)
  else not_unit

(* Outcomes of propagating a run of hints. *)
[@@CMacro] let conflict : U32.t = 0ul
[@@CMacro] let hint_not_unit : U32.t = 1ul
[@@CMacro] let no_conflict : U32.t = 2ul

type propagation = { outcome: U32.t; marks: falsified }

/// Applies the RUP hints in the words `p .. e`, in order. Every hint up to the conflict must name
/// a clause that is unit or falsified; hints after the conflict are not needed and not applied.
let rec propagate (s: words) (d: database) (f: falsified) (p e: nat)
  : Tot propagation (decreases (if p < e then e - p else 0)) =
  if p >= e then { outcome = no_conflict; marks = f }
  else
    let k = find d (hint_id (at s p)) in
    if k >= Seq.length d then { outcome = hint_not_unit; marks = f }
    else
      let c = Seq.index d k in
      let u = unit_of s f c.first (last_literal c) no_literal in
      if u = no_literal then { outcome = conflict; marks = f }
      else if u = not_unit then { outcome = hint_not_unit; marks = f }
      else propagate s d (falsify f (negate u)) (p + 1) e

(* ---- RUP and RAT ---- *)

/// First RAT marker among the words `p .. e`, or `e`.
let rec next_marker (s: words) (p e: nat)
  : Tot nat (decreases (if p < e then e - p else 0)) =
  if p >= e then e else if is_marker (at s p) then p else next_marker s (p + 1) e

/// Each marker from `p` on names an active clause with the negated pivot, and the RUP hints that
/// follow the marker refute the resolvent of the added clause with that clause.
let rec resolvents_refuted (s: words) (d: database) (f: falsified) (negated: U32.t) (p e: nat)
  : Tot bool (decreases (if p < e then e - p else 0)) =
  if p >= e then true
  else
    let k = find d (hint_id (at s p)) in
    if k >= Seq.length d then false
    else
      let c = Seq.index d k in
      if not (occurs s negated c.first (last_literal c)) then false
      else
        let assumed = falsify_all s f c.first (last_literal c) negated in
        let stop = next_marker s (p + 1) e in
        if (propagate s d assumed (p + 1) stop).outcome <> conflict then false
        else if stop <= p then false
        else resolvents_refuted s d f negated stop e

/// Whether a marker for this clause id is among the words `p .. e`.
let rec marker_names (s: words) (id: nat) (p e: nat)
  : Tot bool (decreases (if p < e then e - p else 0)) =
  if p >= e then false
  else if is_marker (at s p) && U32.v (hint_id (at s p)) = id then true
  else marker_names s id (p + 1) e

/// Every active clause from position `k` on that contains the negated pivot is named by a marker.
let rec partners_named (s: words) (d: database) (negated: U32.t) (p e: nat) (k: nat{k <= Seq.length d})
  : Tot bool (decreases Seq.length d - k) =
  if k = Seq.length d then true
  else
    let c = Seq.index d k in
    if c.live && occurs s negated c.first (last_literal c) && not (marker_names s c.id p e) then false
    else partners_named s d negated p e (k + 1)

/// Checks that the clause with literals `first .. first + count` follows by RUP or RAT from `d`,
/// using the hint words `p .. e`. A step with at least one marker is a RAT step.
let derivation_status (s: words) (d: database) (first count p e: nat) : U32.t =
  let stop = next_marker s p e in
  let assumed = falsify_all s none_falsified first (first + count) no_literal in
  let prefix = propagate s d assumed p stop in
  if prefix.outcome = conflict then ok
  else if stop >= e then err_lrat_rup_failed
  else if prefix.outcome = hint_not_unit || count = 0 then err_lrat_rat_failed
  else
    let negated = negate (at s first) in
    if resolvents_refuted s d prefix.marks negated stop e && partners_named s d negated p e 0
    then ok
    else err_lrat_rat_failed

(* ---- The stream ---- *)

/// State between two steps of an obligation.
type progress = {
  clauses: database;
  last_id: nat;            (* highest clause id so far *)
  closed: bool;            (* the latest Add Clause step added the empty clause *)
}

/// Status, and on success the position of the next word and the state after it.
type result = { status: U32.t; next: nat; after: progress }

let fail (status: U32.t) (st: progress) : result = { status = status; next = 0; after = st }

/// Reads the initial clauses `n + 1 .. expected`; clause ids are implicit and start at 1.
let rec initial_clauses (s: words) (max_var: U32.t) (p: nat) (expected n: nat) (d: database)
  : Tot result (decreases (if n < expected then expected - n else 0)) =
  let st = { clauses = d; last_id = n; closed = false } in
  if n >= expected then { status = ok; next = p; after = st }
  else if p >= Seq.length s then fail err_lrat_truncated_stream st
  else
    let count = U32.v (at s p) in
    if count > Seq.length s - p - 1 then fail err_lrat_truncated_stream st
    else if not (literals_ok s max_var (p + 1) (p + 1 + count)) then fail err_lrat_bad_op_or_var st
    else initial_clauses s max_var (p + 1 + count) expected (n + 1)
           (Seq.snoc d ({ id = n + 1; first = p + 1; count = count; live = true }))

/// Whether every hint word of `p .. e` names an active clause.
let rec hints_active (s: words) (d: database) (p e: nat)
  : Tot bool (decreases (if p < e then e - p else 0)) =
  if p >= e then true
  else if is_active d (hint_id (at s p)) then hints_active s d (p + 1) e
  else false

/// Add Clause: op_word, clause_id, lit_count, hint_count, literals, hints.
let add_clause (s: words) (max_var: U32.t) (p: nat) (st: progress) : result =
  if p + 4 > Seq.length s then fail err_lrat_truncated_stream st
  else
    let id = U32.v (at s (p + 1)) in
    let count = U32.v (at s (p + 2)) in
    let hints = U32.v (at s (p + 3)) in
    let first = p + 4 in
    let first_hint = first + count in
    let stop = first_hint + hints in
    if stop > Seq.length s then fail err_lrat_truncated_stream st
    else if id <= st.last_id || id >= U32.v marker_bit then fail err_lrat_clause_id_order st
    else if not (literals_ok s max_var first first_hint) then fail err_lrat_bad_op_or_var st
    else if not (hints_active s st.clauses first_hint stop) then fail err_lrat_clause_id_order st
    else
      let status = derivation_status s st.clauses first count first_hint stop in
      if status <> ok then fail status st
      else {
        status = ok; next = stop;
        after = {
          clauses = Seq.snoc st.clauses ({ id = id; first = first; count = count; live = true });
          last_id = id;
          closed = (count = 0);
        }
      }

let retire (d: database) (k: nat{k < Seq.length d}) : database =
  Seq.upd d k ({ Seq.index d k with live = false })

/// Retires the clauses named by the words `p .. e`, in order.
let rec delete_clauses (s: words) (p e: nat) (st: progress)
  : Tot result (decreases (if p < e then e - p else 0)) =
  if p >= e then { status = ok; next = e; after = st }
  else
    let k = find st.clauses (at s p) in
    if k >= Seq.length st.clauses then fail err_lrat_clause_id_order st
    else delete_clauses s (p + 1) e ({ st with clauses = retire st.clauses k })

/// Delete Clause: op_word, del_count, clause ids.
let delete_step (s: words) (p: nat) (st: progress) : result =
  if p + 2 > Seq.length s then fail err_lrat_truncated_stream st
  else
    let stop = p + 2 + U32.v (at s (p + 1)) in
    if stop > Seq.length s then fail err_lrat_truncated_stream st
    else delete_clauses s (p + 2) stop st

let step (s: words) (max_var: U32.t) (p: nat) (st: progress) : result =
  if p >= Seq.length s then fail err_lrat_truncated_stream st
  else if at s p = op_add then add_clause s max_var p st
  else if at s p = op_delete then delete_step s p st
  else fail err_lrat_bad_op_or_var st

let rec steps (s: words) (max_var: U32.t) (p remaining_steps: nat) (st: progress)
  : Tot result (decreases remaining_steps) =
  if remaining_steps = 0 then { status = ok; next = p; after = st }
  else
    let r = step s max_var p st in
    if r.status <> ok then r else steps s max_var r.next (remaining_steps - 1) r.after

let no_progress : progress = { clauses = Seq.empty; last_id = 0; closed = false }

/// The initial clauses of the obligation whose header is at `p`.
let read_initial (s: words) (p: nat) : result =
  initial_clauses s (at s (p + 1)) (p + 4) (U32.v (at s (p + 2))) 0 Seq.empty

/// One obligation: obligation_id, max_var_id, initial_clause_count, step_count, clauses, steps.
let obligation (s: words) (p index: nat) : result =
  if p + 4 > Seq.length s then fail err_lrat_truncated_stream no_progress
  else if U32.v (at s p) <> index then fail err_lrat_bad_obligation_id no_progress
  else
    let max_var = at s (p + 1) in
    if max_var = 0ul || U32.gt max_var max_var_ceiling then fail err_lrat_bad_op_or_var no_progress
    else
      let initial = read_initial s p in
      if initial.status <> ok then initial
      else
        let r = steps s max_var initial.next (U32.v (at s (p + 3))) initial.after in
        if r.status <> ok then r
        else if not r.after.closed then fail err_lrat_no_empty_clause r.after
        else r
