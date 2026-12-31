export const config = {
  pagesUrl: "https://utxsol.github.io/Leana/",
  paths: {
    readme: "README.md",
    lightSvg: "docs/assets/blueprint-light.svg",
    darkSvg: "docs/assets/blueprint-dark.svg",
    previewClip: "docs/assets/blueprint-preview.gif",
  },
  markers: {
    start: "<!-- blueprint-sync:start -->",
    end: "<!-- blueprint-sync:end -->",
  },
  viewport: { width: 740, height: 1250 },
  labelFit: { monospaceAdvanceEm: 0.6, paddingPx: 8 },
  previewClip: { viewHoldMs: 1600, inspectorHoldMs: 2600 },
} as const;

export type Theme = "light" | "dark";
