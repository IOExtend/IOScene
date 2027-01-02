using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using IOScene.Formats;

namespace IOScene.Tools.Tests;

public class GlbTextureImportTests
{
    // One-pixel RGB test images created for this test.
    private const string TransparentPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DAAAAEAQEARwbK3gAAAABJRU5ErkJggg==";
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR42mNocFAAAAIkAOGVpLGLAAAAAElFTkSuQmCC";
    private const string Jpeg = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDl6KKK8c/Rz//Z";

    [Theory]
    [InlineData("image/png", Png)]
    [InlineData("image/jpeg", Jpeg)]
    public void Load_ImportsOneImageForTwoTintedMaterials(string mime, string encoded)
    {
        byte[] imageBytes = Convert.FromBase64String(encoded);
        using var input = RewriteGlb(CreateSource(mime, imageBytes), root =>
        {
            var textures = root["textures"]!.AsArray();
            textures.Add(textures[0]!.DeepClone());
            root["materials"]![1]!["pbrMetallicRoughness"]!["baseColorTexture"]!["index"] = 1;
            root["materials"]![0]!["pbrMetallicRoughness"]!.AsObject().Remove("baseColorFactor");
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        Assert.Equal(mime, texture.MimeType);
        Assert.Equal(imageBytes, texture.Data);
        Assert.Equal(1, texture.ScaleX);
        Assert.Equal(1, texture.ScaleY);
        Assert.Equal(2, scene.Materials.Count);
        Assert.All(scene.Materials, m => Assert.Equal(texture.Id, m.TextureId));
        Assert.Equal(RgbaColor.White, scene.Materials[0].Color);
        Assert.Equal(new RgbaColor(128, 64, 32), scene.Materials[1].Color);
        Assert.All(scene.Geometries, g => Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], g.UVs));
    }

    [Theory]
    [InlineData("image/png", Png, false, false)]
    [InlineData("image/jpeg", Jpeg, true, true)]
    [InlineData("image/png", TransparentPng, true, false)]
    public void Load_ImportsDataUriImageAndReexportsItAsAnEmbeddedView(string mime, string encoded, bool declareMime, bool escapePayload)
    {
        byte[] bytes = Convert.FromBase64String(encoded);
        using var input = RewriteGlb(CreateSource(mime, bytes), root =>
        {
            var image = root["images"]![0]!.AsObject();
            image.Remove("bufferView");
            if (!declareMime) image.Remove("mimeType");
            image["uri"] = $"data:{mime};base64,{(escapePayload ? Uri.EscapeDataString(encoded) : encoded)}";
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        Assert.Equal(mime, texture.MimeType);
        Assert.Equal(bytes, texture.Data);
        Assert.All(scene.Materials, material => Assert.Equal(texture.Id, material.TextureId));
        Assert.All(scene.Geometries, geometry =>
            Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], geometry.UVs));

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        var reopened = GlbSceneReader.Load(output);
        Assert.Equal(bytes, Assert.Single(reopened.Textures).Data);
    }

