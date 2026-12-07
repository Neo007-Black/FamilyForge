# FamilyForge — architecture

FamilyForge is a clean-room AI family creator for Revit 2022–2026. You describe an object, attach photos, drawings or a sketch, and get a loadable `.rfa`. It has two modes: **Parametric** (reference planes, labelled dimensions, flexing types) and **Complex 3D** (fixed-size, detailed geometry).

## 1. What we learned from BIM Pure MCP 0.1.6 (observable behaviour only)

We studied the installer `BIM-Pure-MCP-0.1.6-beta-signed.exe` without running it or decompiling the program. We read the installer's file list and the user guides it ships. Its own documentation says the family engine is deliberately obfuscated in a runtime DLL to stop source copying. FamilyForge therefore copies **no code**; it reimplements the same *kind* of pipeline from scratch.

| BIM Pure layer | Observed | FamilyForge equivalent |
|---|---|---|
| Packaging | Inno Setup 6.7; per-version folders `Revit\2022…2027` | `build.ps1` builds one DLL set per version into `dist\<v>`; `install.ps1` copies per user |
| Add-in | `BIMPure.Revit.dll` + `.addin` | `FamilyForge.Revit.dll` + `FamilyForge.addin` |
| Tools | `tool.cs` + `tool.json` compiled at runtime by Roslyn | Not in the MVP (roadmap, phase 4) |
| UI | WPF + WebView2, offline Three.js r147 preview with 3D/Plan/Front/Side | WPF window hosting WebView2; HTML/JS UI; Three.js r160 preview with the same four views |
| AI access | Drives the user's Claude Code / Codex CLI on their subscription; "structured tasks" with schema checks and ≤3 retries | 5 providers behind `IAiProvider`: Claude Code CLI, Codex CLI, Antigravity CLI, Anthropic API, OpenAI API; JSON spec + validator + bounded repair loop |
| Engine | AI → family script → JSON spec → builder; AI visual review ("Could be better"); Refine keeps the better-scoring version | AI → **FamilyForge spec** (our own format) → `FamilyBuilder`; AI visual review; Refine keeps the higher score |
| Standards | Markdown folder + `family-creator.json` (`naming_prefix`, `category_codes`, `save_folder`) | Markdown folder + `familyforge.json` (`naming_prefix`, `category_codes`, `save_folder`, `default_material_prefix`) |
| MCP | `BIMPure.MCP.exe` stdio server registered in Claude Code / Desktop | Not planned: FamilyForge calls the AI directly |

## 2. Pipeline

```
 Describe + references (WebView2 UI)
        │  postMessage
        ▼
 CreatorSession (WPF/Revit UI thread)
        │
        ├─► FamilyGenerator ──► IAiProvider (CLI or API) ──► reply text
        │        │                                            │
        │        └── JsonExtract → FamilySpec → SpecValidator ◄┘
        │                 ▲          (normalise, then check)  │ errors
        │                 └──────── Prompts.Repair ◄──────────┘  (≤ 3 retries)
        │
        ├─► RevitDispatcher (ExternalEvent) ──► FamilyBuilder ──► temp .rfa + BuildReport (+ PNG)
        │        Revit errors / "does not flex" ──► AI fix round (≤ 2)
        │
        ├─► FamilyGenerator.ReviewAsync (references + render) ──► score, good, issues
        │
        └─► Create family: final build → SaveAs → LoadFamily → PostRequestForElementTypePlacement
```

Key rules:
- **AI calls never run inside Revit API execution.** Revit work is short and goes through `RevitDispatcher`, which wraps one `ExternalEvent` behind `Task`.
- **The spec is the contract.** The AI's free text is never executed. A JSON spec is validated, previewed, built and diffed.
- **Validation before Revit.** Every type is resolved. Each labelled dimension must match its plane gap, and each EQ must be centred, or the AI gets the exact error back.
- **One undo step** when loading into the project.

## 3. Projects

| Project | Target | Purpose |
|---|---|---|
| `FamilyForge.Core` | netstandard2.0 | Spec model, expression evaluator, resolver, validator, checks, preview scene, prompts, AI providers, settings, standards. No Revit references, so it is unit-testable. |
| `FamilyForge.Revit` | net48 (2022–24) / net8.0-windows (2025+) | Ribbon, command, dispatcher, `FamilyBuilder`, load/place, WebView2 window, `CreatorSession`, `web/` UI |
| `FamilyForge.Core.Tests` | net8.0 xUnit | Expression, validator, samples, rename, JSON extraction, standards, and the full repair loop with a scripted fake AI |
| `tests/web` | Node `--test` | `geom.js` math, formatting and sample sanity |

