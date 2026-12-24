# Farcard

Octahedral impostors for Unity 6 and URP. Right-click a prefab, bake, and it gets a last LOD that costs 2 to 16 triangles, from any direction and under any light.

![A landscape in which the distant objects are impostors](Documentation~/images/field.jpg)

The card is cut into eight strips that follow the silhouette, so fewer empty pixels are drawn. The strip idea is inspired by a post about distant objects in a recent open-world game. This is an independent implementation, and I do not know how that game does it.

![Strips of four impostors, discarded pixels in red](Documentation~/images/strips.jpg)

- Works with any material that has a `UniversalGBuffer` pass, such as URP Lit, Simple Lit and lit Shader Graphs. Objects can have several meshes and materials.
- Lit in real time: normals, smoothness, depth, cast and received shadows, correct intersections.
- Forward+, Deferred and Deferred+, SSAO, LOD crossfade, SRP Batcher and GPU Resident Drawer.
- No scripts at runtime and no CPU work per object. It is a mesh, a material and three textures in one asset file.

## Install

Requires Unity 6000.3 or newer and URP 17.3.

In **Window > Package Management > Package Manager**, choose **+ > Install package from git URL** and enter:

```
https://github.com/schyro/unity-octahedral-impostors.git
```

## Use

1. Right-click a prefab in the Project window, or an object in the Hierarchy, and choose **Farcard > Bake Impostor**.
2. That is all. The impostor becomes the last level of the object's LODGroup, and a LODGroup is added if there is none.

Baking again updates the same asset in `Assets/Farcard`. A default bake takes 4 to 12 seconds for the objects below.

**Window > Farcard > Impostor Baker** has the few settings there are, and a preview that shows the strips:

| Setting | Default | |
| --- | --- | --- |
| Views | 12 x 12 | More views make turning around the object smoother |
| View Size | 160 px | Match it to the screen height at which the impostor takes over |
| Views From Below | Off | Bake a full sphere, for objects seen from underneath |
| Transition Height | 0.15 | Screen height at which the impostor replaces the mesh |

An impostor takes 9.4 MB of GPU memory with the default settings.

From code, in the editor:

```csharp
using Farcard.Editor;

ImpostorSetup.Create(prefab, BakeSettings.Default);
```

For many instances, turn on the GPU Resident Drawer in the URP asset. Unity supports it with the Forward+ and Deferred+ rendering paths, not with the classic Deferred path.

## Performance

GPU time per frame on an RTX 4050 Laptop at 1080p, Forward+, Direct3D 12, for four scanned models mixed together, all at least as far away as the distance where the impostor takes over:

| Objects | Mesh with Unity Mesh LODs | Farcard |
| --- | ---: | ---: |
| 1,000 | 23.6 ms | 1.4 ms |
| 10,000 | 30.9 ms | 2.2 ms |
| 100,000 | 41.0 ms | 3.8 ms |

Expect less with lighter models. One tree with 3.9 million triangles causes most of the mesh time. The smallest gain was 2.3 ms to 1.3 ms, for 10,000 slim trees.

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

- [How it works](Documentation~/Technique.md)
- [Benchmark method and all results](Documentation~/Performance.md)
- [Changelog](CHANGELOG.md)

## License

[MIT](LICENSE). The pictures show CC0 models from [Poly Haven](https://polyhaven.com), which are not part of the package.
