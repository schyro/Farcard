# Benchmark

All numbers are GPU milliseconds per frame, including 0.2 ms for the empty scene. Each is the median of two or three runs of 1.2 seconds per case, taken in turns. Runs within one launch of the player agree within 0.1 ms, but launches differ, see [below](#differences-between-launches).

## Setup

- RTX 4050 Laptop, Core i5-13500H, Windows 11, Direct3D 12
- Unity 6000.3.29f1, URP 17.3, Forward+, GPU Resident Drawer, release player at 1920 x 1080 with V-Sync off
- One directional light without shadows, no ambient occlusion, no post-processing
- Four CC0 models from Poly Haven, scaled to a height of 6 m: quiver tree (150,124 triangles), boulder (59,066), tower (4,772) and jacaranda (3,863,832)
- Objects fill the view at one per 25 square metres. The nearest stands where the impostor takes over, at 15% of the screen height, so no case has close-up meshes

**Mesh** is the original model with the Mesh LODs that Unity generates on import, at default settings. Hand-made LODs could be faster, and the scanned models are heavier than typical game assets. **Flat card** is the impostor without strips. **Farcard** is what the package does: strips for large impostors, one flat card for small ones.

## Mesh against impostor

| Objects, four models mixed | Mesh | Flat card | Strips | Farcard |
| --- | ---: | ---: | ---: | ---: |
| 1,000 | 23.64 | 1.17 | 1.18 | 1.16 |
| 10,000 | 30.93 | 1.78 | 2.02 | 1.77 |
| 100,000 | 41.01 | 2.86 | 4.56 | 2.87 |

The gain depends on the model. The jacaranda has 3.9 million triangles and accounts for most of the mesh time above:

| 10,000 of one model | Mesh | Farcard |
| --- | ---: | ---: |
| Quiver tree | 2.32 | 1.09 |
| Boulder | 11.69 | 1.87 |
| Tower | 12.16 | 1.58 |
| Jacaranda | 86.85 | 2.12 |

With soft shadows up to 300 m, 10,000 mixed objects took 91 ms as meshes and 2.8 to 3.1 ms as impostors.

Other configurations with the same scene:

| Objects | Direct3D 11, mesh | Direct3D 11, Farcard | Deferred+, mesh | Deferred+, Farcard |
| --- | ---: | ---: | ---: | ---: |
| 1,000 | 23.62 | 1.01 | 23.87 | 1.20 |
| 10,000 | 30.87 | 1.54 | 31.12 | 1.67 |
| 100,000 | 40.84 | 2.46 | 41.13 | 2.82 |

## Differences between launches

The same player with the same scene is faster in some launches than in others, at the same GPU clock and power. In seven launches, 1,000 impostors took 1.02 to 1.15 ms, 10,000 took 1.55 to 1.74 ms and 100,000 took 2.49 to 2.84 ms. The tables above come from one of the slower launches.

Within a launch, changing the resolution or creating the objects again switches between the two speeds. The shader reads the transform of every object from the buffer of the GPU Resident Drawer, and reading less from it for every pixel made the difference much smaller: before that, 100,000 impostors took 2.6 ms in some launches and 3.7 ms in others. That points to the order of the objects in the buffer, but the exact cause is not proven.

## Do the strips help?

Only for large impostors. 4,000 mixed objects at one distance each:

| Height on screen | Flat card | Strips | Farcard |
| --- | ---: | ---: | ---: |
| 160 to 80 px | 7.07 | 6.14 | 6.18 |
| 80 to 40 px | 1.94 | 1.92 | 1.91 |
| 40 to 20 px | 0.86 | 0.97 | 0.86 |
| 20 to 10 px | 0.45 | 0.56 | 0.45 |
| 10 to 5 px | 0.31 | 0.41 | 0.31 |

The strips do cut overdraw. Pixels drawn per visible pixel, averaged over 48 directions at 160 pixels:

| Model | Flat card | Strips | Discarded pixels saved |
| --- | ---: | ---: | ---: |
| Quiver tree | 8.1 | 4.1 | 55% |
| Boulder | 2.7 | 1.8 | 51% |
| Tower | 1.7 | 1.5 | 27% |
| Jacaranda | 5.9 | 3.5 | 50% |

But strips cost vertices. Above about 80 pixels the frame gets 13% cheaper, below 40 pixels the vertices cost more than the pixels they save. So the card mesh has two Mesh LODs, the strips and the whole card, and Unity picks one by size on screen. Both draw the same picture.

## Drawing 100,000 objects

A prototype that culled in a compute shader and drew the strips with `RenderMeshIndirect` took 4.04 ms, against 3.77 ms for ordinary renderers with the GPU Resident Drawer at that time. It was faster at 1,000 and 10,000 objects, by 0.3 and 0.4 ms, and at 100,000 objects it needed 0.6 ms instead of 1.3 ms on the main thread. The GPU was the bottleneck in every case, so that did not justify a second drawing path, and the package has none.

Without the GPU Resident Drawer, the main thread needed 3.8 ms instead of 0.8 ms for 10,000 impostors with shadows.
