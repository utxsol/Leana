import { GIFEncoder } from "gifenc";
import { PNG } from "pngjs";
import type { Browser, Page } from "playwright-core";
import { clearSelection, openDiagram, type OpenOptions, settleTransitions } from "./browser.ts";
import { config } from "./config.ts";
import { indexByFrequency } from "./palette.ts";
import { blueprintSource, leanaSource } from "./sources.ts";

interface Frame {
  readonly png: Buffer;
  readonly holdMs: number;
}

const MAX_GIF_COLORS = 256;

export async function renderPreviewClip(browser: Browser, root: string): Promise<Uint8Array> {
  const options: OpenOptions = { root, theme: "light", network: "webfonts" };
  const page = await openDiagram(browser, blueprintSource, options);
  const inspected = await page.locator(`${blueprintSource.selectors.node}.is-selected`).getAttribute("data-id");
  await clearSelection(page, blueprintSource);
  const frames: Frame[] = [];
  const tabs = await page.locator(blueprintSource.selectors.tab).all();
  for (const tab of tabs) {
    await tab.dispatchEvent("click");
    frames.push(await captureFrame(page, config.previewClip.viewHoldMs));
  }
  frames.push(await captureLeanaFrame(browser, options));
  await tabs[0]?.dispatchEvent("click");
  await page.locator(`${blueprintSource.selectors.node}[data-id="${inspected}"]`).dispatchEvent("click");
  frames.push(await captureFrame(page, config.previewClip.inspectorHoldMs));
  await page.close();
  return encodeLoopingGif(frames);
}

async function captureLeanaFrame(browser: Browser, options: OpenOptions): Promise<Frame> {
  const page = await openDiagram(browser, leanaSource, options);
  await clearSelection(page, leanaSource);
  const frame = await captureFrame(page, config.previewClip.viewHoldMs);
  await page.close();
  return frame;
}

async function captureFrame(page: Page, holdMs: number): Promise<Frame> {
  await settleTransitions(page);
  return { png: await page.screenshot(), holdMs };
}

function encodeLoopingGif(frames: readonly Frame[]): Uint8Array {
  const encoder = GIFEncoder();
  for (const { png, holdMs } of frames) {
    const { data, width, height } = PNG.sync.read(png);
    const { palette, indexed } = indexByFrequency(data, MAX_GIF_COLORS);
    encoder.writeFrame(indexed, width, height, { palette, delay: holdMs, repeat: 0 });
  }
  encoder.finish();
  return encoder.bytes();
}
