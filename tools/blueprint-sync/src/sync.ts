import { join } from "node:path";
import { chromium, type Browser } from "playwright-core";
import { clearSelection, openDiagram } from "./browser.ts";
import { renderPreviewClip } from "./clip.ts";
import { config, type Theme } from "./config.ts";
import { extractDiagram } from "./extract.ts";
import { renderMermaid } from "./mermaid.ts";
import type { Diagram } from "./model.ts";
import { renderRegion, type RenderedView, replaceRegion } from "./readme.ts";
import { captureDiagram } from "./snapshot.ts";
import { blueprintSource, type DiagramSource, leanaSource } from "./sources.ts";
import { renderStaticSvg } from "./svg.ts";
import { validateMermaid, validateXml } from "./validate.ts";

export interface SyncOptions {
  readonly root: string;
  readonly previewClip: boolean;
}

export async function sync({ root, previewClip }: SyncOptions): Promise<string[]> {
  const browser = await chromium.launch();
  try {
    const light = await exportSvg(browser, root, "light");
    const dark = await exportSvg(browser, root, "dark");
    await validateXml(browser, [light, dark]);
    const outputs: [string, string | Uint8Array][] = [
      [config.paths.lightSvg, light],
      [config.paths.darkSvg, dark],
      [config.paths.readme, await updateReadme(browser, root)],
    ];
    if (previewClip) outputs.push([config.paths.previewClip, await renderPreviewClip(browser, root)]);
    for (const [path, content] of outputs) await Bun.write(join(root, path), content);
    return outputs.map(([path]) => path);
  } finally {
    await browser.close();
  }
}

async function updateReadme(browser: Browser, root: string): Promise<string> {
  const blueprint = await readDiagram(browser, root, blueprintSource);
  const leana = await readDiagram(browser, root, leanaSource);
  const views = [blueprint, leana].flatMap(renderViews);
  await validateMermaid(browser, views);
  const readme = await Bun.file(join(root, config.paths.readme)).text();
  return replaceRegion(readme, renderRegion(blueprint, leana, views));
}

function renderViews(diagram: Diagram): RenderedView[] {
  return diagram.views.map((view) => ({ view, mermaid: renderMermaid(diagram, view) }));
}

async function readDiagram(browser: Browser, root: string, source: DiagramSource): Promise<Diagram> {
  const page = await openDiagram(browser, source, { root, theme: "light", network: "offline" });
  const diagram = await extractDiagram(page, source);
  await page.close();
  return diagram;
}

async function exportSvg(browser: Browser, root: string, theme: Theme): Promise<string> {
  const page = await openDiagram(browser, blueprintSource, { root, theme, network: "offline" });
  await clearSelection(page, blueprintSource);
  const svg = renderStaticSvg(await captureDiagram(page));
  await page.close();
  return svg;
}
