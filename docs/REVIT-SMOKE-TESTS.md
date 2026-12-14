# FamilyForge Day 1 Revit smoke tests

Run these checks in a licensed Windows Revit session with a matching FamilyForge build. Use a disposable project and save each output to a scratch folder with a unique family name. Close production projects before the run because **Create family** can load the saved family into an open project. Use copies for custom templates, version tests, and open-family editing.

Record the FamilyForge commit, Revit version and build, Windows version, Revit UI language, project units, and template root. Record each actual result as `pass`, `fail`, `blocked`, or `not applicable`. Automated Core and Node tests, reference-assembly builds, and live Revit checks are separate evidence. Live results are pending.

## Prepare the fixtures

1. In a scratch project, create a wall, ceiling, floor, and roof. Keep a plan, reflected ceiling plan, section, and 3D view available for checking placement. Add a compatible supply duct and a reference plane for the MEP and work-plane checks.
2. Locate the installed metric and imperial templates used by this Revit version. Note which wall, ceiling, floor, roof, face, work-plane, Door, Window, and 2D templates are available. Open fresh Revit families from the relevant templates when you need the Family Editor as a comparison.
3. In FamilyForge, use **Load spec…** to open the repository fixtures. Use the scratch folder as the destination for each create operation.
4. From the repository root, prepare two hosted variants of the existing diffuser. The variants keep the original supply connector, geometry, and class.

```powershell
$scratch = Join-Path ([System.IO.Path]::GetTempPath()) ('FamilyForge-RevitSmoke-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $scratch | Out-Null
$source = '.\samples\ceiling-diffuser.spec.json'
foreach ($hostKind in 'ceiling based', 'face based') {
    $spec = Get-Content -Raw $source | ConvertFrom-Json
    $spec | Add-Member -NotePropertyName templateKind -NotePropertyValue $hostKind -Force
    $spec | Add-Member -NotePropertyName builtInCategory -NotePropertyValue OST_DuctTerminal -Force
    $fileName = 'diffuser-' + $hostKind.Replace(' ', '-') + '.spec.json'
    $spec | ConvertTo-Json -Depth 100 | Set-Content -Encoding UTF8 (Join-Path $scratch $fileName)
}
$scratch
```

## Day 1 P0 template resolution

| ID | Run in Revit | Expected evidence |
| --- | --- | --- |
| D1-01 | Load `base-cabinet.spec.json`. Select **Template** and **Automatic · default for the category**. Create it, open the RFA, and check **Family Category and Parameters**. Repeat with `geometry-showcase.spec.json`. | The cabinet is non-hosted Casework and the showcase is non-hosted Mechanical Equipment. When the native category template is available, its file appears in the build report. Preview, family types, and generated geometry remain usable. Record any compatible generic fallback. |
| D1-02 | Load the ceiling variant. Select a Generic Model ceiling-based `.rft`, select **Apply Air Terminals** under **Build category**, and create. Repeat with the face variant and a Generic Model face-based `.rft`. Exercise **Automatic** in a test installation where the matching native candidate is absent and a known compatible generic template is available. If a native candidate is instead available, test that Automatic prefers it and use explicit selection to exercise the fallback. | The report identifies the chosen template. The resulting family is Air Terminals in both the Family Editor and Project Browser. In the disposable project, place the family on the matching host or face, check face alignment and offsets in section, and connect supply duct to the single round neck connector. Confirm connector placement at the neck, supply-air classification, direction, and size. The sample's default Neck Diameter is 250 mm. Record automatic and explicit fallback separately. |
| D1-03 | With the ceiling diffuser loaded, select a wall or floor template, then try to create. Select the compatible generic ceiling template again and choose **Keep template category**. Also test without a usable template, for example by moving an explicitly selected custom scratch copy after selection. | The wrong placement, incompatible preserved category, and missing template each produce an actionable diagnostic or disabled create action. No new RFA or placed instance appears. Checks never count a saved Generic Models diffuser as success. |
| D1-04 | In a test-only configured template root, create two scratch subfolders and put a valid category-specific `.rft` with the same basename in both. Use **Automatic**, then choose one of the two paths explicitly. Browse a separate copy named `Modèle personnalisé.rft` outside the Revit content root. Repeat on a localized Revit installation if available. | Equal-priority paths require a choice. The inventory shows actual installed and user-selected `.rft` paths. Explicit selection works with localized/custom names when the underlying Revit metadata matches. Filename and folder are evidence about the file path, while category and placement come from the opened document. |
| D1-05 | Create family specs from scratch copies of a basic fixture. Set `category` and `builtInCategory` to `Doors`/`OST_Doors` or `Windows`/`OST_Windows`, set `templateKind` to `wall based`, and load each spec. Inspect the native Door or Window template, then attempt the same spec using a Generic Model wall template. Inspect a matching curtain template separately if installed. | Category IDs and wall placement are reported from the native templates. Generic wall templates are incompatible with the Door/Window requests. A curtain variant only applies when it matches the requested variant and capability. Record template/category identification and any experimental build separately from actual opening, flip, or placement validation. |
| D1-06 | Load `detail-plywood-section.spec.json` and `annotation-equipment-tag.spec.json`. Inspect and create using their corresponding templates. Also inspect any available profile, detail item, tag, annotation, title block, line, two-level, adaptive, pattern, and curtain panel templates. | Both legacy 2D fixtures use their appropriate category and view mode. Other templates report their actual available, inspect-only, or experimental capability. Capture a diagnostic for any inspect-only build attempt and list any absent template as `blocked`. |
| D1-07 | On an older supported Revit version, browse a scratch `.rft` saved by a genuinely newer version, then browse the same-version copy. In a separate case, make a disposable editable RFA active and build into **Open family**. | The newer file is rejected in the older version, while the same-version copy opens. Inspection leaves the source files unchanged. The open-family workflow keeps its existing category and open document unless an explicit supported edit changes the category. Recheck unrelated original elements. |

| D1-08 | Before inspecting several valid, incompatible, and invalid templates, record the active Revit document and the count from `UIApplication.Application.Documents`. Select several paths in succession and return to the first. Compare the source files' SHA-256 hashes and the local AI activity log before and after. | The latest selection owns the displayed metadata. The active document and count are stable after the dispatcher completes. The source RFT hashes are unchanged and no generation or refinement calls were logged. |

Autodesk documents `WorkPlaneBased` as a family placed on a work plane **or** a face. Inspectors need additional evidence to distinguish them. The `FamilyHostingBehavior` enum documents `None = 0` and `Face = 5`. Compare the value exposed by each actual template, including versions that may expose incomplete metadata. [Placement type](https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/2abb8627-1da3-4069-05c9-19e4be5e02ad.htm) · [Hosting behavior](https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/978751ef-c881-d15f-405f-9a2e96577daf.htm)

## Record observations

| Case | Revit build and locale | Template basename and capability | Result | Evidence or blocker |
| --- | --- | --- | --- | --- |
| | | | | |

For native geometry checks, attach a screenshot or record the Revit value, its units, and the corresponding Review value. Include the app report, observed host placement, connector test, source-file hashes where applicable, and document counts for the cases that require them. A preview image or Family Editor regeneration alone cannot verify a project host cut or connector connection.
