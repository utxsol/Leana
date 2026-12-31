import { join } from "node:path";
import { chromium, type Browser } from "playwright-core";
import { clearSelection, openBlueprint } from "./browser.ts";
import { renderPreviewClip } from "./clip.ts";
import { config, type Theme } from "./config.ts";
import { extractBlueprint } from "./extract.ts";
import { renderMermaid } from "./mermaid.ts";
import type { Blueprint } from "./model.ts";
import { renderRegion, replaceRegion } from "./readme.ts";
import { captureDiagram } from "./snapshot.ts";
import { renderStaticSvg } from "./svg.ts";
import { validateMermaid, validateXml } from "./validate.ts";

export interface SyncOptions {
  readonly root: string;
  readonly previewClip: boolean;
}

export async function sync({ root, previewClip }: SyncOptions): Promise<string[]> {
  const blueprintPath = join(root, config.paths.blueprint);
  const readmePath = join(root, config.paths.readme);
  const browser = await chromium.launch();
  try {
    const blueprint = await readBlueprint(browser, blueprintPath);
    const diagrams = new Map(blueprint.views.map((view) => [view.id, renderMermaid(blueprint, view)]));
    const light = await exportSvg(browser, blueprintPath, "light");
    const dark = await exportSvg(browser, blueprintPath, "dark");
    await validateMermaid(browser, diagrams);
    await validateXml(browser, [light, dark]);
    const readme = replaceRegion(await Bun.file(readmePath).text(), renderRegion(blueprint, diagrams));
    const outputs: [string, string | Uint8Array][] = [
      [config.paths.lightSvg, light],
      [config.paths.darkSvg, dark],
      [config.paths.readme, readme],
    ];
    if (previewClip) outputs.push([config.paths.previewClip, await renderPreviewClip(browser, blueprintPath)]);
    for (const [path, content] of outputs) await Bun.write(join(root, path), content);
    return outputs.map(([path]) => path);
  } finally {
    await browser.close();
  }
}

async function readBlueprint(browser: Browser, blueprintPath: string): Promise<Blueprint> {
  const page = await openBlueprint(browser, blueprintPath, "light", "offline");
  const blueprint = await extractBlueprint(page);
  await page.close();
  return blueprint;
}

async function exportSvg(browser: Browser, blueprintPath: string, theme: Theme): Promise<string> {
  const page = await openBlueprint(browser, blueprintPath, theme, "offline");
  await clearSelection(page);
  const svg = renderStaticSvg(await captureDiagram(page));
  await page.close();
  return svg;
}
