using System.Linq;
using NUnit.Framework;
using UnityEngine;

public sealed class SpriteNormalFrameTests
{
    [Test]
    public void Generate_LuminanceRisesUpward_NormalTiltsTowardNegativeY()
    {
        var pixels = new Color32[9];
        for (int i = 0; i < pixels.Length; i++)
        {
            byte value = (byte)(100 * (i / 3));
            pixels[i] = new Color32(value, value, value, 255);
        }

        Color32[] result = SpriteNormalFrame.Generate(pixels, 3, 3, 0f, 1f, 0, false);
        Assert.That(result.Length, Is.EqualTo(9));
        Assert.That(result[4].r, Is.EqualTo(128).Within(1));
        Assert.That(result[4].g, Is.LessThan(127));
        Assert.That(result[4].b, Is.GreaterThan(128));
    }

    [Test]
    public void Generate_ClampEdge_OpaqueFlatFrameHasNoBevelAtItsBorder()
    {
        var pixels = Enumerable.Repeat(new Color32(90, 90, 90, 255), 16).ToArray();

        Color32[] clamped = SpriteNormalFrame.Generate(pixels, 4, 4, 2f, 0f, 1, SpriteNormalEdge.Clamp);
        Assert.That(clamped, Is.All.EqualTo(new Color32(128, 128, 255, 255)));

        Color32[] flat = SpriteNormalFrame.Generate(pixels, 4, 4, 2f, 0f, 1, false);
        Assert.That(flat[0], Is.Not.EqualTo(new Color32(128, 128, 255, 255)), "The default edge still bevels at the border.");
        Assert.That(SpriteNormalFrame.Generate(pixels, 4, 4, 2f, 0f, 1, SpriteNormalEdge.Flat), Is.EqualTo(flat));
    }

    [Test]
    public void Generate_ClampEdge_StillBevelsAtTransparentPixelsInsideTheFrame()
    {
        var pixels = new Color32[25];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = i % 5 == 3 ? new Color32(0, 0, 0, 0) : new Color32(90, 90, 90, 255);

        Color32[] result = SpriteNormalFrame.Generate(pixels, 5, 5, 2f, 0f, 0, SpriteNormalEdge.Clamp);

        Assert.That(result[2 * 5 + 2].r, Is.GreaterThan(160), "Opaque pixel next to a hole bevels (height falls toward +x).");
        Assert.That(result[2 * 5 + 0], Is.EqualTo(new Color32(128, 128, 255, 255)), "Left border stays flat.");
    }

    [Test]
    public void Generate_WrapBoolAndEdgeOverloadsAgree()
    {
        var pixels = new Color32[9];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32((byte)(i * 25), 0, 0, 255);

        Assert.That(SpriteNormalFrame.Generate(pixels, 3, 3, 1f, 1f, 1, SpriteNormalEdge.Wrap),
            Is.EqualTo(SpriteNormalFrame.Generate(pixels, 3, 3, 1f, 1f, 1, true)));
    }
}

