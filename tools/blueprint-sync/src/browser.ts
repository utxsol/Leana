import { pathToFileURL } from "node:url";
import type { Browser, Page } from "playwright-core";
import { config, type Theme } from "./config.ts";

export type NetworkPolicy = "offline" | "webfonts";

export async function openBlueprint(
  browser: Browser,
  blueprintPath: string,
  theme: Theme,
  network: NetworkPolicy,
): Promise<Page> {
  const page = await browser.newPage({ viewport: config.viewport, colorScheme: theme });
  if (network === "offline") {
    await page.route(/^https?:/, (route) => route.abort());
  }
  await page.goto(pathToFileURL(blueprintPath).href, { waitUntil: "load" });
  await page.evaluate(() => document.fonts.ready);
  return page;
}

export async function clearSelection(page: Page): Promise<void> {
  await page.locator("#canvas-bg").dispatchEvent("click");
  await settleTransitions(page);
}

export async function settleTransitions(page: Page): Promise<void> {
  await page.evaluate(() => {
    for (const animation of document.getAnimations()) animation.finish();
  });
}
