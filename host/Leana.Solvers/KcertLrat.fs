/// The constants of the `.kcert` v1.0 Section 3 LRAT stream.
module Leana.Solvers.KcertLrat

/// The largest `max_var_id` an obligation may declare.
[<Literal>]
let MaxVariableId = 262_144

/// The largest clause ID: every ID is below 2^31, because bit 31 marks a RAT hint.
[<Literal>]
let MaxClauseId = 0x7FFFFFFF

/// The most words Section 3 can hold, and so the most one obligation can hold.
[<Literal>]
let MaxSectionWords = 4_194_304

/// The bit that marks a hint as a RAT witness instead of a RUP antecedent.
[<Literal>]
let RatMarker = 0x80000000u

/// The `op_word` of an Add Clause step.
[<Literal>]
let AddClauseOp = 1u

/// The `op_word` of a Delete Clause step.
[<Literal>]
let DeleteClauseOp = 2u
