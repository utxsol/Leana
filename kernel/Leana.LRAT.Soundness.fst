/// Soundness of the LRAT checker: if an obligation is accepted, its initial clauses have no model.
module Leana.LRAT.Soundness

open Leana.Types
open Leana.Spec.Aux { words, at, remaining }
open Leana.Spec.LRAT
open Leana.Spec.Stage4
open Leana.LRAT.Unfold
open Leana.LRAT.Semantics
module U32 = FStar.UInt32
module Seq = FStar.Seq
module C = FStar.Classical

(* ---- Markers ---- *)

let rec next_marker_spec (s: words) (p e: nat)
  : Lemma (requires p <= e)
          (ensures (let r = next_marker s p e in
                    p <= r /\ r <= e /\ (r < e ==> is_marker (at s r)) /\
                    (forall (q: nat). {:pattern at s q} p <= q /\ q < r ==> not (is_marker (at s q)))))
          (decreases e - p)
  = next_marker_unfold s p e;
    if p < e && not (is_marker (at s p)) then next_marker_spec s (p + 1) e

let rec occurs_spec (s: words) (l: U32.t) (p e: nat)
  : Lemma (ensures occurs s l p e <==> (exists (q: nat). {:pattern at s q} p <= q /\ q < e /\ at s q = l))
          (decreases (if p < e then e - p else 0))
  = occurs_unfold s l p e;
    if p < e && at s p <> l then occurs_spec s l (p + 1) e

let rec marker_names_spec (s: words) (id: nat) (p e: nat)
  : Lemma (requires marker_names s id p e)
          (ensures exists (q: nat). {:pattern at s q}
             p <= q /\ q < e /\ is_marker (at s q) /\ U32.v (hint_id (at s q)) = id)
          (decreases (if p < e then e - p else 0))
  = marker_names_unfold s id p e;
    if p < e && not (is_marker (at s p) && U32.v (hint_id (at s p)) = id)
    then marker_names_spec s id (p + 1) e

let rec partners_named_spec (s: words) (d: database) (negated: U32.t) (p e: nat)
    (k: nat{k <= Seq.length d}) (j: nat{k <= j /\ j < Seq.length d})
  : Lemma (requires partners_named s d negated p e k)
          (ensures (let c = Seq.index d j in
                    c.live /\ occurs s negated c.first (last_literal c) ==> marker_names s c.id p e))
          (decreases Seq.length d - k)
  = partners_named_unfold s d negated p e k;
    if k < j then partners_named_spec s d negated p e (k + 1) j

(* ---- RAT ---- *)

/// Clause `c` has a true literal other than `negated`.
let true_apart_from (a: assignment) (s: words) (c: clause) (negated: U32.t) : prop =
  exists (q: nat). {:pattern at s q}
    c.first <= q /\ q < last_literal c /\ at s q <> negated /\ literal_true a (at s q)

/// The clause that the hint at `q` names.
let named_clause (s: words) (d: database) (q: nat) : clause =
  let k = find d (hint_id (at s q)) in
  if k < Seq.length d then Seq.index d k else { id = 0; first = 0; count = 0; live = false }

/// One refuted resolvent: in a model that agrees with the assumptions, the partner clause is true
/// by some literal other than the negated pivot.
let resolvent_sound (a: assignment) (s: words) (d: database) (last_id: nat) (f: falsified)
    (negated: U32.t) (c: clause) (p e: nat)
  : Lemma (requires agrees a f /\ models a s d /\ well_formed s d last_id /\
                    (propagate s d (falsify_all s f c.first (last_literal c) negated) p e).outcome = conflict)
          (ensures true_apart_from a s c negated)
  = let refute () : Lemma (requires ~(true_apart_from a s c negated)) (ensures False) =
      falsify_all_agrees a s f c.first (last_literal c) negated;
      propagate_sound a s d last_id (falsify_all s f c.first (last_literal c) negated) p e
    in
    C.move_requires refute ()

