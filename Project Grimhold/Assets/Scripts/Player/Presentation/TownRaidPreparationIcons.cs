using System;
using UnityEngine;

/// <summary>
/// Procedural one-colour pixel glyphs (check, cross, pending, info, crown, team kinds) for the preparation panel.
/// The atlas has no status art and the alagard font lacks the matching characters, so the glyphs are drawn once
/// from small bitmaps and tinted through <c>Image.color</c>. Textures are point filtered, readable (a few dozen pixels) and never saved.
/// </summary>
public static class TownRaidPreparationIcons
{
    private static readonly string[][] Bitmaps =
    {
        // Check
        new[]
        {
            ".........",
            "........#",
            ".......##",
            "#.....##.",
            "##...##..",
            ".##.##...",
            "..###....",
            "...#.....",
            "........."
        },
        // Cross
        new[]
        {
            ".........",
            ".##...##.",
            "..##.##..",
            "...###...",
            "....#....",
            "...###...",
            "..##.##..",
            ".##...##.",
            "........."
        },
        // Pending: a ring with a hand
        new[]
        {
            "..#####..",
            ".#.....#.",
            "#...#...#",
            "#...#...#",
            "#...##..#",
            "#.......#",
            "#.......#",
            ".#.....#.",
            "..#####.."
        },
        // Info: the letter i
        new[]
        {
            "...##...",
            "...##...",
            "........",
            "..###...",
            "...##...",
            "...##...",
            "...##...",
            "..####.."
        },
        // Crown
        new[]
        {
            "#...#...#",
            "##..#..##",
            "#########",
            "#########",
            "#########"
        },
        // Solo
        new[]
        {
            "..##..",
            "..##..",
            "......",
            ".####.",
            "######",
            "######"
        },
        // Duo
        new[]
        {
            "..##....##..",
            "..##....##..",
            "............",
            ".####..####.",
            "############",
            "############"
        }
    };

    private static readonly Sprite[] Cache = new Sprite[Bitmaps.Length];

    public static Sprite Get(TownRaidPreparationIconKind kind)
    {
        int index = (int)kind;
        if (index < 0 || index >= Bitmaps.Length) throw new ArgumentOutOfRangeException(nameof(kind));
        if (Cache[index] == null) Cache[index] = Create(Bitmaps[index], kind.ToString());
        return Cache[index];
    }

    /// <summary>The glyph that backs a status tone: check, ring, cross or info.</summary>
    public static TownRaidPreparationIconKind ForTone(TownRaidPreparationTone tone) => tone switch
    {
        TownRaidPreparationTone.Ready => TownRaidPreparationIconKind.Check,
        TownRaidPreparationTone.Pending => TownRaidPreparationIconKind.Pending,
        TownRaidPreparationTone.Failed => TownRaidPreparationIconKind.Cross,
        _ => TownRaidPreparationIconKind.Info
    };

    public static Sprite ForToneSprite(TownRaidPreparationTone tone) => Get(ForTone(tone));

    public static Sprite ForTeamKind(TownRaidPreparationTeamKind kind) =>
        Get(kind == TownRaidPreparationTeamKind.Duo ? TownRaidPreparationIconKind.Duo : TownRaidPreparationIconKind.Solo);

    private static Sprite Create(string[] rows, string name)
    {
        int height = rows.Length;
        int width = rows[0].Length;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = "TownRaidPreparationIcon." + name,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontSave
        };
        var pixels = new Color32[width * height];
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++)
            {
                bool filled = rows[row][column] == '#';
                // Texture rows count from the bottom; the bitmaps are written top-down.
                pixels[(height - 1 - row) * width + column] = filled ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        Sprite sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 1f);
        sprite.name = texture.name;
        sprite.hideFlags = HideFlags.DontSave;
        return sprite;
    }
}
