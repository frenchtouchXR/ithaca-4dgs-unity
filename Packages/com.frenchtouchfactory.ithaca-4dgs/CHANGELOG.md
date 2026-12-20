# Changelog

All notable changes to this package will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.2.5] - unreleased

### Dense gaussian shadows in URP shadow maps
- `Shaders/GaussiennesOmbreURP.shader` (shadow of the gaussians in URP's shadow maps: main light, cascades, spots, point
  lights): same method as the ITHACA JS player (`SPLAT_SHADOW` / shadow fragment) and the shadow atlas of the Quest
  app, which already gave a solid shadow. Each gaussian is an oriented disc on its two largest axes (no longer a round
  disc facing the light). Each axis is at least half a shadow-map texel, with opacity scaled by the area ratio. Coverage
  is stochastic, with a threshold drawn per texel AND per gaussian (`opacity × exp(−r) ≥ 0.6·n + 0.002`), so
  overlapping gaussians add up (1 − Π(1 − a)). Before, every gaussian of a texel shared the same threshold, so the
  shadow came out sparse, in patches. URP soft shadows (PCF) of the receivers smooth the dither.
- `Splat4DUtilities.compute`: the shadow buffer holds the centre, opacity and the two largest world axes of each
  gaussian at the drawn time (4D, gaze and effects included), from the eigen decomposition of its covariance.
- Batch test `Editor/Montage/MontageEssaiOmbresDenses.cs`: captures of the shadow test scene (directional + spot, spot
  only), with and without the person's shadow, at the same time and framing.

## [0.2.4] - 2026-12-20

### Montage skies (« Ciel » tab of Mes Montages)
- Sky segments of the site (`k: "ciel"`: `g`, `lum`, `rot`, `nuages`, `vitN`, `brume`, `etoiles`, `teinte`, `eclaire`,
  fades and crossfades) are imported: one `MontageSegment` of genre `Ciel` per segment (plus a directional `Light` when
  the sky has a sun or a moon), a `MontageCiel` component on the montage root, the montage's `Ciel.mat` as
  `RenderSettings.skybox`, camera background set to Skybox.
- `Shaders/CielMontage.shader` (`ITHACA/Ciel Montage`, built-in and URP, single-pass stereo): faithful port of the
  site's procedural sky (gradient, sun disc and halos, moon with its seas, twinkling stars, Milky Way, aurora curtains,
  drifting fbm clouds, horizon haze, tint, brightness, rotation). Two skies in one pass for the change from one sky to
  the next while they overlap; fades blend into the background colour. Same displayed colours as the site.
- `Runtime/Montage/MontageCiel.cs`: the 12 skies of the site (`CielsMontage`, same values as `CIELS`), skies present at
  `t` like the site's `cielA`, sky lights like `lumieresCiel` (only the latest sky lights the scene: sky → ground
  ambient added to the « ambiante » segments, sun or moon as a directional light with the importer's « soleil »
  convention, shadows below 0.85 cloud cover, softness 0.2 + 0.6 × clouds), driven by `MontageTimeline` in edit mode,
  Play and builds. The scene's material is never modified while playing (unsaved copy, back to the asset on save / stop).
- Sky light settings (same contract as the site): `astreI` (sun / moon intensity factor), `ambI` (ambient factor),
  `douceur` (shadow softness, automatic 0.2 + 0.6 × clouds when absent), `ombres` (casts shadows, automatic below 0.85
  cloud cover when absent), `hauteur` (sun / moon elevation for both the light direction and the drawn disc). Skies
  without these fields behave exactly as before.
- `docs/format_archive_unity.md`: « ciel » segments.
- Batch test `Editor/Montage/MontageEssaiCiel.cs`: imports a small montage with four skies (overlap, fade in, fade out,
  crossfade), checks skies, blend factors, light, shadows, ambient and directions at several times, then one capture per
  sky.

## [0.2.3] - 2026-12-13

### Gaussian removal list: every path checked with a real list, editor assets, `.4dgs` from a share
- Checked with a real list of the platform (25 sequences of a 27-sequence HD 4DGS render, 6,885 gaussians): shared
  render, `.4dgs` index, imported montage (archive and share link, edit mode, Play, Windows build, Android copy) keep
  exactly the gaussians of the reference (`orchestrateur/suppressions.py`), rank by rank.
