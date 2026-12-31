export interface DiagramSelectors {
  readonly canvas: string;
  readonly tab: string;
  readonly node: string;
  readonly nodeBox: string;
  readonly edge: string;
  readonly subtitle: string;
  readonly viewDescription: string;
  readonly field: string;
}

export interface DiagramSource {
  readonly path: string;
  readonly viewScope: "every-tab" | "overview";
  readonly selectors: DiagramSelectors;
}

export const blueprintSource: DiagramSource = {
  path: "docs/blueprint.html",
  viewScope: "every-tab",
  selectors: {
    canvas: "#canvas-bg",
    tab: '.filter-bar [role="tab"]',
    node: ".arch-node",
    nodeBox: ".node-box",
    edge: ".arch-edge",
    subtitle: "#insp-tier",
    viewDescription: "#insp-hint",
    field: ".inspector-cell",
  },
};

export const leanaSource: DiagramSource = {
  path: "docs/Leana.html",
  viewScope: "overview",
  selectors: {
    canvas: "#svg-bg-clear",
    tab: '#view-filter-group [role="tab"]',
    node: ".node-group",
    nodeBox: ".node-rect",
    edge: ".edge-path",
    subtitle: "#insp-format",
    viewDescription: "#insp-format",
    field: ".inspector-field",
  },
};
