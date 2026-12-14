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


## Day 2 P0 template-aware Review

Use a matching development build on a licensed Revit release. Use the disposable project from Day 1 and a scratch folder for custom template copies and saved RFAs. Record the add-in build or commit, template path and SHA-256, Revit build and locale, active document and open-document count, and whether the evidence came from the Review UI or a dispatcher-only test harness.

| ID | Run in Revit | Expected evidence |
| --- | --- | --- |
| D2-01 | Browse a copy of a wall-based RFT. Compare it to a fresh native family from the same template in 3D, front, plan, side and section. Compare the wall face, insertion/reference origin, reference planes and one named dimension where exposed. | Host and reference overlays match source geometry and dimensions within the displayed precision. The wall placement face aligns with the build coordinate origin on the host axis. The RFT remains unchanged. Record unavailable data as such. |
| D2-02 | Repeat with ceiling-, floor-, roof- and face-based RFTs that are installed. Use one metric and one imperial or localized RFT where available. | Distinguish actual host meshes and face data from missing data. Check a real host surface and one measurable offset in each case where Revit exposes them. Link the recorded measurement to the selected RFT. |
| D2-03 | Use a native Door or Window RFT with an opening. Show the host, origin, references, openings and dimensions separately. Change opacity and, where enabled, the thickness simulation. Switch between views. | Each layer can be toggled independently. Measurable thickness simulation keeps the placement face fixed. Compare the native RFT, construction settings and design JSON before and after. Record any unavailable opening boundary separately from missing host geometry. |
| D2-04 | In a scratch copy, inspect template A, switch to B while inspection is pending, then cancel and inspect B again. Return to A. Compare with the native templates. Check the active document identity and total open-document count before and after. | The final selection owns the displayed scene. Canceled or stale work stays cleared. Repeated inspections leave the active document and open-document count unchanged. Record warm and cold timings and whether the response reports a cache hit. |
| D2-05 | Choose **Automatic** for a compatible hosted fixture. Record the resolved template shown in Review, then create using a scratch output folder. Use a custom copy for a separate check and replace or rename that copy after inspection. | The built family uses the exact reviewed template. A removed or changed candidate requires a fresh inspection before building. Confirm that the stale attempt produced no RFA, category change or loaded family. |
| D2-06 | Change templates and all overlay controls on a loaded spec. Export JSON before and after, inspect the generated-part list, open the standalone generated preview, and compare AI activity before and after. | The design JSON and generated parts stay identical. Generated geometry, standalone export and provider snapshots contain only the generated content expected for those operations. Local template browsing, inspection, cancellation and controls issue zero AI requests. |
| D2-07 | Load `base-cabinet.spec.json` and `geometry-showcase.spec.json`. Compare generated size and preview with D1. Load `detail-plywood-section.spec.json` and `annotation-equipment-tag.spec.json` and compare 2D output. Test **Open family** using a disposable RFA. | Legacy generated geometry, proper 2D review and active-family creation and editing remain usable. Clearing or leaving template mode removes stale context overlays. |

### Day 2 live observations

| Case | Revit build and template | Result | Evidence |
| --- | --- | --- | --- |
| D2-01–D2-07 | Pending | Not run | Automated bridge and geometry tests and reference-assembly builds are recorded separately in [sprint progress](SPRINT-PROGRESS.md). |

### Recorded Day 2 results in Revit 2019

The native checks used the isolated Day 2 assemblies in a Revit dispatcher and opened temporary copies or scratch RFAs. They did not exercise the installed FamilyForge WebView.

| Case | Live observation |
| --- | --- |
| Host and origin | Actual stock metric wall, ceiling, floor, roof and face meshes extracted. Host data was empty for unhosted Generic Model, detail and annotation. Ceiling was exposed as a planar surface. The bounding range remained aligned with the FamilyForge frame. |
| Ceiling diffuser | Use `samples/ceiling-diffuser.spec.json` with `templateKind: "ceiling based"` and `builtInCategory: "OST_DuctTerminal"`. Choose the stock Metric Generic Model ceiling RFT. Four forms measured 595 × 595 × 320 mm, from Z 3940 to 4260 mm in the Revit family document. The Air Terminals family contained one duct connector at Z 4260 mm. |
| Wall panel | Use a parametric wall-based Generic Model made from one box. X is ±Panel Width / 2 with Panel Width set to 300 mm. Use reference planes at the two X bounds with a dimension labelled Panel Width. Y runs from −40 mm to Placement Side. Z runs from 100 to 300 mm. In the stock metric wall RFT, the measured bounds were (−25, −115, 100) to (275, −75, 300) mm. The build reported three locked faces. |
| Stale and preserved source | A wrong file fingerprint or origin prevented the native build. A scratch same-size edit with the same modification time changed the content fingerprint. All sampled stock RFT hashes were stable, the active document stayed the same, and Revit's open-document count stayed at 12. |
| Door and Window inspection | The stock metric native templates exposed four opening edges each and three and one placement controls, respectively. Opening cuts and placement need a separate project test. |

The existing Day 2 checklist still applies to the installed WPF/WebView2 workflow, localized and imperial templates, and newer native Revit runs.
