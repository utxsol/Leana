import { cp, mkdtemp } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { config } from "../src/config.ts";

export const repoRoot = resolve(import.meta.dir, "../../..");

export async function createWorkspace(edit: (html: string) => string, readme: string): Promise<string> {
  const root = await mkdtemp(join(tmpdir(), "blueprint-sync-"));
  const target = join(root, config.paths.blueprint);
  await cp(join(repoRoot, config.paths.blueprint), target);
  await Bun.write(target, edit(await Bun.file(target).text()));
  await Bun.write(join(root, config.paths.readme), readme);
  return root;
}

export function replaceOnce(text: string, search: string, replacement: string): string {
  if (text.split(search).length !== 2) throw new Error(`Fixture anchor must occur once: ${search}`);
  return text.replace(search, () => replacement);
}
