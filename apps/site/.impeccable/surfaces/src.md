---
version: 1
slug: "src"
primary_target: "src"
related_targets: []
---

# Landing page

Scope: `apps/site/src`, the public landing page for PBI-Ops. Visitor mode: Persuade.

Audience and job: platform owners, reporting engineers and DevOps engineers at SaaS providers who run Power BI for many customers and are deciding whether this open-source project is worth following, starring or trying. Action: star or open the repository; secondary, read the roadmap and the quick start.

Proof on hand: the product itself in the tour (the real admin UI on the demo fleet, from the screenshots in docs/images), the lifecycle shown working (simulated fleet rollout), the quick start with the real commands (Compose, the command line, the host API, the MCP server), the architecture, the roadmap gates, the stated promises. No customers, testimonials, metrics or benchmarks exist and none are shown.

Constraints: the project is at 1.0; the page says so in its first line. Fleet data is simulated and labelled. Terminal output is illustrative and labelled. Every claim follows `docs/` and the code: when the product changes, the page's copy changes with it. No Microsoft marks. Independent-project notice in the footer.

Memorable moment: the hero's fleet rolling out by itself, a release washing across the cells. It plays a rollout the way the product runs one: a first wave, a stop for a person, equal waves after it, and a stop when a step fails.

## Direction contract

THESIS: An open-source project page that proves its mechanism in the first viewport: a fleet of customer cells taking a release, wave by wave. It refuses the category default of a dark developer-tool hero with a gradient glow and three feature cards.

OWN-WORLD: The established PBI-Ops system. Ivory paper, deep Fabric-teal ink, mist dot-grid panels, Power BI yellow as the signal, four pastel fields that own whole regions, Schibsted Grotesk at regular weight, Cascadia Mono for labels and code, square controls.

STORY: The visitor learns what PBI-Ops is, believes it because the lifecycle, manifest, architecture and promises are shown plainly, and stars the repository or reads the roadmap.

FIRST VIEWPORT: Announcement bar stating that 1.0 is out. Mono navigation. Left on paper: the headline "One release. Five hundred workspaces." at display size, the one-sentence description, and the primary action "Star on GitHub" with "See the quick start" beside it. Right: a field-yellow dot-grid panel holding the auto-playing rollout of 500 cells on a sheet that runs off the right and bottom edges.

FORM: gaiia's page grammar played in PBI-Ops's voice: split hero, scrubbed statement, a product tour on a field-blue dot-grid (real screens, auto-advancing until someone picks one), persona band, pinned lifecycle story, ruled capability grid, then the open-source sections gaiia has no equivalent for (terminal and manifest, architecture, promises, roadmap by gates), a yellow closing field and an ink footer. Signature interaction: the self-running rollout. Motion grammar: decelerating rises, scroll-scrubbed type, a pinned panel changing field colour, a slow marquee, lines that draw. seed: none (pinned) "it should have a open-source feeling but using a similiar design like gaiaa (don't make it feel like it's the same website), come up with all the content that is relevant and add those animations like gaiia has around them".

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

## Documentation pages

`/docs` and `/docs/<guide>` render docs/*.md at build time (apps/site/docs-plugin.ts). Visitor mode: Read. Same header and footer as the landing page; a guide list on the left, the article at a 70-character measure, "On this page" on the right from xl. Tables scroll inside themselves, code sits on the rail like the landing page's terminal. Links between guides stay inside the site; anchors follow GitHub's, so the same Markdown works on GitHub and here. Every page gets its own index.html at build, so any static host serves it.
