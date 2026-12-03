# Terrain Stacker (Unity)

The Terrain Stack editor tool behind the Terrain Stacker demo on my portfolio, as a standalone Unity project.
It's non-destructive: height stamps, noise, ground paint, paths and tree scatters are stacked as layers and the terrain is rebuilt from them on every change.
Unity **6000.0.85f2**, Built-in Render Pipeline.

## Try it

1. Open the project in Unity 6000.0.85f2.
2. Open `Assets/Scenes/TerrainStack.unity`: a 1 km terrain with three mountain stamps, FBM noise, four ground layers, a trail and a forest.
3. Open the Terrain Stack window (**Tools > Terrain Stack**), then move, resize, reorder or add stamps and watch the terrain rebuild.
4. **Noise Lab** (`Assets/NoiseLab`) is a companion window for designing noise stamps.
