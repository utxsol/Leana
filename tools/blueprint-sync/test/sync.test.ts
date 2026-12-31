import { afterAll, beforeAll, describe, expect, test } from "bun:test";
import { rm } from "node:fs/promises";
import { join } from "node:path";
import { config } from "../src/config.ts";
import { assertStaticSvg } from "../src/svg.ts";
import { sync } from "../src/sync.ts";
import { createWorkspace, replaceOnce, repoRoot } from "./fixture.ts";

const HANDWRITTEN = "# Leana\n\nIntro kept verbatim.\n\n## Usage\n\nAlso kept.\n";
const TIMEOUT_MS = 60_000;
const roots: string[] = [];

interface Outputs {
  readonly light: string;
  readonly dark: string;
  readonly readme: string;
}

async function syncWith(edit: (html: string) => string): Promise<Outputs> {
  const root = await createWorkspace(edit, HANDWRITTEN);
  roots.push(root);
  await sync({ root, previewClip: false });
  return readOutputs(root);
}

async function readOutputs(root: string): Promise<Outputs> {
  const read = (path: string): Promise<string> => Bun.file(join(root, path)).text();
  const [light, dark, readme] = await Promise.all([
    read(config.paths.lightSvg),
    read(config.paths.darkSvg),
    read(config.paths.readme),
  ]);
  return { light, dark, readme };
}

function addView(html: string): string {
  const lastTab = 'data-flow="sandbox">JIT Sandbox Firewall</button>';
  const extraTab = '<button type="button" role="tab" data-flow="probe">Probe View</button>';
  const withTab = replaceOnce(html, lastTab, `${lastTab}${extraTab}`);
  const withText = replaceOnce(withTab, "const FLOW_DESCRIPTIONS = {", "const FLOW_DESCRIPTIONS = { probe: 'Probe description.',");
  return withText.replaceAll('data-flows="full tcb dual"', 'data-flows="full tcb dual probe"').replace(
    'data-flows="full tcb dual sandbox"',
    'data-flows="full tcb dual sandbox probe"',
  );
}

afterAll(() => Promise.all(roots.map((root) => rm(root, { recursive: true }))));

describe("sync of the committed blueprint", () => {
  let html: string;
  let baseline: Outputs;

  beforeAll(async () => {
    html = await Bun.file(join(repoRoot, config.paths.blueprint)).text();
    baseline = await syncWith((source) => source);
  }, TIMEOUT_MS);

  test("exports sanitized, themed SVGs", () => {
    expect(() => assertStaticSvg(baseline.light)).not.toThrow();
    expect(() => assertStaticSvg(baseline.dark)).not.toThrow();
    expect(baseline.light).not.toBe(baseline.dark);
  });

  test("covers every tab, node and edge of the source", () => {
    const tabs = [...html.matchAll(/role="tab"[^>]*data-flow="[^"]+">([^<]+)</g)].map((match) => match[1]);
    const nodeCount = html.split('data-id="').length - 1;
    const edgeCount = html.split('class="arch-edge"').length - 1;
    expect(tabs.length).toBeGreaterThan(0);
    for (const tab of tabs) expect(baseline.readme).toContain(`<summary><strong>${tab}</strong>`);
    expect(baseline.readme.split("```mermaid").length - 1).toBe(tabs.length);
    expect(baseline.readme).toContain(`(${nodeCount} components, ${edgeCount} connections)`);
    expect(baseline.readme.match(/^\| \*\*/gm)).toHaveLength(nodeCount);
  });

  test("keeps handwritten README content", () => {
    const { start, end } = config.markers;
    const [before = "", rest = ""] = baseline.readme.split(start);
    expect(before + rest.split(end)[1]?.trimStart()).toBe(HANDWRITTEN);
  });

  test("is idempotent", async () => {
    const root = roots[0]!;
    await sync({ root, previewClip: false });
    expect(await readOutputs(root)).toEqual(baseline);
  }, TIMEOUT_MS);
});

describe("propagation of a blueprint edit", () => {
  let edited: Outputs;

  beforeAll(async () => {
    edited = await syncWith((html) => {
      const renamed = replaceOnce(html, ">Custard C11 Backend</text>", ">Probe Backend</text>");
      const regated = replaceOnce(renamed, "gate: 'Clang -Wall -Wextra -Werror compile gate'", "gate: 'Probe | gate'");
      return addView(regated);
    });
  }, TIMEOUT_MS);

  test("reaches both SVGs", () => {
    expect(edited.light).toContain(">Probe Backend</text>");
    expect(edited.dark).toContain(">Probe Backend</text>");
  });

  test("reaches the Mermaid views, including a newly added tab", () => {
    expect(edited.readme).toContain('custard_c11(["Probe Backend<br/>');
    expect(edited.readme).toContain("<summary><strong>Probe View</strong>");
    expect(edited.readme).toContain("Probe description.");
  });

  test("reaches the contract tables", () => {
    expect(edited.readme).toContain("| Probe \\| gate |");
  });
});

test("rejects a view that shows an edge without both of its nodes", async () => {
  const broken = syncWith((html) =>
    replaceOnce(html, 'data-id="fstar_spec" data-flows="full tcb dual"', 'data-id="fstar_spec" data-flows="full"'),
  );
  await expect(broken).rejects.toThrow("without both nodes");
}, TIMEOUT_MS);
