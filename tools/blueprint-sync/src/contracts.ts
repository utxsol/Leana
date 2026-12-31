import { details, escapeMarkdown, escapeXml } from "./markdown.ts";
import { type Diagram, type DiagramNode, groupBy } from "./model.ts";

type DescribeCell = (node: DiagramNode) => string;

export function renderContractsByZone(diagram: Diagram): string {
  const upstream = upstreamTitles(diagram);
  const describeUpstream: DescribeCell = ({ id }) => {
    const titles = upstream.get(id);
    return titles ? `<br><br><em>Upstream:</em> ${titles.map(escapeMarkdown).join(", ")}` : "";
  };
  return [...groupBy(diagram.nodes, (node) => node.trustZone)]
    .map(([zone, nodes]) => renderSection(zone, renderTable(nodes, () => "", describeUpstream), nodes.length))
    .join("\n\n");
}

export function renderContractsInOneTable(diagram: Diagram): string {
  const nodes = [...groupBy(diagram.nodes, (node) => node.trustZone).values()].flat();
  const describeZone: DescribeCell = (node) => `<br><em>Trust zone:</em> ${escapeMarkdown(node.trustZone)}`;
  const describeFlows: DescribeCell = ({ flows }) =>
    `<br><br><em>Direct artifact flows:</em><br>${flows.map(escapeMarkdown).join("<br>")}`;
  return renderSection(diagram.title, renderTable(nodes, describeZone, describeFlows), nodes.length);
}

function renderSection(name: string, table: string, count: number): string {
  return details(`<strong>${escapeXml(name)}</strong> (${count} ${count === 1 ? "contract" : "contracts"})`, table);
}

function renderTable(
  nodes: readonly DiagramNode[],
  componentNote: DescribeCell,
  firstFieldNote: DescribeCell,
): string {
  const labels = [...new Set(nodes.flatMap((node) => node.contract.map((field) => field.label)))];
  const rows = nodes.map((node) => {
    const values = new Map(node.contract.map((field) => [field.label, field.value]));
    const [first = "", ...others] = labels.map((label) => escapeMarkdown(values.get(label) ?? ""));
    const component = `**${escapeMarkdown(node.name)}**<br>${escapeMarkdown(node.subtitle)}`;
    return [component + componentNote(node), first + firstFieldNote(node), ...others];
  });
  return [["Component", ...labels.map(escapeMarkdown)], ["---", ...labels.map(() => "---")], ...rows]
    .map((cells) => `| ${cells.join(" | ")} |`)
    .join("\n");
}

function upstreamTitles(diagram: Diagram): Map<string, string[]> {
  const titles = new Map(diagram.nodes.map((node) => [node.id, node.title]));
  const edges = new Map(
    diagram.views.flatMap((view) => view.edges).map((edge) => [`${edge.from}>${edge.to}`, edge]),
  );
  return new Map(
    [...groupBy([...edges.values()], (edge) => edge.to)].map(([id, incoming]) => [
      id,
      incoming.map((edge) => titles.get(edge.from) ?? edge.from),
    ]),
  );
}
