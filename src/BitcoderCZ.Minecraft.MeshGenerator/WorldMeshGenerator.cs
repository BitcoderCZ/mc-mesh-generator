using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using BitcoderCZ.Maths.Vectors;
using BitcoderCZ.Minecraft.MeshGenerator.Models.ResourcePacks;
using BitcoderCZ.Minecraft.MeshGenerator.Utils;
using BitcoderCZ.Utils;
using Cyotek.Data.Nbt;
using TagList = Cyotek.Data.Nbt.TagList;

namespace BitcoderCZ.Minecraft.MeshGenerator;

/// <summary>
/// Generate mesh from minecraft java world.
/// </summary>
public sealed class WorldMeshGenerator
{
    private static readonly SearchValues<string> FullAndOpaqueBlocks = SearchValues.Create(
    [
        "glass",
        "leaves",
        "slime",
        "honey",
        "ice",
        "trapdoor"
    ], StringComparison.Ordinal);

    private readonly ResourcePackManager _resourcePack;
    private readonly Random _rng = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="WorldMeshGenerator"/> class.
    /// </summary>
    /// <param name="resourcePackManager">The <see cref="ResourcePackManager"/> to use, must contain the vanilla resource pack, or all the vanilla block states and block models.</param>
    public WorldMeshGenerator(ResourcePackManager resourcePackManager)
    {
        _resourcePack = resourcePackManager;
    }

    /// <summary>
    /// Generates mesh from a world directory.
    /// </summary>
    /// <param name="path">Path to the world directory.</param>
    /// <param name="worldOffset">Offset to apply to the mesh.</param>
    /// <param name="progress">An optional <see cref="IProgress{ProgressReport}"/> to report progress to.</param>
    /// <param name="cancellationToken">An optional <see cref="CancellationToken"/>.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    public async Task<MeshData> GenerateFromDirectoryAsync(string path, int3 worldOffset, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var cacheRegionsProgress = progress?.WrapRange(0.00, 0.90);
        cacheRegionsProgress?.Report(new ProgressReport(0.00, $"Caching regions"));
        var lastReportedPercentage = 0;

        var mesh = new MeshData.Builder();
        var subChunkCache = new Dictionary<int3, CachedSubChunk>();

        var regionFiles = Directory.GetFiles(Path.Combine(path, "region"));

        cacheRegionsProgress?.Report(new ProgressReport(0.00, null));

        var decompressedBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        ZLibDecoder? zlibDecoder = null;
        GZipDecoder? gzipDecoder = null;
        try
        {
            var regionIndex = 0;
            foreach (var regionPath in regionFiles)
            {
                var regionFile = new FileInfo(regionPath);
                var regionLength = checked((int)regionFile.Length);
                var regionData = ArrayPool<byte>.Shared.Rent(regionLength);
                try
                {
                    using var entryStream = regionFile.OpenRead();
                    await entryStream.ReadExactlyAsync(regionData.AsMemory(0, regionLength), cancellationToken);

                    CacheRegion(regionData.AsSpan(0, regionLength), RegionUtils.PathToPos(regionFile.FullName), subChunkCache, ref decompressedBuffer, ref zlibDecoder, ref gzipDecoder);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(regionData);
                }

                regionIndex++;

                var currentPercentage = (int)((double)regionIndex / regionFiles.Length * 100);
                if (currentPercentage != lastReportedPercentage)
                {
                    cacheRegionsProgress?.Report(new ProgressReport((double)regionIndex / regionFiles.Length, null));
                }

                lastReportedPercentage = currentPercentage;
            }

            var processChunksProgress = progress?.WrapRange(0.90, 0.98);
            ProcessChunks(subChunkCache, mesh, worldOffset, processChunksProgress);
        }
        finally
        {
            ReturnSubChunkBuffers(subChunkCache);
            ArrayPool<byte>.Shared.Return(decompressedBuffer);
            zlibDecoder?.Dispose();
            gzipDecoder?.Dispose();
        }

        var entitiesDir = Path.Combine(path, "entities");
        if (Directory.Exists(entitiesDir))
        {
            var entityGenerator = new EntityMeshGenerator(_resourcePack);
            foreach (var entityRegionPath in Directory.GetFiles(entitiesDir, "*.mca"))
            {
                var regionFile = new FileInfo(entityRegionPath);
                if (regionFile.Length < RegionUtils.HeaderLength)
                {
                    continue;
                }

                var regionLength = checked((int)regionFile.Length);
                var regionData = ArrayPool<byte>.Shared.Rent(regionLength);
                try
                {
                    using var entryStream = regionFile.OpenRead();
                    await entryStream.ReadExactlyAsync(regionData.AsMemory(0, regionLength), cancellationToken);

                    ProcessEntityRegion(regionData.AsMemory(0, regionLength), entityGenerator, worldOffset, mesh);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(regionData);
                }
            }
        }

        progress?.Report(new ProgressReport(1.0, null));

