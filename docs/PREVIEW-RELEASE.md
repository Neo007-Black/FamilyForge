# FamilyForge Day 7 local preview

Preview installer version 2.0.7.12 targets Revit 2018–2026.

## Approval workflow

Create Family saves an RFA as a draft and records the build and any scratch-project results in Recent. For doors, windows, and air terminals, approval requires the applicable passing project checks for every declared type. Missing results and failed measurements block approval. Checks with limited or unsupported coverage are shown separately. Review the saved RFA in Revit and use **Approve family** in **Checks** after the required checks pass. **Save as example** is available after approval.

Approval belongs to the saved file's SHA-256 fingerprint. If the RFA is replaced or cannot be read, rebuild and review it again. Earlier Recent entries are treated as drafts until rebuilt with QA evidence. Existing examples remain accessible. This preview uses the existing example workflow and does not introduce automatic reuse.

## Verification scope

- The installer includes builds against the Revit 2018–2026 reference APIs.
- Automated tests cover draft and approval state, blocking missing or failed checks, the saved-file fingerprint, and the Review bridge.
- Live Revit testing was deferred. Native door fit and swing, wall cuts, ceiling placement and duct connections remain pending. The archived scratch-project instructions explain the scope and limitations of those checks.
- The installer is an unsigned local preview. Close Revit before updating.

See [the Revit smoke-test guide](REVIT-SMOKE-TESTS.md) for fixtures and expected observations.
