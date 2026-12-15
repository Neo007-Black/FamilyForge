# FamilyForge beta sprint progress

## Baseline

The sprint branch `codex/familyforge-beta-sprint` starts from `3ca0d453df2995ce05073416eeeaa5e0bdf4b1e8` (`main`, FamilyForge v2.0.7). The checkout was clean. The attached engineering roadmap was read in full. Core, WebView, and QA changes were developed in isolated Git worktrees and reviewed in the integration checkout.

- Core targets `netstandard2.0`. The Revit add-in targets `net47` for 2018–2020, `net48` for 2021–2024, and `net8.0-windows` for 2025–2026. The installed application supplies the runtime Revit APIs. NuGet assemblies support automated compile checks.
- v2.0.7 already held native forms, reference planes, labelled dimensions, some parametric geometry, connector creation, nested families, lookup tables, 2D symbols, Complex 3D previews, existing-RFA editing, and type regeneration. Review had template inventory and manual parameter editing. The example library indexed approved JSON by name and keywords. Regeneration and the first-type size measurement left native flex, host cutting, and connector behavior unverified.
- Linux, .NET SDK 8.0.419, and Node. No Windows/Revit installation or RFT library is available in this environment. Native behavior and Windows DPAPI tests require a Windows test environment. Installer and release publication remain pending.
- Baseline `node --test tests/web/geom.test.mjs` exited 0. Baseline `dotnet test tests/FamilyForge.Core.Tests/FamilyForge.Core.Tests.csproj -c Release --nologo` exited 1 with 164 passed and two Windows DPAPI failures: `EmailAccessEnforcesAllowlistAndDpapiTokenExpiry` and `ExpiredAccessStatusMentionsSupportEmail`. The existing access and encryption code remains in use.

## Roadmap checklist

| ID | Priority | Status | Acceptance evidence still needed |
| --- | --- | --- | --- |
| D1 | P0 | Implemented. Windows regression tests passed. Live Revit 2019 verified a ceiling-hosted Air Terminal build and face-template category assignment. | Imperial/localized native checks and Door/Window build and placement. |
| D2 | P0 | Implemented. Automated tests and live Revit 2019 template extraction and native build checks passed. | Installed WebView flow, newer native Revit versions, and project placement/cutting. |
| D3 | P0 | Implemented for supported boxes. Core and web tests passed. | User deferred live Revit. Use the Day 3 smoke fixture to verify installed Review and native connector and formula behavior. |
| D4 | P0/P1 | Implemented for basic forms. Core and web tests passed. | Live Revit verification deferred. Door fit, advanced native constraints and connectors remain outside strict approval. |
| D5 | P1 | Implemented opt-in scratch-project checks for the initial family scope. | Live Revit validation deferred. Door leaf fit and swing, nonrectangular openings, and broader MEP categories remain outside this checkpoint. |
| D6 | P0/P1 | Implemented draft QA and explicit approval for the local preview. | Native acceptance remains pending. Automatic compatible reuse was deferred. |
| D7 | P0 | Local preview 2.0.7.12 built and verified. | Live Revit acceptance and release publication remain pending. |

## Day 1. Template resolution

- `FamilySpec` now accepts optional `builtInCategory` with a stable `OST_*` name. Legacy specs use `category`. Explicit placement names are normalized or rejected with diagnostics. Automatic choice prioritizes compatible native names and alternate units before a permitted generic candidate. Equal ranking requires a deliberate selection. Previously inspected localized templates are eligible by native metadata. A custom file can be selected using the file picker.
- `TemplateResolver` reads native category and placement from the new family document before building. An explicit file uses the chosen path. A failed assignment or incompatible placement blocks the build. New files default to applying the target category. Preserve mode requires a matching target, except a legacy Generic Models specification with no stable category ID may adopt the selected supported native category. Existing active-family safeguards and the explicit category edit remain in place. Generic fallbacks are disabled for Doors, Windows, and 2D families. Specialized templates are inspect-only except experimental native Doors and Windows. Category/placement engine eligibility has no live validation in this environment.
- `CreatorSession` shares the installed inventory with Review and accepts custom paths from the local file picker. Selecting an RFT reads its Revit metadata on the dispatcher, reports placement, category, and eligibility, and closes the temporary document without saving. The asset cache uses the file path, Revit version, file size, and modification time. The companion smoke checklist records the live validation steps. `FamilyBuilder` verifies category and placement in the transaction and preserves the legacy work-plane flag for unhosted designs. The old project version and template source are unchanged.
- Day 1 xUnit added `TemplateResolutionTests.cs` with 19 cases. The Linux-compatible Core run exited 0 with 183 passed after excluding the two known DPAPI cases. `node --check src/FamilyForge.Revit/web/app.js`, `node --test tests/web/geom.test.mjs`, and `git diff --check` exited 0.
- The first Revit 2026 reference build exited 1 because the existing asset packer invokes `powershell`, which the Linux image lacked. A task-local PowerShell 7.4.13 runs the existing packer. `dotnet build src/FamilyForge.Revit/FamilyForge.Revit.csproj -c Release -p:RevitVersion=<version> -p:EnableWindowsTargeting=true --nologo` exited 0 for 2019, 2024, and 2026, with one baseline `CS1998` warning in each build. Other versions and installer packaging were not run.
- The mocked WebView bridge smoke check exited 0. It exercised the target category from the stable ID, ignored an obsolete metadata response, and confirmed the intended active-family and template category payloads. It was a Node mock without WebView2 or Revit.
- Implementation locations are `src/FamilyForge.Core/Spec`, `src/FamilyForge.Core/Generation/Prompts.cs`, `src/FamilyForge.Revit/RevitOps/{RevitHelpers,TemplateResolver,FamilyBuilder}.cs`, `src/FamilyForge.Revit/UI/CreatorSession.cs`, and `src/FamilyForge.Revit/web/{app.js,index.html}`. See `docs/REVIT-SMOKE-TESTS.md` for the Day 1 live acceptance checks.