- Editor assets: **Tools ▸ Gaussian Splats ▸ Create GaussianSplatAsset** has an optional **ITHACA Removal List** field
  (`suppressions.json`, or a `.4dgs` whose index carries the list; filled automatically when a `suppressions.json` lies
  next to the input file). The listed gaussians of the file are left out of the asset (static 3DGS scenes and 4D
  sequences; entry by file name, else by gaussian count, size and hash; an entry that no longer matches is ignored).
- `GaussianSplatRuntimeLoader.RemoveSplats`: the filtering shared by the runtime loader and the creator window.
- `Gaussian4DSequencePlayer`: a share description reduced to its `.4dgs` file (`fichier`) keeps its `suppressions` link
  (`Open4dgs(url, titre, suppressions)`); this list (current) is used instead of the one in the `.4dgs` index, which
  stays the fallback when the link cannot be read (offline, expired link). Renders without a list play as before.
- Batch tests: `Editor/SuppressionsEssaiLecture.cs` (share or `.4dgs` description played in Play mode, captures and
  gaussian counts per sequence), `SuppressionsEssai.Createur` (creator window).
- `docs/format_archive_unity.md`: the `suppressions` file of each render in the export archive.

## [0.2.2] - 2026-12-12

### Gaussian removal list of the ITHACA platform
- `Utils/GaussianRemovals.cs`: the non-destructive removal list saved by the owner with the platform's
  « Sélecteur de gaussiennes » (Mes données ▸ Cadrer) is applied when loading: listed gaussians of each sequence file
  are dropped before the Morton ordering (ranks in the file, checked against the gaussian count, size and FNV-1a hash
  of the first 64 KiB; an entry that no longer matches is ignored). Same gaussians as the web viewer and the JS player.
- Read from a share (`suppressions` link), a `.4dgs` index and imported montages (`MontageSegment.suppressionsJson`).
- Limits: Low Quality (4C4D) sequences and files over 2 GiB keep all their gaussians.
- `SequenceInfo.nom`, `RenduInfo.suppressions`, `Stats.removedGaussians`; batch test `Editor/SuppressionsEssai.cs`.

## [0.2.1] - 2026-12-12

### Imported montages in Android / Meta Quest builds
- The files of an imported montage (4D / 3D sequences, gaze rig weights) are copied into StreamingAssets at build
  time, with their list, sizes and a build version (`StreamingAssets/ITHACA/montages_fichiers.json`). On Android they
  stay compressed inside the APK, so on the first launch `MontageCopie` streams them (`UnityWebRequest` →
  `DownloadHandlerFile`, never the whole file in memory) to `Application.persistentDataPath/ITHACA/Montages/<name>/`.
  A complete copy of the same build is not made again; a new build copies again. The montage clock waits for the
  copy (`MontageTimeline.progressionCopie`, `statusCopie`). Free disk space is checked first, with a clear message
  when it is too small. `MontageCopie.Supprimer()` (or the « Supprimer la copie locale des montages » context menu of
  `MontageTimeline`) deletes the copy. Other platforms are unchanged (files read in place).
- The Android build warning « montage not playable in an APK » is removed.

## [0.2.0] - 2026-12-12

### Import of ITHACA « Mes Montages » scenes (URP)
- Menu **ITHACA ▸ Importer un montage…** (import a montage): paste the share link or code of a montage, or pick a
  `montage.ithaca-unity.zip` archive exported from the website (« Export to Unity »). Every file (4D / 3D renders,
  skeletons, gaze rigs, GLB models, sounds) is copied into `Assets/ITHACA/Montages/<name>/` and an editable URP scene is
  built: one GameObject per montage item, real Unity `Light`s (sun, point, spot, ambient), GLB models with Cast / Receive
  Shadows from the montage, camera on the start view. Archive format: `docs/format_archive_unity.md`.
- `MontageTimeline` + window **ITHACA ▸ Montage**: time slider, play / pause and frame steps in Edit mode and in Play
  mode (segments, source time, fades, light intensities, sounds).
