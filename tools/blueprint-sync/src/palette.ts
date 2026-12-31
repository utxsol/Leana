export type Rgb = readonly [number, number, number];

export interface IndexedImage {
  readonly palette: readonly Rgb[];
  readonly indexed: Uint8Array;
}

const BYTES_PER_PIXEL = 4;

// Keeps the most frequent colors exact; general-purpose quantizers tint the blueprint's near-white surfaces.
export function indexByFrequency(rgba: Uint8Array, maxColors: number): IndexedImage {
  const pixels = Uint32Array.from({ length: rgba.length / BYTES_PER_PIXEL }, (_, i) => {
    const offset = i * BYTES_PER_PIXEL;
    return (rgba[offset]! << 16) | (rgba[offset + 1]! << 8) | rgba[offset + 2]!;
  });
  const counts = new Map<number, number>();
  for (const pixel of pixels) counts.set(pixel, (counts.get(pixel) ?? 0) + 1);
  const ranked = [...counts].sort(([a, x], [b, y]) => y - x || a - b).map(([color]) => color);
  const palette = ranked.slice(0, maxColors).map(unpack);
  const indexOf = new Map(ranked.map((color, i) => [color, i < maxColors ? i : nearest(palette, unpack(color))]));
  return { palette, indexed: Uint8Array.from(pixels, (pixel) => indexOf.get(pixel)!) };
}

function unpack(color: number): Rgb {
  return [color >> 16, (color >> 8) & 0xff, color & 0xff];
}

function nearest(palette: readonly Rgb[], [r, g, b]: Rgb): number {
  const distances = palette.map(([pr, pg, pb]) => (pr - r) ** 2 + (pg - g) ** 2 + (pb - b) ** 2);
  return distances.indexOf(Math.min(...distances));
}
