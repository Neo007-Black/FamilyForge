# FamilyForge v2.0.0 — Installation & Software UI Guide

This guide walks you through installing **FamilyForge** with `FamilyForge-Setup.exe` and using every part of the **Software UI** inside Autodesk Revit (2018–2026).

---

## Part 1: Installing FamilyForge (`FamilyForge-Setup.exe`)

```mermaid
flowchart LR
    A["1. Download FamilyForge-Setup.exe"] --> B["2. Close Revit"]
    B --> C["3. Step 1: Select Revit Versions"]
    C --> D["4. Step 2: Choose & Check AI Provider"]
    D --> E["5. Step 3: Click Install"]
    E --> F["6. Open Revit → FamilyForge Tab"]
```

### Before You Start
1. **Close Autodesk Revit** completely (all open sessions).
2. **Download** [`FamilyForge-Setup.exe`](https://github.com/Neo007-Black/FamilyForge/releases/latest) from GitHub Releases.
3. **Prepare one AI provider** (you only need one):
   - **Claude Code**, **Codex** or **Antigravity** requires an account with the selected provider and internet access for installation and sign-in.
   - **Anthropic API** or **OpenAI API**: have your API key ready (stored encrypted with Windows DPAPI for your user account only).

### Installer Walkthrough (3 Steps)
Double-click `FamilyForge-Setup.exe`.
> **Windows SmartScreen:** If Windows shows *"Windows protected your PC"*, click **More info** → **Run anyway**.

If Setup finds an older FamilyForge version, click **Update**. Setup updates the listed Revit versions and keeps your AI settings and saved families. For a first installation, follow the three steps below.

1. **Step 1 — Revit**
   - FamilyForge auto-detects installed Revit versions (**2018–2026**) and ticks them automatically.
   - Confirm the versions you want to install for, then click **Next**.

2. **Step 2 — AI provider**
   - Select your AI provider (or paste your API key).
   - Setup checks the selected CLI and its sign-in status. Choose **Install & sign in** to download and install a missing CLI for your Windows account, or **Sign in** for an existing CLI. Complete the provider's prompts in the browser or terminal. Setup checks your session again automatically.
   - For an API key, click **Check**. If installation is blocked, install the selected CLI manually and retry.
   - **Next** unlocks once the check passes.

3. **Step 3 — Install**
   - Click **Install**. Files are copied per-user to `%APPDATA%\Autodesk\Revit\Addins\<year>\FamilyForge\`.
   - Click **Finish**, then start Revit.

> **To Uninstall:** Run `FamilyForge-Setup.exe` again and click **Uninstall FamilyForge**.

---

## Part 2: Software UI Guide (Inside Revit)

1. Open a Revit project (or a `.rfa` / `.rft` family document).
2. Go to the **FamilyForge** ribbon tab and click **Family Creator**.

### Top Bar Controls
| Control | What it does |
|---|---|
| **Breadcrumbs** (`New family` / `Describe` › `Family Name`) | Switch between the **Describe** screen and the **3D Review** screen. |
| **Provider Pill** (top right) | Shows active AI provider, status dot, and model. Click to open **AI connection** settings, change models, or set your **Save folder**. |
| **Recent** | Opens your last 5 created families with thumbnails for one-click reload. |
| **Help** | Opens the built-in quick guide and release links. |
| **Theme Toggle** (Sun / Moon) | Switches between **Porcelain (Light)** and **Graphite (Dark)** themes. |
| **Full Screen (`⛶`) / New Window (`+`)** | Maximize the workspace or open a second FamilyForge window. |

---

### Mode 1: New Family
Use **New family** to create a brand-new loadable `.rfa` from text, photos, spec sheets, or sketches.

![FamilyForge New Family UI with Parametric Control and Before I Build parameter picker](images/ui-new-family.png)

1. **Describe the Object**
   - Type dimensions (in mm or imperial), materials, and behavior in the prompt box.
   - Click **Attach image** (or drag-and-drop / paste up to 8 images) or click **Sketch** to draw a quick reference.
   - Optional shortcuts:
     - **Types from Excel**: paste a tab-separated table from Excel (`Type` in column 1, parameter names in row 1) to generate multiple types automatically.
     - **Batch from list**: paste one family description per line to generate a queue of families.
     - **Load spec…**: load an existing `.spec.json` (try `samples\base-cabinet.spec.json` without using AI calls).

2. **Configure Options**
   - **Units**: `Metric` or `Imperial`.
   - **Model**:
     - `Parametric` — creates reference planes, labelled dimensions, and flexing types.
       - **Adjustable parameters**:
         - **Ask me** *(default)*: before building, AI suggests parameters tailored to your object and asks which ones should be **main** vs. **All parameters adjustable manually**.
         - **Main only**: only primary dimensions get manual sliders (or type your own list, e.g. `Width, Depth, Height`); secondary parts scale via formulas.
         - **All manual**: every meaningful sub-part size, thickness, offset, angle, and count gets an independent editable parameter.
     - `Complex 3D` — fixed-size, high-detail geometry without flexing planes.
   - **2D symbol**: `None`, `From the 3D`, or `My reference` (attach/sketch a plan symbol; choose `Symbol only` or `Symbol + 3D`, and `Symbolic lines`, `Detail item`, or `Generic annotation`).
   - **Category** & **Part Type** (for MEP fittings/accessories).
   - **Firm standards**: point to a folder of `.md` rules and optional `familyforge.json`.
   - **Switches**: `Simplified plan graphics` and `Cut voids for me`.

3. **Generate & Answer `"Before I build"`**
   - Click **Generate** (`Ctrl + Enter`).
   - In **Parametric (Ask me)** mode, the **Before I build** card appears with toggleable `✓` parameter chips, an **All parameters adjustable manually** option, and `+ Custom…`. Pick your choices and click **Build** (or **Skip, use best guesses**).

---

### Mode 2: Edit Existing `.rfa`
Use **Edit existing .rfa** to inspect and modify an existing Revit family without rebuilding it from scratch.

![FamilyForge Edit Existing Family UI with Family Analysis card and What things need to update prompt](images/ui-edit-family.png)

1. Switch the top tab to **Edit existing .rfa**.
2. Click **Open .rfa…** to open a family file, or switch to an open family in Revit and click **Analyse active family**.
3. **Review the Family Analysis Card**:
   - FamilyForge immediately inspects the whole family and displays:
     - **Family behaviour badges** (`Work-plane based`, `Always vertical`, `Shared family`, `Part Type`, overall `W × D × H` size)
     - **Geometry forms** with Revit element IDs (`#1234 Extrusion`, `Void`, material, subcategory, visibility)
     - **Parameters & types** (type/instance scope, current values, formulas)
     - **Behaviour, constraints & MEP** (labelled dimensions, `EQ` constraints, arrays, lookup tables, MEP connectors, nested families, 2D symbolic lines/regions)
4. **Answer `"What things need to update?"`**:
   - Describe what to **update** (values, formulas, type/instance), **replace** or **delete** (reference elements by `#id` or name), or **add** (new solids, voids, MEP connectors, 2D plan symbols, subcategories).
   - Click **Edit family**, review the changes, and click **Apply updates to \<Family\>** to update and save the `.rfa` in Revit.

---

### Review & 3D Preview Screen
Nothing touches Revit until you click **Create family** (or **Apply updates**):

* **Viewport Toolbar**: Switch between `3D`, `Plan`, `Front`, `Side`, and detail levels (`Coarse`, `Medium`, `Fine`), or click the **View Cube**.
* **Left Panel (Parameters)**: Switch types, drag sliders to flex the 3D model, reference planes, and gold dimensions live, or toggle `Dims` / `Planes` / `Voids`.
* **Right Panel (Inspector)**:
  * Edit the family name and **Build into** target (`Default template`, `Active family`, or custom `.rft`).
  * Check **Size check**, **Checks**, **2D Symbol** tools, and **Connectors**.
  * Use **Change with AI** (with optional screenshot markup) or **Refine** to iterate before building.
  * Click **Create family** to build the native Revit geometry, save the `.rfa`, load it into your project, and start placement.
  * Click **Looks right, learn from this** after creation to save the family as a local reference example for future runs.