## 4. The FamilyForge spec (v1)

Millimetres everywhere. Origin = centre of the footprint on the floor. X = width, Y = depth (front is −Y), Z = height.

```jsonc
{
  "name": "Base Cabinet 2 Door", "category": "Casework", "mode": "parametric",
  "parameters": [ { "name": "Width", "kind": "length", "value": 1200 },
                  { "name": "Door Height", "kind": "length", "formula": "Height - 120" },
                  { "name": "Door Material", "kind": "material", "value": "Laminate - Oak" } ],
  "materials":  [ { "name": "Laminate - Oak", "color": "#C8A06A", "param": "Door Material" } ],
  "planes":     [ { "name": "Left", "axis": "x", "offset": "-Width/2" } ],
  "dimensions": [ { "from": "Left", "to": "Right", "param": "Width" } ],
  "equalities": [ ["Left", "Center (Left/Right)", "Right"] ],
  "solids": [ { "id": "carcass", "kind": "box", "material": "…", "x": ["Left","Right"], "y": [...], "z": [...] } ],
  "types": [ { "name": "1200 x 450 x 850", "values": { "Width": 1200 } } ]
}
```

Solid kinds cover every Revit family form method, each as a solid or a `void`:

| Kind | Revit method | Notes |
|---|---|---|
| `box` | Extrusion | `fillet` rounds the vertical edges |
| `cylinder` | Extrusion | axis x/y/z; `innerRadius` makes rings, tubes and washers |
| `polygon` | Extrusion | regular N-gon prism (`sides`, `acrossFlats` or `radius`, `rotation`, `innerRadius`): hex nuts, octagonal posts |
| `extrude` | Extrusion | polygon in xy/xz/yz, corner radius per point `[u, v, r]`, `holes` (inner loops); `thickness` makes the profile an open centreline of a bent sheet (bends rounded: inner R − t/2, outer R + t/2; `Curves.Thicken`) for strut channels, angles and folded metal |
| `revolve` | Revolve | `[r, h]` profile about axis x/y/z through `center`; `angle` [start, end] for partial revolves |
| `loft` | Blend | `bottom`/`top` or 2+ `sections` at rising z; each a rectangle, circle or polygon |
| `sweep` | Sweep | circle (`radius`, `innerRadius` for pipes), rectangle (`size`) or custom `profile` along a 3D `path`, corners rounded by `bend` |
| `sweptBlend` | Swept blend | `start` and `end` sections along a 2-point line or 3-point arc |

`repeat: { count, step: [dx, dy, dz] }` copies any solid (louvres, slats, bolts); copies get ids `id#2`, `id#3`… Aliases accepted from the AI: `hex`/`prism` → polygon, `blend` → loft, `swept_blend` → sweptBlend. The validator enforces Revit's ~1 mm minimum (walls, gaps, sections), holes inside their profile, rising loft sections and non-collinear arc paths. Rounded corners and bends use one shared geometry routine (`Curves` in C#, mirrored in `geom.js`), so the preview matches Revit. A bound is a plane name, a number, or an expression such as `"Width/2 - 50"`. The built-in planes are `Center (Left/Right)`, `Center (Front/Back)` and `Ref. Level`.

