# BILE Workbench Capability Matrix

Status: Active working baseline  
Product: bile-workbench  
Baseline commit: 74994c2be61f0a4e1a81e708ab979f6bf4057f6b  
Last audited: 2026-11-06

This matrix separates what the current BILE Workbench source actually implements from the broader Reconstruction Animation Studio parity target. A research note, proposal, parser model, test fixture, or documentation claim is not automatically a user-accessible editing capability.

## Status vocabulary

- **Implemented / UI / tests** — implementation exists, is reachable through the desktop UI, and has focused automated coverage.
- **Implemented / API** — implementation exists behind a Python API but is not a complete user-facing workflow.
- **Read-only** — inspection or preview only; no write-back capability.
- **NoGo** — deliberately rejected by the current writer/validator.
- **Not implemented** — no implementation found in the audited source.
- **Unverified** — a parity target has been identified, but its predecessor implementation or exact semantics have not been independently re-verified in the currently available authority.

## 1. Current BILE Workbench capabilities

| Capability | Implementation evidence | UI reachability | Automated evidence | Current status |
|---|---|---|---|---|
| BILE v2/v3/v4 strict parse | bile_format.py | Open BIN / resource navigator | test_bile_format.py and related parser tests | Implemented; v2 write remains NoGo |
| Raw-byte preservation | raw_image.py | Used by project/edit pipeline | test_safe_mutation.py | Implemented |
| XML and atlas loading | assets.py, xml_safety.py | Resource dock and preview | asset/parser tests | Implemented within documented compatibility scope |
| Animation tree, channels, frames and tracks | bile_format.py, ui_animation_navigator.py, track_context.py | Navigator, timeline and track inspector | parser and track-context tests | Implemented for inspection |
| 2D preview and slot stepping | preview_renderer.py, app.py | Main canvas, play/pause, previous/next slot | preview and app tests | Implemented |
| BELE affine transform / ARGB / phase edits | edit_session.py, interchange.py, safe_mutation.py | Keyframe inspector | edit-session and safe-mutation tests | Implemented for fixed fields on v3/v4 |
| BMTI anchor edits | edit_session.py, safe_mutation.py | Inspector / canvas hotspot | app and safe-mutation tests | Implemented for fixed fields on v3/v4 |
| BRTS equal-byte-length rename | Project Model field contract | No dedicated direct-edit control established in the audited action list | Project Model tests | API/Project Edit Set only; not a full UI workflow |
| Undo / redo | edit_session.py, document_session.py | Edit actions | session tests | Implemented for supported field edits |
| Reference-only Project | project_model.py, project_workflow.py | New/Open Project actions | project model/workflow tests | Implemented |
| Ordered field Edit Set | project_model.py, project_workflow.py | Sync staged edits / operation history | project workflow tests | Implemented; only the current SetField allowlist |
| Existing-BILE Overlay Compiler | overlay_compiler.py | Build candidate action | overlay compiler tests | Implemented for the current fixed-field allowlist |
| Canonical candidate validation | candidate_validation.py | Validate candidate action | candidate validation tests | Implemented; offline only |
| Safe candidate publication | safe_mutation.py | Candidate workflow | safe mutation tests | Implemented; source is never overwritten |
| Candidate diff / track impact / regression evidence | diff_analysis.py, track_evidence.py, regression_case.py, experiment_package.py | Dedicated actions | corresponding tests | Implemented within static/offline evidence scope |
| Animation sequence export | sequence_export.py | Export sequence action | sequence tests | Implemented |
| AI interchange / scene proposal | interchange.py, bile_scene_interchange.py, bile_scene_proposal.py | JSON and proposal actions | interchange/proposal tests | Implemented within explicit field allowlists |
| Theme plugins | theme_plugins.py, theme.py | Theme and import actions | plugin/theme tests | Implemented |
| Spine 3.8/4.1 static read and partial pose preview | spine38_format.py, spine41_format.py, spine_pose.py, spine_workspace.py | Open Spine / pose timeline | Spine tests; some private-fixture tests may skip | Read-only and version-/feature-qualified |

## 2. Structural editing parity targets

The following items are the agreed direction for bringing the Workbench toward the broader Reconstruction BILE editor capability. They are **not** claims about the current BILE Workbench implementation.

