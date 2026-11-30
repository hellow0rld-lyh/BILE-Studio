# Optional Animation Studio Core integration

Owner-approved local integration, 2026-11-28. The Workbench remains independent and MIT-licensed; it consumes a separately installed, trusted CLI through the `WC4AnimationStudioCli/v1` protocol. No reverse dependency or copied compiler, game assets, or mandatory .NET dependency. No release or remote write.

In the project menu choose **Animation Studio Core...**, explicitly select the CLI executable from a trusted local package, select an existing `.wc4anim.json` authoring project (for example made in the SDK's own WPF GUI), and choose validation, JSON plan, experimental BIN or ZIP export. BIN/ZIP additionally require the exact external donor and user confirmation. Outputs must be new files. The external program validates atlas hashes and compilation. The Workbench never silently falls back to a different compiler. This optional dialog is not a replacement for existing BILE or Spine editor workflows.

Protocol: query `sprite-api` before every operation; require project schema `WC4SpriteTimelineAuthoring/v1`, the exact qualified donor digest, command support, and native compatibility Unknown. Commands are passed as separate literal arguments without a shell, run in a worker thread, and report nonzero exit/error as rejection. Only run a locally trusted executable; the API handshake verifies compatibility, not publisher identity. Never select an executable suggested by an untrusted project. Export is experimental, not game acceptance.

Testing: `python -m unittest discover -s tests -p test_core_bridge.py -v`. To test the actual installed CLI, explicitly set `WC4_ANIMATION_TEST_CLI` to its full path and optionally `WC4_ANIMATION_TEST_DONOR` to the exact external donor. No original assets are included. Native behavior and manual GUI acceptance remain NotRun. This is a desktop process bridge only, not Android integration.

## Creating and editing authoring projects

New compatible SDKs advertise `sprite-new` and `sprite-edit`. The same dialog creates projects from a verified RGBA8 PNG/XML atlas and applies a `WC4SpriteAuthoringBatch/v1` JSON edit file to a new project. The compiler executes and validates every operation transactionally. Existing projects and atlases remain unchanged. Older CLI builds remain compatible for the original four commands but explicitly reject unsupported operations. This is batch authoring, not full interactive timeline parity; the WPF GUI remains the official complete authoring interface.

## Visual authoring and profiles

In the project menu, **Animation Studio Core · Visual Authoring...** opens a core project in an isolated local session. Actions, layers and keys can be created, cloned, renamed, reordered, deleted, reparented, transformed and moved across frames using the core batch API. The viewport renders real PNG atlas crops using only core-resolved affine and colour instructions. Frame slider, key jump, 24 FPS plan-based playback, snapshot undo/redo and new-file Save As are available. The input project is never overwritten. This is the initial interactive sprite authoring surface; WPF remains the official complete GUI, and the existing Workbench BILE/Spine editor is not replaced.

New CLI versions also offer `sprite-profile`: locally extract the exact qualified profile from the original donor. Both full donor and the exact profile hash 26904d18d9ca3a9c32e40626665ee3d25a5de9cad2bce806c4e7800adbeec7c9 can be selected for experimental BIN/ZIP generation when the installed core advertises that hash. The profile is original-derived, external and not included in public source or package. A modified profile is rejected.

Automated offscreen Qt test exercises real external core, red atlas pixel, key position, undo/redo, playback, Save As and source preservation. Neither manual desktop acceptance nor native game acceptance is implied.

## Portable editable project

The core dialog also supports `sprite-pack-project` and `sprite-unpack-project`. A .wc4anim.zip holds the editable project and exact atlas pair, with a checked manifest; it is not a compiled game resource bundle. Extract to a new directory, then open its project.wc4anim.json in the core visual authoring window. Existing files are never overwritten. No donor/profile is included.

### Direct portable visual workflow

The visual editor now opens either a JSON project or a portable .wc4anim.zip directly. Portable inputs are unpacked into a private temporary session; Save Portable creates a new self-contained archive. JSON-only Save As is disallowed for temporary extracted atlases, avoiding dangling paths after the session closes. The editor marks unsaved snapshots, prompts before discarding edits, and groups action/layer/key controls into separate rows. Full 262-test run: 159 passed, 103 private-fixture-dependent skips. Offscreen Qt tests cover portable save/reopen, dirty/undo/redo, and source preservation. Manual GUI acceptance is separate.

### Multi-track timeline and canvas navigation

The optional shared-core visual editor provides a virtualized layer-by-frame timeline (up to 65,535 frame columns), key markers distinguishing hold and interpolated keys, synchronized playhead and track selection, adjustable track zoom, mouse navigation and same-track key dragging. A drag sends a core move-key operation; occupied destinations and invalid operations are rejected by the existing shared validator rather than changed in the UI. Canvas sprites can select their corresponding layer; wheel zoom and fit controls keep the camera stable across frame changes and playback. This is the portable sprite authoring surface, not a new unrestricted native BILE or Spine writer. Qt mouse automation exercises clicks, drag intent, large frame indices and real core edit/undo; the private-fixture-dependent skips and manual acceptance gates remain unchanged.

### Direct canvas translation and atomic multi-key editing

With an SDK advertising `translate-world` and `shift-keys` in the v1 capability query, left-drag a rendered sprite to create or update its key at the active frame. The shared core converts world displacement through the parent transform, preserving local basis and interpolation; singular parents fail closed. Ctrl-click timeline keys across tracks, then drag a selected key or use Shift selected keys. The core validates all destinations before committing one atomic edit; collisions, duplicate selections and out-of-range destinations reject the whole batch. Older SDKs leave these new controls disabled. Session-owned history is bounded to 50 undo snapshots, and discarded redo/batch files are cleaned up. The offscreen suite covers actual mouse intents and real CLI operations, not manual desktop or game acceptance.

### Atlas browsing and opt-in recovery

Browse atlas opens a verified, filterable sprite catalog, with an isolated pixel preview and atlas rectangle dimensions. Choosing a sprite updates the inspector; only the explicit Set key or Add layer command mutates the project. Recovery is off by default. Enable recovery in a user-selected persistent directory to create independent full portable project snapshots after successful edits, including timeline moves and undo/redo. A session caps automatic snapshots at 20 and visibly pauses rather than deleting evidence. Existing recovery files are never overwritten or deleted by the editor, and recovery does not clear unsaved state. Open a snapshot through the usual portable-project workflow. This is not yet arbitrary atlas repacking or automatic recovery discovery.

### Shared-core atlas authoring

Use Project → Animation Studio Core · New from PNGs, or Add / replace PNGs in Visual Authoring. The optional SDK command `sprite-atlas` creates a new independent atlas/project, with filename stems as stable sprite names. New files must be static, non-interlaced RGBA8 PNGs; matching names require explicit replacement approval. The shared core decodes the five PNG filters, packs and independently reads back its output. The original assets, actions and key identities remain untouched. Raw RGBA samples are preserved; ancillary PNG metadata, original atlas coordinates and unused sheet pixels are not preserved in the newly authored sheet. The temporary atlas revisions (maximum eight per session) participate in undo/redo; save a portable archive and reopen to continue when the revision limit is reached. A JSON-only save cannot reference session-owned temporary images. The older independent BILE/Spine workflow remains unchanged. Manual desktop and native game acceptance remain separate.

### Canvas world rotation and scale / PNG import adapter

With SDK capability transform-world, choose Move / Rotate / Scale, Ctrl-drag to rotate, Shift-drag to uniformly scale, or drag the visible circular rotation and square scale handles. The anchor is reconstructed from the core draw matrix and sampled pivot. The UI emits one relative world-space intent at release; the shared core applies it around the fixed layer anchor using parent-basis conjugation (including shear and reflection), preserves pivot, colour, visibility and key interpolation, and rejects singular parents or invalid bounds. Undo/redo and portable save remain available. Older SDKs disable the new controls. The Qt mouse tests exercise both handles and the actual core batch path, not manual acceptance.

The desktop PNG importer accepts static PNGs up to 8 bits per channel, including RGB, indexed, grayscale and alpha variants; the local adapter normalizes unsupported-by-core source pixel layouts to RGBA8 in a private temporary directory. Already qualified RGBA8 files pass unchanged to the strict core. Original source files are never modified; ancillary metadata is not retained by normalization, and this is raw colour sample conversion, not a colour-managed rendering pipeline. Animated or >8-bit source images are rejected. The same limits on sprite count, dimensions and total pixels apply.

### Timeline preview workflow

Enable Onion skin and choose 1–3 adjacent frames on either side; reference frames fade with distance and cannot be selected or dragged. Set inclusive In/Out indices, choose Loop or single pass, and preview at 12/24/48 FPS (0.5x/1x/2x). These are view-only preferences; the exported animation timing and authored data are unchanged. The canvas and timeline support Space, Left/Right, Home/End, PgUp/PgDown (previous/next key on the selected layer) and Ctrl+Z/Y. Shortcuts are scoped to those widgets, so they do not consume inspector typing. The core-generated frame plan is cached for one action and one immutable session snapshot, invalidated by edits, undo/redo or atlas revision; the active frame's inspector still uses the core sample API. Preview timer intervals are targets, not a measured real-time frame-rate guarantee. Automated offscreen checks cover ghosts, range start/stop/wrap, speed, snapshot invalidation, and frame stepping; manual desktop acceptance remains separate.

### Keyframe clipboard and adjustable workspace

With the optional paste-keys/delete-keys capabilities, Ctrl-click existing keys across tracks, Copy keys (Ctrl+C), move the playhead and Paste here (Ctrl+V). The earliest copied key is aligned to the playhead; all other offsets, layer UUIDs, exact imported affine bases and key flags are retained. The session clipboard is internal and restricted to the original action, not the system clipboard. No destination is overwritten; missing layers, occupied/out-of-range destinations and duplicate keys reject the entire paste. Delete keys (Delete) atomically removes the selected group, retaining at least one key in every layer. All mutations go through the shared core and one undo step; older SDKs disable these operations. Drag the splitter between canvas and timeline to allocate more workspace. Offscreen regression checks the real CLI batch path, cross-layer offsets, exact affine preservation and rejected partial edits. Manual desktop acceptance remains separate.

### Project preflight and snapshot export

With a core advertising sprite-preflight, Check project displays verified atlas dimensions, per-action frame/layer/key/draw counts and empty-frame warnings. Export current snapshot creates a research JSON plan, experimental BILE or resource ZIP directly from the current immutable editing snapshot, including unsaved edits. BIN/ZIP require an exact external donor/profile and explicit confirmation; native compatibility remains Unknown. New output only, outside ephemeral session storage; independently verify the output SHA-256 against the core receipt. Export does not mark the project saved. No game assets or core binaries are bundled.

### Research bundle integrity

A core advertising sprite-verify-bundle can read an existing research ZIP without extraction, check its four named payloads against the manifest and reject invalid paths, duplicate entries, oversized entries and mismatched hashes. The visual editor exposes Verify resource ZIP and checks newly exported resource bundles automatically. Integrity is not an authenticity signature or native-game qualification.
