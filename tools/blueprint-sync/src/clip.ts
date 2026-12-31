import { GIFEncoder } from "gifenc";
import { PNG } from "pngjs";
import type { Browser, Page } from "playwright-core";
import { clearSelection, openBlueprint, settleTransitions } from "./browser.ts";
import { config } from "./config.ts";
import { indexByFrequency } from "./palette.ts";

interface Frame {
  readonly png: Buffer;
  readonly holdMs: number;
}

const MAX_GIF_COLORS = 256;

export async function renderPreviewClip(browser: Browser, blueprintPath: string): Promise<Uint8Array> {
  const page = await openBlueprint(browser, blueprintPath, "light", "webfonts");
  const inspected = await page.locator(".arch-node.is-selected").getAttribute("data-id");
  await clearSelection(page);
  const frames: Frame[] = [];
  const tabs = await page.locator('.filter-bar [role="tab"]').all();
  for (const tab of tabs) {
    await tab.dispatchEvent("click");
    frames.push(await captureFrame(page, config.previewClip.viewHoldMs));
  }
  await tabs[0]?.dispatchEvent("click");
  await page.locator(`.arch-node[data-id="${inspected}"]`).dispatchEvent("click");
  frames.push(await captureFrame(page, config.previewClip.inspectorHoldMs));
  await page.close();
  return encodeLoopingGif(frames);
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
