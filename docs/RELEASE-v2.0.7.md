# FamilyForge v2.0.7

For Autodesk Revit **2018–2026**, including Revit 2019.

## Preview and part refinement

- **Explosion spacing** is adjustable from **0% to 200%** in the Parts panel and in the standalone browser preview. At 0%, parts are assembled. At positive settings, the preview separates the bounding boxes of moving parts and assemblies along straight axes. Nested assemblies and bolt rings can move together. The spacing applies only to the preview and uses no AI tokens.
- **Refine selected** applies validated part-only edits directly to the preview after you enter a comment. **Undo** restores the previous draft. FamilyForge identifies repeated instances and asks you to review changes that affect shared settings before applying them.

## Generation and repair

- **Better sample matching** uses the description as well as the selected category, including when the category is **Auto**. The best matching approved example takes precedence when available.
- **Targeted JSON repair** lets the AI correct individual fields after validation catches a problem. FamilyForge validates the entire revised specification before showing it. Full-spec repair remains available for cases that need it.
- **Timing diagnostics** record validation time separately from AI response time. Provider and model selection are unchanged.

## Support and sign-in

- **Report issue** sends an error summary, optional reproduction steps, and recent diagnostics to FamilyForge support. There is a checkbox to include the current family JSON. Review the information and clear that checkbox when the family should stay private.
- **Access and registration** messages explain how to contact support after the trial expires.

## Also included

- A parent family's **Show Hardware** Yes/No parameter can drive the corresponding visibility switch in nested hardware.
- Wall-based families use the template's placement-side face as their mounting datum. The builder also checks Revit's short-curve tolerance.
- **Refine** inspects the current family JSON using Check and Revit diagnostics as context.

## Install and verify

Close Revit and run **FamilyForge-Setup.exe**. Setup offers **Update** when it detects an older add-in and preserves your existing settings.

This installer is unsigned. Windows Smart App Control may block it on PCs that require a trusted publisher.

Verified with **213 automated tests** and installation checks for all nine Revit payloads in an isolated profile. Live generation speed and the hosted issue-report service were not tested for this release.