- Edit-mode preview of 4D / 3D renders at the current time (only the sequences near the current time are loaded).

### Relighting, shadows, gaze and effects
- `Gaussian4DLighting` / `Gaussian4DUnityLights`: splats lit by the scene's Unity lights (up to 8, 4 with shadows),
  same formula as the ITHACA web viewer; changing a Light relights the captured people live.
- `Gaussian4DOmbreUrp`: splats cast shadows into the URP shadow maps (meshes and ground receive them with standard
  URP Lit materials) and receive URP shadows from meshes and other splats.
- `Gaussian4DGaze`: gaze at camera with the automatic rig of the ITHACA « Skeleton » task (torso from 45°).
- Effects of the website montages on the splats (dissolve, teleport, evaporation, flames, halo, hologram, sparks,
  glitch, neon, projected hologram), driven by the montage time, in Edit and Play mode.
- New dependency: glTFast 6.19 (GLB models of montages). The montage features need URP 17.


### Color correction and HSV filter (2026-11-28, same computation as the ITHACA web viewer)
- New separate script `Gaussian4DColorFilters`: color correction (exposure, brightness, contrast, saturation,
  temperature, tint, gamma) and HSV filter (removes the splats whose base color, after the color correction, is
  within a hue / saturation / value range; optional cube, inside or outside). Applies to every
  `Gaussian4DSplatRenderer` below it (`m_ColorFilters` on the renderer to pick one explicitly).
- `Gaussian4DSequencePlayer` reads the `colorimetrie` of the render (`.4dgs` index or share JSON) and applies it
  (`Use Render Settings`, on by default); the filter cube is placed in the scene frame, like the cadrage box.

### Playback robustness (2026-11-28, port of the ITHACA web viewer 20261127h)
No change needed in existing code; new statistics in `Gaussian4DSequencePlayer.stats`.
- The character is never erased: when the sequence to play is not ready, the last picture drawn stays on screen
  (same instant, same crossfade weights; sorted again if the camera moves), time and sound wait and resume together
  at the same speed, also when looping (`stats.heldFrames`). Before, nothing was drawn while waiting.
- No time jump after a freeze (entering / leaving immersive or AR mode, application in the background, headset
  removed): beyond ~0.75 s without a frame, the sound is stopped and restarts from the picture displayed
  (`stats.clockResumes`). Before, the clock caught up the whole freeze at once.
- Memory budget held at all times: capacity recomputed on each prepared model from the real weight of the heaviest
  sequence of the render (GPU: model data + render buffers, 68 bytes per gaussian; CPU: prepared data kept during the
  upload; compressed file while loading), leaving room for one sequence in flight; a decode only starts if its place
  fits in the budget; on mobile (Quest), at most one sequence waiting for its upload, and for heavy sequences
  (> 150 MB) 2 decodes and 1 pending upload at most (`stats.memoryMB`, `stats.budgetMB`).
- Loop end without reloading: the first sequences stay in memory during the whole playback, inside the window
  (2 from 6 places, 1 from 4; `stats.keptAtStart`).
- Start according to the real preparation rate: ready sequences per second compared with sequences played per second;
  preparation less than 1.25 times faster than playback → start once the window is full, otherwise as soon as every
  missing sequence of the window will be ready before its turn (`stats.prepRate`, `stats.playRate`). The first picture
  is drawn while waiting (`State.Waiting`). Playback speed never changes.
- GPU uploads paced on all pending sequences (cumulated), target `uploadMsPerFrame` or 15 % of a long frame (10 ms max).
- `Gaussian4DSplatRenderer.m_SkipStillSorts` (on by default): 4D sort skipped when the drawn instant did not change and
  the camera moved less than 1 % of the model's radius (pause, held picture, waiting); during playback the instant
  changes every frame, so splats are sorted every frame as before (`Gaussian4DSplatRenderer.sortsSkipped`).

