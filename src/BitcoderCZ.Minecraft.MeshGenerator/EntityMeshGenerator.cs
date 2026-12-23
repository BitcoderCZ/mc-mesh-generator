using System.Numerics;
using BitcoderCZ.Maths.Vectors;
using BitcoderCZ.Minecraft.MeshGenerator.Models.ResourcePacks;
using Cyotek.Data.Nbt;
using TagList = Cyotek.Data.Nbt.TagList;

namespace BitcoderCZ.Minecraft.MeshGenerator;

/// <summary>
/// Generates 3D meshes for Minecraft Java and Minecraft Earth (Fountain) entities from NBT data.
/// </summary>
internal sealed class EntityMeshGenerator
{
    private const float PixelScale = 1f / 16f;

    private readonly ResourcePackManager _resourcePack;

    public EntityMeshGenerator(ResourcePackManager resourcePack)
    {
        _resourcePack = resourcePack;
    }

    public void GenerateEntityMesh(TagCompound entityTag, int3 worldOffset, MeshData.Builder mesh)
    {
        if (!entityTag.Value.TryGetValue("id", out var idTag) || idTag is not TagString idStr || string.IsNullOrEmpty(idStr.Value))
        {
            return;
        }

        var id = idStr.Value;

        if (!entityTag.Value.TryGetValue("Pos", out var posTag) || posTag is not TagList posList || posList.Value.Count < 3)
        {
            return;
        }

        var x = (float)((TagDouble)posList.Value[0]).Value + worldOffset.X;
        var y = (float)((TagDouble)posList.Value[1]).Value + worldOffset.Y;
        var z = (float)((TagDouble)posList.Value[2]).Value + worldOffset.Z;
        var worldPos = new Vector3(x, y, z);

        var yaw = 0f;
        if (entityTag.Value.TryGetValue("Rotation", out var rotTag) && rotTag is TagList rotList && rotList.Value.Count >= 1)
        {
            yaw = ((TagFloat)rotList.Value[0]).Value;
        }

        var isBaby = (entityTag.Value.TryGetValue("Age", out var ageTag) && ageTag is TagInt ageInt && ageInt.Value < 0)
            || GetBool(entityTag, "IsBaby");

        var isSheared = GetBool(entityTag, "Sheared");
        var isDried = GetBool(entityTag, "Dried");
        var isAngry = GetInt(entityTag, "AngerTime") > 0;

        var baseScale = isBaby ? 0.5f : 1f;
        var geoScale = id is "genoa:tropical_slime"
            ? (GetInt(entityTag, "Size", defaultValue: 1) + 1) * 0.999f
            : baseScale;
        var geoTransform = Matrix4x4.CreateScale(geoScale)
            * Matrix4x4.CreateRotationY(float.DegreesToRadians(180f - yaw))
            * Matrix4x4.CreateTranslation(worldPos);

        // prefer resource-pack Bedrock .geo.json model when available
        if (TryResolveEntityGeoModel(id, isSheared, isDried, isAngry, out var geoModel, out var geoTexture))
        {
            var vScale = id is "genoa:tropical_slime" ? (1f / 48f) : 1f;
            BuildGeoModel(mesh.GetPrimitive(geoTexture), geoModel, geoTransform, isSheared, vScale);

            // Tropical Slime outer translucent gel shell (geometry.genoa.tropical_slime_shell)
            if (id is "genoa:tropical_slime"
                && _resourcePack.TryGetEntityGeoModel("fountain:tropical_slime#geometry.genoa.tropical_slime_shell", out var shellGeo)
                && _resourcePack.HasTexture("fountain:entity/slime/tropical_slime_shell"))
            {
                BuildGeoModel(mesh.GetPrimitive("fountain:entity/slime/tropical_slime_shell"), shellGeo, geoTransform, isSheared: false, vScale: 1f);
            }

            return;
        }

        var scale = baseScale;
        if (id is "genoa:jumbo_rabbit")
        {
            scale *= 1.8f;
        }
        else if (id is "genoa:bone_spider")
        {
            scale *= 0.55f;
        }

        var entityTransform = Matrix4x4.CreateScale(scale)
            * Matrix4x4.CreateRotationY(float.DegreesToRadians(180f - yaw))
            * Matrix4x4.CreateTranslation(worldPos);

        switch (id)
        {
            // === Pigs ===
            case "minecraft:pig":
            case "genoa:mottled_pig":
            case "genoa:mud_pig":
            case "genoa:pale_pig":
            case "genoa:piebald_pig":
            case "genoa:pink_footed_pig":
            case "genoa:sooty_pig":
            case "genoa:spotted_pig":
                {
                    var tex = id switch
                    {
                        "genoa:mottled_pig" => ResolveTexture("fountain:entity/pig/pig_mottled", "minecraft:entity/pig/pig"),
                        "genoa:mud_pig" => isDried
                            ? ResolveTexture("fountain:entity/pig/mud_pig_dried", "fountain:entity/pig/mud_pig", "minecraft:entity/pig/pig")
                            : ResolveTexture("fountain:entity/pig/mud_pig", "minecraft:entity/pig/pig"),
                        _ when id.StartsWith("genoa:", StringComparison.Ordinal) => ResolveTexture($"fountain:entity/pig/{id[6..]}", "minecraft:entity/pig/pig"),
                        _ => "minecraft:entity/pig/pig",
                    };
                    BuildPig(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Cows ===
            case "minecraft:cow":
            case "genoa:albino_cow":
            case "genoa:ashen_cow":
            case "genoa:cookie_cow":
            case "genoa:cream_cow":
            case "genoa:dairy_cow":
            case "genoa:moo_bloom":
            case "genoa:moolip":
            case "genoa:pinto_cow":
            case "genoa:sunset_cow":
            case "genoa:umbra_cow":
            case "genoa:wooly_cow":
                {
                    var tex = id switch
                    {
                        "genoa:wooly_cow" when isSheared => ResolveTexture("fountain:entity/cow/wooly_cow_sheared", "fountain:entity/cow/wooly_cow", "minecraft:entity/cow/cow"),
                        "genoa:umbra_cow" when isSheared => ResolveTexture("fountain:entity/cow/umbra_cow_sheared", "fountain:entity/cow/umbra_cow", "minecraft:entity/cow/cow"),
                        _ when id.StartsWith("genoa:", StringComparison.Ordinal) => ResolveTexture($"fountain:entity/cow/{id[6..]}", "minecraft:entity/cow/cow"),
                        _ => "minecraft:entity/cow/cow",
                    };
                    BuildCow(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Chickens ===
            case "minecraft:chicken":
            case "genoa:amber_chicken":
            case "genoa:bronzed_chicken":
            case "genoa:cluck_shroom":
            case "genoa:fancy_chicken":
            case "genoa:gold_crested_chicken":
            case "genoa:midnight_chicken":
            case "genoa:skewbald_chicken":
            case "genoa:stormy_chicken":
                {
                    var tex = id.StartsWith("genoa:", StringComparison.Ordinal)
                        ? ResolveTexture($"fountain:entity/chicken/{id[6..]}", "minecraft:entity/chicken")
                        : "minecraft:entity/chicken";
                    BuildChicken(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Sheep ===
            case "minecraft:sheep":
            case "genoa:flecked_sheep":
            case "genoa:fuzzy_sheep":
            case "genoa:horned_sheep":
            case "genoa:inky_sheep":
            case "genoa:long_nosed_sheep":
            case "genoa:patched_sheep":
            case "genoa:rainbow_sheep":
            case "genoa:rocky_sheep":
                {
                    var isCustom = id.StartsWith("genoa:", StringComparison.Ordinal);
                    var baseTex = isCustom
                        ? ResolveTexture($"fountain:entity/sheep/{id[6..]}", "minecraft:entity/sheep/sheep")
                        : "minecraft:entity/sheep/sheep";
                    BuildSheepBody(mesh.GetPrimitive(baseTex), entityTransform);

                    if (!isSheared)
                    {
                        var woolTex = isCustom && _resourcePack.HasTexture($"fountain:entity/sheep/{id[6..]}")
                            ? $"fountain:entity/sheep/{id[6..]}"
                            : $"minecraft:entity/sheep/sheep_fur#{GetSheepDyeHex(GetByte(entityTag, "Color"))}";
                        BuildSheepWool(mesh.GetPrimitive(woolTex), entityTransform);
                    }

                    break;
                }

            // === Rabbits ===
            case "minecraft:rabbit":
            case "genoa:bold_striped_rabbit":
            case "genoa:freckled_rabbit":
            case "genoa:harelequin_rabbit":
            case "genoa:jumbo_rabbit":
            case "genoa:muddy_foot_rabbit":
            case "genoa:vested_rabbit":
                {
                    var fallback = GetInt(entityTag, "RabbitType") switch
                    {
                        1 => "minecraft:entity/rabbit/white",
                        2 => "minecraft:entity/rabbit/black",
                        3 => "minecraft:entity/rabbit/white_splotched",
                        4 => "minecraft:entity/rabbit/gold",
                        5 => "minecraft:entity/rabbit/salt",
                        _ => "minecraft:entity/rabbit/brown",
                    };
                    var tex = id.StartsWith("genoa:", StringComparison.Ordinal)
                        ? ResolveTexture($"fountain:entity/rabbit/{id[6..]}", fallback)
                        : fallback;
                    BuildRabbit(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Wolf / Skeleton Wolf ===
            case "minecraft:wolf":
            case "genoa:skeleton_wolf":
                {
                    var tex = id is "genoa:skeleton_wolf"
                        ? ResolveTexture("fountain:entity/wolf/skeleton_wolf", "minecraft:entity/wolf/wolf")
                        : "minecraft:entity/wolf/wolf";
                    BuildWolf(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Llama / Jolly Llama ===
            case "minecraft:llama":
            case "genoa:jolly_llama":
                {
                    var fallback = GetInt(entityTag, "Variant") switch
                    {
                        1 => "minecraft:entity/llama/white",
                        2 => "minecraft:entity/llama/brown",
                        3 => "minecraft:entity/llama/gray",
                        _ => "minecraft:entity/llama/creamy",
                    };
                    var tex = id is "genoa:jolly_llama"
                        ? ResolveTexture("fountain:entity/llama/jolly_llama", fallback)
                        : fallback;
                    BuildLlama(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Iron Golem / Furnace Golem ===
            case "minecraft:iron_golem":
            case "genoa:furnace_golem":
                {
                    var tex = id is "genoa:furnace_golem"
                        ? ResolveTexture("fountain:entity/golem/furnace_golem", "minecraft:entity/iron_golem/iron_golem")
                        : "minecraft:entity/iron_golem/iron_golem";
                    BuildIronGolem(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Snow Golem / Melon Golem ===
            case "minecraft:snow_golem":
            case "genoa:melon_golem":
                {
                    var tex = id is "genoa:melon_golem"
                        ? ResolveTexture("fountain:entity/golem/melon_golem", "minecraft:entity/snow_golem")
                        : "minecraft:entity/snow_golem";
                    BuildSnowGolem(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Zombies ===
            case "minecraft:zombie":
            case "genoa:bouldering_zombie":
            case "genoa:lobber_zombie":
                {
                    var tex = id.StartsWith("genoa:", StringComparison.Ordinal)
                        ? ResolveTexture($"fountain:entity/zombie/{id[6..]}", "minecraft:entity/zombie/zombie")
                        : "minecraft:entity/zombie/zombie";
                    BuildHumanoid(mesh.GetPrimitive(tex), entityTransform, 64f, 64f, armsRaised: true);
                    break;
                }

            // === Mob of Me ===
            case "fountain:persona_mob":
                {
                    var skinId = GetString(entityTag, "PersonaSkinId");
                    var appearance = GetString(entityTag, "PersonaAppearance");
                    var isSlim = GetBool(entityTag, "PersonaSkinIsSlim")
                        || appearance.Contains("\"arm\":\"slim\"", StringComparison.OrdinalIgnoreCase)
                        || appearance.Contains("customSlim", StringComparison.OrdinalIgnoreCase)
                        || skinId.Contains("Alex", StringComparison.OrdinalIgnoreCase);

                    string tex;
                    if (entityTag.Value.TryGetValue("PersonaSkinPng", out var skinPngTag) && skinPngTag is TagByteArray { Value.Length: > 0 } skinPng)
                    {
                        var hash = System.Security.Cryptography.SHA256.HashData(skinPng.Value);
                        tex = $"fountain:entity/persona_mob?embedded={Convert.ToHexString(hash.AsSpan(0, 8))}";
                        mesh.RegisterEmbeddedTexture(tex, skinPng.Value);
                    }
                    else if (isSlim)
                    {
                        tex = ResolveTexture("fountain:entity/persona_mob", "minecraft:entity/player/slim/alex", "minecraft:entity/player/wide/steve");
                    }
                    else
                    {
                        tex = ResolveTexture("fountain:entity/persona_mob", "minecraft:entity/player/wide/steve");
                    }

                    BuildHumanoid(mesh.GetPrimitive(tex), entityTransform, 64f, 64f, armsRaised: false, isSlim: isSlim, includeOverlay: true);
                    break;
                }

            // === Skeletons ===
            case "minecraft:skeleton":
            case "genoa:oobe_skeleton":
                BuildSkeleton(mesh.GetPrimitive("minecraft:entity/skeleton/skeleton"), entityTransform);
                break;

            // === Witch / Viler Witch ===
            case "minecraft:witch":
            case "genoa:viler_witch":
                {
                    var tex = id is "genoa:viler_witch"
                        ? ResolveTexture("fountain:entity/witch/viler_witch", "minecraft:entity/witch")
                        : "minecraft:entity/witch";
                    BuildWitch(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Creeper ===
            case "minecraft:creeper":
                BuildCreeper(mesh.GetPrimitive("minecraft:entity/creeper/creeper"), entityTransform);
                break;

            // === Spider / Bone Spider ===
            case "minecraft:spider":
            case "genoa:bone_spider":
                {
                    var tex = id is "genoa:bone_spider"
                        ? ResolveTexture("fountain:entity/spider/bone_spider", "minecraft:entity/spider/spider")
                        : "minecraft:entity/spider/spider";
                    BuildSpider(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Slimes ===
            case "minecraft:slime":
            case "genoa:genoa_slime":
            case "genoa:genoa_slime_half":
            case "genoa:genoa_slime_quarter":
            case "genoa:tropical_slime":
                {
                    var size = GetInt(entityTag, "Size", defaultValue: 1) + 1;
                    var slimeScale = size * 0.5f;
                    var slimeTransform = Matrix4x4.CreateScale(slimeScale)
                        * Matrix4x4.CreateRotationY(float.DegreesToRadians(180f - yaw))
                        * Matrix4x4.CreateTranslation(worldPos);
                    var tex = id is "genoa:tropical_slime"
                        ? ResolveTexture("fountain:entity/slime/tropical_slime", "minecraft:entity/slime/slime")
                        : "minecraft:entity/slime/slime";
                    BuildSlime(mesh.GetPrimitive(tex), slimeTransform);
                    break;
                }

            // === Squid / Glow Squid ===
            case "minecraft:squid":
            case "minecraft:glow_squid":
                {
                    var tex = id is "minecraft:glow_squid"
                        ? ResolveTexture("minecraft:entity/squid/glow_squid", "minecraft:entity/squid/squid")
                        : "minecraft:entity/squid/squid";
                    BuildSquid(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Ocelot ===
            case "minecraft:ocelot":
                BuildOcelot(mesh.GetPrimitive("minecraft:entity/cat/ocelot"), entityTransform);
                break;

            // === Parrot ===
            case "minecraft:parrot":
                {
                    var tex = GetInt(entityTag, "Variant") switch
                    {
                        1 => "minecraft:entity/parrot/parrot_blue",
                        2 => "minecraft:entity/parrot/parrot_green",
                        3 => "minecraft:entity/parrot/parrot_yellow_blue",
                        4 => "minecraft:entity/parrot/parrot_grey",
                        _ => "minecraft:entity/parrot/parrot_red_blue",
                    };
                    BuildParrot(mesh.GetPrimitive(tex), entityTransform);
                    break;
                }

            // === Polar Bear ===
            case "minecraft:polar_bear":
                BuildPolarBear(mesh.GetPrimitive("minecraft:entity/bear/polarbear"), entityTransform);
                break;

            // === Salmon ===
            case "minecraft:salmon":
                BuildSalmon(mesh.GetPrimitive("minecraft:entity/fish/salmon"), entityTransform);
                break;

            // === Tropical Fish ===
            case "minecraft:tropical_fish":
                BuildTropicalFish(mesh.GetPrimitive("minecraft:entity/fish/tropical_a"), entityTransform);
                break;

            // === Minecart ===
            case "minecraft:minecart":
                BuildMinecart(mesh.GetPrimitive("minecraft:entity/minecart"), entityTransform);
                break;
        }
    }

    private bool TryResolveEntityGeoModel(string id, bool isSheared, bool isDried, bool isAngry, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out BedrockGeoModel? geoModel, out string texture)
    {
        geoModel = null;
        texture = string.Empty;

        if (!id.StartsWith("genoa:", StringComparison.Ordinal))
        {
            return false;
        }

        var shortName = id[6..];
        var geoName = shortName switch
        {
            "fancy_chicken" or "cluck_shroom" or "moo_bloom" or "moolip" or "wooly_cow" or "mud_pig" or "jumbo_rabbit" or "fuzzy_sheep" or "horned_sheep" or "rainbow_sheep" or "jolly_llama" or "tropical_slime" or "furnace_golem" or "melon_golem" or "bone_spider" or "skeleton_wolf" or "bouldering_zombie" or "lobber_zombie" or "viler_witch" => $"fountain:{shortName}",
            "umbra_cow" => "fountain:wooly_cow",
            "amber_chicken" or "bronzed_chicken" or "gold_crested_chicken" or "midnight_chicken" or "skewbald_chicken" or "stormy_chicken" => "fountain:genoa_chicken",
            "albino_cow" or "ashen_cow" or "cookie_cow" or "pinto_cow" or "sunset_cow" => "fountain:genoa_cow_v2",
            "cream_cow" or "dairy_cow" => "fountain:genoa_cow",
            "mottled_pig" or "pale_pig" => "fountain:genoa_pig",
            "piebald_pig" or "pink_footed_pig" or "sooty_pig" or "spotted_pig" => "fountain:genoa_pig_v2",
            "bold_striped_rabbit" or "freckled_rabbit" or "harelequin_rabbit" or "muddy_foot_rabbit" or "vested_rabbit" => "fountain:genoa_rabbit",
            "flecked_sheep" or "inky_sheep" or "long_nosed_sheep" or "patched_sheep" or "rocky_sheep" => "fountain:genoa_sheep_v2",
            _ => $"fountain:{shortName}",
        };

        if (!_resourcePack.TryGetEntityGeoModel(geoName, out geoModel))
        {
            return false;
        }

        var texCandidate = shortName switch
        {
            "mottled_pig" => "fountain:entity/pig/pig_mottled",
            "mud_pig" when isDried => "fountain:entity/pig/mud_pig_dried",
            "wooly_cow" when isSheared => "fountain:entity/cow/wooly_cow_sheared",
            "umbra_cow" when isSheared => "fountain:entity/cow/umbra_cow_sheared",
            _ when shortName.EndsWith("_chicken", StringComparison.Ordinal) || shortName is "cluck_shroom" => $"fountain:entity/chicken/{shortName}",
            _ when shortName.EndsWith("_cow", StringComparison.Ordinal) || shortName is "moo_bloom" or "moolip" => $"fountain:entity/cow/{shortName}",
            _ when shortName.EndsWith("_pig", StringComparison.Ordinal) => $"fountain:entity/pig/{shortName}",
            _ when shortName.EndsWith("_rabbit", StringComparison.Ordinal) => $"fountain:entity/rabbit/{shortName}",
            _ when shortName.EndsWith("_sheep", StringComparison.Ordinal) => $"fountain:entity/sheep/{shortName}",
            "jolly_llama" => "fountain:entity/llama/jolly_llama",
            "tropical_slime" => "fountain:entity/slime/tropical_slime",
            "furnace_golem" => "fountain:entity/golem/furnace_golem",
            "melon_golem" => "fountain:entity/golem/melon_golem",
            "bone_spider" => "fountain:entity/spider/bone_spider",
            "skeleton_wolf" when isAngry => "fountain:entity/wolf/skeleton_wolf_angry",
            "skeleton_wolf" => "fountain:entity/wolf/skeleton_wolf",
            "bouldering_zombie" => "fountain:entity/zombie/bouldering_zombie",
            "lobber_zombie" => "fountain:entity/zombie/lobber_zombie",
            "viler_witch" => "fountain:entity/witch/viler_witch",
            _ => string.Empty,
        };

        if (string.IsNullOrEmpty(texCandidate) || !_resourcePack.HasTexture(texCandidate))
        {
            geoModel = null;
            return false;
        }

        texture = texCandidate;
        return true;
    }

    private static void BuildGeoModel(MeshPrimitive.Builder primitive, BedrockGeoModel geo, Matrix4x4 entityTransform, bool isSheared, float vScale = 1f)
    {
        var boneMap = new Dictionary<string, BedrockGeoModel.GeoBone>(StringComparer.Ordinal);
        foreach (var bone in geo.Bones)
        {
            boneMap[bone.Name] = bone;
        }

        var isSpider = boneMap.ContainsKey("leg4");
        var boneTransforms = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);

        Matrix4x4 GetBoneTransform(BedrockGeoModel.GeoBone bone)
        {
            if (boneTransforms.TryGetValue(bone.Name, out var cached))
            {
                return cached;
            }

            var rx = -bone.Rotation.X;
            var ry = -bone.Rotation.Y;
            var rz = bone.Rotation.Z;

            if (isSpider && bone.Name.StartsWith("leg", StringComparison.OrdinalIgnoreCase) && bone.Name.Length > 3)
            {
                var legIdx = bone.Name[3] - '0';
                var isRight = (legIdx % 2) == 0;
                var pair = legIdx / 2;
                ReadOnlySpan<float> ySpreads = [45f, 22.5f, -22.5f, -45f];
                ReadOnlySpan<float> zTilts = [45f, 33.3f, 33.3f, 45f];
                if (pair is >= 0 and < 4)
                {
                    ry += isRight ? ySpreads[pair] : -ySpreads[pair];
                    rz += isRight ? zTilts[pair] : -zTilts[pair];
                }
            }

            var pivot = bone.Pivot * PixelScale;
            var local = Matrix4x4.Identity;
            if (rx is not 0f || ry is not 0f || rz is not 0f)
            {
                local = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateRotationX(float.DegreesToRadians(rx)) * Matrix4x4.CreateRotationY(float.DegreesToRadians(ry)) * Matrix4x4.CreateRotationZ(float.DegreesToRadians(rz)) * Matrix4x4.CreateTranslation(pivot);
            }

            var world = bone.Parent is not null && boneMap.TryGetValue(bone.Parent, out var parentBone)
                ? local * GetBoneTransform(parentBone)
                : local;

            boneTransforms[bone.Name] = world;
            return world;
        }

        Span<Vector3> worldPositions = stackalloc Vector3[16];

        foreach (var bone in geo.Bones)
        {
            if (bone.PolyMesh is not { } pm)
            {
                continue;
            }

            if (bone.Name.Contains("blink", StringComparison.OrdinalIgnoreCase)
                || bone.Name is "aggro_head" or "face_attack")
            {
                continue;
            }

            if (isSheared && (bone.Name.StartsWith("flowers", StringComparison.OrdinalIgnoreCase)
                || bone.Name.EndsWith("_floof", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var transform = GetBoneTransform(bone) * entityTransform;

            foreach (var poly in pm.Polys)
            {
                if (poly.Length < 3 || poly.Length > worldPositions.Length)
                {
                    continue;
                }

                var startIndex = primitive.VertexCount;

                for (var i = 0; i < poly.Length; i++)
                {
                    var v = poly[i];
                    var pos = v.PositionIndex >= 0 && v.PositionIndex < pm.Positions.Length
                        ? pm.Positions[v.PositionIndex] * PixelScale
                        : Vector3.Zero;
                    worldPositions[i] = Vector3.Transform(pos, transform);
                }

                // Bedrock poly_mesh polygons are wound clockwise when viewed from outside;
                // compute true outward geometric normal (some MCE .geo.json files export inverted X normals)
                var geoCross = Vector3.Cross(worldPositions[2] - worldPositions[0], worldPositions[1] - worldPositions[0]);
                var faceNormal = geoCross.LengthSquared() > 1e-6f
                    ? Vector3.Normalize(geoCross)
                    : Vector3.UnitY;

                for (var i = 0; i < poly.Length; i++)
                {
                    var v = poly[i];
                    var rawUv = v.UvIndex >= 0 && v.UvIndex < pm.Uvs.Length
                        ? pm.Uvs[v.UvIndex]
                        : Vector2.Zero;

                    var uv = pm.NormalizedUvs
                        ? new Vector2(rawUv.X, (1f - rawUv.Y) * vScale)
                        : new Vector2(rawUv.X / geo.TextureWidth, rawUv.Y / geo.TextureHeight * vScale);

                    primitive.AddVertex(new MeshVertex(worldPositions[i], faceNormal, uv));
                }

                // Reverse CW -> CCW for outward-facing glTF triangles
                for (var i = 1; i + 1 < poly.Length; i++)
                {
                    primitive.AddIndex(startIndex);
                    primitive.AddIndex(startIndex + i + 1);
                    primitive.AddIndex(startIndex + i);
                }
            }
        }
    }

    private string ResolveTexture(params ReadOnlySpan<string> candidates)
    {
        foreach (var candidate in candidates)
        {
            if (_resourcePack.HasTexture(candidate))
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    private static void BuildPig(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Snout
        AddBox(primitive, world, -4f, 8f, -14f, 8f, 8f, 8f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -2f, 12f, -15f, 4f, 3f, 1f, 16f, 16f, 64f, 32f);
        // Body
        var bodyRot = PartRotation(0f, 11f, 2f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -5f, 1f, -5f, 10f, 16f, 8f, 28f, 8f, 64f, 32f);
        // 4 Legs
        AddBox(primitive, world, -5f, 18f, 5f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 1f, 18f, 5f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, -5f, 18f, -7f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 1f, 18f, -7f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
    }

    private static void BuildCow(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Horns
        AddBox(primitive, world, -4f, 0f, -14f, 8f, 8f, 6f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -5f, -1f, -12f, 1f, 3f, 1f, 22f, 0f, 64f, 32f);
        AddBox(primitive, world, 4f, -1f, -12f, 1f, 3f, 1f, 22f, 0f, 64f, 32f);
        // Body + Udder
        var bodyRot = PartRotation(0f, 5f, 2f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -6f, -5f, -5f, 12f, 18f, 10f, 18f, 4f, 64f, 32f);
        AddBox(primitive, bodyRot, -2f, 7f, -6f, 4f, 6f, 1f, 52f, 0f, 64f, 32f);
        // 4 Legs
        AddBox(primitive, world, -6f, 12f, 5f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 2f, 12f, 5f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, -6f, 12f, -7f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 2f, 12f, -7f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
    }

    private static void BuildChicken(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Beak + Wattle
        AddBox(primitive, world, -2f, 9f, -6f, 4f, 6f, 3f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -2f, 11f, -8f, 4f, 2f, 2f, 14f, 0f, 64f, 32f);
        AddBox(primitive, world, -1f, 13f, -7f, 2f, 2f, 2f, 14f, 4f, 64f, 32f);
        // Body
        var bodyRot = PartRotation(0f, 16f, 0f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -3f, 12f, -3f, 6f, 8f, 6f, 0f, 9f, 64f, 32f);
        // Wings
        AddBox(primitive, world, -4f, 13f, -3f, 1f, 4f, 6f, 24f, 13f, 64f, 32f);
        AddBox(primitive, world, 3f, 13f, -3f, 1f, 4f, 6f, 24f, 13f, 64f, 32f);
        // Legs
        AddBox(primitive, world, -3f, 19f, -2f, 3f, 5f, 3f, 26f, 0f, 64f, 32f);
        AddBox(primitive, world, 0f, 19f, -2f, 3f, 5f, 3f, 26f, 0f, 64f, 32f);
    }

    private static void BuildSheepBody(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head
        AddBox(primitive, world, -3f, 2f, -14f, 6f, 6f, 8f, 0f, 0f, 64f, 32f);
        // Body
        var bodyRot = PartRotation(0f, 5f, 2f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -4f, -5f, -5f, 8f, 16f, 6f, 28f, 8f, 64f, 32f);
        // 4 Legs
        AddBox(primitive, world, -5f, 12f, 5f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 1f, 12f, 5f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, -5f, 12f, -7f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 1f, 12f, -7f, 4f, 12f, 4f, 0f, 16f, 64f, 32f);
    }

    private static void BuildSheepWool(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -3f, 2f, -12f, 6f, 6f, 6f, 0f, 0f, 64f, 32f, inflate: 0.6f);
        var bodyRot = PartRotation(0f, 5f, 2f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -4f, -5f, -5f, 8f, 16f, 6f, 28f, 8f, 64f, 32f, inflate: 1.75f);
        AddBox(primitive, world, -5f, 12f, 5f, 4f, 6f, 4f, 0f, 16f, 64f, 32f, inflate: 0.5f);
        AddBox(primitive, world, 1f, 12f, 5f, 4f, 6f, 4f, 0f, 16f, 64f, 32f, inflate: 0.5f);
        AddBox(primitive, world, -5f, 12f, -7f, 4f, 6f, 4f, 0f, 16f, 64f, 32f, inflate: 0.5f);
        AddBox(primitive, world, 1f, 12f, -7f, 4f, 6f, 4f, 0f, 16f, 64f, 32f, inflate: 0.5f);
    }

    private static void BuildRabbit(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Nose + Ears
        AddBox(primitive, world, -2.5f, 12f, -6f, 5f, 4f, 5f, 32f, 0f, 64f, 32f);
        AddBox(primitive, world, -0.5f, 13.5f, -6.5f, 1f, 1f, 1f, 32f, 9f, 64f, 32f);
        AddBox(primitive, world, -2.5f, 7f, -2f, 2f, 5f, 1f, 52f, 0f, 64f, 32f);
        AddBox(primitive, world, 0.5f, 7f, -2f, 2f, 5f, 1f, 58f, 0f, 64f, 32f);
        // Body + Tail
        AddBox(primitive, world, -3f, 15f, -3f, 6f, 5f, 10f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -1.5f, 16f, 7f, 3f, 3f, 2f, 52f, 6f, 64f, 32f);
        // Front legs
        AddBox(primitive, world, -3f, 17f, -2f, 2f, 7f, 2f, 8f, 15f, 64f, 32f);
        AddBox(primitive, world, 1f, 17f, -2f, 2f, 7f, 2f, 0f, 15f, 64f, 32f);
        // Haunches + Rear feet
        AddBox(primitive, world, -3.5f, 19f, 2f, 2f, 4f, 5f, 30f, 15f, 64f, 32f);
        AddBox(primitive, world, 1.5f, 19f, 2f, 2f, 4f, 5f, 16f, 15f, 64f, 32f);
        AddBox(primitive, world, -3.5f, 23f, 1f, 2f, 1f, 7f, 26f, 24f, 64f, 32f);
        AddBox(primitive, world, 1.5f, 23f, 1f, 2f, 1f, 7f, 8f, 24f, 64f, 32f);
    }

    private static void BuildWolf(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Snout + Ears
        AddBox(primitive, world, -3f, 10.5f, -10f, 6f, 6f, 4f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -1.5f, 13.5f, -13f, 3f, 3f, 4f, 0f, 10f, 64f, 32f);
        AddBox(primitive, world, -3f, 8.5f, -8f, 2f, 2f, 1f, 16f, 14f, 64f, 32f);
        AddBox(primitive, world, 1f, 8.5f, -8f, 2f, 2f, 1f, 16f, 14f, 64f, 32f);
        // Mane + Body
        var bodyRot = PartRotation(0f, 14f, 2f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -4f, 6f, -3f, 8f, 6f, 7f, 21f, 0f, 64f, 32f);
        AddBox(primitive, bodyRot, -3f, 12f, -3f, 6f, 9f, 6f, 18f, 14f, 64f, 32f);
        // Tail
        AddBox(primitive, world, -1f, 12f, 8f, 2f, 8f, 2f, 9f, 18f, 64f, 32f);
        // 4 Legs
        AddBox(primitive, world, -2.5f, 16f, 6f, 2f, 8f, 2f, 0f, 18f, 64f, 32f);
        AddBox(primitive, world, 0.5f, 16f, 6f, 2f, 8f, 2f, 0f, 18f, 64f, 32f);
        AddBox(primitive, world, -2.5f, 16f, -5f, 2f, 8f, 2f, 0f, 18f, 64f, 32f);
        AddBox(primitive, world, 0.5f, 16f, -5f, 2f, 8f, 2f, 0f, 18f, 64f, 32f);
    }

    private static void BuildLlama(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Snout + Neck + Ears
        AddBox(primitive, world, -2f, -7f, -16f, 4f, 4f, 9f, 0f, 0f, 128f, 64f);
        AddBox(primitive, world, -4f, -9f, -12f, 8f, 18f, 6f, 0f, 14f, 128f, 64f);
        AddBox(primitive, world, -4f, -12f, -10f, 3f, 3f, 2f, 17f, 0f, 128f, 64f);
        AddBox(primitive, world, 1f, -12f, -10f, 3f, 3f, 2f, 17f, 0f, 128f, 64f);
        // Body
        var bodyRot = PartRotation(0f, 5f, 2f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -6f, -5f, -5f, 12f, 18f, 10f, 29f, 0f, 128f, 64f);
        // 4 Legs
        AddBox(primitive, world, -5.5f, 10f, 4f, 4f, 14f, 4f, 29f, 29f, 128f, 64f);
        AddBox(primitive, world, 1.5f, 10f, 4f, 4f, 14f, 4f, 29f, 29f, 128f, 64f);
        AddBox(primitive, world, -5.5f, 10f, -7f, 4f, 14f, 4f, 29f, 29f, 128f, 64f);
        AddBox(primitive, world, 1.5f, 10f, -7f, 4f, 14f, 4f, 29f, 29f, 128f, 64f);
    }

    private static void BuildIronGolem(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Nose
        AddBox(primitive, world, -4f, -19f, -7.5f, 8f, 10f, 8f, 0f, 0f, 128f, 128f);
        AddBox(primitive, world, -1f, -12f, -9.5f, 2f, 4f, 2f, 24f, 0f, 128f, 128f);
        // Torso + Waist
        AddBox(primitive, world, -9f, -9f, -6f, 18f, 12f, 11f, 0f, 40f, 128f, 128f);
        AddBox(primitive, world, -4.5f, 3f, -3f, 9f, 5f, 6f, 0f, 70f, 128f, 128f);
        // Arms
        AddBox(primitive, world, -13f, -9.5f, -3f, 4f, 30f, 6f, 60f, 21f, 128f, 128f);
        AddBox(primitive, world, 9f, -9.5f, -3f, 4f, 30f, 6f, 60f, 58f, 128f, 128f);
        // Legs
        AddBox(primitive, world, -7.5f, 8f, -3f, 6f, 16f, 5f, 37f, 0f, 128f, 128f);
        AddBox(primitive, world, 1.5f, 8f, -3f, 6f, 16f, 5f, 60f, 0f, 128f, 128f);
    }

    private static void BuildSnowGolem(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head
        AddBox(primitive, world, -4f, -4f, -4f, 8f, 8f, 8f, 0f, 0f, 64f, 64f);
        // Upper body
        AddBox(primitive, world, -5f, 4f, -5f, 10f, 10f, 10f, 0f, 16f, 64f, 64f);
        // Lower body
        AddBox(primitive, world, -6f, 14f, -6f, 12f, 10f, 12f, 0f, 36f, 64f, 64f);
        // Arms
        AddBox(primitive, world, -14f, 6f, -1f, 9f, 2f, 2f, 32f, 0f, 64f, 64f);
        AddBox(primitive, world, 5f, 6f, -1f, 9f, 2f, 2f, 32f, 0f, 64f, 64f);
    }

    private static void BuildHumanoid(MeshPrimitive.Builder primitive, Matrix4x4 world, float textureW, float textureH, bool armsRaised, bool isSlim = false, bool includeOverlay = false)
    {
        var armW = isSlim ? 3f : 4f;
        // Head
        AddBox(primitive, world, -4f, -8f, -4f, 8f, 8f, 8f, 0f, 0f, textureW, textureH);
        // Body
        AddBox(primitive, world, -4f, 0f, -2f, 8f, 12f, 4f, 16f, 16f, textureW, textureH);
        // Arms
        if (armsRaised)
        {
            var armRot = PartRotation(0f, 2f, 0f, -90f, 0f, 0f) * world;
            AddBox(primitive, armRot, -4f - armW, 0f, -2f, armW, 12f, 4f, 40f, 16f, textureW, textureH);
            AddBox(primitive, armRot, 4f, 0f, -2f, armW, 12f, 4f, 40f, 16f, textureW, textureH);
        }
        else
        {
            AddBox(primitive, world, -4f - armW, 0f, -2f, armW, 12f, 4f, 40f, 16f, textureW, textureH);
            AddBox(primitive, world, 4f, 0f, -2f, armW, 12f, 4f, 32f, 48f, textureW, textureH);
        }

        // Legs
        AddBox(primitive, world, -4f, 12f, -2f, 4f, 12f, 4f, 0f, 16f, textureW, textureH);
        AddBox(primitive, world, 0f, 12f, -2f, 4f, 12f, 4f, 16f, 48f, textureW, textureH);

        // Second skin layer for 64x64 player skins
        if (includeOverlay && textureH >= 64f)
        {
            AddBox(primitive, world, -4f, -8f, -4f, 8f, 8f, 8f, 32f, 0f, textureW, textureH, inflate: 0.5f);
            AddBox(primitive, world, -4f, 0f, -2f, 8f, 12f, 4f, 16f, 32f, textureW, textureH, inflate: 0.25f);
            AddBox(primitive, world, -4f - armW, 0f, -2f, armW, 12f, 4f, 40f, 32f, textureW, textureH, inflate: 0.25f);
            AddBox(primitive, world, 4f, 0f, -2f, armW, 12f, 4f, 48f, 48f, textureW, textureH, inflate: 0.25f);
            AddBox(primitive, world, -4f, 12f, -2f, 4f, 12f, 4f, 0f, 32f, textureW, textureH, inflate: 0.25f);
            AddBox(primitive, world, 0f, 12f, -2f, 4f, 12f, 4f, 0f, 48f, textureW, textureH, inflate: 0.25f);
        }
    }

    private static void BuildSkeleton(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -4f, -8f, -4f, 8f, 8f, 8f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -4f, 0f, -2f, 8f, 12f, 4f, 16f, 16f, 64f, 32f);
        AddBox(primitive, world, -6f, 0f, -1f, 2f, 12f, 2f, 40f, 16f, 64f, 32f);
        AddBox(primitive, world, 4f, 0f, -1f, 2f, 12f, 2f, 40f, 16f, 64f, 32f);
        AddBox(primitive, world, -3f, 12f, -1f, 2f, 12f, 2f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 1f, 12f, -1f, 2f, 12f, 2f, 0f, 16f, 64f, 32f);
    }

    private static void BuildWitch(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -4f, -10f, -4f, 8f, 10f, 8f, 0f, 0f, 64f, 128f);
        AddBox(primitive, world, -1f, -3f, -6f, 2f, 4f, 2f, 24f, 0f, 64f, 128f);
        // 4-tier witch hat
        AddBox(primitive, world, -5f, -10.03f, -5f, 10f, 2f, 10f, 0f, 64f, 64f, 128f);
        AddBox(primitive, world, -3.25f, -14.03f, -3f, 7f, 4f, 7f, 0f, 76f, 64f, 128f);
        AddBox(primitive, world, -1.5f, -18.03f, -1f, 4f, 4f, 4f, 0f, 87f, 64f, 128f);
        AddBox(primitive, world, 0.25f, -20.03f, 1f, 1f, 2f, 1f, 0f, 95f, 64f, 128f, inflate: 0.25f);
        // Body + Robe
        AddBox(primitive, world, -4f, 0f, -3f, 8f, 12f, 6f, 16f, 20f, 64f, 128f);
        AddBox(primitive, world, -4f, 0f, -3f, 8f, 20f, 6f, 0f, 38f, 64f, 128f, inflate: 0.5f);
        // Arms
        var armsRot = PartRotation(0f, 3f, -1f, -42.97f, 0f, 0f) * world;
        AddBox(primitive, armsRot, -8f, 1f, -3f, 4f, 8f, 4f, 44f, 22f, 64f, 128f);
        AddBox(primitive, armsRot, 4f, 1f, -3f, 4f, 8f, 4f, 44f, 22f, 64f, 128f);
        AddBox(primitive, armsRot, -4f, 5f, -3f, 8f, 4f, 4f, 40f, 38f, 64f, 128f);
        // Legs
        AddBox(primitive, world, -4f, 12f, -2f, 4f, 12f, 4f, 0f, 22f, 64f, 128f);
        AddBox(primitive, world, 0f, 12f, -2f, 4f, 12f, 4f, 0f, 22f, 64f, 128f);
    }

    private static void BuildCreeper(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -4f, -2f, -4f, 8f, 8f, 8f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -4f, 6f, -2f, 8f, 12f, 4f, 16f, 16f, 64f, 32f);
        AddBox(primitive, world, -4f, 18f, 2f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 0f, 18f, 2f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, -4f, 18f, -6f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, 0f, 18f, -6f, 4f, 6f, 4f, 0f, 16f, 64f, 32f);
    }

    private static void BuildSpider(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head, Neck, Abdomen
        AddBox(primitive, world, -4f, 11f, -11f, 8f, 8f, 8f, 32f, 4f, 64f, 32f);
        AddBox(primitive, world, -3f, 12f, -3f, 6f, 6f, 6f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -5f, 11f, 3f, 10f, 8f, 12f, 0f, 12f, 64f, 32f);
        // 8 Legs
        float[] zOffsets = [-1f, 0f, 1f, 2f];
        float[] yAngles = [45f, 22.5f, -22.5f, -45f];
        float[] zTilts = [45f, 33.3f, 33.3f, 45f];
        for (var i = 0; i < 4; i++)
        {
            var leftRot = PartRotation(4f, 15f, zOffsets[i], 0f, -yAngles[i], -zTilts[i]) * world;
            AddBox(primitive, leftRot, 3f, 14f, zOffsets[i] - 1f, 16f, 2f, 2f, 18f, 0f, 64f, 32f);

            var rightRot = PartRotation(-4f, 15f, zOffsets[i], 0f, yAngles[i], zTilts[i]) * world;
            AddBox(primitive, rightRot, -19f, 14f, zOffsets[i] - 1f, 16f, 2f, 2f, 18f, 0f, 64f, 32f);
        }
    }

    private static void BuildSlime(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Inner core + outer gel cube
        AddBox(primitive, world, -3f, 17f, -3f, 6f, 6f, 6f, 0f, 16f, 64f, 32f);
        AddBox(primitive, world, -4f, 16f, -4f, 8f, 8f, 8f, 0f, 0f, 64f, 32f);
    }

    private static void BuildSquid(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -6f, 0f, -6f, 12f, 16f, 12f, 0f, 0f, 64f, 32f, inflate: 0.02f);
        for (var i = 0; i < 8; i++)
        {
            var angle = i * float.Pi * 2f / 8f;
            var tx = float.Cos(angle) * 5f;
            var tz = float.Sin(angle) * 5f;
            var yawDeg = float.RadiansToDegrees(i * -float.Pi * 2f / 8f + float.Pi * 0.5f);
            var tentRot = PartRotation(tx, 15f, tz, 0f, yawDeg, 0f) * world;
            AddBox(primitive, tentRot, tx - 1f, 15f, tz - 1f, 2f, 18f, 2f, 48f, 0f, 64f, 32f);
        }
    }

    private static void BuildOcelot(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Nose + Ears
        AddBox(primitive, world, -2.5f, 13f, -12f, 5f, 4f, 5f, 0f, 0f, 64f, 32f);
        AddBox(primitive, world, -1.5f, 15f, -13f, 3f, 2f, 2f, 0f, 24f, 64f, 32f);
        AddBox(primitive, world, -2f, 12f, -9f, 1f, 1f, 2f, 0f, 10f, 64f, 32f);
        AddBox(primitive, world, 1f, 12f, -9f, 1f, 1f, 2f, 6f, 10f, 64f, 32f);
        // Body
        var bodyRot = PartRotation(0f, 12f, -10f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -2f, 15f, -18f, 4f, 16f, 6f, 20f, 0f, 64f, 32f);
        // Tail
        var tail1Rot = PartRotation(0f, 15f, 8f, 51.57f, 0f, 0f) * world;
        AddBox(primitive, tail1Rot, -0.5f, 15f, 8f, 1f, 8f, 1f, 0f, 15f, 64f, 32f);
        AddBox(primitive, world, -0.5f, 20f, 14f, 1f, 8f, 1f, 4f, 15f, 64f, 32f);
        // Legs
        AddBox(primitive, world, 0.1f, 18f, 6f, 2f, 6f, 2f, 8f, 13f, 64f, 32f);
        AddBox(primitive, world, -2.1f, 18f, 6f, 2f, 6f, 2f, 8f, 13f, 64f, 32f);
        AddBox(primitive, world, 0.2f, 14.1f, -5f, 2f, 10f, 2f, 40f, 0f, 64f, 32f);
        AddBox(primitive, world, -2.2f, 14.1f, -5f, 2f, 10f, 2f, 40f, 0f, 64f, 32f);
    }

    private static void BuildParrot(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Body
        var bodyWorld = PartRotation(0f, 16.5f, -3.0f, 28.29f, 0f, 0f) * world;
        AddBox(primitive, bodyWorld, -1.5f, 16.5f, -4.5f, 3f, 6f, 3f, 2f, 8f, 32f, 32f);

        // Tail
        var tailWorld = PartRotation(0f, 21.07f, 1.16f, 58.15f, 0f, 0f) * world;
        AddBox(primitive, tailWorld, -1.5f, 20.07f, 0.16f, 3f, 4f, 1f, 22f, 1f, 32f, 32f);

        // Wings
        var leftWingWorld = PartRotation(1.5f, 16.94f, -2.76f, -40.0f, 180f, 0f) * world;
        AddBox(primitive, leftWingWorld, 1.0f, 16.94f, -4.26f, 1f, 5f, 3f, 19f, 8f, 32f, 32f);
        var rightWingWorld = PartRotation(-1.5f, 16.94f, -2.76f, -40.0f, 180f, 0f) * world;
        AddBox(primitive, rightWingWorld, -2.0f, 16.94f, -4.26f, 1f, 5f, 3f, 19f, 8f, 32f, 32f);

        // Head
        const float hx = 0f;
        const float hy = 15.69f;
        const float hz = -2.76f;
        AddBox(primitive, world, hx - 1f, hy - 1.5f, hz - 1f, 2f, 3f, 2f, 2f, 2f, 32f, 32f);
        AddBox(primitive, world, hx - 1f, hy - 2.5f, hz - 3.0f, 2f, 1f, 4f, 10f, 0f, 32f, 32f);
        // Beak
        AddBox(primitive, world, hx - 0.5f, hy - 1.5f, hz - 2.0f, 1f, 2f, 1f, 11f, 7f, 32f, 32f);
        AddBox(primitive, world, hx - 0.5f, hy - 1.75f, hz - 2.95f, 1f, 2f, 1f, 16f, 7f, 32f, 32f);
        // Feather
        var featherWorld = PartRotation(hx, hy - 2.15f, hz + 0.15f, -12.69f, 0f, 0f) * world;
        AddBox(primitive, featherWorld, hx, hy - 6.15f, hz - 1.85f, 0.01f, 5f, 4f, 2f, 18f, 32f, 32f);

        // Legs
        AddBox(primitive, world, 0.5f, 22.0f, -1.55f, 1f, 2f, 1f, 14f, 18f, 32f, 32f);
        AddBox(primitive, world, -1.5f, 22.0f, -1.55f, 1f, 2f, 1f, 14f, 18f, 32f, 32f);
    }

    private static void BuildPolarBear(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        // Head + Mouth + Ears
        AddBox(primitive, world, -3.5f, 7f, -19f, 7f, 7f, 7f, 0f, 0f, 128f, 64f);
        AddBox(primitive, world, -2.5f, 11f, -22f, 5f, 3f, 3f, 0f, 44f, 128f, 64f);
        AddBox(primitive, world, -4.5f, 6f, -17f, 2f, 2f, 1f, 26f, 0f, 128f, 64f);
        AddBox(primitive, world, 2.5f, 6f, -17f, 2f, 2f, 1f, 26f, 0f, 128f, 64f);
        // Body
        var bodyRot = PartRotation(-2f, 9f, 12f, 90f, 0f, 0f) * world;
        AddBox(primitive, bodyRot, -7f, -4f, 5f, 14f, 14f, 11f, 0f, 19f, 128f, 64f);
        AddBox(primitive, bodyRot, -6f, -16f, 5f, 12f, 12f, 10f, 39f, 0f, 128f, 64f);
        // Legs
        AddBox(primitive, world, -6.5f, 14f, 4f, 4f, 10f, 8f, 50f, 22f, 128f, 64f);
        AddBox(primitive, world, 2.5f, 14f, 4f, 4f, 10f, 8f, 50f, 22f, 128f, 64f);
        AddBox(primitive, world, -5.5f, 14f, -10f, 4f, 10f, 6f, 50f, 40f, 128f, 64f);
        AddBox(primitive, world, 1.5f, 14f, -10f, 4f, 10f, 6f, 50f, 40f, 128f, 64f);
    }

    private static void BuildSalmon(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -1.5f, 17.5f, 0f, 3f, 5f, 8f, 0f, 0f, 32f, 32f);
        AddBox(primitive, world, -1.5f, 17.5f, 8f, 3f, 5f, 8f, 0f, 13f, 32f, 32f);
        AddBox(primitive, world, -1f, 18f, -3f, 2f, 4f, 3f, 22f, 0f, 32f, 32f);
        AddBox(primitive, world, 0f, 17.5f, 16f, 0.01f, 5f, 6f, 20f, 10f, 32f, 32f);
        AddBox(primitive, world, 0f, 15.5f, 5f, 0.01f, 2f, 3f, 2f, 1f, 32f, 32f);
        AddBox(primitive, world, 0f, 15.5f, 7f, 0.01f, 2f, 4f, 0f, 2f, 32f, 32f);
    }

    private static void BuildTropicalFish(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        AddBox(primitive, world, -1f, 20.5f, -3f, 2f, 3f, 6f, 0f, 0f, 32f, 32f);
        AddBox(primitive, world, 0f, 20.5f, 3f, 0.01f, 3f, 6f, 22f, -6f, 32f, 32f);
        AddBox(primitive, world, 0f, 17.5f, -3f, 0.01f, 3f, 6f, 10f, -5f, 32f, 32f);
    }

    private static void BuildMinecart(MeshPrimitive.Builder primitive, Matrix4x4 world)
    {
        var bottomRot = PartRotation(0f, 22f, 0f, 90f, 0f, 0f) * world;
        AddBox(primitive, bottomRot, -10f, 14f, -1f, 20f, 16f, 2f, 0f, 10f, 64f, 32f);

        var frontRot = PartRotation(-9f, 22f, 0f, 0f, 270f, 0f) * world;
        AddBox(primitive, frontRot, -17f, 13f, -1f, 16f, 8f, 2f, 0f, 0f, 64f, 32f);

        var backRot = PartRotation(9f, 22f, 0f, 0f, 90f, 0f) * world;
        AddBox(primitive, backRot, 1f, 13f, -1f, 16f, 8f, 2f, 0f, 0f, 64f, 32f);

        var leftRot = PartRotation(0f, 22f, -7f, 0f, 180f, 0f) * world;
        AddBox(primitive, leftRot, -8f, 13f, -8f, 16f, 8f, 2f, 0f, 0f, 64f, 32f);

        AddBox(primitive, world, -8f, 13f, 6f, 16f, 8f, 2f, 0f, 0f, 64f, 32f);
    }

    private static Matrix4x4 PartRotation(float px, float py, float pz, float degX, float degY, float degZ)
    {
        var pivot = new Vector3(px * PixelScale, (24f - py) * PixelScale, pz * PixelScale);
        return Matrix4x4.CreateTranslation(-pivot)
            * Matrix4x4.CreateRotationX(float.DegreesToRadians(-degX))
            * Matrix4x4.CreateRotationY(float.DegreesToRadians(-degY))
            * Matrix4x4.CreateRotationZ(float.DegreesToRadians(degZ))
            * Matrix4x4.CreateTranslation(pivot);
    }

    private static void AddBox(MeshPrimitive.Builder primitive, Matrix4x4 transform, float x, float y, float z, float dx, float dy, float dz, float u, float v, float texW, float texH, float inflate = 0f)
    {
        var minX = (x - inflate) * PixelScale;
        var maxX = (x + dx + inflate) * PixelScale;
        var maxY = (24f - (y - inflate)) * PixelScale;
        var minY = (24f - (y + dy + inflate)) * PixelScale;
        var minZ = (z - inflate) * PixelScale;
        var maxZ = (z + dz + inflate) * PixelScale;

        Vector2 UV(float pu, float pv)
        {
            return new Vector2(pu / texW, pv / texH);
        }

        // Top (+Y)
        AddQuad(primitive, transform,
            new Vector3(minX, maxY, maxZ), new Vector3(maxX, maxY, maxZ),
            new Vector3(maxX, maxY, minZ), new Vector3(minX, maxY, minZ),
            new Vector3(0f, 1f, 0f),
            UV(u + dz, v + dz), UV(u + dz + dx, v + dz), UV(u + dz + dx, v), UV(u + dz, v));

        // Bottom (-Y)
        AddQuad(primitive, transform,
            new Vector3(minX, minY, minZ), new Vector3(maxX, minY, minZ),
            new Vector3(maxX, minY, maxZ), new Vector3(minX, minY, maxZ),
            new Vector3(0f, -1f, 0f),
            UV(u + dz + dx, v), UV(u + dz + dx + dx, v), UV(u + dz + dx + dx, v + dz), UV(u + dz + dx, v + dz));

        // Front (-Z)
        AddQuad(primitive, transform,
            new Vector3(maxX, minY, minZ), new Vector3(minX, minY, minZ),
            new Vector3(minX, maxY, minZ), new Vector3(maxX, maxY, minZ),
            new Vector3(0f, 0f, -1f),
            UV(u + dz + dx, v + dz + dy), UV(u + dz, v + dz + dy), UV(u + dz, v + dz), UV(u + dz + dx, v + dz));

        // Back (+Z)
        AddQuad(primitive, transform,
            new Vector3(minX, minY, maxZ), new Vector3(maxX, minY, maxZ),
            new Vector3(maxX, maxY, maxZ), new Vector3(minX, maxY, maxZ),
            new Vector3(0f, 0f, 1f),
            UV(u + dz + dx + dz + dx, v + dz + dy), UV(u + dz + dx + dz, v + dz + dy), UV(u + dz + dx + dz, v + dz), UV(u + dz + dx + dz + dx, v + dz));

        // Right (-X)
        AddQuad(primitive, transform,
            new Vector3(minX, minY, minZ), new Vector3(minX, minY, maxZ),
            new Vector3(minX, maxY, maxZ), new Vector3(minX, maxY, minZ),
            new Vector3(-1f, 0f, 0f),
            UV(u + dz, v + dz + dy), UV(u, v + dz + dy), UV(u, v + dz), UV(u + dz, v + dz));

        // Left (+X)
        AddQuad(primitive, transform,
            new Vector3(maxX, minY, maxZ), new Vector3(maxX, minY, minZ),
            new Vector3(maxX, maxY, minZ), new Vector3(maxX, maxY, maxZ),
            new Vector3(1f, 0f, 0f),
            UV(u + dz + dx + dz, v + dz + dy), UV(u + dz + dx, v + dz + dy), UV(u + dz + dx, v + dz), UV(u + dz + dx + dz, v + dz));
    }

    private static void AddQuad(MeshPrimitive.Builder primitive, Matrix4x4 transform, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal, Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3)
    {
        var startIndex = primitive.VertexCount;
        var norm = Vector3.Normalize(Vector3.TransformNormal(normal, transform));

        primitive.AddVertex(new MeshVertex(Vector3.Transform(p0, transform), norm, uv0));
        primitive.AddVertex(new MeshVertex(Vector3.Transform(p1, transform), norm, uv1));
        primitive.AddVertex(new MeshVertex(Vector3.Transform(p2, transform), norm, uv2));
        primitive.AddVertex(new MeshVertex(Vector3.Transform(p3, transform), norm, uv3));

        primitive.AddIndex(startIndex + 0);
        primitive.AddIndex(startIndex + 1);
        primitive.AddIndex(startIndex + 2);
        primitive.AddIndex(startIndex + 2);
        primitive.AddIndex(startIndex + 3);
        primitive.AddIndex(startIndex + 0);
    }

    private static bool GetBool(TagCompound tag, string key)
    {
        if (tag.Value.TryGetValue(key, out var value))
        {
            if (value is TagByte @byte)
            {
                return @byte.Value != 0;
            }

            if (value is TagInt @int)
            {
                return @int.Value != 0;
            }
        }

        return false;
    }

    private static int GetInt(TagCompound tag, string key, int defaultValue = 0)
        => tag.Value.TryGetValue(key, out var value) && value is TagInt i ? i.Value : defaultValue;

    private static byte GetByte(TagCompound tag, string key, byte defaultValue = 0)
        => tag.Value.TryGetValue(key, out var value) && value is TagByte b ? b.Value : defaultValue;

    private static string GetString(TagCompound tag, string key)
        => tag.Value.TryGetValue(key, out var value) && value is TagString { Value: not null } s ? s.Value : string.Empty;

    private static string GetSheepDyeHex(byte color) => color switch
    {
        0 => "F9FFFE",
        1 => "F9801D",
        2 => "C74EBD",
        3 => "3AB3DA",
        4 => "FED83D",
        5 => "80C71F",
        6 => "F38BAA",
        7 => "474F52",
        8 => "9D9D97",
        9 => "169C9C",
        10 => "8932B8",
        11 => "3C44AA",
        12 => "835432",
        13 => "5E7C16",
        14 => "B02E26",
        15 => "1D1D21",
        _ => "F9FFFE",
    };
}
