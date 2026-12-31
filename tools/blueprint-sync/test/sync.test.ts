import { afterAll, beforeAll, describe, expect, test } from "bun:test";
import { rm } from "node:fs/promises";
import { join } from "node:path";
import { config } from "../src/config.ts";
import { blueprintSource, leanaSource } from "../src/sources.ts";
import { assertStaticSvg } from "../src/svg.ts";
import { sync } from "../src/sync.ts";
import { createWorkspace, type Edits, replaceOnce, repoRoot } from "./fixture.ts";

const HANDWRITTEN = "# Leana\n\nIntro kept verbatim.\n\n## Usage\n\nAlso kept.\n";
const TIMEOUT_MS = 60_000;
const roots: string[] = [];

interface Outputs {
  readonly light: string;
  readonly dark: string;
  readonly readme: string;
}

async function syncWith(edits: Edits): Promise<Outputs> {
  const root = await createWorkspace(edits, HANDWRITTEN);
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

describe("sync of the committed diagrams", () => {
  let html: string;
  let leanaHtml: string;
  let baseline: Outputs;

  beforeAll(async () => {
    html = await Bun.file(join(repoRoot, blueprintSource.path)).text();
    leanaHtml = await Bun.file(join(repoRoot, leanaSource.path)).text();
    baseline = await syncWith({});
  }, TIMEOUT_MS);

  test("exports sanitized, themed SVGs", () => {
    expect(() => assertStaticSvg(baseline.light)).not.toThrow();
    expect(() => assertStaticSvg(baseline.dark)).not.toThrow();
    expect(baseline.light).not.toBe(baseline.dark);
  });

  test("covers every tab, node and edge of the blueprint", () => {
    const tabs = [...html.matchAll(/role="tab"[^>]*data-flow="[^"]+">([^<]+)</g)].map((match) => match[1]);
    const nodeCount = html.split('data-id="').length - 1;
    const edgeCount = html.split('class="arch-edge"').length - 1;
    expect(tabs.length).toBeGreaterThan(0);
    for (const tab of tabs) expect(baseline.readme).toContain(`<summary><strong>${tab}</strong>`);
    expect(baseline.readme).toContain(`(${nodeCount} components, ${edgeCount} connections)`);
    const leanaNodeCount = leanaHtml.split('data-id="').length - 1;
    expect(baseline.readme.match(/^\| \*\*/gm)).toHaveLength(nodeCount + leanaNodeCount);
    expect(baseline.readme.split("```mermaid").length - 1).toBe(tabs.length + 1);
  });

  test("covers every node and labelled edge of the Leana Architecture view", () => {
    const nodeCount = leanaHtml.split('data-id="').length - 1;
    const labels = [...leanaHtml.matchAll(/\{ from: '\w+', to: '\w+', label: '([^']+)'/g)].map((match) => match[1]!);
    expect(labels.length).toBeGreaterThan(0);
    expect(baseline.readme).toContain(
      `<summary><strong>Leana Architecture</strong> (${nodeCount} components, ${labels.length} connections)`,
    );
    const decoded = baseline.readme.replaceAll(/#(\d+);/g, (_, code) => String.fromCodePoint(Number(code)));
    for (const label of labels) expect(decoded).toContain(`-->|"${label}"|`);
  });

  test("links to both interactive pages", () => {
    expect(baseline.readme).toContain('<a href="https://utxsol.github.io/Leana/">');
    expect(baseline.readme).toContain('<a href="https://utxsol.github.io/Leana/Leana.html"><strong>Leana Architecture</strong></a>');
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

describe("propagation of a source edit", () => {
  let edited: Outputs;

  beforeAll(async () => {
    edited = await syncWith({
      blueprint: (html) => {
        const renamed = replaceOnce(html, ">Custard C11 Backend</text>", ">Probe Backend</text>");
        const gate = "gate: 'Clang -Wall -Wextra -Werror compile gate'";
        return addView(replaceOnce(renamed, gate, "gate: 'Probe | gate'"));
      },
      leana: (html) => {
        const relabelled = replaceOnce(html, "label: 'Emits proof bundle'", "label: 'Probe flow'");
        return replaceOnce(relabelled, "kind: 'F# .NET 10 Compiler CLI'", "kind: 'Probe kind'");
      },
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

  test("reaches the Leana Architecture view and contracts", () => {
    expect(edited.readme).toContain('leanac -->|"Probe flow"| art_kcert');
    expect(edited.readme).toContain("Shippable Executables · Probe kind");
    expect(edited.readme).toContain("<br>IN leanac · Probe flow<br>");
  });
});

test("rejects a view that shows an edge without both of its nodes", async () => {
  const broken = syncWith({
    blueprint: (html) =>
      replaceOnce(html, 'data-id="fstar_spec" data-flows="full tcb dual"', 'data-id="fstar_spec" data-flows="full"'),
  });
  await expect(broken).rejects.toThrow("without both nodes");
}, TIMEOUT_MS);