        return mesh.Drain();
    }

    /// <summary>
    /// Generates mesh from a zip containing the world.
    /// </summary>
    /// <param name="path">Path to the zip file.</param>
    /// <param name="worldOffset">Offset to apply to the mesh.</param>
    /// <param name="progress">An optional <see cref="IProgress{ProgressReport}"/> to report progress to.</param>
    /// <param name="cancellationToken">An optional <see cref="CancellationToken"/>.</param>
    /// <returns>The generated mesh for the world.</returns>
    public async Task<MeshData> GenerateFromZipFileAsync(string path, int3 worldOffset, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        return await GenerateFromZipAsync(zip, worldOffset, progress, cancellationToken);
    }

    /// <summary>
    /// Generates mesh from a zip containing the world.
    /// </summary>
    /// <param name="worldDataZip">A zip containing the world.</param>
    /// <param name="worldOffset">Offset to apply to the mesh.</param>
    /// <param name="progress">An optional <see cref="IProgress{ProgressReport}"/> to report progress to.</param>
    /// <param name="cancellationToken">An optional <see cref="CancellationToken"/>.</param>
    /// <returns>The generated mesh for the world.</returns>
    public async Task<MeshData> GenerateFromZipAsync(ZipArchive worldDataZip, int3 worldOffset, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var cacheRegionsProgress = progress?.WrapRange(0.00, 0.90);
        cacheRegionsProgress?.Report(new ProgressReport(0.00, $"Caching regions"));
        var lastReportedPercentage = 0;

        var mesh = new MeshData.Builder();
        var subChunkCache = new Dictionary<int3, CachedSubChunk>();

        var regionCount = worldDataZip.Entries.Count(entry => entry.FullName.StartsWith("region", StringComparison.Ordinal) && !(entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')));

        cacheRegionsProgress?.Report(new ProgressReport(0.00, null));

        var regionIndex = 0;
        var decompressedBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        ZLibDecoder? zlibDecoder = null;
        GZipDecoder? gzipDecoder = null;
        try
        {
            foreach (var entry in worldDataZip.Entries)
            {
                if (entry.FullName.StartsWith("region", StringComparison.Ordinal) && !(entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
                {
                    var regionLength = checked((int)entry.Length);
                    var regionData = ArrayPool<byte>.Shared.Rent(regionLength);
                    try
                    {
                        using var entryStream = await entry.OpenAsync(cancellationToken);
                        await entryStream.ReadExactlyAsync(regionData.AsMemory(0, regionLength), cancellationToken);

                        CacheRegion(regionData.AsSpan(0, regionLength), RegionUtils.PathToPos(entry.FullName), subChunkCache, ref decompressedBuffer, ref zlibDecoder, ref gzipDecoder);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(regionData);
                    }

                    regionIndex++;

                    var currentPercentage = (int)((double)regionIndex / regionCount * 100);
                    if (currentPercentage != lastReportedPercentage)
                    {
                        cacheRegionsProgress?.Report(new ProgressReport((double)regionIndex / regionCount, null));
                    }

                    lastReportedPercentage = currentPercentage;
                }
            }

            var processChunksProgress = progress?.WrapRange(0.90, 0.98);
            ProcessChunks(subChunkCache, mesh, worldOffset, processChunksProgress);
        }
        finally
        {
            ReturnSubChunkBuffers(subChunkCache);
            ArrayPool<byte>.Shared.Return(decompressedBuffer);
            zlibDecoder?.Dispose();
            gzipDecoder?.Dispose();
        }

        var entityGenerator = new EntityMeshGenerator(_resourcePack);
        foreach (var entry in worldDataZip.Entries)
        {
            if (entry.FullName.StartsWith("entities/", StringComparison.Ordinal)
                && entry.FullName.EndsWith(".mca", StringComparison.Ordinal)
                && entry.Length >= RegionUtils.HeaderLength)
            {
                var regionLength = checked((int)entry.Length);
                var regionData = ArrayPool<byte>.Shared.Rent(regionLength);
                try
                {
                    using var entryStream = await entry.OpenAsync(cancellationToken);
                    await entryStream.ReadExactlyAsync(regionData.AsMemory(0, regionLength), cancellationToken);

                    ProcessEntityRegion(regionData.AsMemory(0, regionLength), entityGenerator, worldOffset, mesh);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(regionData);
                }
            }
        }

        progress?.Report(new ProgressReport(1.0, null));

        return mesh.Drain();
    }

    private static void ReturnSubChunkBuffers(Dictionary<int3, CachedSubChunk> subChunkCache)
    {
        foreach (var subChunk in subChunkCache.Values)
        {
            if (!ReferenceEquals(subChunk.Blocks, ChunkUtils.EmptySubChunkUShort))
            {
                ArrayPool<ushort>.Shared.Return(subChunk.Blocks);
            }
        }
    }

    private static void ProcessEntityRegion(ReadOnlyMemory<byte> regionData, EntityMeshGenerator entityGenerator, int3 worldOffset, MeshData.Builder mesh)
    {
        foreach (var localPosition in RegionUtils.GetChunkPositions(regionData))
        {
            var chunkNBT = RegionUtils.ReadChunkNTB(regionData, localPosition);
            if (!chunkNBT.DocumentRoot.Value.TryGetValue("Entities", out var entitiesTag) || entitiesTag is not TagList entitiesList)
            {
                continue;
            }

            foreach (var item in entitiesList.Value)
            {
                if (item is TagCompound entityTag)
                {
                    entityGenerator.GenerateEntityMesh(entityTag, worldOffset, mesh);
                }
            }
        }
    }

    private void ProcessChunks(Dictionary<int3, CachedSubChunk> subChunkCache, MeshData.Builder mesh, int3 worldOffset, IProgress<ProgressReport>? progress)
    {
        progress?.Report(new ProgressReport(0.00, $"Processing chunks"));
        var lastReportedPercentage = 0;

        var resolvedBlockCache = new Dictionary<BlockState, ResolvedPaletteEntry>();
        var variantGroupsBuffer = new List<(IReadOnlyList<VariantModel> Variants, int TotalWeight)>(8);
        var facesBuffer = new List<PrecomputedFace>(16);

        foreach (var subChunk in subChunkCache.Values)
        {
            var palette = subChunk.Palette;
            var resolved = new ResolvedPaletteEntry[palette.Length];
            var hasVisible = false;
            for (var i = 0; i < palette.Length; i++)
            {
                var entry = ResolveBlockState(palette[i], resolvedBlockCache, variantGroupsBuffer, facesBuffer);
                resolved[i] = entry;
                if (!entry.IsInvisible)
                {
                    hasVisible = true;
                }
            }

            subChunk.ResolvedPalette = resolved;
            subChunk.HasVisibleBlocks = hasVisible;
        }

        var chunkIndex = 0;
        foreach (var subChunk in subChunkCache.Values)
        {
            if (subChunk.HasVisibleBlocks)
            {
                ProcessCachedSubChunk(subChunk, subChunkCache, mesh, worldOffset);
            }

            chunkIndex++;

            var currentPercentage = (int)((double)chunkIndex / subChunkCache.Count * 100);
            if (currentPercentage != lastReportedPercentage)
            {
                progress?.Report(new ProgressReport((double)chunkIndex / subChunkCache.Count, null));
            }

            lastReportedPercentage = currentPercentage;
        }
    }

    private ResolvedPaletteEntry ResolveBlockState(
        BlockState blockState,
        Dictionary<BlockState, ResolvedPaletteEntry> cache,
        List<(IReadOnlyList<VariantModel> Variants, int TotalWeight)> variantGroupsBuffer,
        List<PrecomputedFace> facesBuffer)
    {
        if (cache.TryGetValue(blockState, out var cached))
        {
            return cached;
        }

        var blockName = blockState.BlockId;
        var isInvisible = ChunkUtils.InvisibleBlocks.Contains(blockName);
        if (isInvisible)
        {
            var entry = new ResolvedPaletteEntry(blockState, isInvisible: true, isFluid: false, fullOpaqueMask: 0, variantGroups: null);
            cache[blockState] = entry;
            return entry;
        }

        var isFluid = blockName is "minecraft:water" or "minecraft:lava" or "fountain:mud";
        if (isFluid)
        {
            var entry = new ResolvedPaletteEntry(blockState, isInvisible: false, isFluid: true, fullOpaqueMask: 0, variantGroups: null);
            cache[blockState] = entry;
            return entry;
        }

        PrecomputedVariantGroup[]? precomputedGroups = null;
        byte opaqueMask = 0;

        if (_resourcePack.TryGetVariantGroups(blockState, variantGroupsBuffer))
        {
            var groupCount = variantGroupsBuffer.Count;
            precomputedGroups = new PrecomputedVariantGroup[groupCount];
            var representativeVariants = new VariantModel[groupCount];

            for (var i = 0; i < groupCount; i++)
            {
                var (variants, totalWeight) = variantGroupsBuffer[i];
                representativeVariants[i] = variants[0];

                var precomputedVariants = new PrecomputedVariant[variants.Count];
                for (var j = 0; j < variants.Count; j++)
                {
                    precomputedVariants[j] = BuildPrecomputedVariant(variants[j], facesBuffer);
                }

                precomputedGroups[i] = new PrecomputedVariantGroup(precomputedVariants, totalWeight);
            }

            if (!blockName.ContainsAny(FullAndOpaqueBlocks))
            {
                opaqueMask = ComputeFullOpaqueMask(representativeVariants);
            }
        }

        var result = new ResolvedPaletteEntry(blockState, isInvisible: false, isFluid: false, fullOpaqueMask: opaqueMask, variantGroups: precomputedGroups);
        cache[blockState] = result;
        return result;
    }

    private PrecomputedVariant BuildPrecomputedVariant(VariantModel modelVariant, List<PrecomputedFace> facesBuffer)
    {
        facesBuffer.Clear();
        if (!_resourcePack.TryGetModel(modelVariant.Model, out var model))
        {
            return new PrecomputedVariant([], modelVariant.Weight);
        }

        var variantTransform = GeneratorUtils.CreateVariantTransform(modelVariant);
        var hasVariantRotation = modelVariant is not { RotationX: 0, RotationY: 0, RotationZ: 0 };

        Span<Vector3> corners = stackalloc Vector3[4];
        Span<Vector2> uvs = stackalloc Vector2[4];

        foreach (var element in model.Elements)
        {
            var from = element.From * GeneratorUtils.BlockModelScale;
            var to = element.To * GeneratorUtils.BlockModelScale;

            var elementTransform = GeneratorUtils.CreateElementTransform(element.Rotation);
            var finalTransform = elementTransform * variantTransform;

            for (var i = 0; i < 6; i++)
            {
                var direction = (Direction)i;
                var face = element.Faces[i];
                if (face is null)
                {
                    continue;
                }

                var actualTexture = face.Texture;
                while (actualTexture.StartsWith('#') && model.Textures is not null)
                {
                    if (!model.Textures.TryGetValue(actualTexture[1..], out var resolvedTexture))
                    {
                        break;
                    }

                    actualTexture = resolvedTexture;
                }

                if (string.IsNullOrEmpty(actualTexture) || actualTexture.StartsWith('#'))
                {
                    continue;
                }

                sbyte actualCullDirection = -1;
                if (face.CullFace.HasValue)
                {
                    var cullDirection = face.CullFace.Value;
                    if (hasVariantRotation)
                    {
                        var cullNormal = GeneratorUtils.GetDirectionVector3(cullDirection);
                        var rotatedNormal = Vector3.TransformNormal(cullNormal, variantTransform);
                        cullDirection = GeneratorUtils.GetClosestDirection(rotatedNormal);
                    }

                    actualCullDirection = (sbyte)cullDirection;
                }

                GeneratorUtils.GetFaceVertices(direction, from, to, corners, out var rawNormal);
                GeneratorUtils.CalculateUVs(face.UV, face.Rotation, uvs);

                var vertex0 = Vector3.Transform(corners[0], finalTransform);
                var vertex1 = Vector3.Transform(corners[1], finalTransform);
                var vertex2 = Vector3.Transform(corners[2], finalTransform);
                var vertex3 = Vector3.Transform(corners[3], finalTransform);
                var normal = Vector3.Normalize(Vector3.TransformNormal(rawNormal, finalTransform));

                facesBuffer.Add(new PrecomputedFace(
                    vertex0, vertex1, vertex2, vertex3,
                    normal,
                    uvs[0], uvs[1], uvs[2], uvs[3],
                    actualCullDirection,
                    actualTexture));
            }
        }

        return new PrecomputedVariant(facesBuffer.Count is 0 ? [] : [.. facesBuffer], modelVariant.Weight);
    }

    private byte ComputeFullOpaqueMask(ReadOnlySpan<VariantModel> modelVariants)
    {
        byte mask = 0;
        for (var i = 0; i < 6; i++)
        {
            if (IsFaceFullAndOpaque(modelVariants, (Direction)i))
            {
                mask |= (byte)(1 << i);
            }
        }

        return mask;
    }

    private static void CacheRegion(
        ReadOnlySpan<byte> regionData,
        int2 regionPosition,
        Dictionary<int3, CachedSubChunk> cache,
        ref byte[] decompressedBuffer,
        ref ZLibDecoder? zlibDecoder,
        ref GZipDecoder? gzipDecoder)
    {
        var propertiesBuffer = new List<KeyValuePair<string, string>>(8);

        for (var z = 0; z < RegionUtils.RegionSize; z++)
        {
            for (var x = 0; x < RegionUtils.RegionSize; x++)
            {
                var localPosition = new int2(x, z);
                if (!RegionUtils.ContainsChunk(regionData, localPosition))
                {
                    continue;
                }

                var chunkBytes = RegionUtils.DecompressChunkInto(regionData, localPosition, ref decompressedBuffer, ref zlibDecoder, ref gzipDecoder);
                var chunkPosition = RegionUtils.LocalToChunk(localPosition, regionPosition);

                ParseChunkSections(chunkBytes, chunkPosition, cache, propertiesBuffer);
            }
        }
    }

    private static void ParseChunkSections(ReadOnlySpan<byte> chunkBytes, int2 chunkPosition, Dictionary<int3, CachedSubChunk> cache, List<KeyValuePair<string, string>> propertiesBuffer)
    {
        var reader = new FastNbtReader(chunkBytes);
        if (!reader.TryEnterRootCompound())
        {
            return;
        }

        while (true)
        {
            var tagType = reader.ReadByte();
            if (tagType is FastNbtReader.TagEnd)
            {
                break;
            }

            var tagName = reader.ReadStringBytes();
            if (tagType is FastNbtReader.TagList && tagName.SequenceEqual("sections"u8))
            {
                var elementType = reader.ReadByte();
                var sectionCount = reader.ReadInt();
                if (elementType is not FastNbtReader.TagCompound)
                {
                    for (var i = 0; i < sectionCount; i++)
                    {
                        reader.SkipPayload(elementType);
                    }

                    continue;
                }

                for (var i = 0; i < sectionCount; i++)
                {
                    ParseSection(ref reader, chunkPosition, cache, propertiesBuffer);
                }

                return;
            }

            reader.SkipPayload(tagType);
        }
    }

    private static void ParseSection(ref FastNbtReader reader, int2 chunkPosition, Dictionary<int3, CachedSubChunk> cache, List<KeyValuePair<string, string>> propertiesBuffer)
    {
        sbyte sectionY = 0;
        BlockState[]? palette = null;
        ushort[]? blocks = null;

        while (true)
        {
            var tagType = reader.ReadByte();
            if (tagType is FastNbtReader.TagEnd)
            {
                break;
            }

            var tagName = reader.ReadStringBytes();
            if (tagType is FastNbtReader.TagByte && tagName.SequenceEqual("Y"u8))
            {
                sectionY = reader.ReadSByte();
            }
            else if (tagType is FastNbtReader.TagCompound && tagName.SequenceEqual("block_states"u8))
            {
                ParseBlockStates(ref reader, out palette, out blocks, propertiesBuffer);
            }
            else
            {
                reader.SkipPayload(tagType);
            }
        }

        if (palette is null)
        {
            if (blocks is not null && !ReferenceEquals(blocks, ChunkUtils.EmptySubChunkUShort))
            {
                ArrayPool<ushort>.Shared.Return(blocks);
            }

            return;
        }

        var subChunkCoord = new int3(chunkPosition.X, sectionY, chunkPosition.Y);
        if (cache.TryGetValue(subChunkCoord, out var existing) && !ReferenceEquals(existing.Blocks, ChunkUtils.EmptySubChunkUShort))
        {
            ArrayPool<ushort>.Shared.Return(existing.Blocks);
        }

        cache[subChunkCoord] = new CachedSubChunk
        {
            Palette = palette,
            Blocks = blocks ?? ChunkUtils.EmptySubChunkUShort,
            ChunkPosition = subChunkCoord,
        };
    }

    private static void ParseBlockStates(ref FastNbtReader reader, out BlockState[]? palette, out ushort[]? blocks, List<KeyValuePair<string, string>> propertiesBuffer)
    {
        palette = null;
        blocks = null;

        while (true)
        {
            var tagType = reader.ReadByte();
            if (tagType is FastNbtReader.TagEnd)
            {
                break;
            }

            var tagName = reader.ReadStringBytes();
            if (tagType is FastNbtReader.TagList && tagName.SequenceEqual("palette"u8))
            {
                var elementType = reader.ReadByte();
                var count = reader.ReadInt();
                if (elementType is not FastNbtReader.TagCompound)
                {
                    for (var i = 0; i < count; i++)
                    {
                        reader.SkipPayload(elementType);
                    }

                    continue;
                }

                palette = new BlockState[count];
                for (var i = 0; i < count; i++)
                {
                    palette[i] = ParsePaletteEntry(ref reader, propertiesBuffer);
                }
            }
            else if (tagType is FastNbtReader.TagLongArray && tagName.SequenceEqual("data"u8))
            {
                var rawBytes = reader.ReadLongArrayRawBytes(out var longCount);
                blocks = ChunkUtils.ReadBlockDataUShortPooled(rawBytes, longCount);
            }
            else
            {
                reader.SkipPayload(tagType);
            }
        }
    }

    private static BlockState ParsePaletteEntry(ref FastNbtReader reader, List<KeyValuePair<string, string>> propertiesBuffer)
    {
        var name = string.Empty;
        propertiesBuffer.Clear();

        while (true)
        {
            var tagType = reader.ReadByte();
            if (tagType is FastNbtReader.TagEnd)
            {
                break;
            }

            var tagName = reader.ReadStringBytes();
            if (tagType is FastNbtReader.TagString && tagName.SequenceEqual("Name"u8))
            {
                name = reader.ReadString();
            }
            else if (tagType is FastNbtReader.TagCompound && tagName.SequenceEqual("Properties"u8))
            {
                while (true)
                {
                    var propertyType = reader.ReadByte();
                    if (propertyType is FastNbtReader.TagEnd)
                    {
                        break;
                    }

                    var propertyKey = reader.ReadString();
                    if (propertyType is FastNbtReader.TagString)
                    {
                        var propertyValue = reader.ReadString();
                        propertiesBuffer.Add(new KeyValuePair<string, string>(propertyKey, propertyValue));
                    }
                    else
                    {
                        reader.SkipPayload(propertyType);
                    }
                }
            }
            else
            {
                reader.SkipPayload(tagType);
            }
        }

        if (propertiesBuffer.Count is 0)
        {
            return new BlockState(name);
        }

        var array = propertiesBuffer.ToArray();
        return BlockState.CreateNoCopy(name, array, array.Length);
    }

    private static ResolvedPaletteEntry? GetResolvedBlockAtWorldPos(int3 queryWorldPos, ref GetBlockAtPosState state)
    {
        var rawBlockPos = queryWorldPos - state.Offset;

        var targetSubChunkCoord = new int3(
            rawBlockPos.X >> 4,
            rawBlockPos.Y >> 4,
            rawBlockPos.Z >> 4
        );

        if (!state.Cache.TryGetValue(targetSubChunkCoord, out var targetSubChunk))
        {
            return null;
        }

        var localX = rawBlockPos.X & 15;
        var localY = rawBlockPos.Y & 15;
        var localZ = rawBlockPos.Z & 15;
        var targetIndex = localX + (localZ << 4) + (localY << 8);
        var entry = targetSubChunk.ResolvedPalette[targetSubChunk.Blocks[targetIndex]];
        return entry.IsInvisible ? null : entry;
    }

    private void ProcessCachedSubChunk(CachedSubChunk subChunk, Dictionary<int3, CachedSubChunk> cache, MeshData.Builder mesh, int3 offset)
    {
        var position = subChunk.ChunkPosition;
        var chunkBlockPosition = position * ChunkUtils.SubChunkSize;

        cache.TryGetValue(new int3(position.X + 1, position.Y, position.Z), out var neighborEast);
        cache.TryGetValue(new int3(position.X - 1, position.Y, position.Z), out var neighborWest);
        cache.TryGetValue(new int3(position.X, position.Y + 1, position.Z), out var neighborUp);
        cache.TryGetValue(new int3(position.X, position.Y - 1, position.Z), out var neighborDown);
        cache.TryGetValue(new int3(position.X, position.Y, position.Z + 1), out var neighborSouth);
        cache.TryGetValue(new int3(position.X, position.Y, position.Z - 1), out var neighborNorth);

        var neighbors = new NeighborSubChunks(subChunk, neighborEast, neighborWest, neighborUp, neighborDown, neighborSouth, neighborNorth);
        var state = new GetBlockAtPosState(cache, offset);

        var blocks = subChunk.Blocks;
        var palette = subChunk.ResolvedPalette;
        var baseWorldX = chunkBlockPosition.X + offset.X;
        var baseWorldY = chunkBlockPosition.Y + offset.Y;
        var baseWorldZ = chunkBlockPosition.Z + offset.Z;

        var index = 0;
        for (var y = 0; y < ChunkUtils.SubChunkSize; y++)
        {
            var worldY = baseWorldY + y;
            for (var z = 0; z < ChunkUtils.Width; z++)
            {
                var worldZ = baseWorldZ + z;
                for (var x = 0; x < ChunkUtils.Width; x++)
                {
                    var entry = palette[blocks[index++]];
                    if (entry.IsInvisible)
                    {
                        continue;
                    }

                    var currentWorldPosition = new int3(baseWorldX + x, worldY, worldZ);

                    if (entry.IsFluid)
                    {
                        mesh.RegisterBlock(currentWorldPosition);
                        GenerateFluidMesh(entry.State, currentWorldPosition, mesh, ref state);
                        continue;
                    }

                    var groups = entry.VariantGroups;
                    if (groups is null or { Length: 0 })
                    {
                        continue;
                    }

                    mesh.RegisterBlock(currentWorldPosition);

                    var worldPositionVector = new Vector3(currentWorldPosition.X, currentWorldPosition.Y, currentWorldPosition.Z);
                    for (var i = 0; i < groups.Length; i++)
                    {
                        var group = groups[i];
                        var variant = PickPrecomputedVariant(group, _rng);
                        EmitPrecomputedVariant(variant.Faces, worldPositionVector, x, y, z, mesh, in neighbors);
                    }
                }
            }
        }
    }

    private static PrecomputedVariant PickPrecomputedVariant(PrecomputedVariantGroup group, Random rng)
    {
        var variants = group.Variants;
        if (variants.Length is 1)
        {
            return variants[0];
        }

        var randomValue = rng.NextSingle() * group.TotalWeight;
        var cumulative = 0f;
        for (var i = 0; i < variants.Length; i++)
        {
            cumulative += variants[i].Weight;
            if (randomValue < cumulative)
            {
                return variants[i];
            }
        }

        return variants[^1];
    }

    private static void EmitPrecomputedVariant(
        PrecomputedFace[] faces,
        Vector3 blockPosition,
        int localX,
        int localY,
        int localZ,
        MeshData.Builder mesh,
        in NeighborSubChunks neighbors)
    {
        for (var i = 0; i < faces.Length; i++)
        {
            ref var face = ref faces[i];
            if (face.ActualCullDirection >= 0 && neighbors.IsNeighborFaceOpaque(localX, localY, localZ, (Direction)face.ActualCullDirection))
            {
                continue;
            }

            var primitive = face.CachedPrimitive ??= mesh.GetPrimitive(face.Texture);
            var startIndex = primitive.VertexCount;
            primitive.AddVertex(new MeshVertex(blockPosition + face.Vertex0, face.Normal, face.Uv0));
            primitive.AddVertex(new MeshVertex(blockPosition + face.Vertex1, face.Normal, face.Uv1));
            primitive.AddVertex(new MeshVertex(blockPosition + face.Vertex2, face.Normal, face.Uv2));
            primitive.AddVertex(new MeshVertex(blockPosition + face.Vertex3, face.Normal, face.Uv3));
            primitive.AddIndex(startIndex + 0);
            primitive.AddIndex(startIndex + 1);
            primitive.AddIndex(startIndex + 2);
            primitive.AddIndex(startIndex + 2);
            primitive.AddIndex(startIndex + 3);
            primitive.AddIndex(startIndex + 0);
        }
    }

    private void GenerateFluidMesh(
         BlockState blockState,
         int3 blockPosition,
         MeshData.Builder mesh,
         ref GetBlockAtPosState state)
    {
        var blockName = blockState.BlockId;
        var textureName = blockName switch
        {
            "minecraft:water" => "minecraft:block/water_still",
            "minecraft:lava" => "minecraft:block/lava_still",
            "fountain:mud" => _resourcePack.HasTexture("fountain:block/mud_still")
                ? "fountain:block/mud_still"
                : "minecraft:block/water_still#4E331F",
            _ => "minecraft:block/water_still",
        };
        var primitive = mesh.GetPrimitive(textureName);

        // Calculate base height for the current block (fallback)
        var level = GetLevelFromBlockState(blockState);

        var baseHeight = 14f / 16f;
        if (level >= 8)
        {
            baseHeight = 1f;
        }
        else if (level > 0)
        {
            baseHeight = float.Max(0.1f, (14f - level * 1.5f) / 16f);
        }

        float GetFluidHeightForBlock(int3 pos, ref GetBlockAtPosState state)
        {
            var block = GetResolvedBlockAtWorldPos(pos, ref state);
            if (block is null || block.Value.State.BlockId != blockName)
            {
                return -1f;
            }

            var upBlock = GetResolvedBlockAtWorldPos(pos + new int3(0, 1, 0), ref state);
            if (upBlock is not null && upBlock.Value.State.BlockId == blockName)
            {
                return 1f;
            }

            var blockLevel = GetLevelFromBlockState(block.Value.State);

            if (blockLevel >= 8)
            {
                return 1f;
            }

            return float.Max(0.1f, (14f - blockLevel * 1.5f) / 16f);
        }

        float GetCornerHeight(int dx, int dz, ref GetBlockAtPosState state)
        {
            var fluidCount = 0;
            var heightSum = 0f;

            for (var ox = dx - 1; ox <= dx; ox++)
            {
                for (var oz = dz - 1; oz <= dz; oz++)
                {
                    var checkPos = blockPosition + new int3(ox, 0, oz);
                    var h = GetFluidHeightForBlock(checkPos, ref state);
                    if (h >= 0f)
                    {
                        if (h == 1f)
                        {
                            return 1f;
                        }

                        heightSum += h;
                        fluidCount++;
                    }
                }
            }

            return fluidCount == 0 ? baseHeight : heightSum / fluidCount;
        }

        var h00 = GetCornerHeight(0, 0, ref state);
        var h10 = GetCornerHeight(1, 0, ref state);
        var h01 = GetCornerHeight(0, 1, ref state);
        var h11 = GetCornerHeight(1, 1, ref state);

        for (var i = 0; i < 6; i++)
        {
            var dir = (Direction)i;
            var neighborPos = blockPosition + GeneratorUtils.GetDirectionOffset(dir);
            var neighbor = GetResolvedBlockAtWorldPos(neighborPos, ref state);

            var cull = false;
            if (neighbor is not null)
            {
                if (neighbor.Value.State.BlockId == blockName)
                {
                    cull = true;
                }
                else if ((neighbor.Value.FullOpaqueMask & (1 << (i ^ 1))) != 0)
                {
                    cull = true;
                }
            }

            if (!cull)
            {
                GeneratorUtils.BuildFluidFace(blockPosition, dir, h00, h10, h01, h11, primitive);
            }
        }
    }

    private static int GetLevelFromBlockState(BlockState state)
    {
        if (state.TryGetProperty("level", out var levelString) && int.TryParse(levelString, CultureInfo.InvariantCulture, out var level))
        {
            return level;
        }

        return 0;
    }

    private bool IsFaceFullAndOpaque(ReadOnlySpan<VariantModel> modelVariants, Direction faceDirection)
    {
        Span<bool> faceGrid = stackalloc bool[16 * 16];
        faceGrid.Clear();

        var normal = GeneratorUtils.GetDirectionVector3(faceDirection);

        foreach (var modelVariant in modelVariants)
        {
            if (!_resourcePack.TryGetModel(modelVariant.Model, out var model) || model.Elements.IsDefaultOrEmpty)
            {
                continue;
            }

            var variantTransform = GeneratorUtils.CreateVariantTransform(modelVariant);

            foreach (var element in model.Elements)
            {
                var from = element.From * GeneratorUtils.BlockModelScale;
                var to = element.To * GeneratorUtils.BlockModelScale;

                var elementTransform = GeneratorUtils.CreateElementTransform(element.Rotation);
                var finalTransform = elementTransform * variantTransform;

                CalculateTransformedAABB(from, to, finalTransform, out var min, out var max);

                ProjectElementToFaceGrid(min, max, normal, faceGrid);
            }
        }

        for (var i = 0; i < 256; i++)
        {
            if (!faceGrid[i])
            {
                return false;
            }
        }

        return true;
    }

    private static void CalculateTransformedAABB(Vector3 from, Vector3 to, Matrix4x4 transform, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);

        Span<Vector3> corners =
        [
            new Vector3(from.X, from.Y, from.Z),
            new Vector3(to.X, from.Y, from.Z),
            new Vector3(from.X, to.Y, from.Z),
            new Vector3(to.X, to.Y, from.Z),
            new Vector3(from.X, from.Y, to.Z),
            new Vector3(to.X, from.Y, to.Z),
            new Vector3(from.X, to.Y, to.Z),
            new Vector3(to.X, to.Y, to.Z)
        ];

        for (var i = 0; i < 8; i++)
        {
            var transformed = Vector3.Transform(corners[i], transform);
            min = Vector3.Min(min, transformed);
            max = Vector3.Max(max, transformed);
        }
    }

    private static void ProjectElementToFaceGrid(Vector3 min, Vector3 max, Vector3 normal, Span<bool> grid)
    {
        const float Epsilon = 0.01f;
        float uMin = 0, uMax = 0, vMin = 0, vMax = 0;
        var touchesFace = false;

        if (normal.X < -0.5f)      // West Face
        {
            touchesFace = min.X <= Epsilon;
            uMin = min.Z; uMax = max.Z; vMin = min.Y; vMax = max.Y;
        }
        else if (normal.X > 0.5f)  // East Face
        {
            touchesFace = max.X >= 1.0f - Epsilon;
            uMin = min.Z; uMax = max.Z; vMin = min.Y; vMax = max.Y;
        }
        else if (normal.Y < -0.5f) // Down Face
        {
            touchesFace = min.Y <= Epsilon;
            uMin = min.X; uMax = max.X; vMin = min.Z; vMax = max.Z;
        }
        else if (normal.Y > 0.5f)  // Up Face
        {
            touchesFace = max.Y >= 1.0f - Epsilon;
            uMin = min.X; uMax = max.X; vMin = min.Z; vMax = max.Z;
        }
        else if (normal.Z < -0.5f) // North Face
        {
            touchesFace = min.Z <= Epsilon;
            uMin = min.X; uMax = max.X; vMin = min.Y; vMax = max.Y;
        }
        else if (normal.Z > 0.5f)  // South Face
        {
            touchesFace = max.Z >= 1.0f - Epsilon;
            uMin = min.X; uMax = max.X; vMin = min.Y; vMax = max.Y;
        }

        if (!touchesFace)
        {
            return;
        }

        // Convert normalized (0.0 - 1.0) coordinates to grid indices (0 - 16)
        var startU = int.Clamp((int)double.Round(uMin * 16), 0, 16);
        var endU = int.Clamp((int)double.Round(uMax * 16), 0, 16);
        var startV = int.Clamp((int)double.Round(vMin * 16), 0, 16);
        var endV = int.Clamp((int)double.Round(vMax * 16), 0, 16);

        for (var v = startV; v < endV; v++)
        {
            for (var u = startU; u < endU; u++)
            {
                grid[u + v * 16] = true;
            }
        }
    }

    private sealed class CachedSubChunk
    {
        public BlockState[] Palette { get; init; } = null!;
        public ResolvedPaletteEntry[] ResolvedPalette { get; set; } = null!;
        public bool HasVisibleBlocks { get; set; }
        public ushort[] Blocks { get; init; } = null!;
        public int3 ChunkPosition { get; init; }
    }

    private readonly struct ResolvedPaletteEntry
    {
        public readonly BlockState State;
        public readonly PrecomputedVariantGroup[]? VariantGroups;
        public readonly byte FullOpaqueMask;
        public readonly bool IsInvisible;
        public readonly bool IsFluid;

        public ResolvedPaletteEntry(BlockState state, bool isInvisible, bool isFluid, byte fullOpaqueMask, PrecomputedVariantGroup[]? variantGroups)
        {
            State = state;
            IsInvisible = isInvisible;
            IsFluid = isFluid;
            FullOpaqueMask = fullOpaqueMask;
            VariantGroups = variantGroups;
        }
    }

    private readonly struct PrecomputedVariantGroup
    {
        public readonly PrecomputedVariant[] Variants;
        public readonly int TotalWeight;

        public PrecomputedVariantGroup(PrecomputedVariant[] variants, int totalWeight)
        {
            Variants = variants;
            TotalWeight = totalWeight;
        }
    }

    private readonly struct PrecomputedVariant
    {
        public readonly PrecomputedFace[] Faces;
        public readonly int Weight;

        public PrecomputedVariant(PrecomputedFace[] faces, int weight)
        {
            Faces = faces;
            Weight = weight;
        }
    }

    private struct PrecomputedFace
    {
        public readonly Vector3 Vertex0;
        public readonly Vector3 Vertex1;
        public readonly Vector3 Vertex2;
        public readonly Vector3 Vertex3;
        public readonly Vector3 Normal;
        public readonly Vector2 Uv0;
        public readonly Vector2 Uv1;
        public readonly Vector2 Uv2;
        public readonly Vector2 Uv3;
        public readonly sbyte ActualCullDirection;
        public readonly string Texture;
        public MeshPrimitive.Builder? CachedPrimitive;

        public PrecomputedFace(
            Vector3 vertex0,
            Vector3 vertex1,
            Vector3 vertex2,
            Vector3 vertex3,
            Vector3 normal,
            Vector2 uv0,
            Vector2 uv1,
            Vector2 uv2,
            Vector2 uv3,
            sbyte actualCullDirection,
            string texture)
        {
            Vertex0 = vertex0;
            Vertex1 = vertex1;
            Vertex2 = vertex2;
            Vertex3 = vertex3;
            Normal = normal;
            Uv0 = uv0;
            Uv1 = uv1;
            Uv2 = uv2;
            Uv3 = uv3;
            ActualCullDirection = actualCullDirection;
            Texture = texture;
            CachedPrimitive = null;
        }
    }

    private readonly struct NeighborSubChunks
    {
        private readonly CachedSubChunk _center;
        private readonly CachedSubChunk? _east;
        private readonly CachedSubChunk? _west;
        private readonly CachedSubChunk? _up;
        private readonly CachedSubChunk? _down;
        private readonly CachedSubChunk? _south;
        private readonly CachedSubChunk? _north;

        public NeighborSubChunks(
            CachedSubChunk center,
            CachedSubChunk? east,
            CachedSubChunk? west,
            CachedSubChunk? up,
            CachedSubChunk? down,
            CachedSubChunk? south,
            CachedSubChunk? north)
        {
            _center = center;
            _east = east;
            _west = west;
            _up = up;
            _down = down;
            _south = south;
            _north = north;
        }

        public bool IsNeighborFaceOpaque(int x, int y, int z, Direction direction)
        {
            CachedSubChunk? target;
            switch (direction)
            {
                case Direction.East:
                    if (++x < 16)
                    {
                        target = _center;
                    }
                    else
                    {
                        x = 0;
                        target = _east;
                    }

                    break;
                case Direction.West:
                    if (--x >= 0)
                    {
                        target = _center;
                    }
                    else
                    {
                        x = 15;
                        target = _west;
                    }

                    break;
                case Direction.Up:
                    if (++y < 16)
                    {
                        target = _center;
                    }
                    else
                    {
                        y = 0;
                        target = _up;
                    }

                    break;
                case Direction.Down:
                    if (--y >= 0)
                    {
                        target = _center;
                    }
                    else
                    {
                        y = 15;
                        target = _down;
                    }

                    break;
                case Direction.South:
                    if (++z < 16)
                    {
                        target = _center;
                    }
                    else
                    {
                        z = 0;
                        target = _south;
                    }

                    break;
                case Direction.North:
                    if (--z >= 0)
                    {
                        target = _center;
                    }
                    else
                    {
                        z = 15;
                        target = _north;
                    }

                    break;
                default:
                    return false;
            }

            if (target is null)
            {
                return false;
            }

            var blockIndex = target.Blocks[x + (z << 4) + (y << 8)];
            var oppositeBit = 1 << ((int)direction ^ 1);
            return (target.ResolvedPalette[blockIndex].FullOpaqueMask & oppositeBit) != 0;
        }
    }

    private readonly record struct GetBlockAtPosState(
        Dictionary<int3, CachedSubChunk> Cache,
        int3 Offset
    );
}