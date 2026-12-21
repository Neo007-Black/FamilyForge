# FamilyForge v3.1.0

Stable release for Autodesk Revit 2018–2026 on Windows. This document covers the changes from the published v3.0.0 release through the local v3.0.1–v3.0.9 development builds and the v3.1.0 release.

## v3.0.0 — December 15, 2026

- Successfully built families are saved as `.rfa` files. Open them from Recent or save them as reusable design examples.
- Build errors and measurements appear under Checks. The scratch-project placement check remains optional for supported hosted families.
- Refine reviews the current JSON specification. Refine selected supports part-specific AI instructions in assembled and exploded views.
- Review displays the selected template's native host geometry, reference planes and insertion origin. This release also fixed blank previews and the Create Family button.

See the [v3.0.0 release notes](RELEASE-v3.0.0.md).

## v3.0.1 — Reference plane recovery

- Recover omitted reference planes automatically when a declared parameter, dimension or other reference establishes their axis and offset.
- Preserve recovered planes during subsequent AI repair attempts. Unresolved custom offsets are returned to the AI with explicit reference-plane guidance.

## v3.0.2–v3.0.5 — Family creation, parameter control and verification

### Parameter and type rules

- Parametric families use instance-based size parameters by default, with a single default family type. Manufacturer lookup tables retain their size rows, and user-supplied Excel type tables retain their declared types and type-driven columns.
- Material parameters and the built-in door and window template dimensions retain the type behavior required for those families.
- Complex 3D mode uses type parameters and removes unnecessary flex reference planes and dimension constraints from newly generated specifications.
- Existing-family edits preserve their existing parameter and type structure.
- The Main only setting identifies the independent parent sizes. Dependent dimensions, nested component values and placement offsets must follow those controls. The All manual setting permits independent controls as selected by the user.

### Doors and windows

- The creation workflow asks whether frame depth should match the host wall thickness or use a fixed depth.
- Wall-matching frames use the template's Interior and Exterior references. Opening-family templates use the opening origin and retain appropriate existing reference planes and door trim geometry.
- Existing template trim can receive the specified door material. Review continues to show the native template geometry and origin before creation.

### Live parametric tests

- Create Family can check the built native family before saving. Each declared or lookup-table size is exercised, along with valid representative values for continuous parameters, and integer count ranges within supported limits.
- Tests cover resolved native solid geometry, nested parts, repeat counts, connector geometry and 2D symbols. Checks report the results per part and identify fixed or unverified parts.
- Revit changes made during testing are rolled back, and the original family type is restored before saving. Construction and size-test results remain visible under Checks.
- The Fix with AI action uses native failure details to repair the specification. It protects the original design, part identities, main parameters, existing type names, manufacturer lookup rows and reference appearance.

### Part selection and refinement

- Select individual parts in the preview or the Parts panel. Multi-select, Ctrl-click and Shift-click support selecting more than one part.
- The panel indicates when a selection affects multiple repeated copies or nested components. Selected parts can be changed or removed through targeted AI instructions, with a review step for wider changes.

## v3.0.6 — Nested hardware and radial arrays

- Automatically build nuts as nested families across element categories. For pipe and duct accessories, use linked handwheel and stem or packing subassemblies where present.
- Support parameter-driven radial counts and full-circle spacing. Radial layouts respect supported native array size limits with fixed-layout alternatives when required.
- Keep nut flats, bores and placement values linked to the host dimensions. Move a horizontal-axis member into its pre-oriented nested family when the hosted instance cannot be rotated around that axis.

## v3.0.7 — Horizontal-axis flange nuts

- Center the native nut profile and its axial start inside the nested member. Drive the original radial and axial offsets through the linked nested insertion instead of stretching an eccentric sketch.
- Rotate the insertion formulas around the bolt circle and constrain their coordinates to parent-driven planes. Each count layout follows its visibility rule, while the nut size follows the parent parameters.

## v3.0.8 — More reliable geometry comparisons

- Compare the native and resolved solid intersection, position and boundaries with scale-aware numerical tolerances. Minor calculations of curved solid volume can pass when actual overlap and dimensions agree.
- Report inconclusive surface measurements as unverified. Remove duplicate mismatch messages for the same reported native solid.
- Continue detecting meaningful losses of internal volume, shape distortion and incorrect part dimensions, even when the outer extents agree.

## v3.0.9 — Parametric internal profiles

- Drive the individual coordinates of native revolve and extrusion sketches with formula-labelled dimensions and reference planes. This includes inner and outer profile radii, wall thickness, sloped cone edges and internal hole outlines.
- Link circular section diameters and centers, rounded corners, sheet-metal thickness and inner and outer bend radii, loft sections, and straight principal-axis sweep profiles.
- Retain the original design at its starting size. If Revit rejects a full-profile constraint, report the problem in Checks and roll back that attempted constraint.
- The Round Diffuser regression covers the profile formulas at duct sizes from 100 to 600 mm. The user's manual Revit checks of the v3.0.9 beta were reported successful.

## v3.1.0 — Stable release

- Integrates the parametric engine and reference-plane recovery updates with the published v3.0.0 template review, native door checks, and optional scratch-project placement checks.
- Account for the reviewed template's X, Y and Z origin when constraining profiles, placing nested members, and comparing native solids, connectors and symbols.
- Release displays version 3.1.0 in FamilyForge, and the installer supports updating an existing installation while retaining settings.

### Verification

- 231 automated core tests and 62 automated web tests passed, including the published template-review tests and the newer hardware, geometry, profile and repair regression tests.
- The installer contains compiled payloads for Revit 2018, 2019, 2020, 2021, 2022, 2023, 2024, 2025 and 2026.
- The user manually verified the v3.0.9 beta. The integrated v3.1.0 release was checked with the automated suite and compilation across all supported Revit versions. Complex rotated or repeated profiles, multi-segment or oblique sweeps, and native sketch topology changes can still require individual Revit verification.

### Installation

Close Revit and run `FamilyForge-Setup.exe`. Choose **Update** if Setup detects an older version. For first-time installation, select your Revit versions and configure an AI provider. The installer is unsigned and includes no user credentials. See the [Installation & Software UI Guide](INSTALL_GUIDE.md).
