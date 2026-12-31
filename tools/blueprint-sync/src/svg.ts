import { toHexColor } from "./color.ts";
import { fitLabels } from "./fit-labels.ts";
import { escapeXml } from "./markdown.ts";
import type { DiagramSnapshot, SnapshotElement } from "./snapshot.ts";

type Attributes = Record<string, string>;

const ALLOWED_TAGS = new Set([
  "svg", "defs", "marker", "g", "path", "line", "polyline", "polygon", "rect", "circle", "ellipse", "text", "tspan",
]);
const STRIPPED_TAGS = new Set(["script", "style", "foreignObject", "title", "desc"]);
const ALLOWED_ATTRIBUTES = new Set([
  "viewBox", "refX", "refY", "markerUnits", "markerWidth", "markerHeight", "orient", "transform", "x", "y",
  "x1", "y1", "x2", "y2", "dx", "dy", "cx", "cy", "r", "rx", "ry", "width", "height", "d", "points",
  "marker-start", "marker-mid", "marker-end", "textLength", "lengthAdjust",
]);
const INITIAL_PAINT: Attributes = {
  fill: "#000000",
  "fill-opacity": "1",
  stroke: "none",
  "stroke-opacity": "1",
  "stroke-width": "1",
  "stroke-linecap": "butt",
  "stroke-linejoin": "miter",
  "stroke-dasharray": "none",
  "letter-spacing": "normal",
  "text-anchor": "start",
};
const FORBIDDEN: readonly (readonly [string, RegExp])[] = [
  ["<script>", /<script/i],
  ["<style>", /<style/i],
  ["<foreignObject>", /<foreignObject/i],
  ["event handler", /\son[a-z]+\s*=/i],
  ["CSS variable", /var\(|--[a-z-]+\s*:/i],
  ["non-local url()", /url\((?!#)/i],
  ["link or import", /\b(?:href|src)\s*=|@import/i],
  ["external URL", /(?<!xmlns=")\b(?:https?|data|javascript):/i],
];

export function renderStaticSvg(snapshot: DiagramSnapshot): string {
  const { root, frame, title } = snapshot;
  const box = framedBox(snapshot);
  const paint = resolvePaint(root);
  const attributes = {
    xmlns: "http://www.w3.org/2000/svg",
    viewBox: `${box.x} ${box.y} ${box.width} ${box.height}`,
    width: box.width,
    height: box.height,
    role: "img",
    "aria-label": title,
    ...changedPaint(paint, INITIAL_PAINT),
  };
  const background = { ...box, rx: String(frame.radius), fill: toHexColor(frame.background).hex };
  const svg = [
    '<?xml version="1.0" encoding="UTF-8"?>',
    `<svg${serialize(attributes)}>`,
    `  <title>${escapeXml(title)}</title>`,
    `  <rect${serialize(background)}/>`,
    ...renderChildren(fitLabels(root), paint, 1),
    "</svg>",
    "",
  ].join("\n");
  assertStaticSvg(svg);
  return svg;
}

export function assertStaticSvg(svg: string): void {
  const violations = FORBIDDEN.filter(([, pattern]) => pattern.test(svg)).map(([name]) => name);
  if (violations.length > 0) throw new Error(`Static SVG contains: ${violations.join(", ")}`);
}

function renderChildren(element: SnapshotElement, paint: Attributes, depth: number): string[] {
  return element.children
    .filter((child) => typeof child !== "string")
    .flatMap((child) => renderElement(child, paint, depth));
}

function renderElement(element: SnapshotElement, inherited: Attributes, depth: number): string[] {
  if (STRIPPED_TAGS.has(element.tag)) return [];
  if (!ALLOWED_TAGS.has(element.tag)) throw new Error(`Unsupported SVG element <${element.tag}>`);
  const paint = resolvePaint(element);
  const indent = "  ".repeat(depth);
  const open = `${indent}<${element.tag}${serialize({
    ...allowedAttributes(element),
    ...changedPaint(paint, inherited),
    ...elementOpacity(element),
  })}`;
  if (element.children.length === 0) return [`${open}/>`];
  if (element.tag === "text" || element.tag === "tspan") {
    return [`${open}>${renderText(element, paint)}</${element.tag}>`];
  }
  return [`${open}>`, ...renderChildren(element, paint, depth + 1), `${indent}</${element.tag}>`];
}

function renderText(element: SnapshotElement, paint: Attributes): string {
  return element.children
    .map((child) => {
      if (typeof child !== "string") return renderElement(child, paint, 0).join("");
      const uppercase = element.style["text-transform"] === "uppercase";
      return escapeXml(uppercase ? child.toUpperCase() : child);
    })
    .join("");
}

function allowedAttributes(element: SnapshotElement): Attributes {
  const entries = Object.entries(element.attributes).filter(
    ([name]) => ALLOWED_ATTRIBUTES.has(name) || (name === "id" && element.tag === "marker"),
  );
  return Object.fromEntries(entries);
}

function elementOpacity(element: SnapshotElement): Attributes {
  const opacity = element.style.opacity;
  return opacity === undefined || opacity === "1" ? {} : { opacity };
}

function resolvePaint(element: SnapshotElement): Attributes {
  const { style } = element;
  const resolved: Attributes = {
    ...resolveColor("fill", style.fill ?? "none"),
    ...resolveColor("stroke", style.stroke ?? "none"),
  };
  for (const name of Object.keys(style)) {
    if (["fill", "stroke", "opacity", "text-transform"].includes(name)) continue;
    resolved[name] = (style[name] ?? "").replaceAll(/([\d.]+)px/g, "$1").replaceAll('"', "'");
  }
  return resolved;
}

function resolveColor(name: "fill" | "stroke", computed: string): Attributes {
  if (computed === "none") return { [name]: "none", [`${name}-opacity`]: "1" };
  const { hex, opacity } = toHexColor(computed);
  if (opacity === 0) return { [name]: "none", [`${name}-opacity`]: "1" };
  return { [name]: hex, [`${name}-opacity`]: String(opacity) };
}

function changedPaint(paint: Attributes, inherited: Attributes): Attributes {
  return Object.fromEntries(Object.entries(paint).filter(([name, value]) => inherited[name] !== value));
}

function framedBox({ root, frame }: DiagramSnapshot): Record<"x" | "y" | "width" | "height", string> {
  const [x, y, width, height] = parseViewBox(root);
  return {
    x: String(x - frame.paddingX),
    y: String(y - frame.paddingY),
    width: String(width + 2 * frame.paddingX),
    height: String(height + 2 * frame.paddingY),
  };
}

function parseViewBox(root: SnapshotElement): [number, number, number, number] {
  const parts = (root.attributes.viewBox ?? "").split(/[\s,]+/).map(Number);
  const [x, y, width, height] = parts;
  if (parts.length !== 4 || parts.some(Number.isNaN)) throw new Error("#arch-svg has no valid viewBox");
  return [x!, y!, width!, height!];
}

function serialize(attributes: Attributes): string {
  return Object.entries(attributes)
    .map(([name, value]) => ` ${name}="${escapeXml(value)}"`)
    .join("");
}
