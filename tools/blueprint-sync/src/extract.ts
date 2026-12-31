import type { Page } from "playwright-core";
import { clearSelection } from "./browser.ts";
import { toHexColor } from "./color.ts";
import type { Diagram, DiagramNode, Edge, View, ZoneStyle } from "./model.ts";
import type { DiagramSelectors, DiagramSource } from "./sources.ts";

export async function extractDiagram(page: Page, source: DiagramSource): Promise<Diagram> {
  const title = await page.title();
  if (title === "") throw new Error(`${source.path} has no <title>`);
  await clearSelection(page, source);
  const tabViews = await page.evaluate(readViews, source.selectors);
  const nodes = await page.evaluate(readNodes, source.selectors);
  await clearSelection(page, source);
  const views = selectViews(tabViews, source, title).map((view) => ({
    ...view,
    edges: view.edges.map((edge) => ({ ...edge, label: edge.label ?? flowLabel(edge, nodes) })),
  }));
  assertConsistent(source, nodes, views);
  return { title, nodes, views, zoneStyles: await extractZoneStyles(page, source.selectors, nodes) };
}

function selectViews(views: readonly View[], source: DiagramSource, title: string): View[] {
  switch (source.viewScope) {
    case "every-tab":
      return [...views];
    case "overview":
      return views.slice(0, 1).map((view) => ({ ...view, label: title }));
  }
}

function flowLabel(edge: Edge, nodes: readonly DiagramNode[]): string | null {
  const flows = nodes.find((node) => node.id === edge.from)?.flows ?? [];
  if (flows.length === 0) return null;
  const prefix = `OUT ${nodes.find((node) => node.id === edge.to)?.name} · `;
  const flow = flows.find((text) => text.startsWith(prefix));
  if (!flow) throw new Error(`Inspector lists no flow for ${edge.from} -> ${edge.to}`);
  return flow.slice(prefix.length);
}

function readNodes(selectors: DiagramSelectors): DiagramNode[] {
  const textOf = (el: Element | null | undefined): string => el?.textContent?.trim() ?? "";
  return Array.from(document.querySelectorAll<SVGGElement>(selectors.node), (node) => {
    node.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    return {
      id: node.dataset.id ?? "",
      title: textOf(node.querySelector(".node-title")),
      caption: textOf(node.querySelector(".node-sub")),
      name: textOf(document.querySelector("#insp-title")),
      subtitle: textOf(document.querySelector(selectors.subtitle)),
      trustZone: textOf(document.querySelector("#insp-trust")),
      contract: Array.from(document.querySelectorAll(`${selectors.field}:not(:has(.link-tag))`), (field) => ({
        label: textOf(field.firstElementChild),
        value: textOf(field.lastElementChild),
      })),
      flows: Array.from(document.querySelectorAll(".link-tag"), textOf),
    };
  });
}

function readViews(selectors: DiagramSelectors): View[] {
  const tabs = Array.from(document.querySelectorAll<HTMLElement>(selectors.tab));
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
      id: tab.dataset.flow ?? tab.dataset.view ?? "",
      label: tab.textContent?.trim() ?? "",
      description: document.querySelector(selectors.viewDescription)?.textContent?.trim() ?? "",
      nodeIds: visible(selectors.node).map((node) => node.dataset.id ?? ""),
      edges: visible(selectors.edge).map(readEdge),
    };
  });
  tabs[0]?.click();
  return views;
}

function assertConsistent(source: DiagramSource, nodes: readonly DiagramNode[], views: readonly View[]): void {
  if (nodes.length === 0) throw new Error(`${source.path} has no diagram nodes`);
  if (views.length === 0) throw new Error(`${source.path} has no filter tabs`);
  for (const node of nodes) {
    const fields = [node.id, node.title, node.name, node.subtitle, node.trustZone];
    const contract = node.contract.flatMap((field) => [field.label, field.value]);
    if (contract.length === 0 || [...fields, ...contract].includes("")) {
      throw new Error(`${source.path}: node "${node.id}" is missing inspector metadata`);
    }
  }
  for (const view of views) {
    const ids = new Set(view.nodeIds);
    const dangling = view.edges.find((edge) => !ids.has(edge.from) || !ids.has(edge.to));
    if (dangling) {
      throw new Error(
        `${source.path}: view "${view.label}" shows ${dangling.from} -> ${dangling.to} without both nodes`,
      );
    }
  }
}

async function extractZoneStyles(
  page: Page,
  selectors: DiagramSelectors,
  nodes: readonly DiagramNode[],
): Promise<Record<string, ZoneStyle>> {
  const raw = new Map(await page.evaluate(readNodeStyles, selectors));
  const styles: Record<string, ZoneStyle> = {};
  for (const node of nodes) {
    const style = raw.get(node.id);
    if (!style || node.trustZone in styles) continue;
    styles[node.trustZone] = {
      fill: toHexColor(style.fill).hex,
      stroke: toHexColor(style.stroke).hex,
      strokeDasharray: style.strokeDasharray === "none" ? "0" : style.strokeDasharray.replaceAll(/px|,/g, ""),
      text: toHexColor(style.text).hex,
    };
  }
  return styles;
}

function readNodeStyles(selectors: DiagramSelectors): [string, ZoneStyle][] {
  return Array.from(document.querySelectorAll<SVGGElement>(selectors.node), (node) => {
    const { fill, stroke, strokeDasharray } = getComputedStyle(node.querySelector(selectors.nodeBox)!);
    const text = getComputedStyle(node.querySelector(".node-title")!).fill;
    return [node.dataset.id ?? "", { fill, stroke, strokeDasharray, text }];
  });
}