## Pause checkpoint

The user requested a pause after Day 1. Later work is isolated in the existing workstream checkouts and `/workspace/FamilyForge-sprint-next`. The sprint branch contains the Day 1 implementation. Start the next integration with template scene extraction and presentation once the sprint resumes.

## Windows sprint continuation

- The original Windows folder has no Git metadata. The separate checkout at `fd588f5` remained untouched. Fetched release commit `3ca0d45`, overlaid the 13 existing Day 1 paths, and checkpointed the source at `dee310e` in the attached integration and three workstream checkouts. No changes were pushed or installed.
- Day 1 Windows baseline passed 185 Core tests, including both DPAPI tests, and 47 web tests. The prior Windows compile matrix passed 2018–2026. Live category, hosting and placement results are reported independently.

## Day 2. Template-aware Review

- `TemplateSceneReader` triangulates exposed native host solids and reads available references, levels, origin information, openings, dimensions, family parameters and controls into bounded millimetre DTOs. Missing native data is reported. Display outlines for infinite planes and virtual host thickness are identified in Review.
- The browser renders contextual layers beside the generated model in 3D, plan, front, side and section. Hosts and references are excluded from generated part picking, design export, standalone preview and provider screenshots. The active-family editing path retains its existing build behavior.
- The Revit dispatcher opens temporary `.rft` documents, validates category, and closes without saving. Review can cancel pending work and ignores stale replies. Revit's synchronous document open itself is not interruptible. The cache is keyed by request context and the resolved file's revision, including Revit version, byte length, modification time, scene schema and SHA-256. Build verifies the last reviewed path, file fingerprint and origin translation. It does not rerank after Review. Response timing includes dispatcher wait and inspection.
- Integrated bridge and geometry suite passed 54 Node tests. A real Chromium WebGL smoke with deterministic DTOs verified section clipping and independent layers, and produced identical provider images with layers on and off. This is browser evidence. Native validation has a separate checklist.

### Day 2 native evidence and checkpoint

- Day 2 operations use the review token only for new families. In a reviewed hosted RFT, geometry, symbols, nested instances, native references and connectors share the same translation from the design origin into template coordinates. Existing template elements retain their native positions. A single straight wall uses its named Placement Side or its negative-Y face. Review documents the offset. Non-hosted stock and 2D geometry keep their original frame. Unavailable native host data is reported. Roof and ceiling thickness controls remain simulations and require measured geometry to enable.
- Live Revit 2019 through the in-process Routes dispatcher loaded isolated sprint DLLs, inspected six stock Generic Model RFTs and built two scratch RFAs. The five hosted templates exposed a native host. The unhosted template had none. The wall origin was (125, −75, 0) mm. Ceiling and roof origins were (0, 0, 4000) mm. Floor and face origins remained at (0, 0, 0) mm.
- The existing diffuser fixture with `templateKind: "ceiling based"` built through the stock Generic Model ceiling RFT as Air Terminals. Four generated forms measured 595 × 595 × 320 mm. Their document Z range was 3940–4260 mm and the single duct connector was at Z = 4260 mm. The parametric wall panel built against Placement Side using three locked faces. Its bounds were (−25, −115, 100) to (275, −75, 300) mm. A changed reviewed fingerprint and a mismatched origin each blocked the build. SHA-256 detected a same-length fixture edit after the original modification time was restored.
- Separate native reader checks opened Door, Window, detail and annotation templates as well. Door and Window exposed opening edges and flip controls. A category change to Air Terminals on a face template succeeded in a temporary Revit transaction and was rolled back. The stock ceiling exposes a planar face without thickness in Revit 2019. Tested source RFT hashes and the active Revit document were unchanged. Open-document count was 12 before and after.
- The measurements above are Family Editor evidence. They do not verify project placement, cutting, connection under flex, newer native versions, or the installed WPF/WebView2 workflow. Browser overlay and stale message tests use a mocked bridge plus a separate real Chromium canvas smoke. No user add-in was replaced. Stop after Day 2 as requested. Day 3 geometry editing and later roadmap work remain pending.

