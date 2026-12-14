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
| D1 | P0 | Implemented. Core and web tests and three reference builds passed | Installed metric, imperial, and localized RFTs. Compatible hosted fallback assigned to Air Terminals in Revit. Native Doors and Windows. |
| D2 | P0 | Paused before integration | Actual template scene and placement transform, read-only layers, cancellation and exact build template. |
| D3 | P0 | Paused before integration | Atomic geometry edits, dependency preservation, undo and redo, connector follow, export round trip. |
| D4 | P0/P1 | Not started | Measured native flex and strict constraint diagnostics. |
| D5 | P1 | Not started | Host cutting and placement, connector and opening flex, simple Door and Window. |
| D6 | P0/P1 | Not started | Structured native QA, explicit approval, revisioned compatible reuse with zero provider calls. |
| D7 | P0 | Not started | Integration, compatibility matrix, performance evidence, and packaging. |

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
