using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace BitcoderCZ.Minecraft.MeshGenerator.Gltf;

/// <summary>
/// Convert <see cref="MeshData"/> to gltf.
/// </summary>
public sealed class GltfConverter : IDisposable
{
    private static readonly FrozenDictionary<string, string> TextureToColormap = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        { "minecraft:block/grass_block_top", "minecraft:colormap/grass.png" },
        { "minecraft:block/grass_block_side_overlay", "minecraft:colormap/grass.png" },
        { "minecraft:block/fern", "minecraft:colormap/grass.png" },
        { "minecraft:block/large_fern_bottom", "minecraft:colormap/grass.png" },
        { "minecraft:block/large_fern_top", "minecraft:colormap/grass.png" },
        { "minecraft:block/tall_grass_bottom", "minecraft:colormap/grass.png" },
        { "minecraft:block/tall_grass_top", "minecraft:colormap/grass.png" },
        { "minecraft:block/short_grass", "minecraft:colormap/grass.png" },
        { "minecraft:block/oak_leaves", "minecraft:colormap/foliage.png" },
        { "minecraft:block/jungle_leaves", "minecraft:colormap/foliage.png" },
        { "minecraft:block/acacia_leaves", "minecraft:colormap/foliage.png" },
        { "minecraft:block/dark_oak_leaves", "minecraft:colormap/foliage.png" },
        { "minecraft:block/mangrove_leaves", "minecraft:colormap/foliage.png" },
        { "minecraft:block/vine", "minecraft:colormap/foliage.png" }
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, Vector4> HardcodedBlockColors = new Dictionary<string, Vector4>(StringComparer.Ordinal)
    {
        { "minecraft:block/spruce_leaves", HexToVector4(0x619961) },
        { "minecraft:block/birch_leaves", HexToVector4(0x80A755) },
        { "minecraft:block/lily_pad", HexToVector4(0x208030) },
        { "minecraft:block/pumpkin_stem", HexToVector4(0xEFC00F) },
        { "minecraft:block/attached_pumpkin_stem", HexToVector4(0xEFC00F) },
        { "minecraft:block/melon_stem", HexToVector4(0xFFFF00) },
        { "minecraft:block/attached_melon_stem", HexToVector4(0xFFFF00) },
    }.ToFrozenDictionary();

    private static readonly Lazy<byte[]> MissingTexturePng = new(CreateMissingTexturePng);

    private readonly ResourcePackManager _resourcePackManager;
    private readonly ConcurrentDictionary<string, Image<Rgba32>?> _textureImageCache = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="GltfConverter"/> class.
    /// </summary>
    /// <param name="resourcePackManager">The <see cref="ResourcePackManager"/> used to get textures.</param>
    public GltfConverter(ResourcePackManager resourcePackManager)
    {
        ArgumentNullException.ThrowIfNull(resourcePackManager);

        _resourcePackManager = resourcePackManager;
    }

    /// <summary>
    /// Converts the <see cref="MeshData"/> to gltf.
    /// </summary>
    /// <param name="mesh">The <see cref="MeshData"/> to convert.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    public async Task<SharpGLTF.Schema2.ModelRoot> ConvertAsync(MeshData mesh)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var meshBuilder = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>("ExportedMesh");

        var biome = new Biome("forest", 0.7f, 0.8f);

        foreach (var kvp in mesh.Primitives)
        {
            var (textureId, inlineColor) = ParseTextureKey(kvp.Key);
            var primitiveData = kvp.Value;

            byte[] textureBytes;
            if (mesh.EmbeddedTextures.TryGetValue(textureId, out var embeddedBytes))
            {
                textureBytes = embeddedBytes;
            }
            else
            {
                var queryIdx = textureId.IndexOf('?');
                var baseTextureId = queryIdx >= 0 ? textureId[..queryIdx] : textureId;
                if (baseTextureId is "fountain:entity/persona_mob" && !_resourcePackManager.HasTexture(baseTextureId))
                {
                    baseTextureId = "minecraft:entity/player/wide/steve";
                }

                textureBytes = await _resourcePackManager.TryGetTextureDataAsync(baseTextureId) ?? MissingTexturePng.Value;
            }

            var colorMultiplier = inlineColor ?? await TryGetColorMultiplierAsync(textureId, biome);

            var material = new MaterialBuilder(textureId)
                .WithBaseColor(new SharpGLTF.Memory.MemoryImage(textureBytes), colorMultiplier)
                .WithDoubleSide(IsEntityTexture(textureId))
                .WithAlpha(IsTextureSemiTransparent(textureId) ? AlphaMode.BLEND : AlphaMode.MASK)
                .WithMetallicRoughness(0, 1);

            var textureBuilder = material.GetChannel(KnownChannel.BaseColor).Texture;
            textureBuilder.MinFilter = SharpGLTF.Schema2.TextureMipMapFilter.NEAREST;
            textureBuilder.MagFilter = SharpGLTF.Schema2.TextureInterpolationFilter.NEAREST;

            var gltfPrimitive = meshBuilder.UsePrimitive(material);

            var verts = primitiveData.Vertices;
            var indices = primitiveData.Indices;

            for (var i = 0; i < indices.Count; i += 3)
            {
                var v1 = CreateVertexBuilder(verts[indices[i]]);
                var v2 = CreateVertexBuilder(verts[indices[i + 1]]);
                var v3 = CreateVertexBuilder(verts[indices[i + 2]]);

                gltfPrimitive.AddTriangle(v1, v2, v3);
            }
        }

