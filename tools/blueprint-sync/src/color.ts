export interface StaticColor {
  readonly hex: string;
  readonly opacity: number;
}

const RGB = /^rgba?\(([\d.]+), ([\d.]+), ([\d.]+)(?:, ([\d.]+))?\)$/;
const SRGB = /^color\(srgb ([\d.]+) ([\d.]+) ([\d.]+)(?: \/ ([\d.]+))?\)$/;
const CHANNEL_MAX = 255;

export function toHexColor(computed: string): StaticColor {
  const rgb = RGB.exec(computed);
  if (rgb) return fromChannels(rgb.slice(1, 4).map(Number), rgb[4]);
  const srgb = SRGB.exec(computed);
  if (srgb) return fromChannels(srgb.slice(1, 4).map((c) => Number(c) * CHANNEL_MAX), srgb[4]);
  throw new Error(`Unsupported computed color: ${computed}`);
}

function fromChannels(channels: readonly number[], alpha: string | undefined): StaticColor {
  const hex = channels.map((c) => Math.round(c).toString(16).padStart(2, "0")).join("");
  return { hex: `#${hex}`, opacity: alpha === undefined ? 1 : Number(alpha) };
}
