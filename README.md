# Terrain Stacker (Unity)

The Terrain Stack editor tool behind the Terrain Stacker demo on my portfolio, as a standalone Unity project.
It's non-destructive: height stamps, noise, ground paint, paths and tree scatters are stacked as layers and the terrain is rebuilt from them on every change.
Unity **6000.0.85f2**, Built-in Render Pipeline.

## Try it

1. Open the project in Unity 6000.0.85f2.
2. Open `Assets/Scenes/TerrainStack.unity`: a 1 km terrain with three mountain stamps, FBM noise, four ground layers, a trail and a forest.
3. Open the Terrain Stack window (**Tools > Terrain Stack**), then move, resize, reorder or add stamps and watch the terrain rebuild.
4. **Noise Lab** (`Assets/NoiseLab`) is a companion window for designing noise stamps.

## What's here

- `Assets/TerrainStack/`, `Assets/NoiseLab/` and `Assets/Shared/Shaders/LODCrossfade.shader`: the tool, copied unchanged from my working project.
- `Assets/SpookyFalls/Water/WaterLakeMobile.shader`: the water shader the tool loads by path. The ripple normal map next to it was generated for this repo.
- Sample content, made for this repo:
  - `Assets/TerrainStack/Stamps/`: five heightmaps from 3DTexel's Nordic Mountains (CC0 1.0, by Lucas Anton Gomez, https://3dtexel.com/asset-license/), resized to 512 px 16-bit PNG.
  - `Assets/Sample/Textures` and `TerrainLayers`: four Poly Haven textures (CC0 1.0): aerial_grass_rock, rock_face, coast_sand_01, brown_mud_02.
  - `Assets/TerrainStack/Scatter/` and `Assets/Sample/Trees/`: two simple trees made in code; `Assets/TerrainStack/Billboards/` is the tool's own bake of them.

## Not included

My working project also uses Unity's Terrain Sample Asset Pack heightmaps and Quixel Megascans trees and textures. Their licences don't allow redistribution, so they aren't here. The tool still looks in `Assets/TerrainSampleAssets/Textures/Heightmaps` and `Assets/SpookyFalls/Prefabs`, so you can drop your own heightmaps and tree prefabs into those folders (or `Assets/TerrainStack/Stamps` and `Assets/TerrainStack/Scatter`).
