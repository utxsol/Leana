const XML_ENTITIES: Readonly<Record<string, string>> = {
  "&": "&amp;",
  "<": "&lt;",
  ">": "&gt;",
  '"': "&quot;",
};

export function escapeXml(text: string): string {
  return text.replaceAll(/[&<>"]/g, (char) => XML_ENTITIES[char] ?? char);
}

export function escapeMarkdown(text: string): string {
  return text.replaceAll(/[\\`*_[\]<>|~$&]/g, "\\$&").replaceAll(/\s+/g, " ");
}

export function details(summaryHtml: string, body: string): string {
  return `<details>\n<summary>${summaryHtml}</summary>\n\n${body}\n\n</details>`;
}
