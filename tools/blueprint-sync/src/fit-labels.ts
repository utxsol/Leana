import { config } from "./config.ts";
import type { SnapshotElement } from "./snapshot.ts";

// Web fonts cannot load inside an embedded SVG, so label widths are pinned here instead of measured.
export function fitLabels(element: SnapshotElement): SnapshotElement {
  if (element.classes.includes("edge-pill-group")) return widenPill(element);
  if (element.classes.includes("arch-node")) return clampNodeText(element);
  return mapElements(element, fitLabels);
}

function widenPill(group: SnapshotElement): SnapshotElement {
  const widths = childrenOf(group, "text").map(nominalWidth);
  const needed = Math.max(0, ...widths) + 2 * config.labelFit.paddingPx;
  return mapElements(group, (child) => {
    if (child.tag === "text") return withAttributes(child, { textLength: nominalWidth(child) });
    const width = Number(child.attributes.width);
    if (child.tag !== "rect" || width >= needed) return child;
    const x = Number(child.attributes.x) - (needed - width) / 2;
    return withAttributes(child, { x, width: needed });
  });
}

function clampNodeText(node: SnapshotElement): SnapshotElement {
  const box = childrenOf(node, "rect")[0];
  if (!box) return node;
  const available = Number(box.attributes.width) - 2 * config.labelFit.paddingPx;
  return mapElements(node, (child) =>
    child.tag === "text" && isMonospace(child) && nominalWidth(child) > available
      ? withAttributes(child, { textLength: available, lengthAdjust: "spacingAndGlyphs" })
      : child,
  );
}

function nominalWidth(text: SnapshotElement): number {
  const length = [...text.children.join("")].length;
  return length * config.labelFit.monospaceAdvanceEm * Number.parseFloat(text.style["font-size"] ?? "0");
}

function isMonospace(text: SnapshotElement): boolean {
  return /\bmonospace\b/.test(text.style["font-family"] ?? "");
}

function childrenOf(element: SnapshotElement, tag: string): SnapshotElement[] {
  return element.children.filter((child) => typeof child !== "string").filter((child) => child.tag === tag);
}

function mapElements(
  element: SnapshotElement,
  transform: (child: SnapshotElement) => SnapshotElement,
): SnapshotElement {
  const children = element.children.map((child) => (typeof child === "string" ? child : transform(child)));
  return { ...element, children };
}

function withAttributes(
  element: SnapshotElement,
  extra: Readonly<Record<string, string | number>>,
): SnapshotElement {
  const formatted = Object.entries(extra).map(([name, value]) => [
    name,
    typeof value === "number" ? String(Number(value.toFixed(2))) : value,
  ]);
  return { ...element, attributes: { ...element.attributes, ...Object.fromEntries(formatted) } };
}
