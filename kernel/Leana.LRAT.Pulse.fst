/// The LRAT obligation stream in Pulse: the first part of Stage 4.
module Leana.LRAT.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Layout
open Leana.Spec.Wire { bytes }
open Leana.Spec.Aux { words, at }
open Leana.Spec.LRAT
open Leana.Spec.Stage4
open Leana.LRAT.Unfold
open Leana.Memory.Pulse
open Leana.LRAT.Scan.Pulse
open Leana.LRAT.Table.Pulse
open Leana.LRAT.Marks.Pulse
open Leana.LRAT.Steps.Pulse
open FStar.UInt32 { (+), (-), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// The outcome of a run of steps.
let steps_done (scratch: A.array U32.t) (len: capacity) (c: cursor) (r: result) : slprop =
  exists* (d: database) (bound: nat). table scratch len d ** marks_below scratch bound **
    pure (tracks c r /\ (r.status == ok ==> bound <= r.next + 1 /\ r.next <= U32.v len))

/// The progress described by a cursor and the clause table.
let progress_of (d: database) (c: cursor) : progress =
  { clauses = d; last_id = U32.v c.newest_id; closed = c.ends_empty }

/// Between steps: `left` steps from cursor `c` on give the same result as all of them.
let steps_left (v: words) (len: capacity) (max_var left: U32.t) (c: cursor) (d: database) (r: result) : prop =
  c.status == ok /\ U32.v c.clause_count == Seq.length d /\ U32.v c.next <= U32.v len /\
  fitting (progress_of d c) (U32.v c.next) /\
  steps v max_var (U32.v c.next) (U32.v left) (progress_of d c) == r

/// The `count` derivation steps that start at `start.next`.
fn check_steps (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (max_var count: U32.t) (start: cursor)
    (#pm: perm) (#s: erased bytes) (#d0: erased database) (#r: erased result)
  preserves A.pts_to input #pm s
  requires table scratch len d0
  requires marks_below scratch (U32.v start.next + 1)
  requires pure (lrat_section s sec len /\ steps_left (view s sec len) len max_var count start d0 r)
  returns c: cursor
  ensures steps_done scratch len c r
{
  let mut c = start;
  let mut left = count;
  while (!left > 0ul)
    invariant exists* vc vl d. c |-> vc ** left |-> vl ** table scratch len d **
      marks_below scratch (U32.v vc.next + 1) **
      pure (steps_left (view s sec len) len max_var vl vc d r)
    decreases (U32.v !left)
  {
    let vc = !c;
    let vl = !left;
    with d. assert (table scratch len d);
    steps_unfold (view s sec len) max_var (U32.v vc.next) (U32.v vl) (progress_of d vc);
    rewrite (table scratch len d) as (table scratch len (progress_of d vc).clauses);
    let after = check_step input sec len scratch max_var vc.next vc #_ #_ #(progress_of d vc);
    unfold (step_done scratch len vc.next after
              (step (view s sec len) max_var (U32.v vc.next) (progress_of d vc)));
    if (after.status <> ok) {
      fold (steps_done scratch len after r);
      return after;
    };
    with bound. assert (marks_below scratch bound);
    weaken_marks scratch bound (U32.v after.next + 1);
    c := after;
    left := vl - 1ul;
  };
  let vc = !c;
  with d. assert (table scratch len d);
  steps_unfold (view s sec len) max_var (U32.v vc.next) 0 (progress_of d vc);
  fold (steps_done scratch len vc r);
  vc
}

/// What an obligation leaves in scratch: some clause table, and stamps that are below the next
/// position if it was accepted.
let obligation_done (scratch: A.array U32.t) (len: capacity) (status next: U32.t) (r: result) : slprop =
  exists* (d: database) (bound: nat). table scratch len d ** marks_below scratch bound **
    pure (status == r.status /\
          (r.status == ok ==> U32.v next == r.next /\ r.next <= U32.v len /\ bound <= r.next + 1))

/// Outcome of one obligation; `position` is the next word if it was accepted.
type verdict = { verdict_status: U32.t; position: U32.t }

let rejected (status: U32.t) : verdict = { verdict_status = status; position = 0ul }

/// The clauses and steps of the obligation whose header is at `p`, once the header is accepted.
fn check_obligation_body (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (p index: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires table scratch len Seq.empty
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p + 4 <= U32.v len /\
                 at (view s sec len) (U32.v p) == index /\
                 (let max_var = at (view s sec len) (U32.v p + 1) in
                  max_var <> 0ul /\ U32.v max_var <= U32.v max_var_ceiling))
  returns o: verdict
  ensures obligation_done scratch len o.verdict_status o.position
            (obligation (view s sec len) (U32.v p) (U32.v index))
{
  let max_var = read_at input sec (p + 1ul) #len;
  let expected = read_at input sec (p + 2ul) #len;
  let count = read_at input sec (p + 3ul) #len;
  let start = read_initial_clauses input sec len scratch max_var (p + 4ul) expected;
  if (start.status <> ok) {
    let o = rejected start.status;
    fold (obligation_done scratch len o.verdict_status o.position
            (obligation (view s sec len) (U32.v p) (U32.v index)));
    return o;
  };
  with d. assert (table scratch len d);
  weaken_marks scratch (U32.v p + 1) (U32.v start.next + 1);
  let c = check_steps input sec len scratch max_var count start #_ #_ #d
            #(steps (view s sec len) max_var (U32.v start.next) (U32.v count) (progress_of d start));
  unfold (steps_done scratch len c
            (steps (view s sec len) max_var (U32.v start.next) (U32.v count) (progress_of d start)));
  let status = (if c.status <> ok then c.status
                else if c.ends_empty then ok
                else err_lrat_no_empty_clause);
  let o = { verdict_status = status; position = c.next };
  fold (obligation_done scratch len o.verdict_status o.position
          (obligation (view s sec len) (U32.v p) (U32.v index)));
  o
}

/// The obligation whose header is at `p`, which must have id `index`.
fn check_obligation (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (p index: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires table scratch len Seq.empty
  requires marks_below scratch (U32.v p + 1)
  requires pure (lrat_section s sec len /\ U32.v p < U32.v len)
  returns o: verdict
  ensures obligation_done scratch len o.verdict_status o.position
            (obligation (view s sec len) (U32.v p) (U32.v index))
{
  if (len - p < 4ul) {
    let o = rejected err_lrat_truncated_stream;
    fold (obligation_done scratch len o.verdict_status o.position
            (obligation (view s sec len) (U32.v p) (U32.v index)));
    return o;
  };
  let id = read_at input sec p #len;
  let max_var = read_at input sec (p + 1ul) #len;
  if (id <> index) {
    let o = rejected err_lrat_bad_obligation_id;
    fold (obligation_done scratch len o.verdict_status o.position
            (obligation (view s sec len) (U32.v p) (U32.v index)));
    return o;
  };
  if (max_var = 0ul || max_var > max_var_ceiling) {
    let o = rejected err_lrat_bad_op_or_var;
    fold (obligation_done scratch len o.verdict_status o.position
            (obligation (view s sec len) (U32.v p) (U32.v index)));
    return o;
  };
  check_obligation_body input sec len scratch p index
}

/// Status of the whole stream and, if it was accepted, its number of obligations.
type summary = { stream_status: U32.t; obligation_count: U32.t }

let summarizes (o: summary) (r: stream_result) : prop =
  o.stream_status == r.code /\ (r.code == ok ==> U32.v o.obligation_count == r.count)

/// Every obligation of the stream, using scratch that has been prepared for it.
fn check_obligations (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires table scratch len Seq.empty
  requires marks_below scratch 1
  requires pure (lrat_section s sec len)
  returns o: summary
  ensures exists* (d: database) (bound: nat). table scratch len d ** marks_below scratch bound
  ensures pure (summarizes o (obligations (view s sec len) 0 0))
{
  let mut p = 0ul;
  let mut index = 0ul;
  while (!p < len)
    invariant exists* vp vi. p |-> vp ** index |-> vi ** table scratch len Seq.empty **
      marks_below scratch (U32.v vp + 1) **
      pure (U32.v vp <= U32.v len /\ U32.v vi <= U32.v vp /\
            obligations (view s sec len) (U32.v vp) (U32.v vi) ==
            obligations (view s sec len) 0 0)
    decreases (U32.v len - U32.v !p)
  {
    let vp = !p;
    let vi = !index;
    obligations_unfold (view s sec len) (U32.v vp) (U32.v vi);
    obligation_advances (view s sec len) (U32.v vp) (U32.v vi);
    let o = check_obligation input sec len scratch vp vi;
    unfold (obligation_done scratch len o.verdict_status o.position
              (obligation (view s sec len) (U32.v vp) (U32.v vi)));
    if (o.verdict_status <> ok) {
      return ({ stream_status = o.verdict_status; obligation_count = 0ul });
    };
    with bound. assert (marks_below scratch bound);
    weaken_marks scratch bound (U32.v o.position + 1);
    reset_table scratch len;
    p := o.position;
    index := vi + 1ul;
  };
  let vi = !index;
  let vp = !p;
  obligations_unfold (view s sec len) (U32.v vp) (U32.v vi);
  ({ stream_status = ok; obligation_count = vi })
}

/// Scratch words used by a section of `len` words.
let stream_words (len: capacity) : U32.t = mark_words + U32.mul clause_tables len

/// Checks the whole stream. The marks are zeroed and the clause tables start empty, so the result does
/// not depend on what the scratch held before.
fn check_stream (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires region scratch 0ul (stream_words len) t0
  requires pure (lrat_section s sec len)
  returns o: summary
  ensures exists* t. region scratch 0ul (stream_words len) t
  ensures pure (summarizes o (obligations (view s sec len) 0 0))
{
  region_split scratch 0ul mark_words (stream_words len);
  with m. assert (region scratch 0ul mark_words m);
  rewrite (region scratch 0ul mark_words m) as (region scratch marks_base mark_words m);
  with r1. assert (region scratch (U32.add 0ul mark_words) (U32.sub (stream_words len) mark_words) r1);
  rewrite (region scratch (U32.add 0ul mark_words) (U32.sub (stream_words len) mark_words) r1)
    as (region scratch ids_base (U32.mul clause_tables len) r1);
  region_split scratch ids_base len (U32.mul clause_tables len);
  with r2. assert (region scratch (U32.add ids_base len) (U32.sub (U32.mul clause_tables len) len) r2);
  rewrite (region scratch (U32.add ids_base len) (U32.sub (U32.mul clause_tables len) len) r2)
    as (region scratch (offsets_base len) (U32.mul 2ul len) r2);
  region_split scratch (offsets_base len) len (U32.mul 2ul len);
  with r3. assert (region scratch (U32.add (offsets_base len) len) (U32.sub (U32.mul 2ul len) len) r3);
  rewrite (region scratch (U32.add (offsets_base len) len) (U32.sub (U32.mul 2ul len) len) r3)
    as (region scratch (counts_base len) len r3);
  empty_table scratch len;
  clear_marks scratch;
  let o = check_obligations input sec len scratch;
  with d bound. assert (table scratch len d ** marks_below scratch bound);
  unfold (table scratch len d);
  unfold (marks_below scratch bound);
  with counts. assert (region scratch (counts_base len) len counts);
  rewrite (region scratch (counts_base len) len counts)
    as (region scratch (U32.add (offsets_base len) len) (U32.sub (U32.mul 2ul len) len) counts);
  region_join scratch (offsets_base len) len (U32.mul 2ul len);
  with firsts. assert (region scratch (offsets_base len) (U32.mul 2ul len) firsts);
  rewrite (region scratch (offsets_base len) (U32.mul 2ul len) firsts)
    as (region scratch (U32.add ids_base len) (U32.sub (U32.mul clause_tables len) len) firsts);
  region_join scratch ids_base len (U32.mul clause_tables len);
  with tables. assert (region scratch ids_base (U32.mul clause_tables len) tables);
  rewrite (region scratch ids_base (U32.mul clause_tables len) tables)
    as (region scratch (U32.add 0ul mark_words) (U32.sub (stream_words len) mark_words) tables);
  with marks. assert (region scratch marks_base mark_words marks);
  rewrite (region scratch marks_base mark_words marks) as (region scratch 0ul mark_words marks);
  region_join scratch 0ul mark_words (stream_words len);
  o
}