let rec resolvents_sound (a: assignment) (s: words) (d: database) (last_id: nat) (f: falsified)
    (negated: U32.t) (p e q: nat)
  : Lemma (requires agrees a f /\ models a s d /\ well_formed s d last_id /\
                    resolvents_refuted s d f negated p e /\
                    p <= q /\ q < e /\ is_marker (at s q))
          (ensures true_apart_from a s (named_clause s d q) negated)
          (decreases (if p < e then e - p else 0))
  = resolvents_refuted_unfold s d f negated p e;
    let stop = next_marker s (p + 1) e in
    next_marker_spec s (p + 1) e;
    let k = find d (hint_id (at s p)) in
    if p = q then resolvent_sound a s d last_id f negated (Seq.index d k) (p + 1) stop
    else resolvents_sound a s d last_id f negated stop e q

/// `a`, changed so that literal `l` is true.
let make_true (a: assignment) (l: U32.t) : assignment =
  fun x -> if x = U32.v l / 2 then U32.v l % 2 = 0 else a x

let make_true_keeps (a: assignment) (l x: U32.t)
  : Lemma (requires literal_true a x /\ x <> negate l) (ensures literal_true (make_true a l) x)
  = ()

let make_true_clause (a: assignment) (s: words) (c: clause) (l: U32.t)
  : Lemma (requires true_apart_from a s c (negate l)) (ensures clause_true (make_true a l) s c)
  = C.forall_intro (C.move_requires (make_true_keeps a l))

/// Every active clause survives making the pivot true.
let rat_clause_kept (a: assignment) (s: words) (d: database) (last_id: nat) (f: falsified)
    (pivot: U32.t) (first_marker p e: nat) (j: nat{j < Seq.length d})
  : Lemma (requires agrees a f /\ models a s d /\ well_formed s d last_id /\
                    p <= first_marker /\ (forall (q: nat). {:pattern at s q}
                       p <= q /\ q < first_marker ==> not (is_marker (at s q))) /\
                    resolvents_refuted s d f (negate pivot) first_marker e /\
                    partners_named s d (negate pivot) p e 0 /\ (Seq.index d j).live)
          (ensures clause_true (make_true a pivot) s (Seq.index d j))
  = let c = Seq.index d j in
    occurs_spec s (negate pivot) c.first (last_literal c);
    if occurs s (negate pivot) c.first (last_literal c) then begin
      partners_named_spec s d (negate pivot) p e 0 j;
      marker_names_spec s c.id p e;
      eliminate exists (q: nat). p <= q /\ q < e /\ is_marker (at s q) /\ U32.v (hint_id (at s q)) = c.id
      with begin
        position_unique s d last_id j;
        resolvents_sound a s d last_id f (negate pivot) first_marker e q
      end
    end;
    make_true_clause a s c pivot

(* ---- One derived clause ---- *)

/// The clause that an accepted Add Clause step appends.
let derived (id first count: nat) : clause = { id = id; first = first; count = count; live = true }

/// A model in which the clause is false agrees with the assumptions of the derivation.
let assumptions_agree (a: assignment) (s: words) (first e: nat)
  : Lemma (requires literals_valid s first e /\ ~(some_true a s first e))
          (ensures agrees a (falsify_all s none_falsified first e no_literal))
  = falsify_all_agrees a s none_falsified first e no_literal

let models_snoc (a: assignment) (s: words) (d: database) (c: clause)
  : Lemma (requires models a s d /\ clause_true a s c) (ensures models a s (Seq.snoc d c))
  = ()

