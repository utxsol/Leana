import type { Page } from "playwright-core";
import { toHexColor } from "./color.ts";
import type { Blueprint, BlueprintNode, Edge, View, ZoneStyle } from "./model.ts";

export async function extractBlueprint(page: Page): Promise<Blueprint> {
  const title = await page.title();
  if (title === "") throw new Error("The blueprint has no <title>");
  const nodes = await page.evaluate(readNodes);
  const views = await page.evaluate(readViews);
  assertConsistent(nodes, views);
  return { title, nodes, views, zoneStyles: await extractZoneStyles(page, nodes) };
}

function readNodes(): BlueprintNode[] {
  const textOf = (root: ParentNode, selector: string): string =>
    root.querySelector(selector)?.textContent?.trim() ?? "";
  return Array.from(document.querySelectorAll<SVGGElement>(".arch-node"), (node) => {
    node.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    return {
      id: node.dataset.id ?? "",
      title: textOf(node, ".node-title"),
      caption: textOf(node, ".node-sub"),
      name: textOf(document, "#insp-title"),
      tier: textOf(document, "#insp-tier"),
      trustZone: textOf(document, "#insp-trust"),
      contract: Array.from(document.querySelectorAll(".inspector-cell"), (cell) => ({
        label: textOf(cell, ".inspector-label"),
        value: textOf(cell, ".inspector-value"),
      })),
    };
  });
}

function readViews(): View[] {
  const tabs = Array.from(document.querySelectorAll<HTMLElement>('.filter-bar [role="tab"]'));
  const keyOf = (el: SVGElement): string => `${el.dataset.from}>${el.dataset.to}`;
  const labels = new Map(
    Array.from(document.querySelectorAll<SVGGElement>(".edge-pill-group"), (pill) => [
      keyOf(pill),
      pill.textContent?.trim() ?? "",
    ]),
  );
  const readEdge = (el: SVGElement): Edge => ({
    from: el.dataset.from ?? "",
    to: el.dataset.to ?? "",
    label: labels.get(keyOf(el)) ?? null,
  });
  const visible = (selector: string): SVGElement[] =>
    Array.from(document.querySelectorAll<SVGElement>(`${selector}:not(.is-dimmed)`));
  const views = tabs.map((tab) => {
    tab.click();
    return {
      id: tab.dataset.flow ?? "",
      label: tab.textContent?.trim() ?? "",
      description: document.querySelector("#insp-hint")?.textContent?.trim() ?? "",
      nodeIds: visible(".arch-node").map((node) => node.dataset.id ?? ""),
      edges: visible(".arch-edge").map(readEdge),
    };
  });
  tabs[0]?.click();
  return views;
}

function assertConsistent(nodes: readonly BlueprintNode[], views: readonly View[]): void {
  if (nodes.length === 0) throw new Error("No .arch-node elements found in the blueprint");
  if (views.length === 0) throw new Error("No filter tabs found in the blueprint");
  for (const node of nodes) {
    const fields = [node.id, node.title, node.name, node.tier, node.trustZone];
    const contract = node.contract.flatMap((field) => [field.label, field.value]);
    if (contract.length === 0 || [...fields, ...contract].includes("")) {
      throw new Error(`Node "${node.id}" is missing inspector metadata`);
    }
  }
  for (const view of views) {
    const ids = new Set(view.nodeIds);
    const dangling = view.edges.find((edge) => !ids.has(edge.from) || !ids.has(edge.to));
    if (dangling) {
      throw new Error(`View "${view.label}" shows ${dangling.from} -> ${dangling.to} without both nodes`);
    }
  }
}

async function extractZoneStyles(
  page: Page,
  nodes: readonly BlueprintNode[],
): Promise<Record<string, ZoneStyle>> {
  const byId = await page.evaluate(() =>
    Array.from(document.querySelectorAll<SVGGElement>(".arch-node"), (node) => {
      const box = getComputedStyle(node.querySelector(".node-box")!);
      const title = getComputedStyle(node.querySelector(".node-title")!);
      return [
        node.dataset.id ?? "",
        { fill: box.fill, stroke: box.stroke, dash: box.strokeDasharray, text: title.fill },
      ] as const;
    }),
  );
  const raw = new Map(byId);
  const styles: Record<string, ZoneStyle> = {};
  for (const node of nodes) {
    const style = raw.get(node.id);
    if (!style || node.trustZone in styles) continue;
    styles[node.trustZone] = {
      fill: toHexColor(style.fill).hex,
      stroke: toHexColor(style.stroke).hex,
      strokeDasharray: style.dash === "none" ? "0" : style.dash.replaceAll(/px|,/g, ""),
      text: toHexColor(style.text).hex,
    };
  }
  return styles;
}
