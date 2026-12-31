import type { Page } from "playwright-core";

export interface SnapshotElement {
  readonly tag: string;
  readonly classes: readonly string[];
  readonly attributes: Readonly<Record<string, string>>;
  readonly style: Readonly<Record<string, string>>;
  readonly children: readonly (SnapshotElement | string)[];
}

export interface DiagramSnapshot {
  readonly title: string;
  readonly root: SnapshotElement;
  readonly frame: {
    readonly background: string;
    readonly radius: number;
    readonly paddingX: number;
    readonly paddingY: number;
  };
}

export const CAPTURED_STYLES = [
  "fill",
  "stroke",
  "stroke-width",
  "stroke-linecap",
  "stroke-linejoin",
  "stroke-dasharray",
  "font-family",
  "font-size",
  "font-style",
  "font-weight",
  "letter-spacing",
  "text-anchor",
  "text-transform",
  "opacity",
] as const;

export function captureDiagram(page: Page): Promise<DiagramSnapshot> {
  return page.evaluate(readDiagram, [...CAPTURED_STYLES]);
}

function readDiagram(styleNames: string[]): DiagramSnapshot {
  const visit = (el: Element): SnapshotElement => {
    const computed = getComputedStyle(el);
    return {
      tag: el.tagName,
      classes: [...el.classList],
      attributes: Object.fromEntries(Array.from(el.attributes, (a) => [a.name, a.value])),
      style: Object.fromEntries(styleNames.map((name) => [name, computed.getPropertyValue(name)])),
      children: Array.from(el.childNodes).flatMap((child): (SnapshotElement | string)[] => {
        if (child instanceof Element) return [visit(child)];
        const text = child.nodeType === Node.TEXT_NODE ? (child.textContent ?? "").trim() : "";
        return text === "" ? [] : [text];
      }),
    };
  };
  const svg = document.querySelector("#arch-svg")!;
  const shell = getComputedStyle(document.querySelector("#diagram-zone")!);
  return {
    title: document.title,
    root: visit(svg),
    frame: {
      background: shell.backgroundColor,
      radius: Number.parseFloat(shell.borderTopLeftRadius),
      paddingX: Number.parseFloat(shell.paddingLeft),
      paddingY: Number.parseFloat(shell.paddingTop),
    },
  };
}
