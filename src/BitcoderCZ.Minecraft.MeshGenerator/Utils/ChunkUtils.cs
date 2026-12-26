// <copyright file="ChunkUtils.cs" company="BitcoderCZ">
// Copyright (c) BitcoderCZ. All rights reserved.
// </copyright>

using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using BitcoderCZ.Maths.Vectors;
using BitcoderCZ.Minecraft.MeshGenerator.Models.ResourcePacks;
using Cyotek.Data.Nbt;

namespace BitcoderCZ.Minecraft.MeshGenerator.Utils;

internal static class ChunkUtils
{
    public const int Width = 16;
    public const int Height = 256;
    public const int SubChunkSize = 16;

    public static readonly int[] EmptySubChunk = new int[Width * SubChunkSize * Width];

    public static readonly ushort[] EmptySubChunkUShort = new ushort[Width * SubChunkSize * Width];

    public static readonly FrozenSet<string> InvisibleBlocks = new HashSet<string>(StringComparer.Ordinal)
    {
        "minecraft:air",
        "fountain:solid_air",
        "fountain:non_replaceable_air",
        "fountain:invisible_constraint",
        "fountain:blend_constraint",
        "fountain:border_constraint",
    }.ToFrozenSet(StringComparer.Ordinal);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int2 BlockToChunk(int2 blockPosition)
        => new(blockPosition.X >> 4, blockPosition.Y >> 4);

    public static int[] ReadBlockData(TagLongArray nbt)
    {
        if (nbt.Value.Length is 0)
        {
            return EmptySubChunk;
        }

        var resultData = GC.AllocateUninitializedArray<int>(Width * SubChunkSize * Width);

        var longArray = nbt.Value;

        var bits = 4;

        for (var b = 4; b <= 64; b++)
        {
            var vpl = 64 / b;
            var expectedLength = (4096 + vpl - 1) / vpl;

            if (expectedLength == longArray.Length)
            {
                bits = b;
                break;
            }
        }

        var valuesPerLong = 64 / bits;
        var mask = (1L << bits) - 1;

        var dataIndex = 0;

        for (var i = 0; i < longArray.Length; i++)
        {
            var value = longArray[i];

            for (var j = 0; j < valuesPerLong; j++)
            {
                if (dataIndex >= 4096)
                {
                    break;
                }

                resultData[dataIndex++] = (int)((value >> (j * bits)) & mask);
            }
        }

        return resultData;
    }

    public static ushort[] ReadBlockDataUShortPooled(ReadOnlySpan<byte> rawLongBytes, int longCount)
    {
        if (longCount is 0)
        {
            return EmptySubChunkUShort;
        }

        var resultData = ArrayPool<ushort>.Shared.Rent(Width * SubChunkSize * Width);

        var bits = 4;
        for (var i = 4; i <= 64; i++)
        {
            var candidateValuesPerLong = 64 / i;
            var expectedLength = (4096 + candidateValuesPerLong - 1) / candidateValuesPerLong;

            if (expectedLength == longCount)
            {
                bits = i;
                break;
            }
        }

        var valuesPerLong = 64 / bits;
        var mask = (1L << bits) - 1;
        var dataIndex = 0;

        for (var i = 0; i < longCount; i++)
        {
            var value = BinaryPrimitives.ReadInt64BigEndian(rawLongBytes.Slice(i * 8, 8));

            var remaining = 4096 - dataIndex;
            var count = valuesPerLong < remaining ? valuesPerLong : remaining;
            for (var j = 0; j < count; j++)
            {
                resultData[dataIndex++] = (ushort)((value >> (j * bits)) & mask);
            }
        }

        return resultData;
    }

    public static BlockState? TagToBlockStateVisibleFromPool(TagCompound paletteEntry)
    {
        var blockName = ((TagString)paletteEntry["Name"]).Value;

        if (InvisibleBlocks.Contains(blockName))
        {
            return null;
        }

        var propertiesArray = ArrayPool<KeyValuePair<string, string>>.Shared.Rent(64);
        var propertiesArrayLength = 0;
        if (paletteEntry.Value.TryGetValue("Properties", out var propertiesTag))
        {
            foreach (var tag in ((TagCompound)propertiesTag).Value)
            {
                if (propertiesArrayLength >= propertiesArray.Length)
                {
                    ArrayPool<KeyValuePair<string, string>>.Shared.Return(propertiesArray);
                    propertiesArray = ArrayPool<KeyValuePair<string, string>>.Shared.Rent(propertiesArray.Length * 2);
                }

                propertiesArray[propertiesArrayLength++] = new(tag.Name, ((TagString)tag).Value);
            }
        }

        var blockState = BlockState.CreateNoCopy(blockName, propertiesArray, propertiesArrayLength);

        return blockState;
    }
}
