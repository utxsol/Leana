namespace Leana.Wire

open System
open System.Security.Cryptography

/// The four payload sections as flat words, with no claim that their contents are valid.
type Sections =
    { Arena: uint32[]
      AuxPool: uint32[]
      Lrat: uint32[]
      Sbpf: uint32[] }

/// A framed certificate as flat words: the 16 header words exactly as they appear on the wire,
/// followed by the sections.
type Container =
    { HeaderWords: uint32[]
      Sections: Sections }

/// The header fields that cannot be computed from the sections.
type HeaderChoice =
    { MinorVersion: uint16
      FeatureFlags: uint32
      RootTheoremId: uint32 }

module Container =

    let private inFileOrder (sections: Sections) : uint32[] list =
        [ sections.Arena; sections.AuxPool; sections.Lrat; sections.Sbpf ]

    let private payloadBytes (sections: Sections) : byte[] =
        sections |> inFileOrder |> Array.concat |> Words.toBytes

    /// The digest words are the 32 digest bytes in their standard SHA-256 order, read as words.
    let private payloadDigest (sections: Sections) : uint32[] =
        let digest = SHA256.HashData(payloadBytes sections)
        Words.ofBytes (ReadOnlySpan digest)

    /// Frames the sections: fills in the counts and the payload digest.
    let seal (choice: HeaderChoice) (sections: Sections) : Container =
        let fields =
            [| Layout.Magic
               uint32 Layout.MajorVersion ||| (uint32 choice.MinorVersion <<< 16)
               choice.FeatureFlags
               choice.RootTheoremId
               uint32 (sections.Arena.Length / Layout.NodeWords)
               uint32 sections.AuxPool.Length
               uint32 sections.Lrat.Length
               uint32 sections.Sbpf.Length |]

        { HeaderWords = Array.append fields (payloadDigest sections)
          Sections = sections }

    let toBytes (container: Container) : byte[] =
        container.HeaderWords :: inFileOrder container.Sections
        |> Array.concat
        |> Words.toBytes
