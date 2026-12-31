import { config } from "./config.ts";
import { renderContracts } from "./contracts.ts";
import { details, escapeMarkdown, escapeXml } from "./markdown.ts";
import type { Blueprint } from "./model.ts";

export function renderRegion(blueprint: Blueprint, diagrams: ReadonlyMap<string, string>): string {
  return [
    config.markers.start,
    renderBanner(blueprint.title),
    "### Architecture views",
    ...blueprint.views.map((view) =>
      details(
        `<strong>${escapeXml(view.label)}</strong> (${view.nodeIds.length} components, ${view.edges.length} connections)`,
        `${escapeMarkdown(view.description)}\n\n\`\`\`mermaid\n${diagrams.get(view.id)}\n\`\`\``,
      ),
    ),
    "### Component contracts by trust zone",
    renderContracts(blueprint),
    config.markers.end,
  ].join("\n\n");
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

function renderBanner(title: string): string {
  const { lightSvg, darkSvg } = config.paths;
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
  <a href="${config.pagesUrl}"><strong>Open the interactive blueprint</strong></a> to filter paths and click any component for its contract.
</p>`;
}
