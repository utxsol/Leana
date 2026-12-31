/// Wire constants and status codes of `.kcert` v1.0 (docs/.kcert.md sections 2, 4, 5 and 7).
module Leana.Types

module U32 = FStar.UInt32

(* Section 7: kernel status codes reachable in Stages 1-4. *)
[@@CMacro] let ok : U32.t = 0x0000ul
[@@CMacro] let err_hdr_truncated : U32.t = 0x0101ul
[@@CMacro] let err_hdr_bad_magic : U32.t = 0x0102ul
[@@CMacro] let err_hdr_unsupported_version : U32.t = 0x0103ul
[@@CMacro] let err_hdr_reserved_bits : U32.t = 0x0104ul
[@@CMacro] let err_hdr_length_mismatch : U32.t = 0x0105ul
[@@CMacro] let err_hdr_capacity_exceeded : U32.t = 0x0106ul
[@@CMacro] let err_hdr_flag_section_conflict : U32.t = 0x0107ul
[@@CMacro] let err_hdr_sha256_mismatch : U32.t = 0x0108ul
[@@CMacro] let err_arena_empty_or_bad_root : U32.t = 0x0201ul
[@@CMacro] let err_arena_unknown_tag : U32.t = 0x0202ul
[@@CMacro] let err_arena_reserved_node_bits : U32.t = 0x0203ul
[@@CMacro] let err_arena_acyclicity_violation : U32.t = 0x0204ul
[@@CMacro] let err_arena_hash32_mismatch : U32.t = 0x0205ul
[@@CMacro] let err_aux_malformed_record : U32.t = 0x0206ul
[@@CMacro] let err_aux_bad_offset : U32.t = 0x0207ul
[@@CMacro] let err_aux_noncanonical_literal : U32.t = 0x0208ul
[@@CMacro] let err_lrat_truncated_stream : U32.t = 0x0401ul
[@@CMacro] let err_lrat_bad_obligation_id : U32.t = 0x0402ul
[@@CMacro] let err_lrat_bad_op_or_var : U32.t = 0x0403ul
[@@CMacro] let err_lrat_clause_id_order : U32.t = 0x0404ul
[@@CMacro] let err_lrat_rup_failed : U32.t = 0x0405ul
[@@CMacro] let err_lrat_rat_failed : U32.t = 0x0406ul
[@@CMacro] let err_lrat_no_empty_clause : U32.t = 0x0407ul

(* Section 2: header layout and hard ceilings. *)
[@@CMacro] let header_words : U32.t = 16ul
[@@CMacro] let digest_word_index : U32.t = 8ul
[@@CMacro] let digest_words : U32.t = 8ul
[@@CMacro] let magic : U32.t = 0x43414E4Cul
[@@CMacro] let supported_major_version : U32.t = 1ul
[@@CMacro] let max_node_count : U32.t = 1048576ul
[@@CMacro] let max_aux_pool_words : U32.t = 2097152ul
[@@CMacro] let max_lrat_words : U32.t = 4194304ul
[@@CMacro] let max_sbpf_words : U32.t = 262144ul
[@@CMacro] let min_sbpf_words : U32.t = 8ul
[@@CMacro] let words_per_node : U32.t = 4ul

(* Section 2: feature flags. *)
[@@CMacro] let has_lrat : U32.t = 1ul
[@@CMacro] let has_sbpf_v3 : U32.t = 2ul
[@@CMacro] let linear_qtt_strict : U32.t = 4ul
[@@CMacro] let has_x64_metadata : U32.t = 8ul
[@@CMacro] let first_reserved_flag : U32.t = 16ul

(* Section 3: Arena node tags. *)
[@@CMacro] let tag_universe : U32.t = 0x01ul
[@@CMacro] let tag_var : U32.t = 0x02ul
[@@CMacro] let tag_pi : U32.t = 0x03ul
[@@CMacro] let tag_lambda : U32.t = 0x04ul
[@@CMacro] let tag_app : U32.t = 0x05ul
[@@CMacro] let tag_let : U32.t = 0x06ul
[@@CMacro] let tag_bitvec_type : U32.t = 0x07ul
[@@CMacro] let tag_bitvec_literal : U32.t = 0x08ul
[@@CMacro] let tag_bitvec_op : U32.t = 0x09ul
[@@CMacro] let tag_linear_region : U32.t = 0x0Aul
[@@CMacro] let tag_inductive : U32.t = 0x0Bul
[@@CMacro] let tag_lrat_discharge : U32.t = 0x0Cul
[@@CMacro] let tag_sbpf_anchor : U32.t = 0x0Dul
[@@CMacro] let max_multiplicity : U32.t = 2ul
[@@CMacro] let max_bitvec_width : U32.t = 64ul

(* Section 4: auxiliary record kinds. `kind_none` marks a word that starts no record. *)
[@@CMacro] let kind_none : U32.t = 0x0000ul
[@@CMacro] let kind_bv64_lit : U32.t = 0x0001ul
[@@CMacro] let kind_ind_desc : U32.t = 0x0002ul
[@@CMacro] let kind_sbpf_region : U32.t = 0x0003ul
[@@CMacro] let kind_sbpf_lower_map : U32.t = 0x0004ul
[@@CMacro] let kind_x64_lower_map : U32.t = 0x0005ul
[@@CMacro] let kind_loop_bound : U32.t = 0x0006ul
[@@CMacro] let kind_rodata_data : U32.t = 0x0007ul
[@@CMacro] let kind_lockstep_witness : U32.t = 0x0008ul
[@@CMacro] let bv64_lit_words : U32.t = 2ul
[@@CMacro] let ind_desc_fixed_words : U32.t = 2ul
[@@CMacro] let fixed_record_words : U32.t = 4ul

(* Section 5: binary LRAT. *)
[@@CMacro] let max_var_ceiling : U32.t = 262144ul
[@@CMacro] let op_add : U32.t = 1ul
[@@CMacro] let op_delete : U32.t = 2ul
[@@CMacro] let marker_bit : U32.t = 0x80000000ul

let has_flag (flags bit: U32.t) : bool = U32.logand flags bit <> 0ul
