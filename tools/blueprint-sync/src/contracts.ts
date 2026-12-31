import { details, escapeMarkdown, escapeXml } from "./markdown.ts";
import { type Blueprint, type BlueprintNode, groupBy } from "./model.ts";

export function renderContracts(blueprint: Blueprint): string {
  const upstream = upstreamTitles(blueprint);
  return [...groupBy(blueprint.nodes, (node) => node.trustZone)]
    .map(([zone, nodes]) =>
      details(
        `<strong>${escapeXml(zone)}</strong> (${nodes.length} ${nodes.length === 1 ? "contract" : "contracts"})`,
        renderTable(nodes, upstream),
      ),
    )
    .join("\n\n");
}

function renderTable(nodes: readonly BlueprintNode[], upstream: ReadonlyMap<string, string[]>): string {
  const labels = [...new Set(nodes.flatMap((node) => node.contract.map((field) => field.label)))];
  const rows = nodes.map((node) => {
    const values = new Map(node.contract.map((field) => [field.label, field.value]));
    const [inputs = "", ...others] = labels.map((label) => escapeMarkdown(values.get(label) ?? ""));
    const component = `**${escapeMarkdown(node.name)}**<br>${escapeMarkdown(node.tier)}`;
    return [component, inputs + describeUpstream(upstream.get(node.id)), ...others];
  });
  return [["Component", ...labels.map(escapeMarkdown)], ["---", ...labels.map(() => "---")], ...rows]
    .map((cells) => `| ${cells.join(" | ")} |`)
    .join("\n");
}

function describeUpstream(titles: readonly string[] | undefined): string {
  return titles ? `<br><br><em>Upstream:</em> ${titles.map(escapeMarkdown).join(", ")}` : "";
}

function upstreamTitles(blueprint: Blueprint): Map<string, string[]> {
  const titles = new Map(blueprint.nodes.map((node) => [node.id, node.title]));
  const edges = new Map(
    blueprint.views.flatMap((view) => view.edges).map((edge) => [`${edge.from}>${edge.to}`, edge]),
  );
  return new Map(
    [...groupBy([...edges.values()], (edge) => edge.to)].map(([id, incoming]) => [
      id,
      incoming.map((edge) => titles.get(edge.from) ?? edge.from),
    ]),
  );
}