        var sceneBuilder = new SceneBuilder();
        sceneBuilder.AddRigidMesh(meshBuilder, Matrix4x4.Identity);

        return sceneBuilder.ToGltf2();
    }

    /// <summary>
    /// Writes the <see cref="MeshData"/> directly as a glTF 2.0 binary (.glb) to <paramref name="output"/>.
    /// </summary>
    /// <param name="mesh">The <see cref="MeshData"/> to write.</param>
    /// <param name="output">The destination stream.</param>
    /// <param name="cancellationToken">An optional cancellation token.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    public async Task WriteGlbAsync(MeshData mesh, Stream output, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(output);

        var biome = new Biome("forest", 0.7f, 0.8f);
        var primitiveCount = mesh.Primitives.Count;

        var primitiveInfos = new GlbPrimitiveInfo[primitiveCount];
        var imageBytesList = new List<byte[]>(primitiveCount);
        var imageIndexByBytes = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);

        var validPrimitiveCount = 0;
        var binaryOffset = 0;

        foreach (var entry in mesh.Primitives)
        {
            var primitiveData = entry.Value;
            var vertexCount = primitiveData.Vertices.Count;
            var indexCount = primitiveData.Indices.Count;
            if (vertexCount is 0 || indexCount is 0)
            {
                continue;
            }

            var (textureId, inlineColor) = ParseTextureKey(entry.Key);

            byte[] textureBytes;
            if (mesh.EmbeddedTextures.TryGetValue(textureId, out var embeddedBytes))
            {
                textureBytes = embeddedBytes;
            }
            else
            {
                var queryIndex = textureId.IndexOf('?');
                var baseTextureId = queryIndex >= 0 ? textureId[..queryIndex] : textureId;
                if (baseTextureId is "fountain:entity/persona_mob" && !_resourcePackManager.HasTexture(baseTextureId))
                {
                    baseTextureId = "minecraft:entity/player/wide/steve";
                }

                textureBytes = await _resourcePackManager.TryGetTextureDataAsync(baseTextureId, cancellationToken) ?? MissingTexturePng.Value;
            }

            if (!imageIndexByBytes.TryGetValue(textureBytes, out var imageIndex))
            {
                imageIndex = imageBytesList.Count;
                imageIndexByBytes[textureBytes] = imageIndex;
                imageBytesList.Add(textureBytes);
            }

            var colorMultiplier = inlineColor ?? await TryGetColorMultiplierAsync(textureId, biome);

            ComputeVertexBounds(primitiveData, out var minPosition, out var maxPosition);

            var vertexByteOffset = binaryOffset;
            var vertexByteLength = vertexCount * 32;
            binaryOffset += vertexByteLength;

            var useUShortIndices = vertexCount <= ushort.MaxValue;
            var indexByteOffset = binaryOffset;
            var indexByteLength = indexCount * (useUShortIndices ? 2 : 4);
            binaryOffset += Align4(indexByteLength);

            primitiveInfos[validPrimitiveCount++] = new GlbPrimitiveInfo(
                TextureId: textureId,
                Primitive: primitiveData,
                ImageIndex: imageIndex,
                ColorMultiplier: colorMultiplier,
                DoubleSided: IsEntityTexture(textureId),
                SemiTransparent: IsTextureSemiTransparent(textureId),
                MinPosition: minPosition,
                MaxPosition: maxPosition,
                VertexCount: vertexCount,
                IndexCount: indexCount,
                UseUShortIndices: useUShortIndices,
                VertexByteOffset: vertexByteOffset,
                VertexByteLength: vertexByteLength,
                IndexByteOffset: indexByteOffset,
                IndexByteLength: indexByteLength);
        }

        WriteGlbBody(primitiveInfos.AsSpan(0, validPrimitiveCount), imageBytesList, binaryOffset, output);
    }

    private static void ComputeVertexBounds(MeshPrimitive primitive, out Vector3 minPosition, out Vector3 maxPosition)
    {
        var vertices = primitive.VerticesSpan;
        minPosition = new Vector3(float.MaxValue);
        maxPosition = new Vector3(float.MinValue);
        for (var i = 0; i < vertices.Length; i++)
        {
            var position = vertices[i].Position;
            minPosition = Vector3.Min(minPosition, position);
            maxPosition = Vector3.Max(maxPosition, position);
        }
    }

    private static void WriteGlbBody(ReadOnlySpan<GlbPrimitiveInfo> primitiveInfos, List<byte[]> imageBytesList, int binaryOffset, Stream output)
    {
        var validPrimitiveCount = primitiveInfos.Length;

        var imageByteOffsets = new int[imageBytesList.Count];
        for (var i = 0; i < imageBytesList.Count; i++)
        {
            imageByteOffsets[i] = binaryOffset;
            binaryOffset += Align4(imageBytesList[i].Length);
        }

        var totalBinaryLength = binaryOffset;

        var jsonBuffer = new ArrayBufferWriter<byte>(4096 + validPrimitiveCount * 512);
        using (var writer = new Utf8JsonWriter(jsonBuffer))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("asset"u8);
            writer.WriteString("version"u8, "2.0"u8);
            writer.WriteString("generator"u8, "BitcoderCZ.Minecraft.MeshGenerator"u8);
            writer.WriteEndObject();

            writer.WriteNumber("scene"u8, 0);

            writer.WriteStartArray("scenes"u8);
            writer.WriteStartObject();
            writer.WriteStartArray("nodes"u8);
            writer.WriteNumberValue(0);
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WriteStartArray("nodes"u8);
            writer.WriteStartObject();
            writer.WriteNumber("mesh"u8, 0);
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WriteStartArray("buffers"u8);
            writer.WriteStartObject();
            writer.WriteNumber("byteLength"u8, totalBinaryLength);
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WriteStartArray("bufferViews"u8);
            for (var i = 0; i < validPrimitiveCount; i++)
            {
                ref readonly var info = ref primitiveInfos[i];
                writer.WriteStartObject();
                writer.WriteNumber("buffer"u8, 0);
                writer.WriteNumber("byteOffset"u8, info.VertexByteOffset);
                writer.WriteNumber("byteLength"u8, info.VertexByteLength);
                writer.WriteNumber("byteStride"u8, 32);
                writer.WriteNumber("target"u8, 34962);
                writer.WriteEndObject();

                writer.WriteStartObject();
                writer.WriteNumber("buffer"u8, 0);
                writer.WriteNumber("byteOffset"u8, info.IndexByteOffset);
                writer.WriteNumber("byteLength"u8, info.IndexByteLength);
                writer.WriteNumber("target"u8, 34963);
                writer.WriteEndObject();
            }

            var imageBufferViewStart = validPrimitiveCount * 2;
            for (var i = 0; i < imageBytesList.Count; i++)
            {
                writer.WriteStartObject();
                writer.WriteNumber("buffer"u8, 0);
                writer.WriteNumber("byteOffset"u8, imageByteOffsets[i]);
                writer.WriteNumber("byteLength"u8, imageBytesList[i].Length);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("accessors"u8);
            for (var i = 0; i < validPrimitiveCount; i++)
            {
                ref readonly var info = ref primitiveInfos[i];
                var vertexBufferViewIndex = i * 2;
                var indexBufferViewIndex = vertexBufferViewIndex + 1;

                writer.WriteStartObject();
                writer.WriteNumber("bufferView"u8, vertexBufferViewIndex);
                writer.WriteNumber("byteOffset"u8, 0);
                writer.WriteNumber("componentType"u8, 5126);
                writer.WriteNumber("count"u8, info.VertexCount);
                writer.WriteString("type"u8, "VEC3"u8);
                writer.WriteStartArray("min"u8);
                writer.WriteNumberValue(info.MinPosition.X);
                writer.WriteNumberValue(info.MinPosition.Y);
                writer.WriteNumberValue(info.MinPosition.Z);
                writer.WriteEndArray();
                writer.WriteStartArray("max"u8);
                writer.WriteNumberValue(info.MaxPosition.X);
                writer.WriteNumberValue(info.MaxPosition.Y);
                writer.WriteNumberValue(info.MaxPosition.Z);
                writer.WriteEndArray();
                writer.WriteEndObject();

                writer.WriteStartObject();
                writer.WriteNumber("bufferView"u8, vertexBufferViewIndex);
                writer.WriteNumber("byteOffset"u8, 12);
                writer.WriteNumber("componentType"u8, 5126);
                writer.WriteNumber("count"u8, info.VertexCount);
                writer.WriteString("type"u8, "VEC3"u8);
                writer.WriteEndObject();

                writer.WriteStartObject();
                writer.WriteNumber("bufferView"u8, vertexBufferViewIndex);
                writer.WriteNumber("byteOffset"u8, 24);
                writer.WriteNumber("componentType"u8, 5126);
                writer.WriteNumber("count"u8, info.VertexCount);
                writer.WriteString("type"u8, "VEC2"u8);
                writer.WriteEndObject();

                writer.WriteStartObject();
                writer.WriteNumber("bufferView"u8, indexBufferViewIndex);
                writer.WriteNumber("componentType"u8, info.UseUShortIndices ? 5123 : 5125);
                writer.WriteNumber("count"u8, info.IndexCount);
                writer.WriteString("type"u8, "SCALAR"u8);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            if (imageBytesList.Count > 0)
            {
                writer.WriteStartArray("samplers"u8);
                writer.WriteStartObject();
                writer.WriteNumber("magFilter"u8, 9728);
                writer.WriteNumber("minFilter"u8, 9728);
                writer.WriteEndObject();
                writer.WriteEndArray();

                writer.WriteStartArray("images"u8);
                for (var i = 0; i < imageBytesList.Count; i++)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("bufferView"u8, imageBufferViewStart + i);
                    writer.WriteString("mimeType"u8, "image/png"u8);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WriteStartArray("textures"u8);
                for (var i = 0; i < imageBytesList.Count; i++)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("sampler"u8, 0);
                    writer.WriteNumber("source"u8, i);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteStartArray("materials"u8);
            for (var i = 0; i < validPrimitiveCount; i++)
            {
                ref readonly var info = ref primitiveInfos[i];
                writer.WriteStartObject();
                writer.WriteString("name"u8, info.TextureId);
                writer.WriteStartObject("pbrMetallicRoughness"u8);
                writer.WriteStartObject("baseColorTexture"u8);
                writer.WriteNumber("index"u8, info.ImageIndex);
                writer.WriteEndObject();
                if (info.ColorMultiplier is { } color)
                {
                    writer.WriteStartArray("baseColorFactor"u8);
                    writer.WriteNumberValue(color.X);
                    writer.WriteNumberValue(color.Y);
                    writer.WriteNumberValue(color.Z);
                    writer.WriteNumberValue(color.W);
                    writer.WriteEndArray();
                }

                writer.WriteNumber("metallicFactor"u8, 0);
                writer.WriteNumber("roughnessFactor"u8, 1);
                writer.WriteEndObject();
                writer.WriteString("alphaMode"u8, info.SemiTransparent ? "BLEND"u8 : "MASK"u8);
                if (info.DoubleSided)
                {
                    writer.WriteBoolean("doubleSided"u8, true);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("meshes"u8);
            writer.WriteStartObject();
            writer.WriteString("name"u8, "ExportedMesh"u8);
            writer.WriteStartArray("primitives"u8);
            for (var i = 0; i < validPrimitiveCount; i++)
            {
                var baseAccessorIndex = i * 4;
                writer.WriteStartObject();
                writer.WriteStartObject("attributes"u8);
                writer.WriteNumber("POSITION"u8, baseAccessorIndex + 0);
                writer.WriteNumber("NORMAL"u8, baseAccessorIndex + 1);
                writer.WriteNumber("TEXCOORD_0"u8, baseAccessorIndex + 2);
                writer.WriteEndObject();
                writer.WriteNumber("indices"u8, baseAccessorIndex + 3);
                writer.WriteNumber("material"u8, i);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        var jsonLength = jsonBuffer.WrittenCount;
        var jsonPaddedLength = Align4(jsonLength);
        var jsonPadding = jsonPaddedLength - jsonLength;
        if (jsonPadding > 0)
        {
            var paddingSpan = jsonBuffer.GetSpan(jsonPadding);
            paddingSpan[..jsonPadding].Fill((byte)' ');
            jsonBuffer.Advance(jsonPadding);
        }

        var totalGlbLength = 12 + 8 + jsonPaddedLength + 8 + totalBinaryLength;

        if (output is MemoryStream memoryStream && memoryStream.Capacity < memoryStream.Position + totalGlbLength)
        {
            memoryStream.Capacity = checked((int)(memoryStream.Position + totalGlbLength));
        }

        Span<byte> header = stackalloc byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..], 0x46546C67u);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)totalGlbLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)jsonPaddedLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 0x4E4F534Au);
        output.Write(header);

        output.Write(jsonBuffer.WrittenSpan);

        Span<byte> binaryHeader = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(binaryHeader[0..], (uint)totalBinaryLength);
        BinaryPrimitives.WriteUInt32LittleEndian(binaryHeader[4..], 0x004E4942u);
        output.Write(binaryHeader);

        Span<byte> zeroPadding = stackalloc byte[4];
        zeroPadding.Clear();
        byte[]? ushortScratch = null;
        try
        {
            for (var i = 0; i < validPrimitiveCount; i++)
            {
                ref readonly var info = ref primitiveInfos[i];
                var vertices = info.Primitive.VerticesSpan;
                output.Write(MemoryMarshal.AsBytes(vertices));

                var indices = info.Primitive.IndicesSpan;
                if (info.UseUShortIndices)
                {
                    var neededBytes = indices.Length * 2;
                    if (ushortScratch is null || ushortScratch.Length < neededBytes)
                    {
                        if (ushortScratch is not null)
                        {
                            ArrayPool<byte>.Shared.Return(ushortScratch);
                        }

                        ushortScratch = ArrayPool<byte>.Shared.Rent(neededBytes);
                    }

                    var destination = MemoryMarshal.Cast<byte, ushort>(ushortScratch.AsSpan(0, neededBytes));
                    for (var j = 0; j < indices.Length; j++)
                    {
                        destination[j] = (ushort)indices[j];
                    }

                    output.Write(ushortScratch, 0, neededBytes);
                    var padding = Align4(neededBytes) - neededBytes;
                    if (padding > 0)
                    {
                        output.Write(zeroPadding[..padding]);
                    }
                }
                else
                {
                    output.Write(MemoryMarshal.AsBytes(indices));
                }
            }
        }
        finally
        {
            if (ushortScratch is not null)
            {
                ArrayPool<byte>.Shared.Return(ushortScratch);
            }
        }

        for (var i = 0; i < imageBytesList.Count; i++)
        {
            var image = imageBytesList[i];
            output.Write(image, 0, image.Length);
            var padding = Align4(image.Length) - image.Length;
            if (padding > 0)
            {
                output.Write(zeroPadding[..padding]);
            }
        }
    }

    private static int Align4(int value)
        => (value + 3) & ~3;

    private readonly record struct GlbPrimitiveInfo(
        string TextureId,
        MeshPrimitive Primitive,
        int ImageIndex,
        Vector4? ColorMultiplier,
        bool DoubleSided,
        bool SemiTransparent,
        Vector3 MinPosition,
        Vector3 MaxPosition,
        int VertexCount,
        int IndexCount,
        bool UseUShortIndices,
        int VertexByteOffset,
        int VertexByteLength,
        int IndexByteOffset,
        int IndexByteLength
    );

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var img in _textureImageCache.Values)
        {
            img?.Dispose();
        }

        _textureImageCache.Clear();
    }

    private static (string textureId, Vector4? color) ParseTextureKey(string key)
    {
        var separatorIndex = key.IndexOf('#');
        if (separatorIndex < 0)
        {
            return (key, null);
        }

        var textureId = key[..separatorIndex];
        var hexSpan = key.AsSpan(separatorIndex + 1);

        if (int.TryParse(hexSpan, System.Globalization.NumberStyles.HexNumber, null, out var hex))
        {
            return (textureId, HexToVector4(hex));
        }

        return (textureId, null);
    }

    private static bool IsEntityTexture(string texture)
        => texture.Contains(":entity/", StringComparison.Ordinal) || texture.StartsWith("entity/", StringComparison.Ordinal);

    private static bool IsTextureSemiTransparent(string texture)
        => texture is "minecraft:block/water_still" or "minecraft:block/water_flow" or "minecraft:block/ice" or "minecraft:block/frosted_ice_0" or "minecraft:block/frosted_ice_1" or "minecraft:block/frosted_ice_2" or "minecraft:block/frosted_ice_3" or "minecraft:block/slime_block" or "minecraft:block/honey_block_bottom" or "minecraft:block/honey_block_side" or "minecraft:block/honey_block_top" or "minecraft:block/nether_portal" or "fountain:entity/slime/tropical_slime_shell" or "minecraft:entity/slime/slime" || texture.Contains("_glass", StringComparison.Ordinal);

    private static Vector4 HexToVector4(int hex)
        => new(
            ((hex >> 16) & 0xFF) / 255.0f,
            ((hex >> 8) & 0xFF) / 255.0f,
            (hex & 0xFF) / 255.0f,
            1.0f
        );

    private static bool TryGetBiomeOverride(string blockId, Biome biome, out Vector4 overrideColor)
    {
        if (biome.Name is "swamp")
        {
            overrideColor = HexToVector4(0x6A7039);
            return true;
        }

        if (biome.Name.Contains("badlands", StringComparison.Ordinal) && (blockId.Contains("grass", StringComparison.Ordinal) || blockId.Contains("fern", StringComparison.Ordinal)))
        {
            overrideColor = HexToVector4(0x90814D);
            return true;
        }

        overrideColor = Vector4.Zero;
        return false;
    }

    private static bool IsWaterTexture(string texture)
        => texture is "minecraft:block/water_still" or "minecraft:block/water_flow";

    private static Vector4 GetWaterColor(Biome biome) => biome.Name switch
    {
        "swamp" => HexToVector4(0x617B59),
        "mangrove_swamp" => HexToVector4(0x3A7A56),
        "warm_ocean" => HexToVector4(0x43D5EE),
        "lukewarm_ocean" or "deep_lukewarm_ocean" => HexToVector4(0x45ADF2),
        "cold_ocean" or "deep_cold_ocean" => HexToVector4(0x3D57D6),
        "frozen_ocean" or "deep_frozen_ocean" or "frozen_river" => HexToVector4(0x3938C9),
        _ when biome.Name.Contains("badlands", StringComparison.Ordinal) => HexToVector4(0x4E3853),
        _ => HexToVector4(0x3F76E4),
    };

    private static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> CreateVertexBuilder(MeshVertex v)
    {
        var geometry = new VertexPositionNormal(v.Position, v.Normal);

        var material = new VertexTexture1(v.UV);

        return new VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>(geometry, material);
    }

    private async Task<Vector4?> TryGetColorMultiplierAsync(string textureName, Biome biome)
    {
        if (!textureName.AsSpan().Contains(':'))
        {
            textureName = "minecraft:" + textureName;
        }

        if (IsWaterTexture(textureName))
        {
            return GetWaterColor(biome);
        }

        if (HardcodedBlockColors.TryGetValue(textureName, out var color))
        {
            return color;
        }

        if (!TextureToColormap.TryGetValue(textureName, out var colormapPath))
        {
            return null;
        }

        if (TryGetBiomeOverride(textureName, biome, out color))
        {
            return color;
        }

        return await GetColorFromTexture(colormapPath, biome);
    }

    private async Task<Vector4?> GetColorFromTexture(string path, Biome biome)
    {
        var temp = float.Clamp(biome.Temperature, 0f, 1f);
        var humidity = float.Clamp(biome.Downfall, 0f, 1f) * temp;

        var u = (int)((1.0f - temp) * 255.0f);
        var v = (int)((1.0f - humidity) * 255.0f);

        try
        {
            if (!_textureImageCache.TryGetValue(path, out var img))
            {
                img = await _resourcePackManager.TryGetTextureImageAsync(path);
                // add to cache even if null, so don't have to look up from _resourcePackManager again
                _textureImageCache[path] = img;
            }

            if (img is null)
            {
                return null;
            }

            var pixel = img[u, v];
            return new Vector4(pixel.R / 255f, pixel.G / 255f, pixel.B / 255f, 1.0f);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] CreateMissingTexturePng()
    {
        using var image = new Image<Rgba32>(2, 2);
        var magenta = new Rgba32(248, 0, 248, 255);
        var black = new Rgba32(0, 0, 0, 255);
        image[0, 0] = magenta;
        image[1, 0] = black;
        image[0, 1] = black;
        image[1, 1] = magenta;

        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        return ms.ToArray();
    }

    private sealed record Biome(string Name, float Temperature, float Downfall);
}