/// A clause that is false in some model is accepted only as RAT, and then making its first literal
/// true gives a model of the database extended with it.
let rat_extends (a: assignment) (s: words) (d: database) (last_id id first count p e: nat)
  : Lemma (requires models a s d /\ well_formed s d last_id /\ p <= e /\
                    literals_valid s first (first + count) /\
                    ~(some_true a s first (first + count)) /\
                    derivation_status s d first count p e = ok)
          (ensures count > 0 /\
                   models (make_true a (at s first)) s (Seq.snoc d (derived id first count)))
  = let stop = next_marker s p e in
    next_marker_spec s p e;
    let assumed = falsify_all s none_falsified first (first + count) no_literal in
    assumptions_agree a s first (first + count);
    propagate_sound a s d last_id assumed p stop;
    let marks = (propagate s d assumed p stop).marks in
    let pivot = at s first in
    let kept (j: nat{j < Seq.length d})
      : Lemma ((Seq.index d j).live ==> clause_true (make_true a pivot) s (Seq.index d j)) =
      C.move_requires (rat_clause_kept a s d last_id marks pivot stop p e) j in
    C.forall_intro kept;
    assert (literal_true (make_true a pivot) (at s first));
    models_snoc (make_true a pivot) s d (derived id first count)

/// Adding an accepted clause keeps the database satisfiable; an accepted empty clause means that it
/// was not satisfiable to begin with.
let derivation_sound (s: words) (d: database) (last_id id first count p e: nat)
  : Lemma (requires well_formed s d last_id /\ p <= e /\ literals_valid s first (first + count) /\
                    derivation_status s d first count p e = ok /\ satisfiable s d)
          (ensures count > 0 /\ satisfiable s (Seq.snoc d (derived id first count)))
  = eliminate exists (a: assignment). models a s d
    with begin
      C.move_requires (rat_extends a s d last_id id first count p) e;
      C.move_requires (models_snoc a s d) (derived id first count)
    end

(* ---- Steps ---- *)

/// What holds between steps of an obligation whose initial clauses are `initial`.
let sound_progress (s: words) (initial: database) (st: progress) : prop =
  well_formed s st.clauses st.last_id /\
  (satisfiable s initial ==> satisfiable s st.clauses) /\
  (st.closed ==> ~(satisfiable s initial))

let add_clause_sound (s: words) (max_var: U32.t) (p: nat) (initial: database) (st: progress)
  : Lemma (requires sound_progress s initial st /\ (add_clause s max_var p st).status = ok)
          (ensures sound_progress s initial (add_clause s max_var p st).after)
  = let id = U32.v (at s (p + 1)) in
    let count = U32.v (at s (p + 2)) in
    let first = p + 4 in
    let first_hint = first + count in
    let stop = first_hint + U32.v (at s (p + 3)) in
    literals_ok_valid s max_var first first_hint;
    well_formed_snoc s st.clauses st.last_id (derived id first count);
    C.move_requires (derivation_sound s st.clauses st.last_id id first count first_hint) stop

let models_retire (a: assignment) (s: words) (d: database) (k: nat{k < Seq.length d})
  : Lemma (requires models a s d) (ensures models a s (retire d k))
  = ()

let satisfiable_retire (s: words) (d: database) (k: nat{k < Seq.length d})
  : Lemma (requires satisfiable s d) (ensures satisfiable s (retire d k))
  = eliminate exists (a: assignment). models a s d
    with models_retire a s d k

let rec delete_clauses_sound (s: words) (p e: nat) (initial: database) (st: progress)
  : Lemma (requires sound_progress s initial st /\ (delete_clauses s p e st).status = ok)
          (ensures sound_progress s initial (delete_clauses s p e st).after)
          (decreases (if p < e then e - p else 0))
  = delete_clauses_unfold s p e st;
    if p < e then begin
      let k = find st.clauses (at s p) in
      well_formed_retire s st.clauses st.last_id k;
      C.move_requires (satisfiable_retire s st.clauses) k;
      delete_clauses_sound s (p + 1) e initial ({ st with clauses = retire st.clauses k })
    end

