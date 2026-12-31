import { resolve } from "node:path";
import { parseArgs } from "node:util";
import { sync } from "./sync.ts";

const { values } = parseArgs({
  options: {
    root: { type: "string", default: resolve(import.meta.dir, "../../..") },
    "preview-clip": { type: "boolean", default: false },
  },
});

const written = await sync({ root: resolve(values.root), previewClip: values["preview-clip"] });
for (const path of written) console.log(`synced ${path}`);