Fidelity fields (read by the UI and checks; the builder ignores them):
- `drawingDims`: every dimension written on the drawings or in the description, with a `measure` (`width`/`depth`/`height`, or `part.x|y|z|diameter|top|bottom|count`). `SizeCheck` (C#) and `sizeCheck` (`geom.js`, live with the sliders) compare them with the family; the tolerance is 2 mm or 1 %. Mismatches go to the AI on **Refine**.
- `questions`: at most 3 critical questions with ready-made options and the option the spec assumed. Answering sends a change; **Skip** keeps the best guesses.

Nested families: `nested: [{ id, spec, values, placements: [{ at: [x, y, z], rotation }] }]`. The component is a full spec of its own (one level only), modelled around its insertion point. `values` drives its length/number parameters from host parameters or expressions, and its material parameters from host material parameters. The resolver (`Nested.ResolveAll` in C#, `resolveScene` in `geom.js`) places its parts with ids such as `handle#2/bar`, so the preview, sliders, checks and size check all include them.

How it maps to Revit:
- **Native forms first (both modes):** each part is built with Revit's own form so it can be edited in the Family Editor: box/cylinder/polygon/extrude → `NewExtrusion` (inner loops are holes), revolve → `NewRevolution`, loft → `NewBlend` per pair of sections (stacked), sweep → `NewSweep` (a path that bends in 3D is split into planar runs, one sweep each), swept blend → `NewSweptBlend`. Sweep and swept-blend profiles are given flat in XY around the origin; Revit places them on the path. Each part is made in a `SubTransaction`, regenerated and checked for volume.
- **Free-form fallback:** if Revit refuses a native form, that part is built with `GeometryCreationUtilities` as a `FreeFormElement`, and Checks says which part and why. Free-form voids are subtracted from free-form solids with `BooleanOperationsUtils`.
- **Voids:** native voids are joined with `SolidSolidCutUtils`; each cut is verified by the solid's volume, with `CombineElements` as a fallback, and voids that cut nothing are reported.
- **Parametric:** `NewReferencePlane`, `NewDimension` + `FamilyLabel`, `AreSegmentsEqual`. Extrusion faces whose bounds name a plane are `NewAlignment(...).IsLocked = true`. Revolves, blends, sweeps and swept blends flex through their flat faces (`Flex.Prepare`): a loft section's z, a revolve profile's flat steps and the ends of a straight sweep segment that are plane names or parameter expressions get a driven reference plane (hidden `FF …` formula parameter dimensioned from the centre plane or level), and those faces are locked to it. Radii and profile shapes stay as built.
- **Nested families:** after the host's own build transaction (building another document earlier invalidated the host's plane references), each component is built as its own family (temp `.rfa`, driven parameters made instance), opened and loaded with `Document.LoadFamily(host)` (path load as a fallback), placed with `NewFamilyInstance` and rotated about z. Material parameters are always linked to the host's with `AssociateElementParameterToFamilyParameter`; in Parametric mode, values that use host parameters are linked too (through a host formula parameter for expressions), so components follow the host's types.
- **Plan masking region:** with the simplified plan, a masking region is added under the footprint (`FilledRegion.CreateMaskingRegion`, Revit 2024+; skipped with a note in 2022–2023).
- **Materials:** `Material.Create` + colour. `MATERIAL_ID_PARAM` is associated to a family material parameter so users can swap it.
- **Types:** the first type is set before geometry. Each further type is created, set and regenerated in its own transaction. A failure rolls back that type only and is reported as "does not flex" (which triggers an AI fix round).
- **Simplified plan:** `FamilyElementVisibility` hides the 3D in plan. Symbolic footprint lines are locked to matching planes.

## 5. AI providers

| Provider | Auth | How it is called |
|---|---|---|
| Claude Code CLI | Claude subscription | `claude -p --output-format json [--model M]`, prompt on stdin; images as files in a private temp folder (`--add-dir`, `--allowedTools Read`) |
| Codex CLI | ChatGPT subscription | `codex exec --skip-git-repo-check --sandbox read-only --ephemeral -i img1,img2 -o last.txt -` |
| Antigravity CLI | Google account | `agy --output-format json --print-timeout Nm`, prompt piped (non-TTY = headless) |
| Anthropic API | API key (DPAPI-encrypted) | `POST /v1/messages`, base64 image blocks |
| OpenAI API | API key (DPAPI-encrypted) | `POST /v1/responses`, `input_image` data URLs |

Every call is logged to `%APPDATA%\FamilyForge\ai-activity.jsonl` with its purpose, provider, duration and sizes. The log holds no prompts, images or keys.

## 6. v0.2 status (13 Nov 2026)

These have been built, compiled and confirmed working in Revit 2025:
- **Flow:** Describe → Review (preview only) → Create. Revit is touched only by **Create family**. Revit problems from a build go into Checks and are sent to the AI by **Refine**.
- **Live sliders:** `geom.js` mirrors the C# resolver (expressions, planes, solids), so the preview, planes, dimensions and formulas update while dragging. Releasing the slider sends `setParam`, which validates and stores the value in the current type.
- **Build into:** the active family document (`BuildOptions.TargetDocument`, never closed) or a chosen `.rft` (`TemplatePath`, remembered per category). Both keep the template's category, reuse its matching named reference planes and skip parameters it has already dimensioned.
- **History:** `HistoryStore` keeps the five latest approved families (saved by Create family, one entry per family name) with a thumbnail, in `%APPDATA%\FamilyForge\history\`.
- **Model lists:** `IAiProvider.ListModelsAsync`. Live for the Anthropic and OpenAI APIs and for `agy models`; known names plus Custom for Claude Code and Codex.
- **Edit Family fix:** windowless family documents (FamilyForge temp builds, or hidden copies with the same name) are closed before loading. **Open in Family Editor** uses `OpenAndActivateDocument`.
- **UI:** premium graphite (dark) and porcelain (light) themes, champagne-gold accent, Match Windows, floating panels, view cube, gold W/D/H dimension lines.
- Token or cost tracking was considered and dropped at the user's request.

## 6b. Phase 2: fidelity (13 Nov 2026; confirmed in Revit 2025 on 16 Nov)

- **Questions first**, **Parts**, and a live **Size check** in the inspector (see section 4).
- **Three-view review:** the preview renders 3D, front and side (JPEG, 1200 px) for the AI review, plus the Revit render when one exists. The inspector shows the three views next to the score.
- **What changed:** `SpecDiff` lists the parts, parameters, materials, types and overall size that an update or refine added, changed or removed. The review then reports `requestMet` and a one-line note on whether the change did what was asked.
- The AI instructions now include the drawing-reading checklist from the Revit-family-from-image skill.

## 6c. Native forms (14 Nov 2026; confirmed in Revit 2025 on 16 Nov)

Parts are now native Revolve, Blend, Sweep and Swept Blend forms (not free form) in both modes, with a free-form fallback reported in Checks. See section 4.

## 6d. Nested families and plan masking (14 Nov 2026; both confirmed working in Revit 2025 on 16 Nov)

Sample: `base-cabinet-handles.spec.json` (two nested bar handles whose length follows the cabinet height and whose material is the cabinet's Hardware Material).

## 6e. AI check (16 Nov 2026; confirmed working in Revit 2025)

One attempt (19 Nov): the automatic AI check (review, score, fix rounds, Refine, check level, "Ask me before fixing") was removed. Generate first makes a short `QuestionsAsync` call; if something critical is unclear the Describe screen shows up to 3 questions (best guesses preselected, Build or "Skip, use best guesses") and Generate is sent again with `answers` or `skipQuestions`. The design call then runs once with a self-check list ("GET IT RIGHT FIRST TIME") and one embedded sample of the same category and mode (`Generation/Examples.cs`, samples embedded in FamilyForge.Core); at most one repair call when the spec breaks a rule. Revisions go through Change with AI. The size check stays.

The Quick/Balanced/Exact choice and "Ask me before fixing" were removed from the Describe screen at the user's request (16 Nov); the check is fixed at the former Balanced level. AppSettings still has CheckLevel and AskBeforeFix so older settings files load, but nothing uses them.

## 6f. Voids left for the user, and visibility (16 Nov 2026; awaiting a Revit test)

- **Voids:** "Cut voids for me" switch on the Describe screen (off by default, saved in settings as `CutVoids`). When it's off, voids are built but not joined. Checks lists "To cut in Revit · Modify → Cut Geometry: void → solids it overlaps". When it's on, cuts are automatic as before. A "Can't keep elements joined" error is resolved with Revit's own Unjoin (`QuietFailures`) instead of rolling back the build. The AI is told to draw holes, notches, grooves and recesses into outlines (extrude holes and notches, revolve steps, inset panels) and to use voids only as a last resort.
- **Visibility (roadmap step 2):** per solid, `detail` (coarse/medium/fine), `views` (plan/front/side) and `visible` (a yes/no parameter). Top-level `symbols` holds plan-only symbolic lines: line, polyline, rect, circle, arc, and mask (a masking region, Revit 2024+). In Revit these use `FamilyElementVisibility` (Model for forms, ViewSpecific for symbolic curves), `IS_VISIBLE_PARAM` linked to the family parameter, `NewSymbolicCurve` and `FilledRegion.CreateMaskingRegion`. The simplified plan uses the same visibility code. The preview hides parts switched off for the current type, shows symbols in Plan, and honours `views`. It shows Fine until the detail switch is added. Symbols don't flex with parameters yet. Sample: `visibility-demo.spec.json`.

## 6g. Roadmap steps 2-9 (16 Nov 2026; built in one go, browser tests pass, awaiting a Revit build and test)

- **Step 2 UI:** Coarse/Medium/Fine switch in the preview toolbar, shown only when the family uses `detail`; yes/no parameters as switches, saved per type (`setParam` with a boolean).
- **Step 3, parametric arrays:** `repeat.count` may be an integer parameter or a formula. Expressions gained `round`, `rounddown` and `roundup`. In Parametric mode the copies become a Revit `LinearArray` labelled with the count parameter (`ArrayRepeats`); the spacing stays at the built type's step. `FormulaUnits.ToRevit` adds Revit units to formula numbers (count formulas come out unitless: `rounddown((Width - 63 mm) / 42 mm) + 1`), and is used for every length, number and integer formula. Sample: `louvre-array.spec.json`.
- **Step 4, angles:** `rotate { axis, about, angle }` on any solid, with `min`/`max` safe ranges on parameters (sliders stop there; types outside are refused). In Revit a single box turns parametrically (`TurnedBox`: reference plane through the pivot, extrusion sketched on it, labelled angular dimension to a fixed plane; the angle must stay clear of 0°/180° or of 90° across types, otherwise it is fixed). Other turned solids are rotated at the built angle. Turning blades in an array are a nested blade family with its own Angle, placed with a placement `repeat`, which becomes a labelled array of instances. Sample: `louvre-blades-angle.spec.json`. Fixed 19 Nov: the turning plane needs a regenerate before its angular dimension (otherwise "One of the conditions for the inputs was not satisfied" and the angle stayed fixed). Revit refuses a type formula that uses an instance parameter, so `Nested.PropagateInstance` makes such formulas instance (array `Count = round(Length / Spacing)`).
- **Step 5, MEP connectors:** `connectors` (duct/pipe/electrical/cabletray/conduit; system, round/rect, at, direction, size from parameters, flow). Revit: `ConnectorElement.Create…Connector` on the part's face at the point (ring faces accepted), otherwise on a 10 mm collar; the size is linked to its family parameter. Preview: coloured rings and arrows; inspector Connectors list. Samples: `ceiling-diffuser.spec.json`, `fan-coil-unit.spec.json`.
- **Step 6, lookup tables (fittings only, 19 Nov):** `lookups { name, key, columns, rows }` are allowed only on fittings and accessories. The key is the instance length parameter the connectors drive (e.g. Nominal Diameter); row keys are sizes in mm ("50"). Revit: CSV with a `##length##millimeters` key column imported with `FamilySizeTableManager`; columns get `size_lookup(table, "col", default, Nominal Diameter)` and become instance parameters with the key. The Model (text key) picker for equipment was removed: equipment uses one type per model (fan coil sample).
- **Step 7, fittings:** `partType` (Elbow, Tee, Cross, Transition, Cap, Union, Wye, ValveNormal, Damper…), the connector count checked per part type, the Fitting system filled in, connector `angle` linked to Angle (`CONNECTOR_ANGLE`), and `FAMILY_CONTENT_PART_TYPE` set. New categories: Air Terminals, Duct/Pipe Fittings and Accessories, Cable Tray and Conduit Fittings. Part Type dropdown on the Describe screen for fitting categories. Sample: `pipe-elbow.spec.json`. Parametric elbow (19 Nov, `pipe-elbow-angle.spec.json`): a tube revolve `{ radius, bend, angle: [0, "Angle"] }`; Revit links the end angle to Angle and `FlexTube` labels a diameter dimension on the profile circle and a dimension from the revolve axis to the circle (far side = bend + radius), so Outside Diameter and Bend Radius from the table reshape it. End B uses `at` with `cos`/`sin` and `direction: [dx, dy, dz]`; its connector sits on the revolve end face and turns with Angle (checked in Revit 2025).
- **Step 8, subcategories:** `subcategory` per solid; made under the family category (`NewSubcategory`) and set on the form.
- **Step 9, 2D symbol on 3D families (19 Nov):** standalone detail/annotation families were removed. A 3D family gets `planSymbol { show: only | with3d, as: lines | detail }` with its `symbols`. Describe screen: 2D symbol None / From the 3D / My reference (symbol images and sketches kept apart from the 3D references), In plan views show, Draw it as. Review card: Symbol only / + 3D, Symbolic lines / Detail component, Redraw, From image, Sketch, Remove (`symbol` message). Lines: symbolic curves, straight ones locked to the reference planes they lie on, so joined lines stretch with every type; text is skipped. Detail component: a Detail Items family built from the symbols (first type's size, text allowed) and placed on the Ref. Level (work-plane based inside a model family). Symbol only hides the 3D in plan (preview too).
- Rename updates rotate, connectors, lookups, symbols and placement repeats.

## 7. Roadmap (updated 16 Nov 2026)

FamilyForge stays a plain Revit plugin: it calls the AI directly (CLIs or APIs). Decided not to do: an MCP server, a runtime tool platform, importing STEP/SAT details, replacing the Three.js preview.

**Confirmed in Revit 2025 (16 Nov):** native forms, nested families, AI check, fidelity (questions, parts, size check, three-view review, what changed), plan masking region. **Waiting for a Revit test:** flexing curved parts, visibility, voids left for the user to cut, and steps 3-9 (section 6g). Open: an example of an inaccurate family to diagnose; tests in Revit 2022, 2024 and 2026.

1. **Flexing curved parts (built 16 Nov, awaiting a Revit test):** flat faces of revolves, blends and sweeps lock to driven planes; sample `flex-curved-demo.spec.json`. Radii don't flex yet.
2. **Visibility settings and plan symbols (built 16 Nov, awaiting a Revit test):** Coarse/Medium/Fine per part (simple stand-in box at Coarse), view-type visibility, Visible (yes/no) parameters; 2D plan symbols inside 3D families (symbolic lines, arcs, filled/masking regions); Coarse/Medium/Fine switch in the preview.
3. **Parametric arrays (built 16 Nov, awaiting a Revit test; see 6g):** `repeat` count from a formula, built as a labelled `LinearArray` (first/last locked); fixed-pitch or even-fill modes, minimum 2. Example: louvre blade count from the terminal width.
4. **Reference-line angles (built 16 Nov, awaiting a Revit test; see 6g):** angle parameters on reference lines with labelled angular dimensions; parts and nested families ride on them (louvre/damper blades, flaps, tilted panels). Safe-range check.
5. **MEP connectors (built 16 Nov, awaiting a Revit test; see 6g):** pipe, duct and electrical connectors for equipment and air terminals, sizes linked to parameters; flanges and collars sized from the connector.
6. **Lookup tables (built 16 Nov, awaiting a Revit test; see 6g):** CSV size tables in the family (`FamilySizeTableManager`), `size_lookup` formulas, AI builds them from manufacturer charts, Model selector in the preview; standard flange dimensions.
7. **Fittings and accessories (built 16 Nov, awaiting a Revit test; see 6g):** duct/pipe fittings with Part Type (elbow, tee, transition, cap, flange), angle-driven bends, flanged valves as pipe accessories, routing-preference notes.
8. **Subcategories (built 16 Nov, awaiting a Revit test; see 6g):** parts on subcategories (Hardware, Glass, Frame) for Visibility/Graphics.
9. **2D families (built 16 Nov, awaiting a Revit test; see 6g):** detail items (lines, filled regions, text; reference planes and labelled dimensions so they flex) and generic annotation symbols (limited flexing: the API can't add reference planes to annotation families); 2D (SVG) preview.
10. **Distribution:** per-user installer for Revit 2022–2027, code signing, auto-update, licensing (decisions needed).

Not doing: title blocks (decided 14 Nov 2026).

## 6h. Edit existing .rfa (full analysis + element modification)
- **Step 1 (instant analysis):** selecting or opening an `.rfa` (`PickRfaAsync` / `AnalyzeExistingAsync`) runs `FamilyReader.Read(Document)` to inspect every 3D solid/void (`#elementId`, form kind, bounding box, subcategory, material, visibility), all parameters/formulas/types/lookup tables, reference planes, reference lines, labelled dimensions, EQ constraints, parametric arrays, MEP connectors, nested family instances, 2D symbolic/detail items, and family behaviour flags (`WorkPlaneBased`, `AlwaysVertical`, `Shared`, `PartType`), displaying a structured **Family Analysis** card and asking **"What things need to update?"**.
- **Step 2 (AI edit & Revit apply):** `Prompts.EditRequest` sends the complete analysis and skeleton spec to the AI. `FamilySpec` supports `deleteElements` (by `#elementId`), `deleteParameters`, `deleteTypes`, `clearFormula`, parameter type/instance switching, family behaviour flags, void cuts against existing solids, and connectors placed on existing solid faces.