| Parity target | Current Workbench status | Required qualification before enabling writes |
|---|---|---|
| Layer clone / delete / move | Not implemented | Identify exact serialized object, all inbound/outbound references, index remapping and opaque-byte preservation |
| Key Segment clone / delete / move | Not implemented | Establish exact record ownership, frame ordering, timeline cursor rules and cross-channel references |
| Instance clone / delete / move | Not implemented | Establish instance identity, reference fan-out and copy-vs-share semantics |
| BELE Copy-on-Write | Not implemented | Prove shared BELE reference counts, clone ownership rules and no collateral mutation |
| Structural operation log | Not implemented | Stable target identities, before/after structural snapshots, deterministic operation ordering and replay |
| Undo / redo for structural operations | Not implemented | Reversible operation model with exact byte/model restoration |
| Structural Overlay Compiler | NoGo under current writer contract | Rebuild affected sections while preserving unknown bytes and prove exact changed-byte scope |
| Structural Canonical Validation | NoGo under current writer contract | Independent replay, full candidate byte comparison, reference graph and count invariants |
| Full structural editor UI | Not implemented | Selection, hierarchy operations, conflict/impact preview, undo/redo and explicit candidate export |

The existing Project/Edit Set pipeline is a useful foundation, but it is currently a fixed-field SetField pipeline. It must not be described as a structural operation log or structural compiler.

## 3. Reconstruction parity evidence boundary

The Reconstruction Animation Studio product identity previously recorded a selectively imported baseline from predecessor commit:

14df073630e9198d7c1a8f24c11da942dc6ec968

Its currently registered product authority is recorded at:

ca93cbe6b0c1c6428cc4d70a46cb8651248b56b2

At the 2026-11-06 audit, the pinned Reconstruction Registry snapshot was 346da8e4a625c0ad68218c530700ba2b9bc78c63. It lists animation-studio-product as Paused; the authoritative resolver returned READY=NO / GOVERNANCE_DRIFT because no live checkout exists for its registered main branch and the route is not Active.

Consequences:

- No Reconstruction source was copied into this repository in this work unit.
- The predecessor feature list above is a parity target, not independently revalidated source evidence.
- Do not fetch/clone/copy Reconstruction implementation into this repository to bypass its paused route.
- Re-open and resolve the Reconstruction route through its own governance before any source-level parity audit or source migration.
- This repository remains independently buildable and must not gain a source, binary, package, runtime or build dependency on WC4.

## 4. Migration sequence

1. **Authority recovery and parity audit** — re-open/resolve the predecessor Animation Studio route under Reconstruction governance; inspect exact source, tests and evidence; produce a feature-by-feature source mapping. No structural writes are enabled in this phase.
2. **Structural identity model** — define stable Layer / Key Segment / Instance identities and reference graph over the Workbench's raw-preserving model.
3. **BELE ownership and Copy-on-Write** — prove shared-reference semantics and implement isolation with synthetic fixtures and qualified original samples.
4. **In-memory structural operations** — clone/delete/move with reversible undo/redo; no BIN publication yet.
5. **Deterministic operation log** — persist typed structural operations, target identities, preconditions, and replay receipts.
6. **Structural compiler and canonical validator** — rebuild only qualified sections, preserve opaque data, verify all counts/references and independently replay candidates.
7. **Desktop UI parity** — expose hierarchy/timeline operations, impact preview, undo/redo, candidate export and validation.
8. **Acceptance** — automated corpus tests, Windows build, real desktop interaction, and target-game behavior are separate gates.

## 5. Non-negotiable safety gates

- v2 remains read-only unless a separate version-specific authority proves otherwise.
- Unknown fields, opaque section-header values, reserved bytes and unmodified payloads must be preserved exactly.
- Structural edits never target or overwrite the original BIN.
- No structural operation is enabled merely because the parser can read the corresponding record.
- Every structural operation must have a stable target identity, expected-before state, deterministic replay and an inverse or explicit non-undoable boundary.
- Copy-on-Write must prove that only the intended owner is detached; all other users of the original BELE remain unchanged.
- Compiler and validator must independently derive the expected candidate bytes.
- Offline validation is not target-game acceptance.
