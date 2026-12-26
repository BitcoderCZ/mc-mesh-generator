using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BitcoderCZ.Minecraft.MeshGenerator.Models.ResourcePacks;
using SixLabors.ImageSharp.PixelFormats;

namespace BitcoderCZ.Minecraft.MeshGenerator;

/// <summary>
/// Manages multiple <see cref="ResourcePack"/>s.
/// </summary>
public sealed class ResourcePackManager : IReadOnlyList<ResourcePack>
{
    private readonly ResourcePack[] _packs;

    private ResourcePackManager(ResourcePack[] packs)
    {
        _packs = packs;
    }

    /// <summary>
    /// Gets the number of resource packs loaded in the <see cref="ResourcePackManager"/>.
    /// </summary>
    [Obsolete($"Use {nameof(Count)} instead.", error: false)]
    public int LoadedPackCount => _packs.Length;

    /// <summary>
    /// Gets the number of resource packs loaded in the <see cref="ResourcePackManager"/>.
    /// </summary>
    public int Count => _packs.Length;

    /// <summary>
    /// Gets a resource pack at the specified index.
    /// </summary>
    /// <param name="index">Index of the resource pack.</param>
    /// <returns>Resource pack at <paramref name="index"/>.</returns>
    public ResourcePack this[int index] => _packs[index];

