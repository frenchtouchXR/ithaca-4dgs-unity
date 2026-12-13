# 4D Gaussian Splatting playground in Unity

This project extends [aras-p/UnityGaussianSplatting](https://github.com/aras-p/UnityGaussianSplatting) — a
realtime Gaussian Splatting visualization plugin for Unity — with support for **4D Gaussian
Splatting** (temporal, dynamic scenes), including the compact **`.ftgsz`** compressed 4D format,
while keeping full compatibility with the original 3D static workflow. A single project can freely mix a static 3D-splat environment with one or more
animated 4D-splat actors, rendered together in the same scene.

Since version **0.2.0**, the package also imports the scenes made in the ITHACA web editor **« Mes Montages »** as
editable URP scenes (menu **ITHACA ▸ Importer un montage…**), with the captured people **relit by Unity lights**,
**URP shadows** in both directions (people ↔ meshes and ground), **gaze at camera** and the montage **effects**.
Since **0.2.1**, an imported montage also plays in **Android / Meta Quest** builds (its files are copied from the APK
to the device on the first launch).
Since **0.2.2**, the **gaussian removal list** of the ITHACA platform (gaussians removed by the owner, non-destructively)
is applied to shared renders, `.4dgs` files and imported montages; **0.2.3** checks every path with a real list and adds
it to the asset creator window.

[![Screenshot](docs/Images/Screenshot_1.webp)](docs/Images/Screenshot_1.webp)

⚠️ This is a research/production tool built for internal use at French Touch Factory / ITHACA,
shared here for anyone who might find it useful. It is not officially supported by Aras
Pranckevičius or Unity Technologies.

⚠️ Same platform requirements as the original project: **DX12 or Vulkan on Windows, DX11 will
not work.** Not tested on mobile or web.

## Usage

Clone or download this repository, open it as a Unity project (**Unity 6 / 6000.0.77f1**,
Universal Render Pipeline — "Universal 3D" template), and open the sample scene under
`Assets/Scenes/`.

### Installing in an existing project

Copy the `Packages/com.frenchtouchfactory.ithaca-4dgs/` folder into your own project's
`Packages/` directory.

### Installing via Package Manager (Git URL)

Alternatively, install directly from this repository without cloning it: in your project, open
`Window > Package Manager`, click the **+** button → **Install package from git URL...**, and
paste:

https://github.com/frenchtouchXR/ithaca-4dgs-unity.git?path=/Packages/com.frenchtouchfactory.ithaca-4dgs


This requires a Git client (2.14.0+) installed and available on your system `PATH`. Once
installed, a **Demo Scene** sample is available from the package's page in Package Manager
(**Samples** section) — click **Import** to add it to your project. As with the sample scene
in this repository, it references Gaussian Splat assets that must be generated separately;
see [Demo assets](#demo-assets) below.

### Graphics API

⚠️ **DX12 or Vulkan required on Windows — DX11 will not work.** GPU sorting relies on wave
intrinsics unavailable on DX11. Set this in `Project Settings > Player > Other Settings >
Graphics APIs for Windows` (remove Direct3D11, add Direct3D12 and/or Vulkan). Unity will
prompt to restart the editor after this change.

### Render Pipeline setup

Both the 3D and the 4D rendering paths are implemented as separate URP Renderer Features, and
**both must be added** to your active Renderer asset. Reach it either way:

- `Project Settings > Graphics` → Pipeline Asset → Renderer → **Renderer Features**, or
- in the **Project** window, search `t:UniversalRendererData` to find the Renderer asset
  directly and add the features in its Inspector.

Add both:

- `GaussianSplatURPFeature` — static 3D splats (unmodified from aras-p)
- `Gaussian4DURPFeature` — animated 4D splats

`GaussianSplatURPFeature` must be listed **before** `Gaussian4DURPFeature`, otherwise occlusion
between a 3D environment and a 4D actor will be incorrect.

### Demo assets

The sample scene included in this repository references Gaussian Splat assets that are too
large to store in Git. Download them here:
[Demo assets (Google Drive)](https://drive.google.com/file/d/1DrsaGNzCFkl63uh62_RSAf4FhUCFAp24/view?usp=sharing).
The archive includes `Coucou40Deg_HD.ply`, a higher-quality 4D take (replacing the previous
Coucou40deg example): create its asset like any other PLY (its temporal type is detected
automatically), then assign it to a `Gaussian4DSplatRenderer` with a `Gaussian4DPlayer`.

More 4D examples to download: the [ITHACA Featured 4DGS gallery](https://www.ithaca.eu/featured-4dgs/)
(download button on each video; `.ftgsz` files import directly, see below).

Extract the archive's PLY files into `Assets/GS_scenes/` at the root of the project (create
the folder if needed), then generate the corresponding GaussianSplat assets yourself using
`Tools > Gaussian Splats > Create GaussianSplatAsset` (see below) before opening the sample scene.

### Creating a Gaussian Splat asset

[![Asset Creator](docs/Images/Screenshot_2.webp)](docs/Images/Screenshot_2.webp)

Open `Tools > Gaussian Splats > Create GaussianSplatAsset` from the Unity menu. Point **Input PLY/SPZ/FTGSZ File**
to your Gaussian Splat file:

- A regular static PLY (from the original 3DGS paper, or any compatible tool) produces a
  standard 3D asset, usable with either `GaussianSplatRenderer` (3D, aras-p) or
  `Gaussian4DSplatRenderer` (4D) in static mode.
- A **temporal** PLY also generates a `*_tmp.bytes` temporal data file alongside the regular
  asset, enabling animated playback. Two kinds of temporal PLY are detected automatically:
  - 4D rotation models — extra per-splat attributes `t`, `scale_t`, `rot_r_0..3`;
  - velocity models — per-splat `time`, `log_duration`, `velocity_0..2`, with the `n_frames` /
    `min_duration` header comments (time normalized over the whole take). Files assembled by the
    ITHACA pipeline (several sequences in one file, or one file per sequence for streaming) carry
    `seg_start` / `seg_end`: each splat is then only shown within its own sequence, as in the
    ITHACA browser player.

  Colors of any SH degree are accepted (the lightweight ITHACA exports use degree 1).
- A **compressed 4D** file (**`.ftgsz`**, ITHACA format v2) holds either kind of temporal model
  in about a quarter of the PLY size (blocks of 256 splats in Morton order, values quantized within
  each block's bounds, rotations stored on 32 bits, temporal attributes on 16 bits, gzip streams).
  It is decoded once on import into an equivalent PLY, cached in `Library/Ftgsz/` (reused as long
  as the file does not change), then goes through the same import path: same type detection,
  same quality presets, same rendering. The ITHACA browser player reads the same files.

The creator window shows the detected **Type** (3DGS or 4D) under the file size. All quality
presets work with every type.

### Setting up a 4D actor

- Add a `Gaussian4DSplatRenderer` component to a GameObject. Its shader and compute shader
  references are **auto-populated** on add.
- Assign your **Asset** field.
- Add a `Gaussian4DPlayer` component — it auto-links the asset's temporal data, and exposes
  Play / Pause / Stop, looping, and a `Preview Time` scrubber usable directly in the editor.
  With a velocity-model asset, time is normalized over the whole take: `Duration` is set to 1 and
  `Num Frames` to the asset's frame count automatically; playback speed is still set by `Fps`.
- `sRGB Blending` (on by default, per object) on `Gaussian4DSplatRenderer` composites the splats in
  sRGB, matching the training renders and the ITHACA browser player; turn
  it off for the original aras-p linear compositing, which brightens semi-transparent edges in Linear
  color space projects.
- Set the GameObject's **`Scale.y` to `-1`** — Gaussian Splat scenes are authored in COLMAP's
  right-handed coordinate system; this axis flip is the correct way to bring them into Unity's
  left-handed space (a rotation cannot fix a coordinate-system mirroring).

A static 3D environment can be set up the same way as in the original aras-p project, using the
regular `GaussianSplatRenderer` component, and will correctly occlude / be occluded by 4D
actors in the same scene.

**Note:** leave `SH Only` unchecked on `Gaussian4DSplatRenderer` — it's a debug visualization
mode that isolates the spherical-harmonics contribution and forces a grayscale render.

### Importing an ITHACA montage (« Mes Montages » → Unity)

Requires URP 17 (Unity 6000.0); glTFast 6.19 is installed automatically with the package (GLB models).

1. In « Mes Montages » on [ithaca.eu](https://www.ithaca.eu), either share the montage (link or code), or click
   **Export to Unity** to download a `montage.ithaca-unity.zip` archive (Chrome / Edge write it straight to disk).
2. In Unity, menu **ITHACA ▸ Importer un montage…** (import a montage): paste the share link or code, or pick the
   archive. Every file (4D / 3D renders, skeletons, gaze rigs, GLB models, sounds) is copied into
   `Assets/ITHACA/Montages/<name>/`; the result no longer depends on any download link.
3. An editable scene opens: one GameObject per montage item, with
   - 4D / 3D renders lit by the scene lights (`Gaussian4DUnityLights`) and gazing at the camera (`Gaussian4DGaze`);
   - real Unity `Light`s (sun → Directional, point, spot, ambient → environment lighting);
   - GLB models with URP Lit materials, Cast / Receive Shadows set from the montage;
   - sounds, and a camera on the montage start view.
4. Scrub the time with **ITHACA ▸ Montage** (Edit mode: renders, fades, lights and effects follow), or press Play.
5. For spot / point light shadows, use **ITHACA ▸ Utiliser l'asset URP de l'export** (additional light shadows and
   soft shadows), or enable them in your own URP asset.
6. Builds: the imported files are copied into StreamingAssets at build time (Windows, Android / Quest). On Android,
   they are copied once from the APK to the device storage on the first launch (`MontageCopie`, 0.2.1): the montage
   waits for the copy, free space is checked first, `MontageCopie.Supprimer()` deletes the copy.

Archive format: [`docs/format_archive_unity.md`](Packages/com.frenchtouchfactory.ithaca-4dgs/docs/format_archive_unity.md).

### Color correction and HSV filter

`Gaussian4DColorFilters` is a separate script with two filters, computed exactly as in the ITHACA platform's web
viewer. **Color correction** (exposure, brightness, contrast, saturation, temperature, tint, gamma) changes the
color of every splat; the background is left untouched. The **HSV filter** removes the splats whose base color
falls within a hue, saturation and value range. A hue range with low > high wraps around red. The default range
removes black. A cube (any `Transform`, unit cube [-1, 1]) can limit the filter to its inside or its outside.
Put the script on a parent of the `Gaussian4DSplatRenderer` objects (or on the `Gaussian4DSequencePlayer`): it
applies to every model below it, and changes show up on the next frame. When an ITHACA render (`.4dgs` file or
share JSON) has a color correction saved by its owner, `Gaussian4DSequencePlayer` applies it automatically and
adds the script if needed. Uncheck `Use Render Settings` to keep your own settings instead.

## What's different from the original project

| Area | Change |
|---|---|
| Rendering | New `Gaussian4DSplatRenderer` / `Gaussian4DURPFeature` / `Splat4DUtilities.compute`, implementing per-splat temporal displacement and conditional covariance, alongside the unmodified 3D path |
| Playback | New `Gaussian4DPlayer` component: GPU upload of temporal data, Play/Pause/Stop/loop, editor preview scrubbing |
| Asset pipeline | `GaussianFileReader` and `GaussianSplatAssetCreator` read the extra temporal PLY attributes and emit a companion `*_tmp.bytes` file |
| Velocity models | Import of velocity-based temporal PLY (velocity, temporal opacity, sequence window), stored in their own temporal layout; rendered by the same `Gaussian4DSplatRenderer` / `Gaussian4DPlayer` |
| Compressed 4D | `.ftgsz` import (`FtgszFileReader`): decoded into an equivalent PLY, cached in `Library/Ftgsz/`, then imported as usual |
| HD 4DGS | `.trgz` sequences (ITHACA, since 21/11/2026), alone or inside a `.4dgs`: same decoding, then `TemporalFormat.Trigs` — each gaussian keeps its own motion, a rigid screw motion (rotation + translation) whose rate follows a quadratic Bézier curve over its life, evaluated in `Splat4DUtilities.compute` (`_TemporalMode` = 2): centre **and** orientation change over time |
| Streaming | `Gaussian4DSequencePlayer`: plays an ITHACA render while the application runs (share JSON or single-file `.4dgs`), sequence by sequence, with sound; renders made with a transition between sequences are crossfaded, the others cut as before; constant playback speed, the last picture stays on screen (time and sound waiting) when the next sequence is not ready yet, memory budget held at all times |
| Compositing | `sRGB Blending` option on `Gaussian4DSplatRenderer` (on by default, per object); the 3D `GaussianSplatRenderer` keeps the original compositing |
| Montages | Menu **ITHACA ▸ Importer un montage…** (share link / code or `.zip` archive), `MontageSegment` / `MontageTimeline`: editable URP scene, time slider in Edit and Play mode, edit-mode preview of the renders near the current time |
| Relighting | `Gaussian4DLighting` / `Gaussian4DUnityLights`: splats lit by the Unity lights of the scene (up to 8, 4 with shadows), same formula as the ITHACA web viewer |
| Shadows | `Gaussian4DOmbreUrp`: splats cast into the URP shadow maps (received by standard URP Lit materials) and receive URP shadows from meshes and other splats |
| Gaze | `Gaussian4DGaze`: the captured person turns head, neck and torso towards the camera, with the automatic rig of the ITHACA « Skeleton » task |
| Effects | Dissolve, teleport, evaporation, flames, halo, hologram, sparks, glitch, neon, projected hologram — on each gaussian, driven by the montage time |
| Namespacing | Everything lives under `GaussianSplatting4D.*` instead of `GaussianSplatting.*`, so both plugins can be installed side by side |

## License and External Code Used

The code in this repository is under MIT license, same as the original project. See
[`Packages/com.frenchtouchfactory.ithaca-4dgs/LICENSE.md`](Packages/com.frenchtouchfactory.ithaca-4dgs/LICENSE.md).

This is a fork of [aras-p/UnityGaussianSplatting](https://github.com/aras-p/UnityGaussianSplatting)
(MIT license, © Aras Pranckevičius and contributors), extended by French Touch Factory / ITHACA
with 4D Gaussian Splatting support.

As with the original project: keep in mind that the license of the original 3DGS paper
implementation states that the official *training* software is for educational / academic /
non-commercial purposes; commercial usage requires a separate license from INRIA. Even though
this Unity viewer/integration is MIT-licensed, how you obtained your Gaussian Splat PLY files
is a separate consideration.

---
French Touch Factory / ITHACA — [github.com/frenchtouchXR](https://github.com/frenchtouchXR)
