# FamilyForge

FamilyForge is an AI family creator for Revit 2022–2026. Describe an object, attach photos, a spec sheet or a sketch, and it designs, builds, reviews and loads a Revit family. It is a clean-room project inspired by BIM Pure's Family Creator; see [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

**Workflow:** Describe → **Generate** (AI writes a spec, it is validated, then a temporary Revit build runs, then an AI visual review) → **Change with AI / Refine / Previous version** → **Create family** (save the .rfa, load it into the project, start placement).

## What's in it
- **Describe → Review → Create.** Generate gives a spec, a live 3D preview and an AI visual review. Nothing touches Revit until **Create family**.
- **Live sliders.** Every size parameter has a slider. The preview, the reference planes, the gold W/D/H dimensions and any formulas update while you drag. Releasing the slider saves the value to the current type.
- **Build into your template.** Either build into the family you have open in Revit (New → Family → your .rft), or pick any .rft. The template's category, matching reference planes and labelled dimensions are kept.
- **Recent families.** The last five approved families (the versions you created) are kept with a thumbnail and reopen with one click.
- **Model list** per AI provider (Settings → Model → Refresh), with a Custom option.
- **Premium light and dark modes**, plus "Match Windows".

## Requirements
- Windows, Revit 2022–2026
- [.NET 8 SDK](https://dotnet.microsoft.com/download) to build (it also builds the .NET Framework 4.8 targets)
- Microsoft Edge WebView2 Runtime (already installed on Windows 11)
- One AI provider:
  - **Claude Code**: install it, run `claude` once and sign in (Claude subscription)
  - **ChatGPT**: `npm i -g @openai/codex`, run `codex` once and sign in with ChatGPT
  - **Antigravity**: install the Antigravity CLI, run `agy` once interactively to sign in
  - **Anthropic API** or **OpenAI API**: paste a key in Settings (stored encrypted for your Windows user)

## Build and install

For a prebuilt installer, download `FamilyForge-Setup.exe` from the [latest GitHub release](https://github.com/Neo007-Black/FamilyForge/releases/latest). Close Revit, run the installer, select your Revit versions, and complete the AI provider setup.

```powershell
cd FamilyForge
.\build.ps1                     # tests + builds dist\2022 … dist\2026
.\build.ps1 -Versions 2025      # or just your version
.\install.ps1                   # copies to %APPDATA%\Autodesk\Revit\Addins\<v>\
```
Start Revit, open a project, and choose **FamilyForge → Family Creator**. Click the provider chip (top right) to choose the AI, then **Check sign-in**.

## Try it without spending AI calls
Choose **Load spec…** and pick `samples\base-cabinet.spec.json` (a parametric cabinet with 3 flexing types) or `samples\diesel-generator.spec.json` (Complex 3D, matches the generator reference). It builds straight in Revit, so you can test the builder before connecting an AI.

## Firm standards
Point **Firm standards** at a folder of `.md` files (naming, materials, modeling rules). These are added to every prompt. An optional `familyforge.json`:
```json
{ "naming_prefix": "BP", "category_codes": { "Electrical Equipment": "ELEC", "Casework": "CW" },
  "save_folder": "D:\\Families", "default_material_prefix": "BP" }
```
This gives family names like `BP_ELEC_Diesel Generator Silent Canopy 2030x850x1335`.

## Tests
```powershell
dotnet test tests\FamilyForge.Core.Tests
node --test tests\web\geom.test.mjs
```

## Layout
```
src/FamilyForge.Core      spec, validator, resolver, checks, prompts, AI providers, settings  (netstandard2.0)
src/FamilyForge.Revit     ribbon, dispatcher, FamilyBuilder, WebView2 window, session, web UI
  web/                    index.html, app.js, preview.js (Three.js), geom.js, viewer.html, styles.css
samples/                  ready-to-build specs
tests/                    xUnit (Core) and Node (web) tests
docs/ARCHITECTURE.md      design, BIM Pure findings, spec reference, roadmap
```

## Known limits (MVP)
- The preview loads Three.js from jsDelivr. Run `tools\fetch-three.ps1` for offline use.
- Every part is a native Revit form (Extrusion, Revolve, Blend, Sweep, Swept Blend) when Revit accepts it, otherwise free form (listed in Checks). Only extrusion faces lock to reference planes so far. Nested families and masking regions are on the roadmap.
- Revit 2025+ load add-in dependencies into a shared context. If another add-in ships an older Newtonsoft.Json or WebView2, load order can matter.
