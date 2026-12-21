using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace BitcoderCZ.Minecraft.MeshGenerator.Models.ResourcePacks;

/// <summary>
/// Represents a Bedrock/MCE entity geometry (.geo.json) model loaded from a resource pack.
/// </summary>
public sealed class BedrockGeoModel
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="BedrockGeoModel"/> class.
    /// </summary>
    /// <param name="textureWidth">Texture width in pixels.</param>
    /// <param name="textureHeight">Texture height in pixels.</param>
    /// <param name="bones">The bones in this geometry model.</param>
    public BedrockGeoModel(int textureWidth, int textureHeight, IReadOnlyList<GeoBone> bones)
    {
        TextureWidth = textureWidth;
        TextureHeight = textureHeight;
        Bones = bones;
    }

    /// <summary>
    /// Gets the texture width in pixels.
    /// </summary>
    public int TextureWidth { get; }

    /// <summary>
    /// Gets the texture height in pixels.
    /// </summary>
    public int TextureHeight { get; }

    /// <summary>
    /// Gets the bones in this geometry model.
    /// </summary>
    public IReadOnlyList<GeoBone> Bones { get; }

    /// <summary>
    /// Parses a Bedrock <c>.geo.json</c> file into its first <see cref="BedrockGeoModel"/>.
    /// </summary>
    /// <param name="stream">The JSON stream.</param>
    /// <returns>The parsed <see cref="BedrockGeoModel"/>, or <see langword="null"/> if no valid geometry was found.</returns>
    public static BedrockGeoModel? Parse(Stream stream)
    {
        var all = ParseAll(stream);
        return all.Count > 0 ? all[0].Model : null;
    }

    /// <summary>
    /// Parses all geometry definitions in a Bedrock <c>.geo.json</c> file.
    /// </summary>
    /// <param name="stream">The JSON stream.</param>
    /// <returns>All parsed <c>(GeometryName, Model)</c> pairs in file order.</returns>
    public static IReadOnlyList<(string GeometryName, BedrockGeoModel Model)> ParseAll(Stream stream)
    {
        var results = new List<(string GeometryName, BedrockGeoModel Model)>();
        using var doc = JsonDocument.Parse(stream, ParseOptions);
        var root = doc.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
        {
            return results;
        }

        // Format 1.12.0+: { "minecraft:geometry": [ { "description": {...}, "bones": [...] } ] }
        if (root.TryGetProperty("minecraft:geometry", out var geoArray) && geoArray.ValueKind is JsonValueKind.Array)
        {
            foreach (var entry in geoArray.EnumerateArray())
            {
                if (entry.ValueKind is not JsonValueKind.Object)
                {
                    continue;
                }

                var name = string.Empty;
                var textureW = 64;
                var textureH = 64;
                if (entry.TryGetProperty("description", out var desc) && desc.ValueKind is JsonValueKind.Object)
                {
                    if (desc.TryGetProperty("identifier", out var idEl))
                    {
                        name = idEl.GetString() ?? string.Empty;
                    }

                    if (desc.TryGetProperty("texture_width", out var tw))
                    {
                        textureW = tw.GetInt32();
                    }

                    if (desc.TryGetProperty("texture_height", out var th))
                    {
                        textureH = th.GetInt32();
                    }
                }

                if (entry.TryGetProperty("bones", out var bonesEl))
                {
                    results.Add((name, new BedrockGeoModel(textureW, textureH, ParseBones(bonesEl))));
                }
            }

            return results;
        }

        // Format 1.8.0 / 1.10.0: { "format_version": "1.8.0", "geometry.foo": { "texturewidth": 64, "textureheight": 64, "bones": [...] } }
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Name.StartsWith("geometry.", StringComparison.Ordinal) && prop.Value.ValueKind is JsonValueKind.Object)
            {
                var geo = prop.Value;
                var textureW = geo.TryGetProperty("texturewidth", out var tw) ? tw.GetInt32() : 64;
                var textureH = geo.TryGetProperty("textureheight", out var th) ? th.GetInt32() : 64;
                if (geo.TryGetProperty("bones", out var bonesEl))
                {
                    results.Add((prop.Name, new BedrockGeoModel(textureW, textureH, ParseBones(bonesEl))));
                }
            }
        }

        return results;
    }

    private static List<GeoBone> ParseBones(JsonElement bonesElement)
    {
        var bones = new List<GeoBone>();
        if (bonesElement.ValueKind is not JsonValueKind.Array)
        {
            return bones;
        }

        foreach (var boneElement in bonesElement.EnumerateArray())
        {
            var name = boneElement.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var parent = boneElement.TryGetProperty("parent", out var p) ? p.GetString() : null;
            var pivot = boneElement.TryGetProperty("pivot", out var piv) ? ReadVec3(piv) : Vector3.Zero;
            var rotation = boneElement.TryGetProperty("rotation", out var rot) ? ReadVec3(rot) : Vector3.Zero;
            var polyMesh = boneElement.TryGetProperty("poly_mesh", out var pm) ? ParsePolyMesh(pm) : null;

            bones.Add(new GeoBone(name, parent, pivot, rotation, polyMesh));
        }

        return bones;
    }

    private static GeoPolyMesh? ParsePolyMesh(JsonElement polyMeshElement)
    {
        if (polyMeshElement.ValueKind is not JsonValueKind.Object)
        {
            return null;
        }

        var normalizedUvs = polyMeshElement.TryGetProperty("normalized_uvs", out var nuv) && nuv.ValueKind is JsonValueKind.True;

        var positions = polyMeshElement.TryGetProperty("positions", out var posEl) ? ReadVec3Array(posEl) : [];
        var normals = polyMeshElement.TryGetProperty("normals", out var normEl) ? ReadVec3Array(normEl) : [];
        var uvs = polyMeshElement.TryGetProperty("uvs", out var uvEl) ? ReadVec2Array(uvEl) : [];

        var polys = new List<GeoPolyVertex[]>();
        if (polyMeshElement.TryGetProperty("polys", out var polysEl) && polysEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var polyElement in polysEl.EnumerateArray())
            {
                if (polyElement.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var vertices = new GeoPolyVertex[polyElement.GetArrayLength()];
                var index = 0;
                foreach (var vertexElement in polyElement.EnumerateArray())
                {
                    if (vertexElement.ValueKind is JsonValueKind.Array && vertexElement.GetArrayLength() >= 3)
                    {
                        vertices[index++] = new GeoPolyVertex(vertexElement[0].GetInt32(), vertexElement[1].GetInt32(), vertexElement[2].GetInt32());
                    }
                }

                if (index >= 3)
                {
                    polys.Add(index == vertices.Length ? vertices : vertices[..index]);
                }
            }
        }

        return new GeoPolyMesh(normalizedUvs, positions, normals, uvs, polys);
    }

    private static Vector3 ReadVec3(JsonElement element)
        => element.ValueKind is JsonValueKind.Array && element.GetArrayLength() >= 3
            ? new Vector3(element[0].GetSingle(), element[1].GetSingle(), element[2].GetSingle())
            : Vector3.Zero;

    private static Vector3[] ReadVec3Array(JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        var array = new Vector3[element.GetArrayLength()];
        var i = 0;
        foreach (var item in element.EnumerateArray())
        {
            array[i++] = ReadVec3(item);
        }

        return array;
    }

    private static Vector2[] ReadVec2Array(JsonElement element)
    {
        if (element.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        var array = new Vector2[element.GetArrayLength()];
        var i = 0;
        foreach (var item in element.EnumerateArray())
        {
            array[i++] = item.ValueKind == JsonValueKind.Array && item.GetArrayLength() >= 2
                ? new Vector2(item[0].GetSingle(), item[1].GetSingle())
                : Vector2.Zero;
        }

        return array;
    }

    /// <summary>
    /// A bone within a <see cref="BedrockGeoModel"/>.
    /// </summary>
    public sealed record GeoBone(
        string Name,
        string? Parent,
        Vector3 Pivot,
        Vector3 Rotation,
        GeoPolyMesh? PolyMesh
    );

    /// <summary>
    /// A polygon mesh attached to a <see cref="GeoBone"/>.
    /// </summary>
    public sealed record GeoPolyMesh(
        bool NormalizedUvs,
        Vector3[] Positions,
        Vector3[] Normals,
        Vector2[] Uvs,
        IReadOnlyList<GeoPolyVertex[]> Polys
    );

    /// <summary>
    /// Vertex index tuple into a <see cref="GeoPolyMesh"/>.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct GeoPolyVertex(
        int PositionIndex,
        int NormalIndex,
        int UvIndex
    );
}