### Smooth playback (2026-11-24, port of the ITHACA JS player 0.4.0)
No change needed in existing code: public fields, properties and methods keep their meaning; new options have
automatic defaults.
- `Gaussian4DSequencePlayer`: a window of sequences ahead stays loaded (`memoryBudgetMB`, 0 = automatic), prepared by
  several background threads (`decoders`, 0 = automatic); time recalibration (HD 4DGS), widened windows and play
  window computed on those threads too.
- GPU uploads by pieces within a per-frame budget (`uploadMsPerFrame`, ≈ 4 ms, set on the measured cost), earliest
  needed first (`GaussianSplatGpuData`, `GaussianSplatRuntimeLoader.CreateAssetGpu`, `GaussianSplatAsset.gpuData`):
  buffers filled by ranges, colour texture by bands of rows copied on the GPU; the renderer and `Gaussian4DPlayer`
  adopt the data without a copy; a sequence needed at once and not uploaded yet is finished in one go
  (`stats.forcedUploads`, should stay 0). One activation per frame.
- Crossfade: junction model of two neighbour sequences, sorted as a whole (`GaussianSplatJunction`, built on a
  background thread; HD 4DGS: only the gaussians visible during the overlap), continuous weights over the whole
  overlap at constant density (α' = 1 − (1 − α)^w: `Gaussian4DSplatRenderer.junctionSplit` / `junctionWeights`,
  `_JunctionSplit` in Splat4DUtilities.compute; 0 = unchanged rendering). Without a junction ready: both sequences
  with the same weights (fallback).
- Clock at a strictly constant speed (ITHACA rule "il faut rester constant", 2026-11-25): render time = anchor + real
  time (slope 1), anchored on the smoothed sound position (real time / dspTime pairs of the last 0.5 s, line of slope 1);
  no speed-up or slow-down, ever; hard re-anchor only at start, loop, pause / resume / seek, or beyond 0.25 s from the
  smoothed sound; a slow device skips frames. Without sound: real time. Time never goes back. Tracks are scheduled
  where the running clock will be, so the picture never stops at a (re)start. `Pause()`, `Play()`, `Seek()`, `paused`,
  `stats` (`clockRealtime`: real instant of `currentFrame`).
- `.ftgsz` / `.trgz` decoded in memory at runtime (no intermediate PLY file), without per-component arrays;
  `skipUnusedSH`: colour streams above the renderer's `m_SHOrder` neither decompressed nor decoded.
- Fixed: the raw PLY data of each loaded file stayed allocated (≈ 300 MB for a sequence of one million gaussians).
- Same pixels as before (built-in pipeline, 3DGS / 4C4D / FreeTimeGS / HD 4DGS, VeryHigh and Medium, classic and
  piecewise upload paths): 48 / 48 images identical.

### Added
- `Gaussian4DSequencePlayer`: crossfade between sequences for ITHACA renders made with a transition (overlapping
  sequences: `trainPremiere` / `trainImages` in the share JSON, `entrainement_premiere` / `entrainement_images` in
  the .4dgs index). In a transition both sequences are drawn, the one fading in or out in front with its opacity
  weight (`m_OpacityScale`, `m_RenderOrder`), their gaussians' time window widened to their training frames;
  three slots instead of two. `crossfade = false`, or renders without transition: hard cut as before.
- `Gaussian4DSequencePlayer.Open4dgs` and `Utils/Format4dgs`: ITHACA .4dgs single-file videos (index at the end
  of the file, sequences and sound read as byte ranges); a share JSON with a `fichier` (.4dgs) opens it.
- Loading while the application runs: `GaussianSplatRuntimeLoader` builds a `GaussianSplatAsset` from a
  `.ftgsz`, `.ply` or `.spz` file (VeryHigh, High and Medium qualities), on a background thread
  (`PrepareAsync`) then on the main thread (`CreateAsset`).
- `Gaussian4DSequencePlayer`: streams an ITHACA render cut into sequences (share JSON of the ITHACA
  platform), with sound leading the playback, the render's `cadrage`, feet on the floor, and the downloaded
  files deleted on close.
- `Gaussian4DPlayer.SetTemporalData`: changes the temporal data of a player while the application runs.
- `Gaussian4DSequencePlayer`: the cadrage's box (`interieur` / `exterieur`, as a `GaussianCutout` box following
  the player's object), `centerOnOrigin` (model centered on the object, so that it turns and scales around its
  feet), `sons_ogg` tracks preferred when present, UTF-8 byte order mark ignored in front of the JSON.
