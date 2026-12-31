/// One-step unfoldings of the recursive functions in `Leana.Spec.LRAT`, so that no proof about them
/// needs recursion fuel. Each lemma restates one definition verbatim.
module Leana.LRAT.Unfold

open Leana.Types
open Leana.Spec.Aux { words, at }
open Leana.Spec.LRAT
module U32 = FStar.UInt32
module Seq = FStar.Seq

let literals_ok_unfold (s: words) (max_var: U32.t) (p e: nat)
  : Lemma (literals_ok s max_var p e ==
           (if p >= e then true
            else if literal_ok max_var (at s p) then literals_ok s max_var (p + 1) e
            else false))
  = norm_spec [delta_once [`%literals_ok]; zeta] (literals_ok s max_var p e)

let occurs_unfold (s: words) (l: U32.t) (p e: nat)
  : Lemma (occurs s l p e ==
           (if p >= e then false else if at s p = l then true else occurs s l (p + 1) e))
  = norm_spec [delta_once [`%occurs]; zeta] (occurs s l p e)

let position_unfold (d: database) (id: nat) (k: nat{k <= Seq.length d})
  : Lemma (position d id k ==
           (if k = Seq.length d then k
            else if (Seq.index d k).id = id then k
            else position d id (k + 1)))
  = norm_spec [delta_once [`%position]; zeta] (position d id k)

let falsify_all_unfold (s: words) (f: falsified) (p e: nat) (kept: U32.t)
  : Lemma (falsify_all s f p e kept ==
           (if p >= e then f
            else falsify_all s (if at s p = kept then f else falsify f (at s p)) (p + 1) e kept))
  = norm_spec [delta_once [`%falsify_all]; zeta] (falsify_all s f p e kept)

let unit_of_unfold (s: words) (f: falsified) (p e: nat) (u: U32.t)
  : Lemma (unit_of s f p e u ==
           (if p >= e then u
            else if is_false f (at s p) then unit_of s f (p + 1) e u
            else if u = no_literal || u = at s p then unit_of s f (p + 1) e (at s p)
            else not_unit))
  = norm_spec [delta_once [`%unit_of]; zeta] (unit_of s f p e u)

let propagate_unfold (s: words) (d: database) (f: falsified) (p e: nat)
  : Lemma (propagate s d f p e ==
           (if p >= e then { outcome = no_conflict; marks = f }
            else
              let k = find d (hint_id (at s p)) in
              if k >= Seq.length d then { outcome = hint_not_unit; marks = f }
              else
                let c = Seq.index d k in
                let u = unit_of s f c.first (last_literal c) no_literal in
                if u = no_literal then { outcome = conflict; marks = f }
                else if u = not_unit then { outcome = hint_not_unit; marks = f }
                else propagate s d (falsify f (negate u)) (p + 1) e))
  = norm_spec [delta_once [`%propagate]; zeta] (propagate s d f p e)

let next_marker_unfold (s: words) (p e: nat)
  : Lemma (next_marker s p e ==
           (if p >= e then e else if is_marker (at s p) then p else next_marker s (p + 1) e))
  = norm_spec [delta_once [`%next_marker]; zeta] (next_marker s p e)

let resolvents_refuted_unfold (s: words) (d: database) (f: falsified) (negated: U32.t) (p e: nat)
  : Lemma (resolvents_refuted s d f negated p e ==
           (if p >= e then true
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
                  else resolvents_refuted s d f negated stop e))
  = norm_spec [delta_once [`%resolvents_refuted]; zeta] (resolvents_refuted s d f negated p e)

let marker_names_unfold (s: words) (id: nat) (p e: nat)
  : Lemma (marker_names s id p e ==
           (if p >= e then false
            else if is_marker (at s p) && U32.v (hint_id (at s p)) = id then true
            else marker_names s id (p + 1) e))
  = norm_spec [delta_once [`%marker_names]; zeta] (marker_names s id p e)

let partners_named_unfold (s: words) (d: database) (negated: U32.t) (p e: nat)
    (k: nat{k <= Seq.length d})
  : Lemma (partners_named s d negated p e k ==
           (if k = Seq.length d then true
            else
              let c = Seq.index d k in
              if c.live && occurs s negated c.first (last_literal c) &&
                 not (marker_names s c.id p e) then false
              else partners_named s d negated p e (k + 1)))
  = norm_spec [delta_once [`%partners_named]; zeta] (partners_named s d negated p e k)

let initial_clauses_unfold (s: words) (max_var: U32.t) (p: nat) (expected n: nat) (d: database)
  : Lemma (initial_clauses s max_var p expected n d ==
           (let st = { clauses = d; last_id = n; closed = false } in
            if n >= expected then { status = ok; next = p; after = st }
            else if p >= Seq.length s then fail err_lrat_truncated_stream st
            else
              let count = U32.v (at s p) in
              if count > Seq.length s - p - 1 then fail err_lrat_truncated_stream st
              else if not (literals_ok s max_var (p + 1) (p + 1 + count))
              then fail err_lrat_bad_op_or_var st
              else initial_clauses s max_var (p + 1 + count) expected (n + 1)
                     (Seq.snoc d ({ id = n + 1; first = p + 1; count = count; live = true }))))
  = norm_spec [delta_once [`%initial_clauses]; zeta] (initial_clauses s max_var p expected n d)

let hints_active_unfold (s: words) (d: database) (p e: nat)
  : Lemma (hints_active s d p e ==
           (if p >= e then true
            else if is_active d (hint_id (at s p)) then hints_active s d (p + 1) e
            else false))
  = norm_spec [delta_once [`%hints_active]; zeta] (hints_active s d p e)

let delete_clauses_unfold (s: words) (p e: nat) (st: progress)
  : Lemma (delete_clauses s p e st ==
           (if p >= e then { status = ok; next = e; after = st }
            else
              let k = find st.clauses (at s p) in
              if k >= Seq.length st.clauses then fail err_lrat_clause_id_order st
              else delete_clauses s (p + 1) e ({ st with clauses = retire st.clauses k })))
  = norm_spec [delta_once [`%delete_clauses]; zeta] (delete_clauses s p e st)

let steps_unfold (s: words) (max_var: U32.t) (p remaining_steps: nat) (st: progress)
  : Lemma (steps s max_var p remaining_steps st ==
           (if remaining_steps = 0 then { status = ok; next = p; after = st }
            else
              let r = step s max_var p st in
              if r.status <> ok then r else steps s max_var r.next (remaining_steps - 1) r.after))
  = norm_spec [delta_once [`%steps]; zeta] (steps s max_var p remaining_steps st)
