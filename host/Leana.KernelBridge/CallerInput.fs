namespace Leana.KernelBridge

open Leana.Wire

/// A certificate as separate arrays, straight from a caller. Any array may be missing, may disagree
/// with the counts in the header, and may be changed by the caller at any time.
type CertificateSlices =
    {
        /// The 16 header words exactly as they appear on the wire.
        HeaderWords: uint32[] | null
        ArenaWords: uint32[] | null
        AuxPoolWords: uint32[] | null
        LratWords: uint32[] | null
        SbpfWords: uint32[] | null
    }

module CertificateSlices =

    let ofContainer (container: Container) : CertificateSlices =
        { HeaderWords = container.HeaderWords
          ArenaWords = container.Sections.Arena
          AuxPoolWords = container.Sections.AuxPool
          LratWords = container.Sections.Lrat
          SbpfWords = container.Sections.Sbpf }

/// What a caller may hand to the firewall.
type CallerInput =
    /// A whole `.kcert` file.
    | FileBytes of bytes: (byte[] | null)
    | Slices of CertificateSlices

/// Why the firewall refused the caller's arrays (0x0601).
type SliceFault =
    | MissingFile
    | MissingSlice of WireSection
    | WrongHeaderLength of words: int
    | LengthDisagreesWithHeader of section: WireSection * declaredWords: uint64 * actualWords: int