    /// <summary>
    /// Loads the extracted resource packs from a directory.
    /// </summary>
    /// <remarks>
    /// Packs are sorted using <see cref="CompareOptions.NumericOrdering"/>, it is recommended to prefix them with the other in which they should be loaded, e.g. "1. vanilla", "2. my custom resource pack".
    /// </remarks>
    /// <param name="directory">A directory containing the extracted resource packs.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/>.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    public static async Task<ResourcePackManager> LoadAllAsync(DirectoryInfo directory, CancellationToken cancellationToken = default)
        => await LoadAllAsync(directory, StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering), cancellationToken);

    /// <summary>
    /// Loads the extracted resource packs from a directory.
    /// </summary>
    /// <param name="directory">A directory containing the extracted resource packs.</param>
    /// <param name="comparer">A <see cref="StringComparer"/> used to sort the directories, later resource packs override the former.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/>.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    public static async Task<ResourcePackManager> LoadAllAsync(DirectoryInfo directory, StringComparer comparer, CancellationToken cancellationToken = default)
        => await LoadAsync(directory.EnumerateDirectories().Select(directory => (directory.Name, directory)).OrderBy(item => item.Name, comparer).ToList(), cancellationToken);

    /// <summary>
    /// Loads a list of resource packs.
    /// </summary>
    /// <remarks>
    /// Packs are loaded in order, meaning data from the last resource pack will override the rest, the vanilla resource pack should be first.
    /// </remarks>
    /// <param name="packsToLoad">A list of resource packs to load.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/>.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    public static async Task<ResourcePackManager> LoadAsync(IReadOnlyList<(string Name, DirectoryInfo Directory)> packsToLoad, CancellationToken cancellationToken = default)
    {
        var packs = new ResourcePack[packsToLoad.Count];

        // Load in reverse (from base to highest priority custom)
        for (var i = packsToLoad.Count - 1; i >= 0; i--)
        {
            var packDef = packsToLoad[packsToLoad.Count - 1 - i];

            BlockModel? FallbackResolver(string modelName)
            {
                for (var j = i + 1; j < packs.Length; j++)
                {
                    if (packs[j].TryGetModel(modelName, out var baseModel))
                    {
                        return baseModel;
                    }
                }

                return null;
            }

            var packName = packDef.Name.Trim();

            packs[i] = await ResourcePack.LoadFromDirectoryAsync(packName, packDef.Directory, FallbackResolver, cancellationToken);
        }

        return new ResourcePackManager(packs);
    }

    /// <summary>
    /// Gets the model variants to render for a given <see cref="BlockState"/>.
    /// </summary>
    /// <param name="blockState">The <see cref="BlockState"/>.</param>
    /// <param name="rng">The RNG deciding which model to choose.</param>
    /// <param name="result">The result model variants.</param>
    /// <returns>The number of model variants.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when no model variants exist for the specified <see cref="BlockState"/> in any loaded resource pack.</exception>
    public int GetModelVariants(BlockState blockState, Random rng, Span<VariantModel> result)
    {
        if (TryGetModelVariants(blockState, rng, result, out var count))
        {
            return count;
        }

        throw new KeyNotFoundException($"BlockState variant for '{blockState.BlockId}' not found in any loaded resource pack.");
    }

    /// <summary>
    /// Attempts to get the model variants to render for a given <see cref="BlockState"/>.
    /// </summary>
    /// <param name="blockState">The <see cref="BlockState"/>.</param>
    /// <param name="rng">The RNG deciding which model to choose.</param>
    /// <param name="result">The result model variants.</param>
    /// <param name="count">The number of model variants written to <paramref name="result"/>.</param>
    /// <returns><see langword="true"/> if at least one model variant was found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetModelVariants(BlockState blockState, Random rng, Span<VariantModel> result, out int count)
    {
        for (var i = 0; i < _packs.Length; i++)
        {
            count = _packs[i].GetModelVariants(blockState, rng, result);
            if (count > 0)
            {
                return true;
            }
        }

        count = 0;
        return false;
    }

    internal bool TryGetVariantGroups(BlockState blockState, List<(IReadOnlyList<VariantModel> Variants, int TotalWeight)> groups)
    {
        groups.Clear();
        for (var i = 0; i < _packs.Length; i++)
        {
            if (_packs[i].TryGetVariantGroups(blockState, groups))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a <see cref="BlockModel"/> by name.
    /// </summary>
    /// <param name="modelName">Name of the model.</param>
    /// <returns>The <see cref="BlockModel"/>.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when the model does not exist in the resource pack.</exception>
    public BlockModel GetModel(string modelName)
    {
        if (TryGetModel(modelName, out var model))
        {
            return model;
        }

        throw new KeyNotFoundException($"BlockModel '{modelName}' not found in any loaded resource pack.");
    }

    /// <summary>
    /// Attempts to get a <see cref="BlockModel"/> by name from any loaded resource pack.
    /// </summary>
    /// <param name="modelName">Name of the model.</param>
    /// <param name="model">The <see cref="BlockModel"/> if found.</param>
    /// <returns><see langword="true"/> if found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetModel(string modelName, [NotNullWhen(true)] out BlockModel? model)
    {
        for (var i = 0; i < _packs.Length; i++)
        {
            if (_packs[i].TryGetModel(modelName, out model))
            {
                return true;
            }
        }

        model = null;
        return false;
    }

    /// <summary>
    /// Attempts to get an entity <see cref="BedrockGeoModel"/> by name from any loaded resource pack.
    /// </summary>
    /// <param name="modelName">Name of the entity geometry model (e.g. <c>fountain:fancy_chicken</c>).</param>
    /// <param name="model">The <see cref="BedrockGeoModel"/> if found.</param>
    /// <returns><see langword="true"/> if found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetEntityGeoModel(string modelName, [NotNullWhen(true)] out BedrockGeoModel? model)
    {
        for (var i = 0; i < _packs.Length; i++)
        {
            if (_packs[i].TryGetEntityGeoModel(modelName, out model))
            {
                return true;
            }
        }

        model = null;
        return false;
    }

    /// <summary>
    /// Checks whether a texture exists in any loaded resource pack.
    /// </summary>
    /// <param name="name">Name of the texture.</param>
    /// <returns><see langword="true"/> if the texture exists; otherwise, <see langword="false"/>.</returns>
    public bool HasTexture(string name)
    {
        for (var i = 0; i < _packs.Length; i++)
        {
            if (_packs[i].HasTexture(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Get's the file contents of a texture.
    /// </summary>
    /// <remarks>
    /// For animated textures, only the first frame is returned, in the png format.
    /// </remarks>
    /// <param name="name">Name of the texture.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/>.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="FileNotFoundException">Thrown when the texture file does not exist.</exception>
    public async Task<byte[]> GetTextureDataAsync(string name, CancellationToken cancellationToken = default)
    {
        var textureData = await TryGetTextureDataAsync(name, cancellationToken);
        if (textureData is not null)
        {
            return textureData;
        }

        throw new FileNotFoundException($"Texture '{name}' not found in any loaded resource pack.");
    }

    /// <summary>
    /// Attempts to get the file contents of a texture from any loaded resource pack.
    /// </summary>
    /// <remarks>
    /// For animated textures, only the first frame is returned, in the png format.
    /// </remarks>
    /// <param name="name">Name of the texture.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/>.</param>
    /// <returns>The texture bytes if found; otherwise, <see langword="null"/>.</returns>
    public async Task<byte[]?> TryGetTextureDataAsync(string name, CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < _packs.Length; i++)
        {
            var textureData = await _packs[i].TryGetTextureDataAsync(name, cancellationToken);
            if (textureData is not null)
            {
                return textureData;
            }
        }

        return null;
    }

    internal async Task<SixLabors.ImageSharp.Image<Rgba32>> GetTextureImageAsync(string name, CancellationToken cancellationToken = default)
    {
        var image = await TryGetTextureImageAsync(name, cancellationToken);
        if (image is not null)
        {
            return image;
        }

        throw new FileNotFoundException($"Colormap texture '{name}' not found in any loaded resource pack.");
    }

    internal async Task<SixLabors.ImageSharp.Image<Rgba32>?> TryGetTextureImageAsync(string name, CancellationToken cancellationToken = default)
    {
        var textureData = await TryGetTextureDataAsync(name, cancellationToken);
        if (textureData is null)
        {
            return null;
        }

        using var ms = new MemoryStream(textureData);
        return await SixLabors.ImageSharp.Image.LoadAsync<Rgba32>(ms, cancellationToken);
    }

    /// <inheritdoc/>
    public IEnumerator<ResourcePack> GetEnumerator()
        => ((IEnumerable<ResourcePack>)_packs).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator()
        => GetEnumerator();
}