- `Gaussian4DSequencePlayer`: the platform's scene effects (`effets.trajectoire`, applied in the model's frame
  before the cadrage, as the ITHACA viewer), `modelRadius`; with a cadrage, the floor is y = 0 of the framed
  scene and its origin is the placement point (feet were estimated from the robust bounds, which sank models
  whose point cloud goes under the feet).
- `Gaussian4DSplatRenderer.offscreenViews`: extra images of the splats (e.g. a ground shadow silhouette seen
  from above) drawn once per frame inside the main camera's frame, before its opaques, unsorted, without a second
  camera; `after` callback for post-processing (blur).
- `Gaussian4DSplatRenderer.stereoResolutionScale`: in single-pass stereo, splats drawn into a smaller image (0.1
  to 1 of the eye's size) and upscaled with bilinear filtering at composite time, for fill-rate bound headsets.
- `Gaussian4DSplatRenderer.suspended`: GPU data kept, nothing sorted nor drawn.
- `Gaussian4DSplatRenderer.coverageOnlyCameras`: cameras drawn without sorting the splats, for alpha-only uses
  such as a ground shadow silhouette (same alpha, one sort per frame saved).
- Diagnostics: `_Gaussian4DEyeDebug` (left eye red, right eye blue) and `Gaussian4DSplatRenderer.lastPassInfo`.

### Changed
- The asset data creation moved from the editor creator to `Runtime/GaussianSplatAssetBuilder.cs`, and the
  file readers (`FtgszFileReader`, `PLYFileReader`, `GaussianFileReader`, `SPZFileReader`,
  `TinyJsonParser`) to `Runtime/Utils`, namespace `GaussianSplatting4D.Runtime.Utils`. The creator writes the
  same bytes as before (87 data files of 3 models × 5 qualities compared); only `dataHash` changes for the
  chunked qualities, which used to hash the address of a temporary array. The runtime assembly now
  references Burst and Collections.
- XR Single Pass Instanced / multiview (Meta Quest 3): the 4D URP pass sorts the splats once from the camera,
  then for each eye computes the view data with that eye's view and projection matrices (`EyeView`,
  `_MatrixVPEye` / `_MatrixPEye` in `Splat4DUtilities.compute`) and draws and composites them into the eye's
  slice of the camera target. Previously nothing was drawn in this mode; Multi-pass still works, and
  non-XR rendering is unchanged.
- FreeTimeGS support (`.ftgs.ply`, FreeTimeGsVanilla format v1, as produced and assembled by the
  ITHACA pipeline): automatic detection on import, `*_tmp.bytes` in a dedicated 32-byte layout
  (time, duration, velocity, sequence window), `GaussianSplatAsset.temporalFormat` /
  `temporalFrames`, FreeTimeGS branch in `Splat4DUtilities.compute` (`_TemporalMode`), and
  automatic `Duration` / `Num Frames` on `Gaussian4DPlayer`. Spatial data uses the regular 3DGS
  path, so every quality preset applies.
- Sequence window (`seg_start` / `seg_end`): splats of assembled FreeTimeGS files are only shown
  within their own sequence.
- Creator window: detected type (3DGS / 4D 4C4D / 4D FreeTimeGS) shown under the file size.
- `Gaussian4DSplatRenderer.m_SRGBBlending` (on by default): splats are composited over the scene in sRGB,
  as during training and in the ITHACA browser player. The original linear compositing (aras-p) made
  semi-transparent areas up to ~3x brighter in Linear color space projects (halos and floaters around
  silhouettes). Uncheck to get the previous look back. The 3D `GaussianSplatRenderer` is unchanged.
  The setting is per object: 4D objects are composited in consecutive groups sharing the same mode
  (farthest group first); with a single mode in the scene there is one composite pass, as before.

### Fixed
- `Gaussian4DSequencePlayer`: ITHACA renders were shown mirrored left-right (right-handed data read in Unity's
  left-handed frame). New `mirrorX` (on by default) flips the scene on X; feet and centre estimation without a
  cadrage take the flip into account.
