import { join } from "node:path";
import { pathToFileURL } from "node:url";
import type { Browser, Page } from "playwright-core";
import { config, type Theme } from "./config.ts";
import type { DiagramSource } from "./sources.ts";

export type NetworkPolicy = "offline" | "webfonts";

export interface OpenOptions {
  readonly root: string;
  readonly theme: Theme;
  readonly network: NetworkPolicy;
}

export async function openDiagram(browser: Browser, source: DiagramSource, options: OpenOptions): Promise<Page> {
  const page = await browser.newPage({ viewport: config.viewport, colorScheme: options.theme });
  if (options.network === "offline") {
    await page.route(/^https?:/, (route) => route.abort());
  }
  await page.goto(pathToFileURL(join(options.root, source.path)).href, { waitUntil: "load" });
  await page.evaluate(() => document.fonts.ready);
  return page;
}

export async function clearSelection(page: Page, source: DiagramSource): Promise<void> {
  await page.locator(source.selectors.canvas).dispatchEvent("click");
  await settleTransitions(page);
}

export async function settleTransitions(page: Page): Promise<void> {
  await page.evaluate(() => {
    for (const animation of document.getAnimations()) animation.finish();
  });
}
