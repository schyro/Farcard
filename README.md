# Farcard

Octahedral impostors for Unity 6 and URP. Right-click a prefab, bake, and it gets a last LOD that costs 2 to 16 triangles, from any direction and under any light.

![The same landscape three times: as you see it, with all impostors in blue, and with the cards that are drawn](Documentation~/images/field.webp)

**An impostor is a flat card that shows a picture of the real object.** Far away it looks almost the same, for a tiny part of the cost. In the landscape above only the nearest objects are meshes. Everything blue is an impostor.

![Four objects turning, as mesh, as impostor and as strips](Documentation~/images/orbit.webp)

These are the original meshes and their impostors at the size at which one replaces the other, about 160 pixels at 1080p. Closer than that, you see the mesh.

## How it works

![Your object, 144 baked views, one card cut into strips, the impostor](Documentation~/images/how.png)

1. The bake takes pictures of the object from 144 directions: color, normals, smoothness and depth.
2. In the game, the card blends the three pictures closest to the direction you look from. The baked depth keeps them aligned.
3. The card is cut into eight strips that follow the silhouette, so fewer empty pixels are drawn. Red marks the pixels that are still discarded.

[Technique](Documentation~/Technique.md) has the details. The strip idea is inspired by a post about distant objects in a recent open-world game. This is an independent implementation, and I do not know how that game does it.

## Features

![The sun moving around meshes and impostors](Documentation~/images/sun.webp)

- Works with any material that has a `UniversalGBuffer` pass, such as URP Lit, Simple Lit and lit Shader Graphs. Objects can have several meshes and materials.
- Lit in real time: normals, smoothness, depth, cast and received shadows, correct intersections.
- Forward+, Deferred and Deferred+, SSAO, LOD crossfade, SRP Batcher and GPU Resident Drawer.
- No scripts at runtime and no CPU work per object. It is a mesh, a material and three textures in one asset file.

## Install

Requires Unity 6000.3 or newer and URP 17.3.

In **Window > Package Management > Package Manager**, choose **+ > Install package from git URL** and enter:

```
https://github.com/schyro/Farcard.git
```

## Use

1. Right-click a prefab in the Project window, or an object in the Hierarchy, and choose **Farcard > Bake Impostor**.
2. That is all. The impostor becomes the last level of the object's LODGroup, and a LODGroup is added if there is none.

Baking again updates the same asset in `Assets/Farcard`. A default bake takes 4 to 12 seconds for the objects in the pictures.

**Window > Farcard > Impostor Baker** has the few settings there are, and a preview that shows the strips:

| Setting | Default | |
| --- | --- | --- |
| Views | 12 x 12 | More views make turning around the object smoother |
| View Size | 160 px | Match it to the screen height at which the impostor takes over |
| Views From Below | Off | Bake a full sphere, for objects seen from underneath |
| Transition Height | 0.15 | Screen height at which the impostor replaces the mesh |

The LOD Bias in the quality settings also applies: with a bias of 2, the impostor takes over at half the transition height.

An impostor takes 9.4 MB of GPU memory with the default settings.

From code, in the editor:

```csharp
using Farcard.Editor;

ImpostorSetup.Create(prefab, BakeSettings.Default);
```

For many instances, turn on the GPU Resident Drawer in the URP asset. Unity supports it with the Forward+ and Deferred+ rendering paths, not with the classic Deferred path.

## Performance

GPU time per frame on an RTX 4050 Laptop at 1080p, Forward+, Direct3D 12, for four scanned models mixed together, all at least as far away as the distance where the impostor takes over:

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Documentation~/images/chart_dark.png">
  <img src="Documentation~/images/chart_light.png" width="820" alt="GPU time per frame, mesh against Farcard: 1,000 objects 23.6 and 1.2 ms, 10,000 objects 30.9 and 1.8 ms, 100,000 objects 41.0 and 2.9 ms">
</picture>

Expect less with lighter models. One tree with 3.9 million triangles causes most of the mesh time. The smallest gain was 2.3 ms to 1.1 ms, for 10,000 slim trees.

The strips draw 27 to 55% fewer discarded pixels than a flat card. That makes the frame up to 13% cheaper for impostors taller than about 80 pixels and costs more than it saves below 40, so small impostors switch to a flat card on their own.

## Limits

- Made for a distance. Up close, an impostor is a blurry picture. The default transition is where one baked texel covers about one pixel at 1080p.
- Foliage looks softer than the mesh, and up to 20% brighter where it does not receive shadows.
- Silhouettes and intersections can be off by a few pixels, mostly on flat surfaces seen at a grazing angle.
- Metallic is one average for the whole object. Emission is not baked. SpeedTree materials have not been tested.
- No wind or other animation.
- Half-sphere bakes are not meant to be seen from more than about 14 degrees below the horizon.
- Baking happens in the editor only. Terrain trees and skinned meshes are not supported.
- Tested on Windows with Direct3D 12 and Direct3D 11. Not tested on other platforms, mobile or VR.

## More

- [Technique](Documentation~/Technique.md)
- [Benchmark method and all results](Documentation~/Performance.md)
- [Changelog](CHANGELOG.md)

## License

[MIT](LICENSE.md). The pictures show CC0 models from [Poly Haven](https://polyhaven.com), which are not part of the package.