### Automated verification

- Git whitespace check, JavaScript syntax checks, and the Node tests exited 0. The final suite passed 54 web tests and the Core suite passed 185 xUnit tests with no failures or skips.
- Built Release against each Revit reference target from 2018 to 2026 with the local NuGet cache. All nine exited 0, each with the existing CS1998 warning and zero errors. The build command was `dotnet build src/FamilyForge.Revit/FamilyForge.Revit.csproj -c Release -p:RevitVersion=<year> -p:RestoreSources=<local-cache> -p:NuGetAudit=false --nologo`. Core used the same local restore with a Release build, followed by the existing xUnit console runner. Web used `node --test tests/web/*.test.mjs`.
- The first integrated compile found an ambiguous Revit category namespace. Explicit imports fixed it, and the full matrix was rerun. The live probe also had to load the isolated DLL by path to avoid binding to the older installed assembly. The final probe used local assembly revision 2.0.7.6 solely for isolation. The application version and release were not changed.
## Day 3. Interactive Review editing

- Baseline is the clean Day 2 checkpoint `4f9fee7`. The Day 2 internal EXE is v2.0.7.2. Day 3 work is in the attached worktrees.
- A local Review operation carries the current draft revision and stable part identities. Core applies it to a copy and checks the result. The UI submits one operation for a completed gesture. An accepted edit replaces the draft and becomes one undo step. Redo is cleared by a new edit. The operation does not enter the AI or Revit dispatcher.
- First scope is safely supported primitive edits. Connector ownership and native reference dependencies must be demonstrated before an operation can change them. Template changes and native editing are validated independently.

### Day 3 checkpoint

- Review supports multi-select XYZ moves, numeric face resize, and axis handles in Combined view. Drag updates the browser preview and submits a single local edit on release. Template snapping moves to an available axis-aligned native plane. Align & Lock binds a supported box face to a same-axis design datum. Independent numeric boxes support fixed quarter and half turns.
- Core preserves supported formula and connector relationships across declared types. It rejects ambiguous attachments, edits that would lose their native expression lock, and affected unsupported dependencies. Nested assemblies, arbitrary-angle rotation, project placement and host cuts are outside the verified scope. Undo and redo apply to accepted drafts. Template selection retains its independent Day 2 validation.
- Automated workstream checks passed 194 Core tests and 55 web tests. The Windows integration build against the Revit 2019 reference API passed with the existing CS1998 warning. The release packaging run repeats the suites and compiles all nine targets. These checks do not validate native runtime behavior.
- Stop after Day 3. Live Revit testing was deferred at the user's request. The documented fixture records the dimensions and connector behavior to check when the user tests. The Day 3 installer is an internal local preview.

### Day 3 local release

- The installer was built from source checkpoint `19144d2` as local revision `2.0.7.3`. Staging tests passed 194 Core and 55 web tests. Release builds passed against Revit 2018–2026 with the existing CS1998 warning per target. A hidden Chromium smoke verified actual Three.js move handles, template layers and screenshot isolation.
- Setup upgraded all nine v2.0.7.2 add-in payloads in an isolated profile, preserving settings. The installer is unsigned. The original release installer is preserved, and no live Revit test was run.
- Local artifact is `release/day3-v2.0.7.3/FamilyForge-Setup.exe` in the original FamilyForge folder. SHA-256 is `91630062C92FBCE36C70648457FA77FE61439A651C26C80560B8846513AC959B`.
### Create Family responsiveness hotfix

The reported freeze was investigated from the source. A Revit ExternalEvent that never began left the Create Family action busy indefinitely. Dispatch requests now expire after 30 seconds while queued, and timed-out, rejected and cancelled requests cannot execute later. Create Family shows access, build queue, native build and load phases separately. The saved file is retained and reported if loading or placement fails. History thumbnails have a shorter wait. Native Revit operations that are already running still use Revit's API thread. Live testing is deferred.
### Create Family button approval fix

