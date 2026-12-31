namespace Leana.LLIR

/// The `.rodata` section both targets emit: each constant at its offset, zeros between.
module Rodata =
    /// Bytes up to the end of the last constant.
    let size (symbols: RodataSymbol list) : uint64 =
        symbols
        |> List.fold (fun size symbol -> max size (uint64 symbol.Offset + uint64 symbol.Bytes.Length)) 0UL

    /// Requires `size` within `Limits.MaxRodataBytes`, which `Validator` guarantees.
    let image (symbols: RodataSymbol list) : byte array =
        let section = Array.zeroCreate<byte> (int (size symbols))

        for symbol in symbols do
            Array.blit (Array.ofList symbol.Bytes) 0 section (int symbol.Offset) symbol.Bytes.Length

        section
