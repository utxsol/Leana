import { describe, expect, test } from "bun:test";
import { toHexColor } from "../src/color.ts";
import { config } from "../src/config.ts";
import { escapeMarkdown } from "../src/markdown.ts";
import { indexByFrequency } from "../src/palette.ts";
import { replaceRegion } from "../src/readme.ts";
import { assertStaticSvg, renderStaticSvg } from "../src/svg.ts";
import type { SnapshotElement } from "../src/snapshot.ts";

const { start, end } = config.markers;
const region = `${start}\nnew\n${end}`;

function element(tag: string, children: SnapshotElement[] = [], attributes = {}): SnapshotElement {
  return { tag, classes: [], attributes, style: { fill: "none", stroke: "none" }, children };
}

function render(...children: SnapshotElement[]): string {
  const frame = { background: "rgb(255, 255, 255)", radius: 0, paddingX: 0, paddingY: 0 };
  return renderStaticSvg({ title: "T & U", root: element("svg", children, { viewBox: "0 0 10 10" }), frame });
}

describe("replaceRegion", () => {
  test("replaces only the marked region", () => {
    expect(replaceRegion(`a\n${start}\nold\n${end}\nb\n`, region)).toBe(`a\n${region}\nb\n`);
  });

  test("inserts below the title when no markers exist", () => {
    expect(replaceRegion("# Leana", region)).toBe(`# Leana\n\n${region}\n`);
    expect(replaceRegion("Text\n", region)).toBe(`${region}\n\nText\n`);
  });

  test.each([start, end, `${end}\n${start}`, `${region}\n${region}`])("rejects malformed markers", (readme) => {
    expect(() => replaceRegion(readme, region)).toThrow("exactly one ordered pair");
  });
});

describe("static SVG", () => {
  test("strips scripts, styles, foreignObject, handlers and links", () => {
    const hostile = { onclick: "x()", href: "https://example.com", style: "fill:var(--a)", x: "1" };
    const svg = render(element("script"), element("style"), element("foreignObject"), element("rect", [], hostile));
    expect(svg).toContain('<rect x="1"/>');
    expect(svg).not.toMatch(/script|style|foreignObject|onclick|example/);
  });

  test("rejects elements it cannot export", () => {
    expect(() => render(element("image"))).toThrow("Unsupported SVG element <image>");
  });

  test.each([
    "<script/>",
    '<g onload="x"/>',
    '<g fill="var(--a)"/>',
    '<g fill="url(https://a.b)"/>',
    '<a href="#x"/>',
    "<style>@import 'x'</style>",
  ])("assertion flags %s", (svg) => {
    expect(() => assertStaticSvg(svg)).toThrow("Static SVG contains");
  });
});

test("computed colors become hex plus opacity", () => {
  expect(toHexColor("rgba(0, 0, 0, 0.62)")).toEqual({ hex: "#000000", opacity: 0.62 });
  expect(toHexColor("color(srgb 1 0 0.5 / 0.5)")).toEqual({ hex: "#ff0080", opacity: 0.5 });
  expect(() => toHexColor("oklch(0.5 0.1 20)")).toThrow("Unsupported computed color");
});

test("table cells cannot break out of Markdown", () => {
  expect(escapeMarkdown("a | b_c *d* <e>\nf")).toBe("a \\| b\\_c \\*d\\* \\<e\\> f");
});

test("palette keeps frequent colors exact and maps rare ones to the nearest", () => {
  const white = [253, 252, 252, 255];
  const blue = [49, 134, 255, 255];
  const nearBlue = [50, 134, 250, 255];
  const { palette, indexed } = indexByFrequency(Uint8Array.from([white, white, blue, blue, nearBlue].flat()), 2);
  expect(palette).toHaveLength(2);
  expect(palette[indexed[0]!]).toEqual([253, 252, 252]);
  expect(palette[indexed[4]!]).toEqual([49, 134, 255]);
});
