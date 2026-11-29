---
version: 1
slug: "src-styleguide"
primary_target: "src/styleguide"
related_targets: []
---

# Styleguide

Scope: `apps/web/src/styleguide`, the living reference for the PBI-Ops design system. Visitor mode: Read, carrying Operate and Persuade specimens.

Audience and job: contributors and designers building new admin screens or landing sections. They come to learn the colour roles and why each hue has its job, see the patterns working, and copy tokens and components.

Content: foundations (colour, type, shape, depth, motion), shadcn-based components, dashboard patterns (fleet grid, rollout waves, customers table, honest states, destructive confirmation), landing patterns (hero vignette, pinned lifecycle story, ruled capability grid, marquee band, closing call).

Constraints: no fabricated customers, testimonials or metrics; sample fleet data is labelled simulated. No Microsoft marks. Light and dark both supported.

Memorable moment: pressing "Run wave" and watching the release wash across 500 customer cells.

Unresolved: the landing page's call to action and copy; whether the fleet overview leads with the grid or the table.

## Direction contract

THESIS: The fleet is a grid of cells and every surface is built from that cell: square controls, hairline-ruled matrices, one dot per customer. It refuses the category default of a grey admin panel with rounded cards and a single blue accent.

OWN-WORLD: Ivory paper and a near-neutral canvas. Deep Fabric-teal ink carries text, the rail and the primary button. Power BI yellow is the scarce signal: mark, selection, the moving front of a rollout. Fleet blue marks everything interactive or running. Four pastel fields (yellow, teal, blue, coral) own whole regions. Schibsted Grotesk at regular weight for display, Cascadia Mono for data. Square controls, 8px containers, 24px bubbles on dot-grid mist panels.

STORY: The visitor understands what each colour means, sees the dashboard and landing patterns behaving, and leaves able to build an on-system screen.

FIRST VIEWPORT: Ink rail on the left with the formation mark and the section list. To its right the product name and tagline at display size on canvas, directly above the live Fleet Grid of 500 simulated cells with its "Run wave" control and state legend. The signature works before any swatch appears.

FORM: Living styleguide, one scrolling page with a persistent section rail. Signature interaction: Run wave. Motion grammar: decelerating rises with a slight blur, a marquee band, a pinned story whose field colour changes per step. seed: none (pinned) "it should follow the design you see on gaiia but use colors that are more Microsoft / Power BI / Fabric oriented while using those animations you see on this website".

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
