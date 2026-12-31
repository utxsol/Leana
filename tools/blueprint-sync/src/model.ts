export interface Edge {
  readonly from: string;
  readonly to: string;
  readonly label: string | null;
}

export interface View {
  readonly id: string;
  readonly label: string;
  readonly description: string;
  readonly nodeIds: readonly string[];
  readonly edges: readonly Edge[];
}

export interface ContractField {
  readonly label: string;
  readonly value: string;
}

export interface DiagramNode {
  readonly id: string;
  readonly title: string;
  readonly caption: string;
  readonly name: string;
  readonly subtitle: string;
  readonly trustZone: string;
  readonly contract: readonly ContractField[];
  readonly flows: readonly string[];
}

export interface ZoneStyle {
  readonly fill: string;
  readonly stroke: string;
  readonly strokeDasharray: string;
  readonly text: string;
}

export interface Diagram {
  readonly title: string;
  readonly nodes: readonly DiagramNode[];
  readonly views: readonly View[];
  readonly zoneStyles: Readonly<Record<string, ZoneStyle>>;
}

export function groupBy<T>(items: readonly T[], keyOf: (item: T) => string): Map<string, T[]> {
  const groups = new Map<string, T[]>();
  for (const item of items) {
    const group = groups.get(keyOf(item));
    if (group) group.push(item);
    else groups.set(keyOf(item), [item]);
  }
  return groups;
}
