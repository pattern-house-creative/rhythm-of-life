# Which stars the sky shows

The sky is bounded: it draws at most 300 stars the engine serves, chosen from every star the household can read, and
beside them the household's dashboards. This page follows a record from its source to a drawn, named star, lists each
rule with where it lives, and says how to tell a star that is missing from one that is only unnamed or off-screen. The
facts are pinned by fixture tests on fictional households: `engine/tests/Knowledge.Tests/SkySelectionTests.cs` (the
engine's overview, with `SkyPlacesTests` beside it) and `app/tests/sky-selection.test.ts` (what the app draws and
names of it).

## The pipeline

```mermaid
flowchart TD
  A[A source record or a native memory, project, measurement or document] --> B[Rebuild every 15 minutes writes the map snapshot]
  B --> C{Served to this reader now?}
  C -- no --> X1[Not on the map for this reader]
  C -- yes --> D{Confirmed by a rebuild in the last 35 minutes?}
  D -- no --> X2[Not on the map: stale]
  D -- yes --> K[Kept places first, at most 80 of 300: pins, projects with open work, data stars, stars dashboards read, new memories]
  K --> E[Then ranked: memories and what they cite, documents, themes, the rest; most linked, then newest]
  E --> F{In the first 300?}
  F -- no --> X3[Off the overview: search finds it and says its place]
  F -- yes --> G[App adds every dashboard, beside the stars it reads or on its own, and reads a missing pin by id]
  G --> I{Work item with Work items on the sky off?}
  I -- yes --> X5[Hidden by the setting]
  I -- no --> J[Drawn, kept inside the sky]
  J --> L{Named at rest and room for its name?}
  L -- yes --> M[Drawn and named]
  L -- no --> N[Drawn, named on tap, hover, zoom or Show all labels]
```

## The rules

| # | Rule | Where |
|---|---|---|
| 1 | A rebuild lists each source within its caps (5,000 records a pass, `graph.maxMemories`, `graph.maxDocuments`) and writes the snapshot and its links (12,000 at most). | `RelationshipHost` (the pass), `RelationshipEngine.Refresh`, `RelationshipDiscovery.MaximumRecords` |
| 2 | A star is served only while its record is current, authorized and readable by this reader; a native memory's while the memory is not held, deprecated or past its end; a project's while it is listed. | `RelationshipEngine.Served`, `MemoryStars.Served` |
| 3 | A star is served only while a rebuild confirmed it within `graph.freshnessSeconds` (2,100 s). A source whose adapter is off stops being served after that. | `RelationshipEngine.Readable` |
| 4 | The overview keeps places before the ranking (P1, P2, below), then ranks every other fresh star: memories and notes, and what a memory cites by a verified link, first; a replaced memory next; then documents, themes and the rest; within each, most linked, then newest, then by id. It takes `graph.nodeLimit` (300) and the links among them, verified first, at most twice that. The page says how many places it kept. | `RelationshipEngine.ReadSnapshot`, `SkyPlaces.Overview` |
| 5 | Only providers on the map are shown; that filter runs after the cut, and a kept place goes only to a star whose provider is shown. | `GraphProjection.Create`, `AdapterRegistry.Shows` |
| 6 | The app keeps readable stars and the links whose two ends it has. | `app/server/relationshipGraph.ts` |
| 7 | Every saved dashboard joins the sky once the map has stars: beside the stars it reads that are on the map, or on its own when none is. One a screen was asked to open joins whatever is there. | `withDashboards` in `app/src/dashboards.ts` |
| 8 | A pinned star the page lacks is read by id, with its links, at each refresh. The ambient sky (and the explorer's, `skyLimit`) then takes at most 300 of the stars the engine served, and every dashboard star in a place of its own beside them: the opened star, pinned stars, unlinked dashboards, one star per cluster and source, the four newest, their neighbours, then by rank (projects 12, memories 10, what a memory cites 6, other records 0, Drive files −3; a pin +100; links and recency add a little). | `readPinned` in `app/src/useKnowledge.ts`; `ambientWindow`, `graphWindow`, `rankNodes` in `app/src/graphView.ts` |
| 9 | With Work items on the sky off, work items are not drawn unless selected or pinned. | `withoutWork` in `app/src/graphView.ts` |
| 10 | Every drawn star is kept inside the sky at rest; pan and zoom can move it off-screen. | `containGraph` in `app/src/graph.ts` |
| 11 | At rest the sky names topics, folders and projects, dashboards, pinned stars and memories linked to two or more stars; a sky wider than a phone's also names each cluster's hub and runner-up. Collisions decide which names fit, by weight: selected, pointed at, pinned, lit, landmark, dashboard, cluster hub, memory. Every name shows with Show all labels, zoom past 1.6, or under ten stars. | `namedAtRest`, `labelWeight`, `placeLabels` in `app/src/graph.ts`; the `show-labels` class in `app/src/Constellation.tsx` |

## Kept places, promises and reasons

Deterministic, bounded and within the existing access rules: nothing here shows a star a reader is not served.

- **P1. Kept places.** Before the ranking, the overview keeps a place for each of these, in this order while the share
  lasts, each group in the ranking's own order: pinned stars (the household's pins, oldest first), projects with open
  work (a member, by its `in_project` link, that is a work item not done or cancelled), every data star, the stars the
  household's dashboards read (each dashboard's newest version), then P2's new memories. The share is
  `SkyPlaces.Share`: at most 80 places, and never more than half of the overview, so a dense sky still shows its
  best-connected memories. The engine reads the pins and the dashboards' stars (`read_sky_pins`, `read_dashboards`) only
  for the app's login and harnesses; the engine's own reads keep places for the snapshot's own kinds alone. A project
  with members and no open work waits for its rank.
- **P2. New memories.** A memory or note saved in the last day that no rebuild has linked yet keeps a place; once a
  rebuild links it, it competes by its links.
- **P3. The app keeps its promises.** A pinned star the page lacks is read by id and drawn; every dashboard is drawn
  whether or not its stars made the cut; dashboard stars take places of their own instead of pushing served stars off.
- **P4. Say why.** In any answer but the overview (a search, `get`, neighbours or a project's members), a star the
  overview leaves out carries `place`: its `rank` in the overview's order, `of` how many readable stars, and how many
  the overview `holds`. An overview read names, in `absent`, each known id it was given and does not hold that this
  reader is served, with the gate it stopped at: `ranked` (with its rank), `stale` (rule 3) or `hidden` (rule 5); a
  `get` that finds no star does too. A star the reader is not served, or no such star, is named nowhere, so one another
  reader holds answers as an unknown one does. The explorer shows the place under "Not on the sky now".

## Missing, unnamed or off-screen

- **Missing:** search for it. In the explorer, a star found under "Not on the sky now" is readable but off the overview:
  its row says where the overview's order ranks it ("ranked 412 of 699", the full sentence on hover). Not found at all:
  not served to you (rule 2), not confirmed lately (rule 3), or its provider is not on the map (rule 5). An AI client
  can ask the same with the map tool: a known id the overview leaves out comes back in `absent` with its gate.
- **Unnamed:** it is drawn; tap it, point at it, zoom in or turn on Show all labels (rule 11).
- **Off-screen:** it is drawn but outside the view after a pan or zoom; Reset graph view brings it back (rule 10).
