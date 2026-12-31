/// The clause database in scratch: ids, first-literal positions and literal counts, one word each per
/// clause. A deleted clause has position zero, which no clause ever has.
module Leana.LRAT.Table.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Layout
open Leana.Spec.Aux { words }
open Leana.Spec.LRAT
open Leana.LRAT.Unfold
open Leana.Memory.Pulse
open FStar.UInt32 { (+), (-), (/), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U32 = FStar.UInt32
module Seq = FStar.Seq

let entry_stored (c: clause) (id first count: U32.t) : prop =
  U32.v id == c.id /\
  (if c.live then U32.v first == c.first /\ U32.v count == c.count /\ c.first > 0
   else first == 0ul)

let ids_increase (d: database) : prop =
  forall (j k: nat). {:pattern Seq.index d j; Seq.index d k}
    j < k /\ k < Seq.length d ==> (Seq.index d j).id < (Seq.index d k).id

/// Every clause lies inside a section of `len` words.
let clauses_inside (d: database) (len: nat) : prop =
  forall (k: nat). {:pattern Seq.index d k} k < Seq.length d ==> last_literal (Seq.index d k) <= len

let stored (d: database) (ids firsts counts: words) : prop =
  Seq.length d <= Seq.length ids /\
  Seq.length ids == Seq.length firsts /\ Seq.length ids == Seq.length counts /\
  (forall (k: nat). {:pattern Seq.index d k} k < Seq.length d ==>
     entry_stored (Seq.index d k) (Seq.index ids k) (Seq.index firsts k) (Seq.index counts k))

/// Length in words of an LRAT section.
type capacity = n: U32.t{U32.v n <= U32.v max_lrat_words}

/// Room for one clause per word of a section of `cap` words.
let table (scratch: A.array U32.t) (cap: capacity) (d: database) : slprop =
  exists* ids firsts counts.
    region scratch ids_base cap ids **
    region scratch (offsets_base cap) cap firsts **
    region scratch (counts_base cap) cap counts **
    pure (Seq.length ids == U32.v cap /\ stored d ids firsts counts /\ ids_increase d /\
          clauses_inside d (U32.v cap))

let rec position_absent (d: database) (id: nat) (k: nat{k <= Seq.length d})
  : Lemma (requires forall (j: nat). {:pattern Seq.index d j}
                      k <= j /\ j < Seq.length d ==> (Seq.index d j).id <> id)
          (ensures position d id k == Seq.length d)
          (decreases Seq.length d - k)
  = position_unfold d id k;
    if k < Seq.length d then position_absent d id (k + 1)

let rec position_present (d: database) (j: nat{j < Seq.length d}) (k: nat{k <= j})
  : Lemma (requires ids_increase d) (ensures position d (Seq.index d j).id k == j)
          (decreases j - k)
  = position_unfold d (Seq.index d j).id k;
    if k < j then position_present d j (k + 1)

/// Binary search for a clause id among the first `n` table entries; `n` means it is absent.
fn locate (scratch: A.array U32.t) (n id: U32.t)
    (#cap: erased capacity) (#ids: erased words) (#d: erased database)
  preserves region scratch ids_base cap ids
  requires pure (Seq.length d == U32.v n /\ U32.v n <= Seq.length ids /\
                 ids_increase d /\
                 (forall (k: nat). {:pattern Seq.index d k} k < Seq.length d ==>
                    U32.v (Seq.index ids k) == (Seq.index d k).id))
  returns r: U32.t
  ensures pure (U32.v r == position d (U32.v id) 0)
{
  region_length scratch ids_base cap;
  let mut lo = 0ul;
  let mut hi = n;
  while (!lo < !hi)
    invariant exists* vlo vhi. lo |-> vlo ** hi |-> vhi **
      pure (U32.v vlo <= U32.v vhi /\ U32.v vhi <= U32.v n /\
            (forall (j: nat). {:pattern Seq.index d j}
               (j < U32.v vlo ==> (Seq.index d j).id < U32.v id) /\
               (U32.v vhi <= j /\ j < U32.v n ==> (Seq.index d j).id > U32.v id)))
    decreases (U32.v !hi - U32.v !lo)
  {
    let vlo = !lo;
    let vhi = !hi;
    let mid = vlo + (vhi - vlo) / 2ul;
    let x = read_region scratch ids_base mid;
    assert (pure (U32.v x == (Seq.index d (U32.v mid)).id));
    if (x = id) {
      position_present d (U32.v mid) 0;
      return mid;
    };
    if (x < id) {
      lo := mid + 1ul;
    } else {
      hi := mid;
    }
  };
  position_absent d (U32.v id) 0;
  n
}

/// Position of the active clause with this id, or `n` if there is none.
fn find_clause (scratch: A.array U32.t) (cap: capacity) (n id: U32.t)
    (#d: erased database)
  preserves table scratch cap d
  requires pure (Seq.length d == U32.v n)
  returns r: U32.t
  ensures pure (U32.v r == find d id /\ U32.v r <= U32.v n)
{
  unfold (table scratch cap d);
  region_length scratch ids_base cap;
  let k = locate scratch n id #cap #_ #d;
  if (k >= n) {
    fold (table scratch cap d);
    n
  } else {
    let first = read_region scratch (offsets_base cap) k;
    fold (table scratch cap d);
    if (first = 0ul) { n } else { k }
  }
}

/// A clause that is found is active.
let find_live (d: database) (id: U32.t)
  : Lemma (let k = find d id in k < Seq.length d ==> (Seq.index d k).live)
  = ()

/// A clause's literals are the section words `first_word .. end_word`.
type span = { first_word: U32.t; end_word: U32.t }

/// Literals of the active clause at position `k`; an empty span at zero for a deleted clause.
fn read_span (scratch: A.array U32.t) (cap: capacity) (k: U32.t)
    (#d: erased database)
  preserves table scratch cap d
  requires pure (U32.v k < Seq.length d)
  returns r: span
  ensures pure (U32.v k < Seq.length d /\
    (let c = Seq.index d (U32.v k) in
     if c.live
     then U32.v r.first_word == c.first /\ U32.v r.end_word == last_literal c /\ last_literal c <= U32.v cap /\ c.first > 0
     else r.first_word == 0ul))
{
  unfold (table scratch cap d);
  let first = read_region scratch (offsets_base cap) k;
  let count = read_region scratch (counts_base cap) k;
  assert (pure (entry_stored (Seq.index d (U32.v k)) (U32.uint_to_t (Seq.index d (U32.v k)).id) first count /\
                last_literal (Seq.index d (U32.v k)) <= U32.v cap));
  fold (table scratch cap d);
  if (first = 0ul) {
    ({ first_word = 0ul; end_word = 0ul })
  } else {
    ({ first_word = first; end_word = first + count })
  }
}

/// Id of the clause at position `k`.
fn read_clause_id (scratch: A.array U32.t) (cap: capacity) (k: U32.t) (#d: erased database)
  preserves table scratch cap d
  requires pure (U32.v k < Seq.length d)
  returns r: U32.t
  ensures pure (U32.v k < Seq.length d /\ U32.v r == (Seq.index d (U32.v k)).id)
{
  unfold (table scratch cap d);
  let id = read_region scratch ids_base k;
  assert (pure (U32.v id == (Seq.index d (U32.v k)).id));
  fold (table scratch cap d);
  id
}

let stored_snoc (d: database) (ids firsts counts: words) (c: clause) (id first count: U32.t)
  : Lemma (requires stored d ids firsts counts /\ Seq.length d < Seq.length ids /\
                    entry_stored c id first count)
          (ensures (let n = Seq.length d in
                    stored (Seq.snoc d c) (Seq.upd ids n id) (Seq.upd firsts n first) (Seq.upd counts n count)))
  = ()

/// Appends an active clause.
fn append_clause (scratch: A.array U32.t) (cap: capacity)
    (n id first count: U32.t) (#d: erased database)
  requires table scratch cap d
  requires pure (Seq.length d == U32.v n /\ U32.v n < U32.v cap /\ 0 < U32.v first /\
                 U32.v first + U32.v count <= U32.v cap /\
                 (forall (k: nat). {:pattern Seq.index d k}
                    k < Seq.length d ==> (Seq.index d k).id < U32.v id))
  ensures table scratch cap
            (Seq.snoc d ({ id = U32.v id; first = U32.v first; count = U32.v count; live = true }))
{
  unfold (table scratch cap d);
  with ids. assert (region scratch ids_base cap ids);
  with firsts. assert (region scratch (offsets_base cap) cap firsts);
  with counts. assert (region scratch (counts_base cap) cap counts);
  write_region scratch ids_base n id;
  write_region scratch (offsets_base cap) n first;
  write_region scratch (counts_base cap) n count;
  stored_snoc d ids firsts counts
    ({ id = U32.v id; first = U32.v first; count = U32.v count; live = true }) id first count;
  fold (table scratch cap
         (Seq.snoc d ({ id = U32.v id; first = U32.v first; count = U32.v count; live = true })));
}

let stored_retire (d: database) (ids firsts counts: words) (k: nat{k < Seq.length d})
  : Lemma (requires stored d ids firsts counts)
          (ensures stored (retire d k) ids (Seq.upd firsts k 0ul) counts)
  = ()

/// Marks the clause at position `k` as deleted.
fn retire_clause (scratch: A.array U32.t) (cap: capacity) (k: U32.t)
    (#d: erased database{U32.v k < Seq.length d})
  requires table scratch cap d
  ensures table scratch cap (retire d (U32.v k))
{
  unfold (table scratch cap d);
  with ids. assert (region scratch ids_base cap ids);
  with firsts. assert (region scratch (offsets_base cap) cap firsts);
  with counts. assert (region scratch (counts_base cap) cap counts);
  write_region scratch (offsets_base cap) k 0ul;
  stored_retire d ids firsts counts (U32.v k);
  fold (table scratch cap (retire d (U32.v k)));
}

/// An empty database, whatever the three tables held before.
ghost
fn empty_table (scratch: A.array U32.t) (cap: capacity)
  requires exists* ids firsts counts.
    region scratch ids_base cap ids **
    region scratch (offsets_base cap) cap firsts **
    region scratch (counts_base cap) cap counts
  ensures table scratch cap Seq.empty
{
  region_length scratch ids_base cap;
  region_length scratch (offsets_base cap) cap;
  region_length scratch (counts_base cap) cap;
  fold (table scratch cap Seq.empty);
}

/// Forgets the clauses, so that the next obligation starts with an empty database.
ghost
fn reset_table (scratch: A.array U32.t) (cap: capacity) (#d: erased database)
  requires table scratch cap d
  ensures table scratch cap Seq.empty
{
  unfold (table scratch cap d);
  empty_table scratch cap;
}
