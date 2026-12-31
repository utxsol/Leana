/// Boolean semantics of LRAT clause databases, and soundness of unit propagation over hints.
module Leana.LRAT.Semantics

open Leana.Types
open Leana.Layout
open Leana.Spec.Aux { words, at }
open Leana.Spec.LRAT
open Leana.LRAT.Unfold
module U32 = FStar.UInt32
module Seq = FStar.Seq
module C = FStar.Classical

(* ---- Semantics ---- *)

/// A truth value for every variable.
type assignment = nat -> bool

/// Literal `2 * var` is true when `var` is, and `2 * var + 1` when it is not.
let literal_true (a: assignment) (l: U32.t) : bool =
  if U32.v l % 2 = 0 then a (U32.v l / 2) else not (a (U32.v l / 2))

/// Some literal among the words `p .. e` is true.
let some_true (a: assignment) (s: words) (p e: nat) : prop =
  exists (q: nat). {:pattern at s q} p <= q /\ q < e /\ literal_true a (at s q)

let clause_true (a: assignment) (s: words) (c: clause) : prop = some_true a s c.first (last_literal c)

/// Every active clause is true.
let models (a: assignment) (s: words) (d: database) : prop =
  forall (k: nat). {:pattern Seq.index d k}
    k < Seq.length d /\ (Seq.index d k).live ==> clause_true a s (Seq.index d k)

let satisfiable (s: words) (d: database) : prop = exists (a: assignment). models a s d

(* ---- Database shape ---- *)

/// The words `p .. e` are valid literals; in particular none is `no_literal` or `not_unit`.
let literals_valid (s: words) (p e: nat) : prop =
  forall (q: nat). {:pattern at s q} p <= q /\ q < e ==> U32.v (at s q) >= 2

/// Ids increase strictly and all literals are valid.
let well_formed (s: words) (d: database) (last_id: nat) : prop =
  (forall (j k: nat). {:pattern Seq.index d j; Seq.index d k}
     j < k /\ k < Seq.length d ==> (Seq.index d j).id < (Seq.index d k).id) /\
  (forall (k: nat). {:pattern Seq.index d k} k < Seq.length d ==>
     (Seq.index d k).id <= last_id /\
     literals_valid s (Seq.index d k).first (last_literal (Seq.index d k)))

let rec literals_ok_valid (s: words) (max_var: U32.t) (p e: nat)
  : Lemma (requires literals_ok s max_var p e) (ensures literals_valid s p e)
          (decreases (if p < e then e - p else 0))
  = literals_ok_unfold s max_var p e;
    if p < e then literals_ok_valid s max_var (p + 1) e

let snoc_index (d: database) (c: clause) (k: nat{k <= Seq.length d})
  : Lemma (Seq.index (Seq.snoc d c) k == (if k < Seq.length d then Seq.index d k else c))
          [SMTPat (Seq.index (Seq.snoc d c) k)]
  = ()

let well_formed_snoc (s: words) (d: database) (last_id: nat) (c: clause)
  : Lemma (requires well_formed s d last_id /\ c.id > last_id /\
                    literals_valid s c.first (last_literal c))
          (ensures well_formed s (Seq.snoc d c) c.id)
  = ()

let well_formed_retire (s: words) (d: database) (last_id: nat) (k: nat{k < Seq.length d})
  : Lemma (requires well_formed s d last_id) (ensures well_formed s (retire d k) last_id)
  = ()

let rec position_finds (d: database) (id: nat) (k: nat{k <= Seq.length d})
  : Lemma (ensures (let r = position d id k in
                    k <= r /\ (r < Seq.length d ==> (Seq.index d r).id = id)))
          (decreases Seq.length d - k)
  = position_unfold d id k;
    if k < Seq.length d && (Seq.index d k).id <> id then position_finds d id (k + 1)

let find_active (d: database) (id: U32.t)
  : Lemma (let r = find d id in
           r < Seq.length d ==> (Seq.index d r).id = U32.v id /\ (Seq.index d r).live)
  = position_finds d (U32.v id) 0