The live Revit 2024 Review selected the stock Metric Door template and displayed successful inspection metadata, but Create Family stayed disabled after reinspection. Reproduced the root cause against the shipped Json.NET DLL. A JValue created from a null string serializes as null but has type String, so the old token predicate rejected a successful review. Approval now uses the typed inspection error before serialization. Review also displays a template blocker within reach of Create Family. One bridge regression covers the disabled state, reason and successful reinspection. The user's draft was exported privately in the original workspace. The updated add-in has not been loaded into that live session.
### Review Move control removed

Removed the standalone XYZ Move option and its preview handles. Resize, supported rotation, Align & Lock, and snap-to-template-plane still use the existing validated editor. The browser chose Resize face as the default operation. All 56 web tests passed.
### Review manual editing removal

Removed the remaining Geometry Edit panel, its resize, rotate, snap and Align & Lock actions, and its local editing bridge. Exploded View, parameter controls, template Review and AI part refinement remain available. Existing JSON designs still use the same schema.

### Day 4 implementation

Day 4 adds measured native flex reporting and an opt-in strict policy for verified primitive forms. Strict verification runs on a new template-based document. Live Revit testing is deferred at the user's request. Compilation and automated tests are recorded separately.

- Review now reports native bounds against the expected bounds by part and type. Measurement covers supported boxes and solid cylinders, with bounds-only reporting for simple extrusions in regular mode. Strict mode blocks saving when required geometry is unsupported, unmeasured, mismatched or shows no measured movement. Explicit fixed parts are allowed in the eligible shape scope.
- Strict mode accepts declared types and uses rollback-only probes for up to four eligible bounded dimensions. It excludes nested assemblies, connector geometry, curved profiles, rotations, and edits to open family documents. Door and other advanced families can still use regular mode. Part bounds alone cannot verify a door opening, hinge attachment, hardware behavior, or fit.
- The strict panel and cylinder fixture passed Core validation with four declared types. All 192 Core and 59 web tests passed. Native code also compiled against Revit 2019, 2024 and 2026 reference APIs before packaging. These results are separate from Revit execution, which the user deferred.

### Preview initialization hotfix

Removing the manual editor removed the preview part-picking function and truncated part-list setup. Both generated results and history results use that initialization path. The local hotfix restores read-only part selection and the preview workflow. The new result-message regression failed on the original code and passes with the fix. Headless Chromium drew the Review canvas and populated the real DOM part list. No live Revit run was performed.

### Day 5. Scratch-project placement checks

- Added an opt-in Review check for native wall-hosted doors and windows and ceiling-hosted air terminals. The RFA is saved first. Setup and placement run in a separate unsaved project, roll back per type, and close without saving. This workflow leaves the active project alone and reports results under Checks.
- For doors and windows the report checks the intended wall host, wall volume lost to the opening, equivalent full-depth cut area against native Width and Height, and available hand/facing controls. A window sill probe applies a 100 mm change and checks instance elevation. Cut area is a proxy for a rectangular opening and does not certify frame fit, rough opening shape, or swing.
- In Revit 2022–2026 the ceiling case checks one HVAC connector's location, direction, shape, size and classification, then attempts a direct connection to a matching scratch duct. Earlier Revit versions explicitly report the ceiling probe unavailable. A missing project type or untested combination is shown in the results.
- The user requested that live Revit testing be skipped. No live placement, cutting or connector result is recorded. Revit 2019 and 2024 reference builds and the Review bridge tests passed before packaging.

### Day 6 and Day 7. Draft approval and local preview

Recent now records drafts, the build report, QA blockers, unverified checks, and the fingerprint of the saved RFA. Required project checks for doors, windows, and air terminals must pass for every declared type before a user can confirm approval. Only approved families can be saved as examples. A blocked result still leaves the saved draft available. Older history entries require a fresh build before approval. The existing example library remains available. Automatic reuse is deferred.

Day 7 packages an unsigned local preview with the approval workflow and documents its verification limits. Live Revit testing was skipped at the user's request. Reference builds, automated and browser checks, and installer verification are tracked independently.

The 2.0.7.12 installer packages source commit 14a8acb. All 195 Core tests and 63 web tests passed from the packaging checkout. A headless Chromium smoke test confirmed the Review canvas, part list, and blocked, eligible, and approved controls with simulated bridge messages. The add-in compiled against Revit 2018–2026. In an isolated temporary profile, the installer code detected 2.0.7.11 for all nine versions, upgraded them, verified the installed versions and manifest paths, and removed them on uninstall. Both operations preserved the sample settings file. The installer is unsigned. No live Revit testing was performed.

## 3.0.0 release workflow

Removed strict parametric verification and the separate approval step. Successful builds can be saved as examples, and existing history remains readable. Spec validation, native measurement and optional scratch-project diagnostics remain available. Both JSON refinement and selected-part refinement remain in Review.
