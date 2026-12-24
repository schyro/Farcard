# Benchmark

All numbers are GPU milliseconds per frame, including 0.2 ms for the empty scene. Each is the median of three runs of 1.2 seconds per case, taken in turns. A second launch of the player gave the same numbers for cards within 0.1 ms.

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
| 1,000 | 23.60 | 1.42 | 1.40 | 1.39 |
| 10,000 | 30.92 | 2.19 | 2.42 | 2.17 |
| 100,000 | 40.95 | 3.76 | 5.30 | 3.77 |

The gain depends on the model. The jacaranda has 3.9 million triangles and accounts for most of the mesh time above:

| 10,000 of one model | Mesh | Farcard |
| --- | ---: | ---: |
| Quiver tree | 2.32 | 1.32 |
| Boulder | 11.67 | 1.99 |
| Tower | 12.15 | 1.65 |
| Jacaranda | 86.77 | 2.22 |

With soft shadows up to 300 m, 10,000 mixed objects took 91 ms as meshes and 3.1 to 3.7 ms as impostors. The second number changed between launches of the player, not within one.

Other configurations with the same scene:

| Objects | Direct3D 11, mesh | Direct3D 11, Farcard | Deferred+, mesh | Deferred+, Farcard |
| --- | ---: | ---: | ---: | ---: |
| 1,000 | 23.62 | 1.08 | 23.87 | 1.50 |
| 10,000 | 30.87 | 1.65 | 31.12 | 2.31 |
| 100,000 | 40.84 | 2.69 | 41.13 | 3.93 |

## Do the strips help?

Only for large impostors. 4,000 mixed objects at one distance each:

| Height on screen | Flat card | Strips | Farcard |
| --- | ---: | ---: | ---: |
| 160 to 80 px | 7.33 | 6.37 | 6.41 |
| 80 to 40 px | 2.01 | 1.99 | 2.00 |
| 40 to 20 px | 1.02 | 1.13 | 1.00 |
| 20 to 10 px | 0.51 | 0.64 | 0.51 |
| 10 to 5 px | 0.33 | 0.44 | 0.33 |

The strips do cut overdraw. Pixels drawn per visible pixel, averaged over 48 directions at 160 pixels:

| Model | Flat card | Strips | Discarded pixels saved |
| --- | ---: | ---: | ---: |
| Quiver tree | 8.1 | 4.1 | 55% |
| Boulder | 2.7 | 1.8 | 51% |
| Tower | 1.7 | 1.5 | 27% |
| Jacaranda | 5.9 | 3.5 | 50% |

But strips cost vertices. Above about 80 pixels the frame gets 13% cheaper, below 40 pixels the vertices cost more than the pixels they save. So the card mesh has two Mesh LODs, the strips and the whole card, and Unity picks one by size on screen. Both draw the same picture.

## Drawing 100,000 objects

A prototype that culled in a compute shader and drew the strips with `RenderMeshIndirect` took 4.04 ms, against 3.77 ms for ordinary renderers with the GPU Resident Drawer. It was faster at 1,000 and 10,000 objects, by 0.3 and 0.4 ms, and at 100,000 objects it needed 0.6 ms instead of 1.3 ms on the main thread. The GPU was the bottleneck in every case, so that did not justify a second drawing path, and the package has none.

Without the GPU Resident Drawer, the main thread needed 3.8 ms instead of 0.8 ms for 10,000 impostors with shadows.