/// In a well-formed database, looking up a clause's id finds that clause.
let position_unique (s: words) (d: database) (last_id: nat) (j: nat{j < Seq.length d})
  : Lemma (requires well_formed s d last_id) (ensures position d (Seq.index d j).id 0 = j)
  = let id = (Seq.index d j).id in
    let rec go (k: nat{k <= j}) : Lemma (ensures position d id k = j) (decreases j - k) =
      position_unfold d id k;
      if k < j then go (k + 1)
    in
    go 0

(* ---- Unit propagation ---- *)

/// Every literal marked false is false under `a`.
let agrees (a: assignment) (f: falsified) : prop =
  forall (l: U32.t). {:pattern is_false f l} is_false f l ==> not (literal_true a l)

let negate_true (a: assignment) (l: U32.t)
  : Lemma (literal_true a (negate l) == not (literal_true a l))
  = ()

let falsify_is_false (f: falsified) (l x: U32.t)
  : Lemma (is_false (falsify f l) x == (is_false f x || (x = l && U32.lt l mark_words)))
  = ()

let falsify_agrees (a: assignment) (f: falsified) (l: U32.t)
  : Lemma (requires agrees a f /\ not (literal_true a l)) (ensures agrees a (falsify f l))
  = C.forall_intro (falsify_is_false f l)

let rec falsify_all_agrees (a: assignment) (s: words) (f: falsified) (p e: nat) (kept: U32.t)
  : Lemma (requires agrees a f /\
                    (forall (q: nat). {:pattern at s q}
                       p <= q /\ q < e /\ at s q <> kept ==> not (literal_true a (at s q))))
          (ensures agrees a (falsify_all s f p e kept))
          (decreases (if p < e then e - p else 0))
  = falsify_all_unfold s f p e kept;
    if p < e then begin
      let l = at s p in
      if l = kept then falsify_all_agrees a s f (p + 1) e kept
      else begin
        falsify_agrees a f l;
        falsify_all_agrees a s (falsify f l) (p + 1) e kept
      end
    end

/// A `no_literal` answer means the clause is false; any literal answer is the only one that can be true.
let rec unit_of_sound (a: assignment) (s: words) (f: falsified) (p e: nat) (u: U32.t)
  : Lemma (requires agrees a f /\ literals_valid s p e /\ u <> not_unit)
          (ensures (let r = unit_of s f p e u in
                    (r = no_literal ==> u = no_literal /\ ~(some_true a s p e)) /\
                    (r <> no_literal /\ r <> not_unit ==>
                       (u = no_literal \/ u = r) /\
                       (some_true a s p e ==> literal_true a r))))
          (decreases (if p < e then e - p else 0))
  = unit_of_unfold s f p e u;
    if p < e then begin
      let l = at s p in
      if is_false f l then unit_of_sound a s f (p + 1) e u
      else if u = no_literal || u = l then unit_of_sound a s f (p + 1) e l
    end

/// Propagation from a model never reaches a conflict and only marks false literals.
let rec propagate_sound (a: assignment) (s: words) (d: database) (last_id: nat) (f: falsified) (p e: nat)
  : Lemma (requires agrees a f /\ models a s d /\ well_formed s d last_id)
          (ensures (let r = propagate s d f p e in r.outcome <> conflict /\ agrees a r.marks))
          (decreases (if p < e then e - p else 0))
  = propagate_unfold s d f p e;
    if p < e then begin
      let k = find d (hint_id (at s p)) in
      find_active d (hint_id (at s p));
      if k < Seq.length d then begin
        let c = Seq.index d k in
        unit_of_sound a s f c.first (last_literal c) no_literal;
        let u = unit_of s f c.first (last_literal c) no_literal in
        if u <> no_literal && u <> not_unit then begin
          negate_true a u;
          falsify_agrees a f (negate u);
          propagate_sound a s d last_id (falsify f (negate u)) (p + 1) e
        end
      end
    end
