/// Initial clauses and derivation steps of one LRAT obligation.
module Leana.LRAT.Steps.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Spec.Wire { bytes }
open Leana.Spec.Aux { words, at }
open Leana.Spec.LRAT
open Leana.LRAT.Unfold
open Leana.Memory.Pulse
open Leana.LRAT.Scan.Pulse
open Leana.LRAT.Table.Pulse
open Leana.LRAT.Marks.Pulse
open Leana.LRAT.Derive.Pulse
open FStar.UInt32 { (+), (-), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// Machine form of `result`. The clauses themselves are in the scratch table.
type cursor = {
  status: U32.t;
  next: U32.t;
  clause_count: U32.t;
  newest_id: U32.t;
  ends_empty: bool;
}

let tracks (c: cursor) (r: result) : prop =
  c.status == r.status /\ U32.v c.clause_count == Seq.length r.after.clauses /\
  (r.status == ok ==>
     U32.v c.next == r.next /\ U32.v c.newest_id == r.after.last_id /\ c.ends_empty == r.after.closed)

/// At position `p` there is room for another clause, and its id only has to exceed `last_id`.
let fitting (st: progress) (p: nat) : prop =
  Seq.length st.clauses <= p /\
  (forall (k: nat). {:pattern Seq.index st.clauses k}
     k < Seq.length st.clauses ==> (Seq.index st.clauses k).id <= st.last_id)

let stopped (status clause_count: U32.t) : cursor =
  { status = status; next = 0ul; clause_count = clause_count; newest_id = 0ul; ends_empty = false }

/// Reads the `expected` initial clauses that start at `p`.
fn read_initial_clauses (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (max_var p expected: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires table scratch len Seq.empty
  requires pure (lrat_section s sec len /\ 0 < U32.v p /\ U32.v p <= U32.v len)
  returns c: cursor
  ensures exists* d. table scratch len d **
    pure (let r = initial_clauses (view s sec len) max_var (U32.v p) (U32.v expected) 0 Seq.empty in
          d == r.after.clauses /\ tracks c r /\
          (r.status == ok ==> fitting r.after r.next /\ U32.v p <= r.next /\ r.next <= U32.v len))
{
  let mut q = p;
  let mut n = 0ul;
  while (!n < expected)
    invariant exists* vq vn d. q |-> vq ** n |-> vn ** table scratch len d **
      pure (U32.v p <= U32.v vq /\ U32.v vq <= U32.v len /\ U32.v vn <= U32.v expected /\
            Seq.length d == U32.v vn /\
            fitting ({ clauses = d; last_id = U32.v vn; closed = false }) (U32.v vq) /\
            initial_clauses (view s sec len) max_var (U32.v vq) (U32.v expected) (U32.v vn) d ==
            initial_clauses (view s sec len) max_var (U32.v p) (U32.v expected) 0 Seq.empty)
    decreases (U32.v expected - U32.v !n)
  {
    let vq = !q;
    let vn = !n;
    with d. assert (table scratch len d);
    initial_clauses_unfold (view s sec len) max_var (U32.v vq) (U32.v expected) (U32.v vn) d;
    if (vq >= len) {
      return (stopped err_lrat_truncated_stream vn);
    };
    let count = read_at input sec vq #len;
    if (count > len - vq - 1ul) {
      return (stopped err_lrat_truncated_stream vn);
    };
    let stop = vq + 1ul + count;
    let valid = check_literals input sec max_var (vq + 1ul) stop #len;
    if (not valid) {
      return (stopped err_lrat_bad_op_or_var vn);
    };
    append_clause scratch len vn (vn + 1ul) (vq + 1ul) count;
    q := stop;
    n := vn + 1ul;
  };
  let vq = !q;
  let vn = !n;
  with d. assert (table scratch len d);
  initial_clauses_unfold (view s sec len) max_var (U32.v vq) (U32.v expected) (U32.v vn) d;
  ({ status = ok; next = vq; clause_count = vn; newest_id = vn; ends_empty = false })
}

fn check_hints_active (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (n p e: U32.t) (#pm: perm) (#s: erased bytes) (#d: erased database)
  preserves A.pts_to input #pm s
  preserves table scratch len d
  requires pure (lrat_section s sec len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len /\
                 Seq.length d == U32.v n)
  returns r: bool
  ensures pure (r == hints_active (view s sec len) d (U32.v p) (U32.v e))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq. q |-> vq **
      pure (U32.v vq <= U32.v e /\
            hints_active (view s sec len) d (U32.v vq) (U32.v e) ==
            hints_active (view s sec len) d (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    hints_active_unfold (view s sec len) d (U32.v vq) (U32.v e);
    let hint = read_at input sec vq #len;
    let k = find_clause scratch len n (hint_id hint);
    if (k >= n) {
      return false;
    };
    q := vq + 1ul;
  };
  hints_active_unfold (view s sec len) d (U32.v e) (U32.v e);
  true
}

/// What a step leaves behind: the table after it, and stamps below the next position.
let step_done (scratch: A.array U32.t) (len: capacity) (p: U32.t) (c: cursor) (r: result) : slprop =
  exists* (d: database) (bound: nat). table scratch len d ** marks_below scratch bound **
    pure (d == r.after.clauses /\ tracks c r /\
          (r.status == ok ==> bound <= r.next + 1 /\ fitting r.after r.next /\
                              U32.v p < r.next /\ r.next <= U32.v len))

/// The Add Clause step at `p`, given its clause id, literal range `first .. p_hints` and hint range
/// `p_hints .. stop`, all inside the section.
fn add_bounded (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (max_var p id p_hints stop: U32.t) (before: cursor)
    (#pm: perm) (#s: erased bytes) (#st: erased progress)
  preserves A.pts_to input #pm s
  requires table scratch len st.clauses
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p + 4 <= U32.v len /\
                 U32.v before.clause_count == Seq.length st.clauses /\
                 U32.v before.newest_id == st.last_id /\ fitting st (U32.v p) /\
                 id == at (view s sec len) (U32.v p + 1) /\
                 U32.v p_hints == U32.v p + 4 + U32.v (at (view s sec len) (U32.v p + 2)) /\
                 U32.v stop == U32.v p_hints + U32.v (at (view s sec len) (U32.v p + 3)) /\
                 U32.v stop <= U32.v len)
  returns c: cursor
  ensures step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st)
{
  let n = before.clause_count;
  let first = p + 4ul;
  if (id <= before.newest_id || id >= marker_bit) {
    let c = stopped err_lrat_clause_id_order n;
    fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
    return c;
  };
  let valid = check_literals input sec max_var first p_hints #len;
  if (not valid) {
    let c = stopped err_lrat_bad_op_or_var n;
    fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
    return c;
  };
  let active = check_hints_active input sec len scratch n p_hints stop;
  if (not active) {
    let c = stopped err_lrat_clause_id_order n;
    fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
    return c;
  };
  rewrite (marks_below scratch (U32.v p + 1)) as (marks_below scratch (U32.v (p + 1ul)));
  let status = check_derivation input sec len scratch n (p + 1ul) first p_hints stop;
  if (status <> ok) {
    let c = stopped status n;
    fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
    return c;
  };
  append_clause scratch len n id first (p_hints - first);
  let c = { status = ok; next = stop; clause_count = n + 1ul; newest_id = id; ends_empty = (first = p_hints) };
  fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
  c
}

fn add_step (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (max_var p: U32.t) (before: cursor)
    (#pm: perm) (#s: erased bytes) (#st: erased progress)
  preserves A.pts_to input #pm s
  requires table scratch len st.clauses
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p < U32.v len /\
                 U32.v before.clause_count == Seq.length st.clauses /\
                 U32.v before.newest_id == st.last_id /\ fitting st (U32.v p))
  returns c: cursor
  ensures step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st)
{
  let room = len - p;
  if (room < 4ul) {
    let c = stopped err_lrat_truncated_stream before.clause_count;
    fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
    return c;
  };
  let id = read_at input sec (p + 1ul) #len;
  let count = read_at input sec (p + 2ul) #len;
  let hints = read_at input sec (p + 3ul) #len;
  let body = room - 4ul;
  if (count > body || hints > body - count) {
    let c = stopped err_lrat_truncated_stream before.clause_count;
    fold (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st));
    return c;
  };
  let p_hints = p + 4ul + count;
  add_bounded input sec len scratch max_var p id p_hints (p_hints + hints) before
}

/// Retires the clauses named by the words `first .. stop`, for the Delete Clause step at `p`.
fn delete_run (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (p first stop: U32.t) (before: cursor)
    (#pm: perm) (#s: erased bytes) (#st: erased progress)
  preserves A.pts_to input #pm s
  requires table scratch len st.clauses
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p < U32.v first /\ U32.v first <= U32.v stop /\
                 U32.v stop <= U32.v len /\
                 U32.v before.clause_count == Seq.length st.clauses /\
                 U32.v before.newest_id == st.last_id /\ before.ends_empty == st.closed /\
                 fitting st (U32.v p))
  returns c: cursor
  ensures step_done scratch len p c (delete_clauses (view s sec len) (U32.v first) (U32.v stop) st)
{
  let n = before.clause_count;
  let mut q = first;
  while (!q < stop)
    invariant exists* vq d. q |-> vq ** table scratch len d **
      pure (U32.v vq <= U32.v stop /\ Seq.length d == U32.v n /\
            fitting ({ st with clauses = d }) (U32.v p) /\
            delete_clauses (view s sec len) (U32.v vq) (U32.v stop) ({ st with clauses = d }) ==
            delete_clauses (view s sec len) (U32.v first) (U32.v stop) st)
    decreases (U32.v stop - U32.v !q)
  {
    let vq = !q;
    with d. assert (table scratch len d);
    delete_clauses_unfold (view s sec len) (U32.v vq) (U32.v stop) ({ st with clauses = d });
    let id = read_at input sec vq #len;
    let k = find_clause scratch len n id;
    if (k >= n) {
      let c = stopped err_lrat_clause_id_order n;
      fold (step_done scratch len p c (delete_clauses (view s sec len) (U32.v first) (U32.v stop) st));
      return c;
    };
    retire_clause scratch len k;
    q := vq + 1ul;
  };
  with d. assert (table scratch len d);
  delete_clauses_unfold (view s sec len) (U32.v stop) (U32.v stop) ({ st with clauses = d });
  let c = { before with status = ok; next = stop };
  fold (step_done scratch len p c (delete_clauses (view s sec len) (U32.v first) (U32.v stop) st));
  c
}

/// The Delete Clause step at `p`.
fn check_delete_step (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (p: U32.t) (before: cursor)
    (#pm: perm) (#s: erased bytes) (#st: erased progress)
  preserves A.pts_to input #pm s
  requires table scratch len st.clauses
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p < U32.v len /\
                 U32.v before.clause_count == Seq.length st.clauses /\
                 U32.v before.newest_id == st.last_id /\ before.ends_empty == st.closed /\
                 fitting st (U32.v p))
  returns c: cursor
  ensures step_done scratch len p c (delete_step (view s sec len) (U32.v p) st)
{
  let room = len - p;
  if (room < 2ul) {
    let c = stopped err_lrat_truncated_stream before.clause_count;
    fold (step_done scratch len p c (delete_step (view s sec len) (U32.v p) st));
    return c;
  };
  let count = read_at input sec (p + 1ul) #len;
  if (count > room - 2ul) {
    let c = stopped err_lrat_truncated_stream before.clause_count;
    fold (step_done scratch len p c (delete_step (view s sec len) (U32.v p) st));
    return c;
  };
  let first = p + 2ul;
  let c = delete_run input sec len scratch p first (first + count) before;
  rewrite (step_done scratch len p c (delete_clauses (view s sec len) (U32.v first) (U32.v (first + count)) st))
    as (step_done scratch len p c (delete_step (view s sec len) (U32.v p) st));
  c
}

/// The step at `p`.
fn check_step (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (max_var p: U32.t) (before: cursor)
    (#pm: perm) (#s: erased bytes) (#st: erased progress)
  preserves A.pts_to input #pm s
  requires table scratch len st.clauses
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p <= U32.v len /\
                 U32.v before.clause_count == Seq.length st.clauses /\
                 U32.v before.newest_id == st.last_id /\ before.ends_empty == st.closed /\
                 fitting st (U32.v p))
  returns c: cursor
  ensures step_done scratch len p c (step (view s sec len) max_var (U32.v p) st)
{
  if (p >= len) {
    let c = stopped err_lrat_truncated_stream before.clause_count;
    fold (step_done scratch len p c (step (view s sec len) max_var (U32.v p) st));
    return c;
  };
  let op = read_at input sec p #len;
  if (op = op_add) {
    let c = add_step input sec len scratch max_var p before;
    rewrite (step_done scratch len p c (add_clause (view s sec len) max_var (U32.v p) st))
      as (step_done scratch len p c (step (view s sec len) max_var (U32.v p) st));
    c
  } else if (op = op_delete) {
    let c = check_delete_step input sec len scratch p before;
    rewrite (step_done scratch len p c (delete_step (view s sec len) (U32.v p) st))
      as (step_done scratch len p c (step (view s sec len) max_var (U32.v p) st));
    c
  } else {
    let c = stopped err_lrat_bad_op_or_var before.clause_count;
    fold (step_done scratch len p c (step (view s sec len) max_var (U32.v p) st));
    c
  }
}