    [Theory]
    [InlineData("data:image/png;base64,", null)]
    [InlineData("data:image/png;base64,invalid!", null)]
    [InlineData("data:image/gif;base64,R0lGODlh", null)]
    [InlineData("data:image/png;base64," + Png, "image/jpeg")]
    [InlineData("data:image/png;base64;name=texture.png," + Png, null)]
    [InlineData("data:image/png;name=;base64," + Png, null)]
    [InlineData("data:image/png;=texture.png;base64," + Png, null)]
    [InlineData("data:image/png;name;base64," + Png, null)]
    [InlineData("data:image/png;name=texture#part;base64," + Png, null)]
    [InlineData("data:image%2Fpng;base64," + Png, null)]
    [InlineData("textures/colour.png", null)]
    [InlineData("https://example.invalid/colour.png", null)]
    public void Load_LeavesUnsupportedImageUrisUntextured(string uri, string? mime)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var image = root["images"]![0]!.AsObject();
            image.Remove("bufferView");
            image.Remove("mimeType");
            if (mime is not null) image["mimeType"] = mime;
            image["uri"] = uri;
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, material => Assert.Null(material.TextureId));
        Assert.All(scene.Geometries, geometry => Assert.NotNull(geometry.UVs));
    }

    [Theory]
    [InlineData("data:image/png;name=texture.png;base64,", "image/png", Png)]
    [InlineData("data:image/png;name=texture%23part;base64,", "image/png", Png)]
    [InlineData("data:image/jpeg;name=texture.jpg;base64,", "image/jpeg", Jpeg)]
    [InlineData("data:image/p%6Eg;name=texture.png;base64,", "image/png", Png)]
    [InlineData("data:image/p%6Eg;base64,", "image/png", Png)]
    [InlineData("data:image/png;base64,", "image/png", Png, "#part,2")]
    public void Load_ImportsDataUriWithParametersEscapesOrFragment(string prefix, string mime, string encoded, string fragment = "")
    {
        byte[] bytes = Convert.FromBase64String(encoded);
        using var input = RewriteGlb(CreateSource(mime, bytes), root =>
        {
            var image = root["images"]![0]!.AsObject();
            image.Remove("bufferView");
            image.Remove("mimeType");
            image["uri"] = prefix + encoded + fragment;
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        Assert.Equal(mime, texture.MimeType);
        Assert.Equal(bytes, texture.Data);
        Assert.All(scene.Materials, m => Assert.Equal(texture.Id, m.TextureId));
    }

    [Theory]
    [InlineData("uri")]
    [InlineData("declaredMimeType")]
    [InlineData("bufferViewMimeType")]
    public void Load_KeepsGeometryUntexturedWhenAnImageStringCannotBeRead(string field)
    {
        // A lone surrogate written as a JSON escape cannot be read back as text. The marker is replaced
        // after serialisation, because a lone surrogate in a C# string would be re-encoded as U+FFFD.
        const string marker = "SURROGATE";
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var image = root["images"]![0]!.AsObject();
            if (field == "bufferViewMimeType")
            {
                image["mimeType"] = "image/png" + marker;
                return;
            }
            image.Remove("bufferView");
            image.Remove("mimeType");
            image["uri"] = field == "uri"
                ? "data:image/png;name=" + marker + ".png;base64," + Png
                : "data:image/png;base64," + Png;
            if (field == "declaredMimeType") image["mimeType"] = "image/png" + marker;
        }, json => json.Replace(marker, "\\uD800"));

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
        Assert.All(scene.Geometries, g => Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], g.UVs));
    }

    [Theory]
    [InlineData("textures/colour.png", "bufferV", false)]
    [InlineData("data:image/png;base64," + Png, "bufferV", false)]
    [InlineData("data:image/png;base64," + Png, "mimeTyp", false)]
    [InlineData(null, "u", false)]
    [InlineData(null, "mimeTyp", false)]
    [InlineData(null, "byteLengt", true)]
    public void Load_KeepsGeometryUntexturedWhenAnImagePropertyNameCannotBeRead(string? uri, string start, bool onView)
    {
        // A lookup throws when it compares a name that begins like its own and ends in a lone surrogate.
        // The added property comes last, so the lookup meets it before the property it wants.
        const string marker = "SURROGATE";
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var image = root["images"]![0]!.AsObject();
            var owner = onView ? root["bufferViews"]![image["bufferView"]!.GetValue<int>()]!.AsObject() : image;
            if (uri is not null)
            {
                image.Remove("bufferView");
                image.Remove("mimeType");
                image["uri"] = uri;
            }
            owner[start + marker] = 3;
        }, json => json.Replace(marker, "\\uD800"));

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
        Assert.All(scene.Geometries, g => Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], g.UVs));
    }

    [Theory]
    [InlineData("alphaMod", false)]
    [InlineData("alphaMode", true)]
    public void Load_KeepsGeometryUntexturedWhenADataUriImageMeetsAnUnreadableAlphaMode(string text, bool isValue)
    {
        // An unreadable alpha mode must not prevent import of the surrounding geometry.
        const string marker = "SURROGATE";
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var image = root["images"]![0]!.AsObject();
            image.Remove("bufferView");
            image.Remove("mimeType");
            image["uri"] = "data:image/png;base64," + Png;
            foreach (var material in root["materials"]!.AsArray())
            {
                material!["pbrMetallicRoughness"]!.AsObject().Remove("baseColorFactor");
                if (isValue) material[text] = "OPAQU" + marker;
                else material[text + marker] = 3;
            }
        }, json => json.Replace(marker, "\\uD800"));

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
        Assert.All(scene.Geometries, g => Assert.Equal([new(0, 0), new(1, 0), new(0, 1)], g.UVs));
    }

    [Theory]
    [InlineData("data:image/jpeg;base64," + Png, false)]
    [InlineData("data:image/jpeg;base64," + Png, true)]
    [InlineData("data:image/png;base64," + Jpeg, false)]
    [InlineData("data:image/png;base64," + Jpeg, true)]
    public void Load_KeepsGeometryUntexturedWhenDataUriLabelDoesNotMatchTheBytes(string uri, bool blend)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var image = root["images"]![0]!.AsObject();
            image.Remove("bufferView");
            image.Remove("mimeType");
            image["uri"] = uri;
            if (blend)
                foreach (var material in root["materials"]!.AsArray())
                    material!.AsObject()["alphaMode"] = "BLEND";
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, material => Assert.Null(material.TextureId));
        Assert.All(scene.Geometries, geometry => Assert.NotNull(geometry.UVs));
    }

    [Fact]
    public void Load_DoesNotBindTexturesToTheImplicitMaterial()
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
            root["meshes"]![0]!["primitives"]![0]!.AsObject().Remove("material"));

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var defaultMaterial = Assert.Single(scene.Materials, m => m.Id == scene.Instances[0].MaterialId);
        var texturedMaterial = Assert.Single(scene.Materials, m => m.Id == scene.Instances[1].MaterialId);
        Assert.Null(defaultMaterial.TextureId);
        Assert.Equal(1, defaultMaterial.Metalness);
        Assert.Equal(Assert.Single(scene.Textures).Id, texturedMaterial.TextureId);
        Assert.All(scene.Geometries, g => Assert.NotNull(g.UVs));
    }

    [Theory]
    [InlineData("clamp")]
    [InlineData("mirror")]
    [InlineData("missing alternate UV")]
    public void Load_KeepsGeometryWithoutBindingUnsupportedTexture(string option)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            if (option is "clamp" or "mirror")
            {
                root["samplers"] = new JsonArray(new JsonObject { ["wrapS"] = option == "clamp" ? 33071 : 33648 });
                root["textures"]![0]!["sampler"] = 0;
            }
            else
            {
                foreach (var m in root["materials"]!.AsArray())
                    m!["pbrMetallicRoughness"]!["baseColorTexture"]!["texCoord"] = 1;
            }
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
        Assert.All(scene.Geometries, g => Assert.NotNull(g.UVs));
    }

    [Fact]
    public void Load_ImplicitZeroUvAccessorCanStillUseAnEmbeddedImage()
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            int uvIndex = root["meshes"]![0]!["primitives"]![0]!["attributes"]!["TEXCOORD_0"]!.GetValue<int>();
            var uv = root["accessors"]![uvIndex]!.AsObject();
            uv.Remove("bufferView");
            uv.Remove("byteOffset");
        });

        var scene = GlbSceneReader.Load(input);
        var tex = Assert.Single(scene.Textures);
        Assert.Equal(tex.Id, scene.Materials[0].TextureId);
        Assert.Equal([new(0, 1), new(0, 1), new(0, 1)], scene.Geometries[0].UVs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_AnUnrepresentableUvChannelDoesNotBindTheSharedImageToThatPrimitive(bool hasOtherUvs)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var p = root["meshes"]![1]!["primitives"]![0]!;
            p["material"] = 0;
            if (hasOtherUvs)
            {
                root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!["texCoord"] = 1;
                var attrs = root["meshes"]![0]!["primitives"]![0]!["attributes"]!;
                attrs["TEXCOORD_1"] = attrs["TEXCOORD_0"]!.DeepClone();
            }
            else
            {
                p["attributes"]!.AsObject().Remove("TEXCOORD_0");
            }
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        var withUvs = scene.Instances[0];
        var withoutUvs = scene.Instances[1];
        Assert.NotNull(scene.Geometries[withUvs.GeometryId].UVs);
        Assert.Equal(hasOtherUvs, scene.Geometries[withoutUvs.GeometryId].UVs is not null);
        var textured = Assert.Single(scene.Materials, m => m.Id == withUvs.MaterialId);
        var fallback = Assert.Single(scene.Materials, m => m.Id == withoutUvs.MaterialId);
        Assert.Equal(texture.Id, textured.TextureId);
        Assert.Null(fallback.TextureId);
        Assert.Equal(textured.Color, fallback.Color);
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        Assert.True(output.Length > 0);
    }

    [Fact]
    public void Load_AnUnsupportedSelectedUvAccessorLeavesThatPrimitiveUntextured()
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!["texCoord"] = 1;
            root["meshes"]![1]!["primitives"]![0]!["material"] = 0;
            var accessors = root["accessors"]!.AsArray();
            var supported = root["meshes"]![0]!["primitives"]![0]!["attributes"]!;
            supported["TEXCOORD_1"] = supported["TEXCOORD_0"]!.DeepClone();
            var unsupported = root["meshes"]![1]!["primitives"]![0]!["attributes"]!;
            // A 32-bit integer coordinate has no meaning for a texture, so that set cannot be sampled.
            var invalidSet = accessors[unsupported["TEXCOORD_0"]!.GetValue<int>()]!.DeepClone();
            invalidSet["componentType"] = 5125;
            unsupported["TEXCOORD_1"] = accessors.Count;
            accessors.Add(invalidSet);
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var texture = Assert.Single(scene.Textures);
        var textured = Assert.Single(scene.Materials, m => m.Id == scene.Instances[0].MaterialId);
        var fallback = Assert.Single(scene.Materials, m => m.Id == scene.Instances[1].MaterialId);
        Assert.NotEqual(textured.Id, fallback.Id);
        Assert.Equal(texture.Id, textured.TextureId);
        Assert.Null(fallback.TextureId);
        Assert.Equal(textured.Color, fallback.Color);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("OPAQUE", false)]
    [InlineData(null, true)]
    [InlineData("OPAQUE", true)]
    public void Load_PreservesOpaqueAndBlendedMaterialsSharingAnAlphaPng(string? mode, bool dataUri)
    {
        byte[] png = Convert.FromBase64String(TransparentPng);
        using var input = RewriteGlb(CreateSource("image/png", png), root =>
        {
            if (dataUri)
            {
                var image = root["images"]![0]!.AsObject();
                image.Remove("bufferView");
                image.Remove("mimeType");
                image["uri"] = "data:IMAGE/PNG;BASE64," + TransparentPng;
            }
            var opaque = root["materials"]![0]!.AsObject();
            if (mode is null) opaque.Remove("alphaMode");
            else opaque["alphaMode"] = mode;
            opaque["pbrMetallicRoughness"]!["baseColorFactor"]![3] = 0.25;
            root["materials"]![1]!["pbrMetallicRoughness"]!["baseColorFactor"]![3] = 0.5;
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        AssertOpaqueAndBlendedTextures(scene, png);

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        Assert.Equal("OPAQUE", ReadAlphaMode(output, 0));
        Assert.Equal("BLEND", ReadAlphaMode(output, 1));
        AssertOpaqueAndBlendedTextures(GlbSceneReader.Load(output), png);
    }

    [Theory]
    [InlineData(0.4999, null, 0)]
    [InlineData(0.75, 0.8, 0)]
    [InlineData(1, 1.1, 0)]
    [InlineData(0, 0.0, 255)]
    [InlineData(0.25, 0.0, 255)]
    [InlineData(0.5, 0.5, 128)]
    public void Load_TexturedMaskUsesConstantOutcomeWhenIndependentOfTexels(double factor, double? cutoff, int expected)
    {
        byte[] png = Convert.FromBase64String(TransparentPng);
        using var input = RewriteGlb(CreateSource("image/png", png), root =>
        {
            var material = root["materials"]![0]!.AsObject();
            material["alphaMode"] = "MASK";
            material["pbrMetallicRoughness"]!["baseColorFactor"]![3] = factor;
            if (cutoff is double value) material["alphaCutoff"] = value;
            root["materials"]![1]!["alphaMode"] = "BLEND";
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        var masked = scene.Materials[0];
        Assert.Equal(expected, masked.Color.A);
        var texture = Assert.Single(scene.Textures, t => t.Id == masked.TextureId);
        if (cutoff == 0)
            Assert.Equal(new byte[] { 0, 255, 0, 0, 255 }, InflatePng(texture.Data));
        else
            Assert.Equal(png, texture.Data);
        Assert.Equal(png, Assert.Single(scene.Textures, t => t.Id == scene.Materials[1].TextureId).Data);

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        Assert.Equal(cutoff == 0 ? "OPAQUE" : "BLEND", ReadAlphaMode(output, 0));
        output.Position = 0;
        Assert.Equal(expected, GlbSceneReader.Load(output).Materials[0].Color.A);
    }

    [Fact]
    public void Load_TexturedMaskRetainsExistingBlendApproximation()
    {
        byte[] png = Convert.FromBase64String(TransparentPng);
        using var input = RewriteGlb(CreateSource("image/png", png), root =>
        {
            var material = root["materials"]![0]!.AsObject();
            material["alphaMode"] = "MASK";
            material["pbrMetallicRoughness"]!["baseColorFactor"]![3] = 0.75;
            material["alphaCutoff"] = 0.5;
        });

        var scene = GlbSceneReader.Load(input);

        Assert.Empty(scene.Validate());
        var masked = scene.Materials[0];
        Assert.Equal(191, masked.Color.A);
        Assert.Equal(png, Assert.Single(scene.Textures, t => t.Id == masked.TextureId).Data);
    }

    private static void AssertOpaqueAndBlendedTextures(SceneDocument scene, byte[] original)
    {
        Assert.Equal(2, scene.Textures.Count);
        var opaque = scene.Materials[0];
        var blended = scene.Materials[1];
        Assert.Equal(byte.MaxValue, opaque.Color.A);
        Assert.Equal(128, blended.Color.A);
        Assert.NotEqual(opaque.TextureId, blended.TextureId);
        Assert.Equal(new byte[] { 0, 255, 0, 0, 255 },
            InflatePng(Assert.Single(scene.Textures, t => t.Id == opaque.TextureId).Data));
        Assert.Equal(original, Assert.Single(scene.Textures, t => t.Id == blended.TextureId).Data);
    }

    [Theory]
    [InlineData(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAAFCAYAAABvsz2cAAAAE0lEQVR4nGPgEpFj0DCycWAEMeTk5ByYxaeYzgAAABRJREFUGKCAmZWLn4Gfn1+BBSYCAEmJAl7sJbbxAAAAAElFTkSuQmCC",
        new byte[] { 0, 10, 20, 30, 255, 40, 50, 60, 255, 1, 10, 20, 30, 255, 30, 30, 30, 0,
            2, 0, 0, 0, 0, 0, 0, 0, 0, 3, 5, 10, 15, 128, 15, 15, 15, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAQAAAH/KCl6AAAAG0lEQVR4nGMQVGJgYDR2YWBgDE1jYFBSYmAAAA/FAaxN70X4AAAAAElFTkSuQmCC",
        new byte[] { 0, 17, 34, 255, 255, 1, 51, 68, 255, 255, 1, 85, 102, 255, 255, 34, 34, 0, 0 })]
    public void Load_OpaquePngKeepsColorBytesAcrossFiltersAndInterlace(string encoded, byte[] expectedRows)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(encoded)), root =>
        {
            foreach (var material in root["materials"]!.AsArray())
                material!.AsObject().Remove("alphaMode");
        });

        var scene = GlbSceneReader.Load(input);
        var texture = Assert.Single(scene.Textures);
        Assert.All(scene.Materials, m => Assert.Equal(texture.Id, m.TextureId));
        Assert.Equal(expectedRows, InflatePng(texture.Data));

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        Assert.Equal("OPAQUE", ReadAlphaMode(output, 0));
        Assert.Equal("OPAQUE", ReadAlphaMode(output, 1));
    }

    [Fact]
    public void Load_RemovesPaletteTransparencyForOpaqueMaterials()
    {
        const string indexed = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABAQMAAAAl21bKAAAABlBMVEX/AAAAAP9sof2OAAAAAXRSTlMAQObYZgAAAApJREFUeJxjYAAAAAIAAUivpHEAAAAASUVORK5CYII=";
        const string opaque = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABAQMAAAAl21bKAAAABlBMVEX/AAAAAP9sof2OAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==";
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(indexed)), root =>
        {
            root["materials"]![0]!["alphaMode"] = "OPAQUE";
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Equal(Convert.FromBase64String(opaque), scene.Textures[0].Data);
        Assert.Equal(Convert.FromBase64String(indexed), scene.Textures[1].Data);

        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        Assert.Equal("OPAQUE", ReadAlphaMode(output, 0));
        Assert.Equal("BLEND", ReadAlphaMode(output, 1));
    }

    [Fact]
    public void Load_KeepsGeometryWhenOpaquePngIsTruncated()
    {
        byte[] truncated = Convert.FromBase64String(TransparentPng)[..^1];
        using var input = RewriteGlb(CreateSource("image/png", truncated), root =>
        {
            foreach (var material in root["materials"]!.AsArray())
                material!.AsObject().Remove("alphaMode");
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Empty(scene.Textures);
        Assert.Equal(2, scene.Instances.Count);
        Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
    }

    [Fact]
    public void Load_KeepsCoreTextureWithOptionalTextureInfoExtension()
    {
        const string extension = "Vendor_texture_annotation";
        byte[] png = Convert.FromBase64String(Png);
        using var input = RewriteGlb(CreateSource("image/png", png), root =>
        {
            root["extensionsUsed"] = new JsonArray(extension);
            root["materials"]![0]!["alphaMode"] = "OPAQUE";
            foreach (var material in root["materials"]!.AsArray())
                material!["pbrMetallicRoughness"]!["baseColorTexture"]!["extensions"] =
                    new JsonObject { [extension] = new JsonObject { ["label"] = "texture A" } };
        });

        var scene = GlbSceneReader.Load(input);
        var texture = Assert.Single(scene.Textures);
        Assert.Equal(png, texture.Data);
        Assert.All(scene.Materials, m => Assert.Equal(texture.Id, m.TextureId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_BakesBaseColorTextureTransformExactlyOncePerSharedGeometry(bool required)
    {
        const string extension = "KHR_texture_transform";
        byte[] png = Convert.FromBase64String(Png);
        using var input = RewriteGlb(CreateSource("image/png", png), root =>
        {
            root["extensionsUsed"] = new JsonArray(extension);
            if (required) root["extensionsRequired"] = new JsonArray(extension);
            var info = root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!;
            info["extensions"] = new JsonObject
            {
                [extension] = new JsonObject
                {
                    ["offset"] = new JsonArray(0.25, 0.5),
                    ["scale"] = new JsonArray(2.0, 0.5),
                    ["rotation"] = Math.PI / 2,
                }
            };
            int node = root["nodes"]!.AsArray().Count;
            root["nodes"]!.AsArray().Add(root["nodes"]!.AsArray().First(n => n!["mesh"] is not null)!.DeepClone());
            root["scenes"]![0]!["nodes"]!.AsArray().Add(node);
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Equal(png, Assert.Single(scene.Textures).Data);
        Assert.All(scene.Materials, m => Assert.NotNull(m.TextureId));
        Assert.Equal(scene.Instances[0].GeometryId, scene.Instances[^1].GeometryId);
        var uv = scene.Geometries[0].UVs!;
        Assert.Equal(new Vector2d(0.75, 0.5), uv[0]);
        Assert.Equal(0.75, uv[1].X, 12);
        Assert.Equal(2.5, uv[1].Y, 12);
        Assert.Equal(new Vector2d(0.25, 0.5), uv[2]);
        Assert.Equal(new Vector2d[] { new(0, 0), new(1, 0), new(0, 1) }, scene.Geometries[1].UVs);
        Assert.Empty(scene.Validate());
    }

    [Fact]
    public void Load_Keeps_Primary_Uvs_When_A_Later_Transformed_Vertex_Overflows()
    {
        const string extension = "KHR_texture_transform";
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            root["extensionsUsed"] = new JsonArray(extension);
            root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!["extensions"] =
                new JsonObject
                {
                    [extension] = new JsonObject
                    {
                        ["offset"] = new JsonArray(1.7e308, 0),
                        ["scale"] = new JsonArray(1e308, 1),
                    },
                };
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Null(scene.Materials[scene.Instances[0].MaterialId!.Value].TextureId);
        Assert.NotNull(scene.Materials[scene.Instances[1].MaterialId!.Value].TextureId);
        Assert.Equal(new Vector2d[] { new(0, 0), new(1, 0), new(0, 1) }, scene.Geometries[0].UVs);
        Assert.Empty(scene.Validate());
    }

    [Fact]
    public void Load_BakesTextureTransformBeforeChangingUvOrigin()
    {
        const float nativeV = 1e-20f;
        const double scale = 5e19;
        byte[] glb = CreateSource("image/png", Convert.FromBase64String(Png));
        int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        var manifest = JsonNode.Parse(glb.AsSpan(20, jsonLength))!;
        int accessorId = manifest["meshes"]![0]!["primitives"]![0]!["attributes"]!["TEXCOORD_0"]!.GetValue<int>();
        var accessor = manifest["accessors"]![accessorId]!;
        var view = manifest["bufferViews"]![accessor["bufferView"]!.GetValue<int>()]!;
        int offset = 28 + jsonLength + (view["byteOffset"]?.GetValue<int>() ?? 0) +
            (accessor["byteOffset"]?.GetValue<int>() ?? 0);
        BinaryPrimitives.WriteSingleLittleEndian(glb.AsSpan(offset + 4), nativeV);
        using var input = RewriteGlb(glb, root =>
        {
            root["extensionsUsed"] = new JsonArray("KHR_texture_transform");
            root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!["extensions"] =
                new JsonObject { ["KHR_texture_transform"] = new JsonObject { ["scale"] = new JsonArray(1, scale) } };
        });

        var scene = GlbSceneReader.Load(input);
        Assert.NotNull(scene.Materials[0].TextureId);
        Assert.Equal(1 - nativeV * scale, scene.Geometries[0].UVs![0].Y, 7);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Load_UsesBaseColorCoordinateSetAndBakesTransform(bool transform, bool required)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            var info = root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!;
            info["texCoord"] = transform ? 0 : 1;
            if (transform)
            {
                root["extensionsUsed"] = new JsonArray("KHR_texture_transform");
                if (required) root["extensionsRequired"] = new JsonArray("KHR_texture_transform");
                info["extensions"] = new JsonObject
                {
                    ["KHR_texture_transform"] = new JsonObject { ["texCoord"] = 1, ["offset"] = new JsonArray(1, 0) },
                };
            }
            var attributes = root["meshes"]![0]!["primitives"]![0]!["attributes"]!;
            var implicitSet = root["accessors"]![attributes["TEXCOORD_0"]!.GetValue<int>()]!.DeepClone().AsObject();
            implicitSet.Remove("bufferView");
            implicitSet.Remove("byteOffset");
            attributes["TEXCOORD_1"] = root["accessors"]!.AsArray().Count;
            root["accessors"]!.AsArray().Add(implicitSet);
        });

        var scene = GlbSceneReader.Load(input);
        Assert.NotNull(scene.Materials[0].TextureId);
        double u = transform ? 1 : 0;
        Vector2d[] expected = [new(u, 1), new(u, 1), new(u, 1)];
        Assert.Equal(expected, scene.Geometries[0].UVs);
        Assert.Equal(new Vector2d[] { new(0, 0), new(1, 0), new(0, 1) }, scene.Geometries[1].UVs);
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        output.Position = 0;
        var roundTrip = GlbSceneReader.Load(output);
        Assert.NotNull(roundTrip.Materials[0].TextureId);
        Assert.Equal(expected, roundTrip.Geometries[0].UVs);
    }

    [Fact]
    public void Load_DoesNotAllocateUnusedPrimaryUvsWhenBindingAlternateUvs()
    {
        const int vertexCount = 32_768;
        byte[] glb = CreateSource("image/png", Convert.FromBase64String(Png));
        using var withPrimary = CreateInput(includePrimary: true);
        using var withoutPrimary = CreateInput(includePrimary: false);
        // Warm both paths before comparing thread-local allocation rather than elapsed time.
        GlbSceneReader.Load(withPrimary);
        GlbSceneReader.Load(withoutPrimary);
        withPrimary.Position = withoutPrimary.Position = 0;

        long before = GC.GetAllocatedBytesForCurrentThread();
        var withPrimaryScene = GlbSceneReader.Load(withPrimary);
        long withPrimaryBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        var withoutPrimaryScene = GlbSceneReader.Load(withoutPrimary);
        long withoutPrimaryBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.NotNull(withPrimaryScene.Materials[0].TextureId);
        Assert.NotNull(withoutPrimaryScene.Materials[0].TextureId);
        Assert.Equal(withoutPrimaryScene.Geometries[0].UVs, withPrimaryScene.Geometries[0].UVs);
        // Allow small differences in JSON parsing, but not an extra Vector2d per vertex.
        Assert.True(withPrimaryBytes - withoutPrimaryBytes < vertexCount * 8,
            $"Import allocated {withPrimaryBytes - withoutPrimaryBytes} extra bytes with unused UV0.");

        MemoryStream CreateInput(bool includePrimary) => RewriteGlb(glb, root =>
        {
            root["materials"]![0]!["pbrMetallicRoughness"]!["baseColorTexture"]!["texCoord"] = 1;
            var attributes = root["meshes"]![0]!["primitives"]![0]!["attributes"]!.AsObject();
            var accessors = root["accessors"]!.AsArray();
            foreach (string name in new[] { "POSITION", "TEXCOORD_0" })
            {
                var accessor = accessors[attributes[name]!.GetValue<int>()]!.AsObject();
                accessor.Remove("bufferView");
                accessor.Remove("byteOffset");
                accessor["count"] = vertexCount;
            }
            attributes["TEXCOORD_1"] = attributes["TEXCOORD_0"]!.DeepClone();
            if (!includePrimary) attributes.Remove("TEXCOORD_0");
        });
    }

    [Theory]
    [InlineData("0e0", true)]
    [InlineData("0.0000000000000000000000000000001", false)]
    [InlineData("2147483648.0", false)]
    public void Load_ReadsTextureIndicesAsExactIntegers(string textureIndex, bool loadsTexture)
    {
        using var input = RewriteGlb(CreateSource("image/png", Convert.FromBase64String(Png)), root =>
        {
            foreach (var material in root["materials"]!.AsArray())
            {
                var info = material!["pbrMetallicRoughness"]!["baseColorTexture"]!;
                info["index"] = JsonNode.Parse(textureIndex);
                info["texCoord"] = JsonNode.Parse("0.0");
            }
            root["textures"]![0]!["sampler"] = JsonNode.Parse("0.0");
            root["textures"]![0]!["source"] = JsonNode.Parse("0e0");
            root["samplers"] = new JsonArray(new JsonObject
            {
                ["wrapS"] = JsonNode.Parse("10497.0"),
                ["wrapT"] = JsonNode.Parse("1.0497e4"),
            });
            var image = root["images"]![0]!;
            int viewIndex = image["bufferView"]!.GetValue<int>();
            image["bufferView"] = JsonNode.Parse(FormattableString.Invariant($"{viewIndex}.0"));
            var view = root["bufferViews"]![viewIndex]!;
            view["buffer"] = JsonNode.Parse("0e0");
            int offset = view["byteOffset"]!.GetValue<int>();
            view["byteOffset"] = JsonNode.Parse(FormattableString.Invariant($"{offset}.0"));
            int length = view["byteLength"]!.GetValue<int>();
            view["byteLength"] = JsonNode.Parse(FormattableString.Invariant($"{length}0e-1"));
        });

        var scene = GlbSceneReader.Load(input);
        Assert.Empty(scene.Validate());
        Assert.Equal(2, scene.Instances.Count);
        if (loadsTexture)
        {
            var texture = Assert.Single(scene.Textures);
            Assert.All(scene.Materials, m => Assert.Equal(texture.Id, m.TextureId));
        }
        else
        {
            Assert.Empty(scene.Textures);
            Assert.All(scene.Materials, m => Assert.Null(m.TextureId));
        }
    }

    [Theory]
    [InlineData(Png, "OPAQUE")]
    [InlineData(TransparentPng, "BLEND")]
    public void Write_SelectsAlphaModeFromTextureWhenTintIsOpaque(string encoded, string expectedMode)
    {
        byte[] glb = CreateSource("image/png", Convert.FromBase64String(encoded));
        using var output = new MemoryStream(glb);
        Assert.Equal(expectedMode, ReadAlphaMode(output, 0));
        Assert.Equal(expectedMode, ReadAlphaMode(output, 1));
    }

    private static string ReadAlphaMode(MemoryStream glb, int index)
    {
        byte[] data = glb.ToArray();
        int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12, 4));
        var material = JsonNode.Parse(data.AsSpan(20, length))!["materials"]![index]!;
        return material["alphaMode"]?.GetValue<string>() ?? "OPAQUE";
    }

    private static byte[] InflatePng(byte[] png)
    {
        using var compressed = new MemoryStream();
        for (int i = 8; i < png.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i));
            if (png.AsSpan(i + 4, 4).SequenceEqual("IDAT"u8))
                compressed.Write(png.AsSpan(i + 8, length));
            i += 12 + length;
        }
        compressed.Position = 0;
        using var stream = new ZLibStream(compressed, CompressionMode.Decompress);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }


    private static byte[] CreateSource(string mime, byte[] texture)
    {
        var scene = new SceneDocument();
        scene.Textures.Add(new SceneTexture { Id = 9, Data = texture, MimeType = mime });
        for (int i = 0; i < 2; i++)
        {
            scene.AddMesh("Face " + i, [Vector3d.Zero, Vector3d.UnitX, Vector3d.UnitY], [0, 1, 2]);
            scene.Geometries[i].UVs = [new(0, 0), new(1, 0), new(0, 1)];
            scene.Materials.Add(new SceneMaterial
            {
                Id = i + 1,
                Name = "Tint " + i,
                TextureId = 9,
                Color = i == 0 ? RgbaColor.White : new RgbaColor(128, 64, 32),
            });
            scene.Instances[i].MaterialId = i + 1;
        }
        using var output = new MemoryStream();
        GlbSceneWriter.Write(scene, output);
        return output.ToArray();
    }

    private static MemoryStream RewriteGlb(byte[] glb, Action<JsonObject> edit, Func<string, string>? editJson = null)
    {
        int oldJsonLength = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        var root = JsonNode.Parse(glb.AsSpan(20, oldJsonLength))!.AsObject();
        edit(root);
        string json = root.ToJsonString();
        if (editJson is not null) json = editJson(json);
        byte[] bytes = Encoding.UTF8.GetBytes(json.PadRight((json.Length + 3) & ~3));
        var rest = glb.AsSpan(20 + oldJsonLength);
        var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(glb.AsSpan(0, 8));
            writer.Write(20 + bytes.Length + rest.Length);
            writer.Write(bytes.Length);
            writer.Write(0x4E4F534Au);
            writer.Write(bytes);
            writer.Write(rest);
        }
        output.Position = 0;
        return output;
    }
}
