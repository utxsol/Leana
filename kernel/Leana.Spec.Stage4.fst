/// Stage 4 as a whole: every obligation in stream order, then the LRAT Discharge nodes.
module Leana.Spec.Stage4

open Leana.Types
open Leana.Spec.Aux { words, at, remaining }
open Leana.Spec.LRAT
open Leana.LRAT.Unfold
module U32 = FStar.UInt32
module Seq = FStar.Seq

(* A successful record ends after its start and inside the section. *)

let rec initial_clauses_advance (s: words) (max_var: U32.t) (p: nat) (expected n: nat) (d: database)
  : Lemma (requires p <= Seq.length s)
          (ensures (let r = initial_clauses s max_var p expected n d in
                    r.status = ok ==> p <= r.next /\ r.next <= Seq.length s))
          (decreases (if n < expected then expected - n else 0))
  = initial_clauses_unfold s max_var p expected n d;
    if n < expected && p < Seq.length s then begin
      let count = U32.v (at s p) in
      if count <= Seq.length s - p - 1 then
        initial_clauses_advance s max_var (p + 1 + count) expected (n + 1)
          (Seq.snoc d ({ id = n + 1; first = p + 1; count = count; live = true }))
    end

let rec delete_clauses_next (s: words) (p e: nat) (st: progress)
  : Lemma (ensures (let r = delete_clauses s p e st in r.status = ok ==> r.next = e))
          (decreases (if p < e then e - p else 0))
  = delete_clauses_unfold s p e st;
    if p < e then begin
      let k = find st.clauses (at s p) in
      if k < Seq.length st.clauses then
        delete_clauses_next s (p + 1) e ({ st with clauses = retire st.clauses k })
    end

let step_advances (s: words) (max_var: U32.t) (p: nat) (st: progress)
  : Lemma (let r = step s max_var p st in r.status = ok ==> p < r.next /\ r.next <= Seq.length s)
  = if p < Seq.length s && at s p <> op_add && at s p = op_delete && p + 2 <= Seq.length s then
      delete_clauses_next s (p + 2) (p + 2 + U32.v (at s (p + 1))) st

let rec steps_advance (s: words) (max_var: U32.t) (p n: nat) (st: progress)
  : Lemma (requires p <= Seq.length s)
          (ensures (let r = steps s max_var p n st in
                    r.status = ok ==> p <= r.next /\ r.next <= Seq.length s))
          (decreases n)
  = steps_unfold s max_var p n st;
    if n > 0 then begin
      step_advances s max_var p st;
      let r = step s max_var p st in
      if r.status = ok then steps_advance s max_var r.next (n - 1) r.after
    end

let obligation_advances (s: words) (p index: nat)
  : Lemma (let r = obligation s p index in
           r.status = ok ==> p < r.next /\ r.next <= Seq.length s)
          [SMTPat (obligation s p index)]
  = if p + 4 <= Seq.length s then begin
      let max_var = at s (p + 1) in
      initial_clauses_advance s max_var (p + 4) (U32.v (at s (p + 2))) 0 Seq.empty;
      let initial = read_initial s p in
      if initial.status = ok then
        steps_advance s max_var initial.next (U32.v (at s (p + 3))) initial.after
    end

/// Status of the whole stream, and the number of obligations read.
type stream_result = { code: U32.t; count: nat }

/// Checks the obligations from position `p` on; the first of them must have id `index`.
let rec obligations (s: words) (p index: nat) : Tot stream_result (decreases (remaining s p)) =
  if p >= Seq.length s then { code = ok; count = index }
  else
    let r = obligation s p index in
    if r.status <> ok then { code = r.status; count = index }
    else obligations s r.next (index + 1)

let obligations_unfold (s: words) (p index: nat)
  : Lemma (obligations s p index ==
           (if p >= Seq.length s then { code = ok; count = index }
            else
              let r = obligation s p index in
              if r.status <> ok then { code = r.status; count = index }
              else obligations s r.next (index + 1)))
  = norm_spec [delta_once [`%obligations]; zeta] (obligations s p index)

/// Every obligation takes at least one word, so the count never exceeds the stream length.
let rec obligations_count (s: words) (p index: nat)
  : Lemma (requires index <= p /\ p <= Seq.length s)
          (ensures (obligations s p index).count <= Seq.length s)
          (decreases (remaining s p))
  = obligations_unfold s p index;
    if p < Seq.length s then begin
      let r = obligation s p index in
      if r.status = ok then obligations_count s r.next (index + 1)
    end

let stage4 (node_count: U32.t) (arena lrat: words{Seq.length lrat <= U32.v max_lrat_words}) : U32.t =
  let r = obligations lrat 0 0 in
  obligations_count lrat 0 0;
  if r.code <> ok then r.code
  else Leana.Spec.Arena.check_discharges arena node_count (U32.uint_to_t r.count) 0
