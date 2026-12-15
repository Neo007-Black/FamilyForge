# FamilyForge Day 7 local preview

Preview installer version 2.0.7.12 targets Revit 2018–2026.

## Approval workflow

Create Family saves an RFA as a draft and records the build and any scratch-project results in Recent. For doors, windows, and air terminals, approval requires the applicable passing project checks for every declared type. Missing results and failed measurements block approval. Checks with limited or unsupported coverage are shown separately. Review the saved RFA in Revit and use **Approve family** in **Checks** after the required checks pass. **Save as example** is available after approval.

Approval belongs to the saved file's SHA-256 fingerprint. If the RFA is replaced or cannot be read, rebuild and review it again. Earlier Recent entries are treated as drafts until rebuilt with QA evidence. Existing examples remain accessible. This preview uses the existing example workflow and does not introduce automatic reuse.

## Verification scope

- The installer includes builds against the Revit 2018–2026 reference APIs.
- All 195 Core tests and 63 web tests passed. Headless Chromium rendered the Review canvas and part list and verified approval state changes using simulated bridge messages.
- Live Revit testing was deferred. Native door fit and swing, wall cuts, ceiling placement and duct connections remain pending. The archived scratch-project instructions explain the scope and limitations of those checks.
- The installer detected and upgraded 2.0.7.11 for all nine Revit versions in a temporary profile. Upgrade and uninstall preserved settings.
- The installer is an unsigned local preview. Close Revit before updating.

See [the Revit smoke-test guide](REVIT-SMOKE-TESTS.md) for fixtures and expected observations.

Installer SHA-256 is 56D145C9D1DFBBFC2669470C671E23B7665C6965F77CCBC9519796EA531F7C36.
