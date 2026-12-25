# How Farcard works

An impostor replaces a distant mesh with a card that shows pictures of it. Farcard takes the pictures from 144 directions by default, blends the three closest to the viewer, and cuts the card into eight strips that follow the silhouette.

## Baking

1. `ImpostorBaker` collects the visible mesh renderers of the most detailed level, including the most detailed Mesh LOD, and measures the bounding cylinder around their vertices.
2. Every view is drawn with an orthographic camera through the `UniversalGBuffer` pass of the object's own materials. Any material with that pass bakes without extra code.
3. A compute shader averages the supersampled result into two atlases.
4. Mips are built on the CPU. They keep the coverage of the cutout and never mix neighbouring views. Empty texels take the color of the nearest coarser level, so filtering does not pull in background.
5. `StripBuilder` fits the strips.

| Texture | Content |
| --- | --- |
| Albedo atlas (BC7, sRGB) | rgb: base color, a: coverage |
| Surface atlas (BC7, linear) | rg: normal relative to the view, b: depth, a: smoothness |
| Strip texture (RGBA16, one texel per view) | first and last column of eight strips, 4 bits each |

Detail that is too small for a texel, such as leaves, averages to a short normal. Its length darkens the base color, because leaves that face away from the light are part of what the texel stands for.

## Views

Directions are laid out on an octahedral grid: half a sphere by default, a full sphere when **Views From Below** is on. A viewer falls into one triangle of the grid, and the three views at its corners are blended.

## Strips

Every strip stores its first and last covered column out of 16, so a view takes eight bytes. The vertex shader reads the strips of the three blended views and draws their union. There is no per-object CPU work.

Since only unions are ever drawn, the strips of one view do not have to cover the object by themselves. For every triangle, the baker measures what has to be covered for all viewers in it, then assigns the edges to the three views so that other triangles grow as little as possible.

The strips hold for viewers at least five bounding radii away and, for half a sphere, not more than about 14 degrees below the horizon. Closer or lower viewers get the uncut card, so nothing is ever cut off.

Strips save pixels and cost vertices, which pays off only for large cards. The card mesh therefore has two Mesh LODs: the eight strips, and the whole card as two triangles. Unity switches when the diagonal of the bounds falls below about 120 pixels at the default Mesh LOD threshold. Both draw the same picture. [Performance](Performance.md) has the measurements.

## Drawing

- The card stands in front of the object and faces the viewer, or the light in the shadow pass.
- For every pixel, the shader slides along the view ray until it meets the depth stored in a view. This keeps the three views aligned while they blend.
- The pixel writes the depth of the surface it found, so impostors intersect the ground and each other correctly. The depth is declared as never nearer than the card (`SV_DepthLessEqual`), which keeps the early depth test working.
- The vertex shader reads the ambient probe of the object and passes on the light from five directions. Reading the whole probe for every pixel was much slower in scenes with many objects.
- A view counts less where its search missed the surface or ended in an empty texel, or where another view found something nearer.

## Material

| Property | Meaning |
| --- | --- |
| Coverage Cutoff | Coverage below which a pixel is discarded |
| Metallic | Average of the object |
| Shadow Bias | Distance that shadow casters move away from the light, in texels of a view. Solid objects need more than foliage. Set by the bake |
| Show Strips | Tints the strips and draws discarded pixels in red |

Baking an object again updates the same asset and resets its material.
