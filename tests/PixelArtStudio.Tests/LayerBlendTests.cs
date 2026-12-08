using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Tests;

public class LayerBlendTests
{
    private const uint Grey = 0xFF808080, Red = 0xFFFF0000, Blue = 0xFF0000FF;

    [Theory]
    [InlineData(BlendMode.Add, 0xFFFFFFFFu)]
    [InlineData(BlendMode.Screen, 0xFFC0C0C0u)]
    [InlineData(BlendMode.Multiply, 0xFF404040u)]
    [InlineData(BlendMode.Normal, 0xFF808080u)]
    public void Blend_KnownValuesOverOpaque(BlendMode mode, uint expected) =>
        Assert.Equal(expected, Compositor.Blend(Grey, Grey, 1.0, mode));

    [Theory]
    [InlineData(BlendMode.Add)]
    [InlineData(BlendMode.Screen)]
    [InlineData(BlendMode.Multiply)]
    public void Blend_TransparentBackdrop_EqualsNormal(BlendMode mode)
    {
        Assert.Equal(Compositor.BlendOver(0, 0xFF123456), Compositor.Blend(0, 0xFF123456, 1.0, mode));
        Assert.Equal(Compositor.BlendOver(0, 0x80123456, 0.5), Compositor.Blend(0, 0x80123456, 0.5, mode));
    }

    [Fact]
    public void Blend_HalfAlphaBackdrop_MixesHalfway()
    {
        // Multiply white over half-transparent black: the blended colour is black, the plain one white.
        uint result = Compositor.Blend(0x80000000, 0xFFFFFFFF, 1.0, BlendMode.Multiply);
        Assert.Equal(255, ColorUtil.A(result));
        Assert.InRange(ColorUtil.R(result), 125, 129);
    }

    [Fact]
    public void Flatten_UsesLayerBlendMode()
    {
        var doc = SpriteDocument.Create(2, 1);
        doc.AddLayer(0);
        doc.GetCel(0, 0).Set(0, 0, Grey);
        doc.GetCel(0, 1).Set(0, 0, Grey);
        doc.GetCel(0, 1).Set(1, 0, Grey);
        doc.Layers[1].Blend = BlendMode.Multiply;

        var flat = Compositor.Flatten(doc, 0);
        Assert.Equal(0xFF404040u, flat.Get(0, 0));
        Assert.Equal(Grey, flat.Get(1, 0));   // nothing below: shown as normal
        Assert.Equal(0xFF404040u, Compositor.Sample(doc, 0, 0, 0));
    }

    [Fact]
    public void Groups_HideAndFadeTheirLayers()
    {
        var doc = SpriteDocument.Create(1, 1);
        doc.AddLayer(0);
        doc.GetCel(0, 0).Set(0, 0, Red);
        doc.GetCel(0, 1).Set(0, 0, Blue);
        doc.Layers[1].Group = "Glow";
        doc.Normalize();
        var group = Assert.Single(doc.Groups);

        group.Visible = false;
        Assert.False(doc.EffectiveVisible(doc.Layers[1]));
        Assert.Equal(Red, Compositor.Flatten(doc, 0).Get(0, 0));

        group.Visible = true;
        group.Opacity = 0.5;
        doc.Layers[1].Opacity = 0.5;
        Assert.Equal(0.25, doc.EffectiveOpacity(doc.Layers[1]), 3);
        Assert.InRange(ColorUtil.B(Compositor.Flatten(doc, 0).Get(0, 0)), 62, 66);

        Assert.True(doc.DeleteGroup("glow"));
        Assert.Null(doc.Layers[1].Group);
        Assert.Empty(doc.Groups);
    }

    [Fact]
    public void Groups_WithoutLayersAreDropped()
    {
        var doc = SpriteDocument.Create(1, 1);
        doc.Groups.Add(new LayerGroup("Empty"));
        doc.Normalize();
        Assert.Empty(doc.Groups);
    }

    [Fact]
    public void ReferenceLayers_AreLeftOutWhenAsked()
    {
        var doc = SpriteDocument.Create(1, 1);
        doc.AddLayer(0);
        doc.GetCel(0, 1).Set(0, 0, Red);
        doc.Layers[1].IsReference = true;

        Assert.Equal(Red, Compositor.Flatten(doc, 0).Get(0, 0));
        Assert.Equal(0u, Compositor.Flatten(doc, 0, includeReference: false).Get(0, 0));
        Assert.Equal(0u, Compositor.FlattenScaled(doc, 0, 16, includeReference: false).Get(0, 0));
        Assert.Equal(0u, Compositor.FlattenRegion(doc, 0, new RectI(0, 0, 1, 1), includeReference: false).Get(0, 0));
        Assert.False(doc.MergeDown(1));
    }

    [Fact]
    public void MetaEdit_UndoesNewLayerProperties()
    {
        var doc = SpriteDocument.Create(1, 1);
        var before = DocumentMeta.Capture(doc);
        var layer = doc.Layers[0];
        (layer.Locked, layer.Blend, layer.Group, layer.IsReference) = (true, BlendMode.Screen, "G", true);
        doc.Normalize();
        doc.Tags.Add(new FrameTag("idle", 0, 0));
        var edit = new MetaEdit("Props", before, DocumentMeta.Capture(doc));

        edit.Undo(doc);
        Assert.Equal((false, BlendMode.Normal, null, false), (layer.Locked, layer.Blend, layer.Group, layer.IsReference));
        Assert.Empty(doc.Groups);
        Assert.Empty(doc.Tags);

        edit.Redo(doc);
        Assert.Equal((true, BlendMode.Screen, "G", true), (layer.Locked, layer.Blend, layer.Group, layer.IsReference));
        Assert.Single(doc.Groups);
        Assert.Equal("idle", Assert.Single(doc.Tags).Name);
    }

    [Fact]
    public void MergeDown_UsesBlendModeAndGroupOpacity()
    {
        var doc = SpriteDocument.Create(1, 1);
        doc.AddLayer(0);
        doc.GetCel(0, 0).Set(0, 0, Grey);
        doc.GetCel(0, 1).Set(0, 0, Grey);
        doc.Layers[1].Blend = BlendMode.Add;

        Assert.True(doc.MergeDown(1));
        Assert.Equal(0xFFFFFFFFu, doc.GetCel(0, 0).Get(0, 0));
    }
}
