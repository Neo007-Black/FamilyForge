# FamilyForge

FamilyForge is an AI family creator for Revit 2018–2026. Describe an object, attach photos, a spec sheet or a sketch, and it designs, builds, reviews and loads a Revit family. It is a clean-room project inspired by BIM Pure's Family Creator; see [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and the full **[Installation & Software UI Guide](docs/INSTALL_GUIDE.md)**.

**Workflow:** Describe → **Generate** (AI asks parameter control & clarifying questions, writes a spec, validates, and renders a live 3D preview) → **Change with AI / Refine / Previous version** → **Create family** (save the `.rfa`, load it into the project, start placement).

## What's in it

See [What's new in v3.1.0](docs/RELEASE-v3.1.0.md) for the complete update history since v3.0.0, features and verification scope.

![FamilyForge Software UI](docs/images/ui-new-family.png)

- **Describe → Review → Create.** Generate gives a spec, a live 3D preview and checks. Nothing touches Revit until **Create family**.
- **Parametric parameter control.** Choose **Ask me** (AI suggests main parameters vs. all parameters manually adjustable before building), **Main only**, or **All manual**.
- **Native parametric verification.** Create a family and check its native Revit geometry at declared manufacturer sizes and representative parameter values. Use **Fix with AI** in Checks to repair reported flex problems while protecting the original design.
- **Nested parametric hardware and complete profile controls.** Linked nuts, accessory handwheels, flange arrays and internal sketch profiles follow the main size parameters, including dimensions for holes, wall thickness and rounded corners.
- **Nested associations and formula validation.** Recover missing links for nested geometry inputs, evaluate conditional formulas across all sizes and report the root formula and its dependent dimensions if validation fails.
- **Edit existing `.rfa` with full analysis.** Open or select an existing family to inspect its geometry (`#id`s), parameters, formulas, constraints, MEP connectors and 2D symbols first, then answer *"What things need to update?"* to modify, replace, delete or add elements.
- **Live sliders.** Every size parameter has a slider. The preview, the reference planes, the gold W/D/H dimensions and any formulas update while you drag. Releasing the slider saves the value to the current type.
- **Build into your template.** Either build into the family you have open in Revit (New → Family → your .rft), or pick any .rft. The template's category, matching reference planes and labelled dimensions are kept.
- **Recent families.** The last five saved families are kept with a thumbnail and reopen with one click. Save a built family as an example when you want to reuse its design.
- **Model list** per AI provider (Settings → Model → Refresh), with a Custom option.
- **Premium light and dark modes**, plus "Match Windows".

## Requirements
- Windows, Revit 2018–2026
- [.NET 8 SDK](https://dotnet.microsoft.com/download) to build (it also builds the .NET Framework 4.8 targets)
- Microsoft Edge WebView2 Runtime (already installed on Windows 11)
- One AI provider:
  - **Claude Code**, **Codex (ChatGPT)** or **Antigravity (Google)**: select your provider in Setup. Choose **Install & sign in** for a missing CLI or **Sign in** for an existing CLI. Complete the provider's sign-in prompts. Setup verifies the session before continuing.
  - **Anthropic API** or **OpenAI API**: paste a key in Settings (stored encrypted for your Windows user)

## Build and install

For a prebuilt installer, download `FamilyForge-Setup.exe` from the [latest GitHub release](https://github.com/Neo007-Black/FamilyForge/releases/latest) and follow the **[Installation & Software UI Guide](docs/INSTALL_GUIDE.md)** (Close Revit → Step 1: Revit versions → Step 2: AI provider & Check → Step 3: Install).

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
- **Offline 3D preview & protected UI:** Three.js r160 is bundled offline and minified/embedded inside `FamilyForge.Revit.dll` (`FamilyForge.WebPak`), so air-gapped offices work without CDN access.
- Every part is a native Revit form (Extrusion, Revolve, Blend, Sweep, Swept Blend) when Revit accepts it, otherwise free form (listed in Checks). Supported sketch profiles and faces connect to formula-driven dimensions. Complex rotations, repeated forms, oblique sweeps and topology changes may require individual verification in Revit.
- Revit 2025+ load add-in dependencies into a shared context. If another add-in ships an older Newtonsoft.Json or WebView2, load order can matter.
