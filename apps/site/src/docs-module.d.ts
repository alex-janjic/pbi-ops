declare module "virtual:pbi-ops-docs" {
  export type DocHeading = { id: string; text: string; depth: number }
  export type DocPage = { slug: string; title: string; summary: string; html: string; headings: DocHeading[]; file: string }
  export const docs: DocPage[]
}
