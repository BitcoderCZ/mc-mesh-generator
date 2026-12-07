# BitcoderCZ.Minecraft.MeshGenerator

Generates 3D mesh data from Minecraft Java Edition worlds and individual blocks/models using extracted Minecraft resource packs.

> **Note:** This library is primarily intended for small builds such as **Minecraft Earth buildplates** and is **not suitable for larger worlds**.

## Features

- Load one or more extracted Minecraft resource packs (vanilla + custom overrides) via `ResourcePackManager`.
- Generate world meshes from a world directory or `.zip` archive via `WorldMeshGenerator`.
- Generate meshes for individual blocks, block states, or block models via `BlockMeshGenerator`.
- Outputs `MeshData` containing vertices, indices, bounds, and primitives grouped by texture.
- Native AOT compatible.

## Usage

### World Mesh

```csharp
using BitcoderCZ.Maths.Vectors;
using BitcoderCZ.Minecraft.MeshGenerator;

// Directory containing extracted resource packs (must include the vanilla pack).
// Packs are loaded in numeric order; later packs override earlier ones (e.g. "1. vanilla", "2. custom").
var resourcePacks = await ResourcePackManager.LoadAllAsync(new DirectoryInfo("resource-packs"));

var generator = new WorldMeshGenerator(resourcePacks);
MeshData mesh = await generator.GenerateFromZipFileAsync("world.zip", int3.Zero);
// Or from an extracted world directory:
// MeshData mesh = await generator.GenerateFromDirectoryAsync("world-dir", int3.Zero);
```

### Single Block Mesh

```csharp
using BitcoderCZ.Minecraft.MeshGenerator;

var blockGenerator = new BlockMeshGenerator(resourcePacks);
MeshData mesh = await blockGenerator.GenerateAsync("minecraft:grass_block");
```

## Exporting to glTF / GLB

To export `MeshData` to glTF/GLB with textures and block tinting, see the companion package [`BitcoderCZ.Minecraft.MeshGenerator.Gltf`](https://www.nuget.org/packages/BitcoderCZ.Minecraft.MeshGenerator.Gltf).

## License

MIT — see the [repository](https://github.com/BitcoderCZ/mc-mesh-generator) for details.
