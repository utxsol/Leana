namespace Leana.Corpus

open System
open Leana.Wire

/// SplitMix64. Written out so that a seed gives the same inputs on every runtime version.
type SplitMix64(seed: uint64) =

    let mutable state = seed

    member _.Next() : uint64 =
        state <- state + 0x9E3779B97F4A7C15UL
        let first = (state ^^^ (state >>> 30)) * 0xBF58476D1CE4E5B9UL
        let second = (first ^^^ (first >>> 27)) * 0x94D049BB133111EBUL
        second ^^^ (second >>> 31)

    /// A value from 0 up to but not including `bound`.
    member this.Below(bound: int) : int = int (this.Next() % uint64 bound)

    member this.Pick(items: 'a[]) : 'a = items[this.Below items.Length]

/// Structure-aware mutation of valid certificates.
module Mutator =

    /// Share of runs, in percent, whose hash32 and digest are recomputed after mutation.
    [<Literal>]
    let private ResealedPercent = 80

    [<Literal>]
    let private MaxEdits = 4

    let private seeds: Draft[] =
        [| Baselines.minimal
           Baselines.terms
           Baselines.proof
           Baselines.program
           Baselines.x64
           Draft.ofCertificate Baselines.everythingCertificate
           LratStream.baseline LratStream.soundSquare
           LratStream.baseline LratStream.soundRat |]

    let private boundaryWords: uint32[] =
        [| 0u
           1u
           2u
           3u
           LratOp.RatMarkerBit
           0x7FFFFFFFu
           0xFFFFFFFFu
           uint32 Layout.MaxNodeCount
           uint32 Layout.MaxNodeCount + 1u
           Layout.MaxLratVarId
           Layout.MaxLratVarId + 1u |]

    let private mutateWord (random: SplitMix64) (word: uint32) : uint32 =
        match random.Below 4 with
        | 0 -> word ^^^ (1u <<< random.Below 32)
        | 1 -> word + 1u
        | 2 -> word - 1u
        | _ -> random.Pick boundaryWords

    let private mutateOneWord (random: SplitMix64) (words: uint32[]) : uint32[] =
        let index = random.Below words.Length
        Array.updateAt index (mutateWord random words[index]) words

    let private swapWords (random: SplitMix64) (words: uint32[]) : uint32[] =
        let first = random.Below words.Length
        let second = random.Below words.Length

        words
        |> Array.updateAt first words[second]
        |> Array.updateAt second words[first]

    let private resize (random: SplitMix64) (unit: int) (words: uint32[]) : uint32[] =
        let size = min unit words.Length
        let start = random.Below(words.Length / size) * size

        if random.Below 2 = 0 then
            Array.removeManyAt start size words
        else
            Array.insertManyAt start (Array.sub words start size) words

    /// `unit` is the smallest number of words the section can grow or shrink by.
    let private mutateSection (random: SplitMix64) (unit: int) (words: uint32[]) : uint32[] =
        if words.Length = 0 then
            words
        else
            match random.Below 6 with
            | 0 -> swapWords random words
            | 1 -> resize random unit words
            | _ -> mutateOneWord random words

    let private mutateSections (random: SplitMix64) (draft: Draft) : Draft =
        let sections = draft.Sections

        let changed =
            match random.Below 4 with
            | 0 ->
                { sections with
                    Arena = mutateSection random Layout.NodeWords sections.Arena }
            | 1 ->
                { sections with
                    AuxPool = mutateSection random 1 sections.AuxPool }
            | 2 ->
                { sections with
                    Lrat = mutateSection random 1 sections.Lrat }
            | _ ->
                { sections with
                    Sbpf = mutateSection random 1 sections.Sbpf }

        { draft with Sections = changed }

    let private mutateHeader (random: SplitMix64) (draft: Draft) : Edit =
        let index = random.Below Layout.HeaderWords
        let header = Words.ofBytes (ReadOnlySpan(Draft.build draft [], 0, Layout.HeaderBytes))
        HeaderWord(index, mutateWord random header[index])

    let private mutateBytes (random: SplitMix64) (bytes: byte[]) : byte[] =
        match random.Below 3 with
        | 0 -> Array.truncate (random.Below(bytes.Length + 1)) bytes
        | 1 -> Array.append bytes (Array.init (1 + random.Below 8) (fun _ -> byte (random.Next())))
        | _ ->
            let index = random.Below bytes.Length
            Array.updateAt index (bytes[index] ^^^ (1uy <<< random.Below 8)) bytes

    let private rawMutation (random: SplitMix64) (draft: Draft) : byte[] =
        let edits =
            if random.Below 2 = 0 then
                [ mutateHeader random draft ]
            else
                [ FileBytes(mutateBytes random) ]

        Draft.build draft edits

    /// The next hostile input of this generator's sequence.
    let next (random: SplitMix64) : byte[] =
        let draft = random.Pick seeds

        if random.Below 100 < ResealedPercent then
            let edits = 1 + random.Below MaxEdits
            let mutated = Seq.fold (fun draft _ -> mutateSections random draft) draft (seq { 1..edits })
            Draft.build mutated []
        else
            rawMutation random draft