let step_sound (s: words) (max_var: U32.t) (p: nat) (initial: database) (st: progress)
  : Lemma (requires sound_progress s initial st /\ (step s max_var p st).status = ok)
          (ensures sound_progress s initial (step s max_var p st).after)
  = if at s p = op_add then add_clause_sound s max_var p initial st
    else delete_clauses_sound s (p + 2) (p + 2 + U32.v (at s (p + 1))) initial st

let rec steps_sound (s: words) (max_var: U32.t) (p n: nat) (initial: database) (st: progress)
  : Lemma (requires sound_progress s initial st /\ (steps s max_var p n st).status = ok)
          (ensures sound_progress s initial (steps s max_var p n st).after)
          (decreases n)
  = steps_unfold s max_var p n st;
    if n > 0 then begin
      let r = step s max_var p st in
      step_sound s max_var p initial st;
      steps_sound s max_var r.next (n - 1) initial r.after
    end

(* ---- Obligations ---- *)

let rec initial_clauses_well_formed (s: words) (max_var: U32.t) (p: nat) (expected n: nat) (d: database)
  : Lemma (requires well_formed s d n /\ (initial_clauses s max_var p expected n d).status = ok)
          (ensures (let st = (initial_clauses s max_var p expected n d).after in
                    well_formed s st.clauses st.last_id /\ not st.closed))
          (decreases (if n < expected then expected - n else 0))
  = initial_clauses_unfold s max_var p expected n d;
    if n < expected then begin
      let count = U32.v (at s p) in
      let c = derived (n + 1) (p + 1) count in
      literals_ok_valid s max_var (p + 1) (p + 1 + count);
      well_formed_snoc s d n c;
      initial_clauses_well_formed s max_var (p + 1 + count) expected (n + 1) (Seq.snoc d c)
    end

/// The initial clauses of the obligation whose header is at `p`.
let initial_database (s: words) (p: nat) : database = (read_initial s p).after.clauses

/// An accepted obligation has no assignment that makes all its initial clauses true.
let obligation_sound (s: words) (p index: nat)
  : Lemma (requires (obligation s p index).status = ok)
          (ensures ~(satisfiable s (initial_database s p)))
  = let max_var = at s (p + 1) in
    let initial = read_initial s p in
    initial_clauses_well_formed s max_var (p + 4) (U32.v (at s (p + 2))) 0 Seq.empty;
    steps_sound s max_var initial.next (U32.v (at s (p + 3))) initial.after.clauses initial.after

/// Position of the header of obligation `index + k`, when obligation `index` starts at `p`.
let rec nth_start (s: words) (p index: nat) (k: nat) : Tot nat (decreases k) =
  if k = 0 then p else nth_start s (obligation s p index).next (index + 1) (k - 1)

let nth_start_unfold (s: words) (p index k: nat)
  : Lemma (nth_start s p index k ==
           (if k = 0 then p else nth_start s (obligation s p index).next (index + 1) (k - 1)))
  = norm_spec [delta_once [`%nth_start]; zeta] (nth_start s p index k)

/// What an accepted stream guarantees for its obligation `id`, whose header is at `p`.
let refuted (s: words) (p id: nat) : prop =
  p < Seq.length s /\ U32.v (at s p) = id /\ ~(satisfiable s (initial_database s p))

let rec obligations_sound (s: words) (p index k: nat)
  : Lemma (requires (obligations s p index).code = ok /\ index + k < (obligations s p index).count)
          (ensures refuted s (nth_start s p index k) (index + k))
          (decreases k)
  = obligations_unfold s p index;
    nth_start_unfold s p index k;
    if k = 0 then obligation_sound s p index
    else obligations_sound s (obligation s p index).next (index + 1) (k - 1)

/// Soundness of Stage 4: in an accepted stream, the initial clauses of every obligation are unsatisfiable.
let stream_sound (s: words) (id: nat)
  : Lemma (requires (obligations s 0 0).code = ok /\ id < (obligations s 0 0).count)
          (ensures refuted s (nth_start s 0 0 id) id)
  = obligations_sound s 0 0 id
