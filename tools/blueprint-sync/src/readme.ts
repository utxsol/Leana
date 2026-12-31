import { basename } from "node:path";
import { config } from "./config.ts";
import { renderContractsByZone, renderContractsInOneTable } from "./contracts.ts";
import { details, escapeMarkdown, escapeXml } from "./markdown.ts";
import type { Diagram, View } from "./model.ts";
import { blueprintSource, leanaSource } from "./sources.ts";

export interface RenderedView {
  readonly view: View;
  readonly mermaid: string;
}

export function renderRegion(blueprint: Diagram, leana: Diagram, views: readonly RenderedView[]): string {
  return [
    config.markers.start,
    `<!-- Generated from ${blueprintSource.path} and ${leanaSource.path}. Edits here are overwritten. -->`,
    renderBanner(blueprint.title, leana.title),
    "### Architecture views",
    ...views.map(renderView),
    "### Component contracts by trust zone",
    renderContractsByZone(blueprint),
    `### ${escapeMarkdown(leana.title)} contracts`,
    renderContractsInOneTable(leana),
    config.markers.end,
  ].join("\n\n");
}

function renderView({ view, mermaid }: RenderedView): string {
  return details(
    `<strong>${escapeXml(view.label)}</strong> (${view.nodeIds.length} components, ${view.edges.length} connections)`,
    `${escapeMarkdown(view.description)}\n\n\`\`\`mermaid\n${mermaid}\n\`\`\``,
  );
}

export function replaceRegion(readme: string, region: string): string {
  const { start, end } = config.markers;
  const starts = readme.split(start).length - 1;
  const ends = readme.split(end).length - 1;
  if (starts === 0 && ends === 0) return insertBelowTitle(readme, region);
  const from = readme.indexOf(start);
  const to = readme.indexOf(end);
  if (starts !== 1 || ends !== 1 || to < from) {
    throw new Error("README.md must contain exactly one ordered pair of blueprint-sync markers");
  }
  return readme.slice(0, from) + region + readme.slice(to + end.length);
}

function insertBelowTitle(readme: string, region: string): string {
  const title = /^# .*(?:\r?\n|$)/.exec(readme)?.[0] ?? "";
  const rest = readme.slice(title.length).replace(/^(?:\r?\n)+/, "");
  return [title.trimEnd(), region, rest].filter((part) => part !== "").join("\n\n").trimEnd() + "\n";
}

function renderBanner(title: string, leanaTitle: string): string {
  const { lightSvg, darkSvg } = config.paths;
  const leanaUrl = new URL(basename(leanaSource.path), config.pagesUrl).href;
  return `<p align="center">
  <a href="${config.pagesUrl}">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="${darkSvg}">
      <source media="(prefers-color-scheme: light)" srcset="${lightSvg}">
      <img alt="${escapeXml(title)}" src="${lightSvg}">
    </picture>
  </a>
</p>
<p align="center">
  <a href="${config.pagesUrl}"><strong>Open the interactive blueprint</strong></a> to filter paths and click any component for its contract, or explore the interactive <a href="${leanaUrl}"><strong>${escapeXml(leanaTitle)}</strong></a>.
</p>`;
}
