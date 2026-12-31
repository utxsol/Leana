import { type Diagram, type DiagramNode, type Edge, groupBy, type View } from "./model.ts";

export function renderMermaid(diagram: Diagram, view: View): string {
  const visible = new Set(view.nodeIds);
  const nodes = diagram.nodes.filter((node) => visible.has(node.id));
  const tiers = [...groupBy(nodes, (node) => tierOf(node.subtitle))];
  const zones = Object.keys(diagram.zoneStyles);
  return [
    "flowchart TB",
    ...tiers.flatMap(([tier, members], index) => renderTier(tier, members, index, zones)),
    ...view.edges.map(renderEdge),
    ...renderClasses(diagram, new Set(nodes.map((node) => node.trustZone))),
  ].join("\n");
}

// Leana.html appends the artifact kind to the column name in the same inspector line.
function tierOf(subtitle: string): string {
  return subtitle.split(" · ")[0] ?? subtitle;
}

function renderTier(
  tier: string,
  members: readonly DiagramNode[],
  index: number,
  zones: readonly string[],
): string[] {
  return [
    `  subgraph tier_${index}["${escapeLabel(tier)}"]`,
    ...members.map((node) => {
      const label = [node.title, node.caption].filter(Boolean).map(escapeLabel).join("<br/>");
      return `    ${node.id}(["${label}"]):::${zoneClass(zones, node.trustZone)}`;
    }),
    "  end",
  ];
}

function renderEdge(edge: Edge): string {
  const arrow = edge.label ? `-->|"${escapeLabel(edge.label)}"|` : "-->";
  return `  ${edge.from} ${arrow} ${edge.to}`;
}

function renderClasses(diagram: Diagram, used: ReadonlySet<string>): string[] {
  const zones = Object.keys(diagram.zoneStyles);
  return Object.entries(diagram.zoneStyles)
    .filter(([zone]) => used.has(zone))
    .map(([zone, style]) => {
      const dash = style.strokeDasharray === "0" ? "" : `,stroke-dasharray:${style.strokeDasharray}`;
      return `  classDef ${zoneClass(zones, zone)} fill:${style.fill},stroke:${style.stroke},color:${style.text}${dash}`;
    });
}

function zoneClass(zones: readonly string[], zone: string): string {
  return `zone_${zones.indexOf(zone)}`;
}

function escapeLabel(text: string): string {
  return text.replaceAll(/[#"<>&`]/g, (char) => `#${char.codePointAt(0)};`);
}
