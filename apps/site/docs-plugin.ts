import { copyFileSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from "node:fs"
import { join, posix, resolve } from "node:path"
import { Marked, type Tokens } from "marked"
import type { Plugin } from "vite"

/*
 * The documentation in docs/*.md, as pages of the site. The Markdown is turned into HTML here, at build time,
 * so the browser receives finished pages and no Markdown parser. Links between the guides become links
 * between pages; a link to a file in the repository goes to that file on GitHub.
 */

const MODULE_ID = "virtual:pbi-ops-docs"
const RESOLVED_ID = "\0" + MODULE_ID

export type DocHeading = { id: string; text: string; depth: number }
export type DocPage = { slug: string; title: string; summary: string; html: string; headings: DocHeading[]; file: string }

/** GitHub's anchors, so a link written for GitHub, like changes.md#packs, lands in the same place here. */
function slugify(text: string) {
  return text
    .toLowerCase()
    .trim()
    .replace(/<[^>]+>/g, "")
    .replace(/[^\p{L}\p{N}\s_-]/gu, "")
    .replace(/\s/g, "-")
}

function escapeHtml(text: string) {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;")
}

function plain(html: string) {
  return html
    .replace(/<[^>]+>/g, "")
    .replace(/&amp;/g, "&")
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&quot;/g, '"')
    .replace(/&#39;/g, "'")
}

const LINK_ICON =
  '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="square" aria-hidden="true"><path d="M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7"/><path d="M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7"/></svg>'

function render(file: string, markdown: string, repoUrl: string): DocPage {
  const slug = file === "README.md" ? "" : file.replace(/\.md$/, "")
  const headings: DocHeading[] = []
  const seen = new Map<string, number>()
  let title = ""

  const href = (target: string) => {
    if (/^(https?:|mailto:|#)/.test(target)) return target
    const guide = /^([\w-]+)\.md(#.*)?$/.exec(target)
    if (guide) return (guide[1] === "README" ? "/docs" : `/docs/${guide[1]}`) + (guide[2] ?? "")
    // Anything else is a file in the repository, written relative to docs/.
    const path = posix.normalize(posix.join("docs", target)).replace(/^\/+/, "")
    return `${repoUrl}/blob/main/${path}`
  }

  const marked = new Marked({ gfm: true })
  marked.use({
    renderer: {
      heading(this: { parser: { parseInline(tokens: Tokens.Generic[]): string } }, token: Tokens.Heading) {
        const inner = this.parser.parseInline(token.tokens)
        if (token.depth === 1) {
          title ||= plain(inner)
          return ""
        }
        const base = slugify(plain(inner))
        const n = seen.get(base) ?? 0
        seen.set(base, n + 1)
        const id = n === 0 ? base : `${base}-${n}`
        if (token.depth <= 3) headings.push({ id, text: plain(inner), depth: token.depth })
        return `<h${token.depth} id="${id}">${inner}<a class="doc-anchor" href="#${id}" aria-label="Link to this section">${LINK_ICON}</a></h${token.depth}>\n`
      },
      link(this: { parser: { parseInline(tokens: Tokens.Generic[]): string } }, token: Tokens.Link) {
        const to = href(token.href)
        const external = /^https?:/.test(to) && !to.startsWith("https://pbiops.app")
        return `<a href="${escapeHtml(to)}"${external ? ' rel="noopener"' : ""}>${this.parser.parseInline(token.tokens)}</a>`
      },
      code(token: Tokens.Code) {
        const lang = (token.lang ?? "").split(/\s/)[0] ?? ""
        return (
          `<div class="doc-code"><div class="doc-code-bar"><span>${escapeHtml(lang || "text")}</span>` +
          `<button type="button" data-copy>Copy</button></div><pre><code>${escapeHtml(token.text)}</code></pre></div>\n`
        )
      },
    },
  })

  const body = (marked.parse(markdown) as string)
    .replace(/<table>/g, '<div class="doc-table"><table>')
    .replace(/<\/table>/g, "</table></div>")

  // The first paragraph says what the guide is about; it is the page's description and its line in the index.
  const first = /<p>([\s\S]*?)<\/p>/.exec(body)
  const summary = first ? plain(first[1]!).replace(/\s+/g, " ").trim() : ""

  return { slug, title: title || slug, summary, html: body, headings, file }
}

export function docsPlugin({ docsDir, repoUrl }: { docsDir: string; repoUrl: string }): Plugin {
  const dir = resolve(docsDir)
  const pages = () =>
    readdirSync(dir)
      .filter((f) => f.endsWith(".md"))
      .sort()
      .map((f) => render(f, readFileSync(join(dir, f), "utf8"), repoUrl))

  let outDir = "dist"

  return {
    name: "pbi-ops-docs",
    configResolved(config) {
      outDir = resolve(config.root, config.build.outDir)
    },
    resolveId(id) {
      return id === MODULE_ID ? RESOLVED_ID : null
    },
    load(id) {
      if (id !== RESOLVED_ID) return null
      for (const f of readdirSync(dir)) if (f.endsWith(".md")) this.addWatchFile(join(dir, f))
      return `export const docs = ${JSON.stringify(pages())};`
    },
    configureServer(server) {
      server.watcher.add(dir)
      server.watcher.on("change", (file) => {
        if (!file.startsWith(dir) || !file.endsWith(".md")) return
        const mod = server.moduleGraph.getModuleById(RESOLVED_ID)
        if (mod) server.moduleGraph.invalidateModule(mod)
        server.ws.send({ type: "full-reload" })
      })
    },
    // Every page gets its own index.html, so any static host serves /docs/connecting without being told how.
    closeBundle() {
      const shell = join(outDir, "index.html")
      let html: string
      try {
        html = readFileSync(shell, "utf8")
      } catch {
        return
      }
      for (const page of pages()) {
        const folder = page.slug ? join(outDir, "docs", page.slug) : join(outDir, "docs")
        mkdirSync(folder, { recursive: true })
        const title = page.slug ? `${page.title} · PBI-Ops documentation` : "PBI-Ops documentation"
        writeFileSync(
          join(folder, "index.html"),
          html
            .replace(/<title>[\s\S]*?<\/title>/, `<title>${escapeHtml(title)}</title>`)
            .replace(/(<meta\s+name="description"\s+content=")[^"]*(")/, `$1${escapeHtml(page.summary)}$2`)
        )
      }
      // Hosts that serve 404.html for unknown paths still land in the site, which says the page is not there.
      copyFileSync(shell, join(outDir, "404.html"))
    },
  }
}