- `Gaussian4DSequencePlayer`: the next sequence, uploaded ahead, was also drawn (sorted and rasterized while
  invisible outside its window) until it became current; for a two-sequence render looping, both were drawn all
  the time (Quest 3: 36 fps instead of 72 for Hello ITHACA). It is now `suspended` until its first frame.
- Single-pass stereo: the splats no longer write the splat depth target, unused with their own depth buffer
  (less memory traffic per pixel; same image).
- FreeTimeGS sequence window: frame f is shown up to f + 1 excluded (ITHACA rule of 23/10/2026, same as the
  browser player and `render_freetimegs.py`). The window is now [first frame − 1 % of a frame, last frame +
  0.99 frame[ instead of half a frame on each side, and the shader test excludes the end (`>=`), so two
  assembled sequences no longer overlap nor leave a gap at their junction.
- Quest 3 (single-pass stereo): the model was cut in one eye; the splats now use their own depth buffer,
  cleared per eye. Splats are drawn with explicit per-view matrices and image size (`EyeView.screenSize`) and
  flipped at composite time when the camera draws straight into the final image (URP global matrices were
  wrong there: model upside down or stretched splats). The composite accumulates alpha, for transparent
  backgrounds (passthrough). Background preparation allocates with `Allocator.Persistent` instead of `TempJob`
  (no more « JobTempAlloc » warnings when it lasts more than 4 frames).
- Quest 3 (Android, Adreno): isolated black pixels around silhouettes, at the edge of nearly transparent
  splats. Both composite shaders (`Gaussian4DComposite`, `GaussianComposite`) now read the splat target in
  full precision and skip invalid or out-of-range values; a valid render is unchanged.
- FreeTimeGS: a file holding only some sequences of a take (e.g. one sequence downloaded on its own) was
  played over the whole take, showing nothing outside its sequence window. `Gaussian4DPlayer` now loops
  over the window of the sequences present in the file (read from `*_tmp.bytes`).
- Player builds (Windows, Android…) failed to compile: `Gaussian4DPlayer` called the editor-only
  `AutoPopulateTemporalDataAsset` from `Awake` and `OnValidate` (CS0103). The calls are now editor-only,
  and a new build step (`Editor/Gaussian4DBuildProcessor.cs`) assigns each player's `*_tmp.bytes`
  in the built scenes, so a sequence whose Temporal Data Asset was left empty still animates in the
  application (a warning is logged when none is found).
- FreeTimeGS: splats are culled when their current opacity (base x temporal) falls below 1/255, like
  the browser player, instead of the 4C4D rule (`temporalCutoff` on the temporal factor alone) that
  made them pop in at 5 % opacity on contours during playback. `temporalCutoff` still applies to 4C4D.
- PLY files with spherical harmonics of degree < 3 (e.g. degree 1) no longer mix color channels
  on import.
- `Export PLY` (3D renderer editor) used the size of the importer's splat structure (with its
  temporal fields) instead of the 62-float layout of the GPU export buffer.

### Unchanged
- Existing 3DGS and 4C4D assets: `temporalFormat` defaults to the previous layout; regenerated
  4C4D assets are byte-identical and render pixel-identical.

## [0.1.0] - 2026-07-22

### Added
- Initial public release: 4D Gaussian Splatting rendering and playback on top of
  aras-p/UnityGaussianSplatting.
- `Gaussian4DSplatRenderer`, `Gaussian4DURPFeature`, `Splat4DUtilities.compute` — temporal
  rendering path, coexisting with the unmodified 3D path.
- `Gaussian4DPlayer` — playback component with play/pause/stop/loop and editor preview
  scrubbing.
- Temporal PLY attribute reading (`t`, `scale_t`, `rot_r_0..3`) and companion `*_tmp.bytes`
  asset generation.
- Auto-population of shader/compute shader references on `Gaussian4DSplatRenderer` when the
  component is added.
- All package code namespaced under `GaussianSplatting4D.*` to avoid conflicts with the
  original aras-p plugin when both are installed side by side.
