import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import type { Browser } from "playwright-core";
import type { RenderedView } from "./readme.ts";

const MERMAID_BUNDLE = join(dirname(fileURLToPath(import.meta.resolve("mermaid"))), "mermaid.min.js");

interface MermaidGlobal {
  initialize(options: { startOnLoad: boolean }): void;
  render(id: string, code: string): Promise<{ svg: string }>;
}

export async function validateMermaid(browser: Browser, views: readonly RenderedView[]): Promise<void> {
  const page = await browser.newPage();
  await page.addScriptTag({ path: MERMAID_BUNDLE });
  for (const { view, mermaid: code } of views) {
    const error = await page.evaluate(async (source) => {
      const { mermaid } = globalThis as unknown as { mermaid: MermaidGlobal };
      mermaid.initialize({ startOnLoad: false });
      return mermaid.render("candidate", source).then(() => null, String);
    }, code);
    if (error) throw new Error(`Mermaid view "${view.label}" is invalid: ${error}`);
  }
  await page.close();
}

export async function validateXml(browser: Browser, documents: readonly string[]): Promise<void> {
  const page = await browser.newPage();
  for (const source of documents) {
    const error = await page.evaluate((xml) => {
      const parsed = new DOMParser().parseFromString(xml, "image/svg+xml");
      return parsed.querySelector("parsererror")?.textContent ?? null;
    }, source);
    if (error) throw new Error(`Static SVG is not well-formed XML: ${error}`);
  }
  await page.close();
}
