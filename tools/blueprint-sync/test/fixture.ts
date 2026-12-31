import { mkdtemp } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { config } from "../src/config.ts";
import { blueprintSource, leanaSource } from "../src/sources.ts";

export const repoRoot = resolve(import.meta.dir, "../../..");

type Edit = (html: string) => string;

export interface Edits {
  readonly blueprint?: Edit;
  readonly leana?: Edit;
}

export async function createWorkspace(edits: Edits, readme: string): Promise<string> {
  const root = await mkdtemp(join(tmpdir(), "blueprint-sync-"));
  const copy = async (path: string, edit: Edit = (html) => html): Promise<void> => {
    await Bun.write(join(root, path), edit(await Bun.file(join(repoRoot, path)).text()));
  };
  await copy(blueprintSource.path, edits.blueprint);
  await copy(leanaSource.path, edits.leana);
  await Bun.write(join(root, config.paths.readme), readme);
  return root;
}

export function replaceOnce(text: string, search: string, replacement: string): string {
  if (text.split(search).length !== 2) throw new Error(`Fixture anchor must occur once: ${search}`);
  return text.replace(search, () => replacement);
}
