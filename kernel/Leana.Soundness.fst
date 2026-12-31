/// What acceptance by the Stage 1-4 kernel guarantees. It says nothing about typing or sBPF.
module Leana.Soundness

open Leana.Types
open Leana.Spec
open Leana.Spec.Wire
open Leana.Spec.Aux { at }
open Leana.Spec.Arena
open Leana.Spec.Stage4
open Leana.LRAT.Soundness
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// Node `i` is not an LRAT Discharge node, or it names one of the first `count` obligations.
let discharge_named (arena: words) (count i: nat) : prop =
  node_tag (node_word arena i 0) = tag_lrat_discharge ==> U32.v (node_word arena i 2) < count

let rec discharges_named (arena: words) (n count: U32.t) (i j: nat)
  : Lemma (requires check_discharges arena n count i = ok /\ i <= j /\ j < U32.v n)
          (ensures discharge_named arena (U32.v count) j)
          (decreases (j - i))
  = check_discharges_unfold arena n count i;
    if i < j then discharges_named arena n count (i + 1) j

/// If the kernel accepts, the initial clauses of every obligation are unsatisfiable, and every LRAT
/// Discharge node names one of those obligations. That the clauses are the node's goal is Stage 5.
let accepted_obligations_refuted (b: bytes) (scratch_len: nat)
  : Lemma (requires verify b scratch_len = ok)
          (ensures sized b /\
            (let count = (obligations (lrat_section b) 0 0).count in
             (forall (id: nat). id < count ==>
                refuted (lrat_section b) (nth_start (lrat_section b) 0 0 id) id) /\
             (forall (i: nat). i < U32.v (parse_header b).node_count ==>
                discharge_named (arena_section b) count i)))
  = header_status_sized b scratch_len;
    let lrat = lrat_section b in
    let count = (obligations lrat 0 0).count in
    let n = (parse_header b).node_count in
    obligations_count lrat 0 0;
    let named (i: nat) : Lemma (i < U32.v n ==> discharge_named (arena_section b) count i) =
      if i < U32.v n then discharges_named (arena_section b) n (U32.uint_to_t count) 0 i in
    let sound (id: nat) : Lemma (id < count ==> refuted lrat (nth_start lrat 0 0 id) id) =
      if id < count then stream_sound lrat id in
    FStar.Classical.forall_intro named;
    FStar.Classical.forall_intro sound
