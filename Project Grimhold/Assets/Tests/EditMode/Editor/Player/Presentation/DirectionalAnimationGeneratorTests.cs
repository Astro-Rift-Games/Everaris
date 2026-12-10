using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public sealed class DirectionalAnimationGeneratorTests
{
    [TestCase("N", -2)]
    [TestCase("NE", -2)]
    [TestCase("NW", -2)]
    [TestCase("S", 22)]
    [TestCase("SE", 22)]
    [TestCase("SW", 22)]
    public void OffHandSorting_AllFacingsKeepTheHoldingHandOnTheWeaponSide(string direction, int expected)
    {
        Assert.That(DirectionalAnimationGenerator.ResolveOffHandSortingOrder(direction), Is.EqualTo(expected));
    }

    // The Main Hand grip is authored: Sprint must hold the weapon at the same place in the drawn
    // right hand as the Walk clip of that facing does, on every frame.
    [TestCase("N")]
    [TestCase("NE")]
    [TestCase("NW")]
    [TestCase("S")]
    [TestCase("SE")]
    [TestCase("SW")]
    public void SprintGrips_MainHandGripFollowsTheDrawnRightHand(string direction)
    {
        Vector2 walkOffset = MainHandGripOffsets("Walk", direction).Distinct().Single();
        Vector2[] sprintOffsets = MainHandGripOffsets("Sprint", direction);

        Assert.That(sprintOffsets, Has.Length.EqualTo(8));
        foreach (Vector2 offset in sprintOffsets)
            Assert.That((offset - walkOffset).magnitude, Is.LessThan(0.0001f), $"Sprint_{direction}");
    }

    // Grip key minus the drawn right hand's anchor, per sprite frame.
    private static Vector2[] MainHandGripOffsets(string motion, string direction)
    {
        var body = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/{motion}/{motion}_{direction}.anim");
        var hand = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            $"Assets/Animations/Player/{motion}/RightHand/RightHand_{motion}_{direction}.anim");
        Assert.That(body, Is.Not.Null, $"{motion}_{direction}");
        Assert.That(hand, Is.Not.Null, $"RightHand_{motion}_{direction}");
        ObjectReferenceKeyframe[] frames = AnimationUtility.GetObjectReferenceCurve(hand,
            new EditorCurveBinding { path = Hand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" });
        AnimationCurve x = Curve(body, Grip, "m_LocalPosition.x");
        AnimationCurve y = Curve(body, Grip, "m_LocalPosition.y");
        Assert.That(x, Is.Not.Null);
        Assert.That(y, Is.Not.Null);
        return frames.Select(frame =>
        {
            Vector2 anchor = DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)frame.value);
            Vector2 grip = new Vector2(x.Evaluate(frame.time + 0.001f), y.Evaluate(frame.time + 0.001f));
            return new Vector2(Mathf.Round((grip.x - anchor.x) * 10000f) / 10000f,
                Mathf.Round((grip.y - anchor.y) * 10000f) / 10000f);
        }).ToArray();
    }

    [TestCase("Idle")]
    [TestCase("Walk")]
    [TestCase("Sprint")]
    public void LocomotionSorting_KeysLeftHandForEveryFacing(string motion)
    {
        foreach (string direction in new[] { "N", "NE", "NW", "S", "SE", "SW" })
        {
            var body = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/{motion}/{motion}_{direction}.anim");
            var hand = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/{motion}/LeftHand/LeftHand_{motion}_{direction}.anim");
            Assert.That(body, Is.Not.Null);
            Assert.That(hand, Is.Not.Null);
            var generated = UnityEngine.Object.Instantiate(body);
            try
            {
                // Remove any baked value so this proves the writer, not the current imported clip.
                AnimationUtility.SetEditorCurve(generated,
                    EditorCurveBinding.FloatCurve(SecondHand, typeof(SpriteRenderer), "m_SortingOrder"), null);
                DirectionalAnimationGenerator.WriteWeaponPoseLocomotion(generated, hand);
                if (motion != "Idle")
                    AssertWalkSwingSorting(generated, hand, SecondHand, 22);
                else
                    AssertConstantSorting(generated, SecondHand, ExpectedIdleOffHandOrder(direction));
            }
            finally { UnityEngine.Object.DestroyImmediate(generated); }
        }
    }

    // Idle rests each hand at its Walk depth: N behind the body, S in front, and on a diagonal the near hand
    // (Main Hand facing east, Off Hand facing west) in front and the far hand behind.
    private static int ExpectedIdleOffHandOrder(string direction) => direction switch
    {
        "N" or "NE" or "SE" => -2,
        _ => 22
    };

    [TestCase("N", -2)]
    [TestCase("NE", 30)]
    [TestCase("NW", -2)]
    [TestCase("SE", 30)]
    [TestCase("SW", -2)]
    public void AuthoredMainHandIdle_RestsAtItsWalkDepth(string direction, int expectedOrder)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            $"Assets/Animations/Player/Idle/RightHand/RightHand_Idle_{direction}.anim");
        Assert.That(clip, Is.Not.Null);
        AssertConstantSorting(clip, Hand, expectedOrder);
    }

    [TestCase("N", false, -2)]
    [TestCase("S", false, 22)]
    [TestCase("NE", false, -2)]
    [TestCase("SE", false, -2)]
    [TestCase("NW", false, 22)]
    [TestCase("SW", false, 22)]
    [TestCase("N", true, -2)]
    [TestCase("S", true, 30)]
    [TestCase("NE", true, 30)]
    [TestCase("SE", true, 30)]
    [TestCase("NW", true, -2)]
    [TestCase("SW", true, -2)]
    public void IdleHandSorting_MatchesTheDiagonalNearAndFarHand(string direction, bool mainHand, int expected)
    {
        Assert.That(DirectionalAnimationGenerator.ResolveIdleHandSortingOrder(direction, mainHand), Is.EqualTo(expected));
    }

    [Test]
    public void WalkSwingSorting_DrawsTheCameraSideHalfOfTheSwingInFrontOfTheBody()
    {
        // Heights are sprite-local (Y up): the lower half of the swing is the half nearer the camera.
        float[] heights = { -0.25f, -0.3125f, -0.25f, -0.25f, -0.125f, -0.125f, -0.125f, -0.1875f };

        Assert.That(DirectionalAnimationGenerator.ResolveWalkSwingSortingOrders(heights, -2, 22),
            Is.EqualTo(new[] { 22, 22, 22, 22, -2, -2, -2, -2 }));
    }

    // Seen on a diagonal, the arm on the camera side of the torso is drawn over it and the other arm
    // behind it for the whole swing: sorting it by height would hide the near hand, and the weapon it
    // holds, behind the body for most of the cycle.
    [TestCase("SE", true, 30)]
    [TestCase("SE", false, -2)]
    [TestCase("NE", true, 30)]
    [TestCase("NE", false, -2)]
    [TestCase("SW", true, -2)]
    [TestCase("SW", false, 22)]
    [TestCase("NW", true, -2)]
    [TestCase("NW", false, 22)]
    public void LocomotionHandSorting_DiagonalsKeepTheNearHandInFrontAndTheFarHandBehind(
        string direction, bool mainHand, int expected)
    {
        float[] heights = { -0.25f, -0.3125f, -0.25f, -0.25f, -0.125f, -0.125f, -0.125f, -0.1875f };

        Assert.That(
            DirectionalAnimationGenerator.ResolveLocomotionHandSortingOrders(
                direction, mainHand, heights, -2, mainHand ? 30 : 22),
            Is.All.EqualTo(expected));
    }

    [TestCase("S")]
    [TestCase("N")]
    public void LocomotionHandSorting_TowardAndAwayFromTheCameraFollowsTheSwing(string direction)
    {
        float[] heights = { -0.25f, -0.3125f, -0.25f, -0.25f, -0.125f, -0.125f, -0.125f, -0.1875f };

        Assert.That(
            DirectionalAnimationGenerator.ResolveLocomotionHandSortingOrders(direction, false, heights, -2, 22),
            Is.EqualTo(new[] { 22, 22, 22, 22, -2, -2, -2, -2 }));
    }

    [Test]
    public void WalkSwingSorting_HandThatDoesNotSwingStaysBehindTheBody()
    {
        Assert.That(DirectionalAnimationGenerator.ResolveWalkSwingSortingOrders(new[] { -0.25f, -0.25f }, -2, 22),
            Is.EqualTo(new[] { -2, -2 }));
    }

    // In every facing the half of the swing nearer the camera is in front of the torso and the other
    // half is behind it, so a swinging hand cannot keep one depth for the whole cycle: the baked Walk
    // and Sprint clips key it per drawn frame.
    [TestCase("N")]
    [TestCase("NE")]
    [TestCase("NW")]
    [TestCase("S")]
    [TestCase("SE")]
    [TestCase("SW")]
    public void SwingSorting_HandsPassInFrontOfTheBodyOnTheirCameraSideSwing(string direction)
    {
        foreach (string motion in new[] { "Walk", "Sprint" })
        {
            var body = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/{motion}/{motion}_{direction}.anim");
            var left = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/{motion}/LeftHand/LeftHand_{motion}_{direction}.anim");
            var right = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/{motion}/RightHand/RightHand_{motion}_{direction}.anim");
            Assert.That(body, Is.Not.Null);
            Assert.That(left, Is.Not.Null);
            Assert.That(right, Is.Not.Null);

            AssertWalkSwingSorting(body, left, SecondHand, 22);
            AssertWalkSwingSorting(right, right, Hand, 30);
        }
    }

    // SocialPlayer has no hand pivots: its hands sit directly under the visual root and take their
    // sprites from the body clip's flat LeftHand / RightHand bindings, so the body clip must key the
    // same depth there or the Town avatar keeps both hands over the torso for the whole cycle.
    [TestCase("N")]
    [TestCase("NE")]
    [TestCase("NW")]
    [TestCase("S")]
    [TestCase("SE")]
    [TestCase("SW")]
    public void SwingSorting_PivotlessHandsFollowTheSameSwingDepth(string direction)
    {
        foreach (string motion in new[] { "Walk", "Sprint" })
        {
            var body = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/{motion}/{motion}_{direction}.anim");
            var hand = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/{motion}/LeftHand/LeftHand_{motion}_{direction}.anim");
            Assert.That(body, Is.Not.Null);
            Assert.That(hand, Is.Not.Null);

            AssertWalkSwingSorting(body, body, "LeftHand", 22);
            AssertWalkSwingSorting(body, body, "RightHand", 30);

            var generated = UnityEngine.Object.Instantiate(body);
            try
            {
                // Remove the baked values so this proves the writer, not the current imported clip.
                foreach (string path in new[] { "LeftHand", "RightHand" })
                    AnimationUtility.SetEditorCurve(generated,
                        EditorCurveBinding.FloatCurve(path, typeof(SpriteRenderer), "m_SortingOrder"), null);
                DirectionalAnimationGenerator.WriteWeaponPoseLocomotion(generated, hand);
                AssertWalkSwingSorting(generated, body, "LeftHand", 22);
                AssertWalkSwingSorting(generated, body, "RightHand", 30);
            }
            finally { UnityEngine.Object.DestroyImmediate(generated); }
        }
    }

    [TestCase("N")]
    [TestCase("NE")]
    [TestCase("NW")]
    [TestCase("S")]
    [TestCase("SE")]
    [TestCase("SW")]
    public void SwingSorting_MainHandWriterKeysTheSwingFromTheDrawnFrames(string direction)
    {
        foreach (string motion in new[] { "Walk", "Sprint" })
        {
            var right = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/{motion}/RightHand/RightHand_{motion}_{direction}.anim");
            Assert.That(right, Is.Not.Null);
            var generated = UnityEngine.Object.Instantiate(right);
            try
            {
                generated.name = right.name;
                // Remove any baked value so this proves the writer, not the current imported clip.
                AnimationUtility.SetEditorCurve(generated,
                    EditorCurveBinding.FloatCurve(Hand, typeof(SpriteRenderer), "m_SortingOrder"), null);
                DirectionalAnimationGenerator.WriteMainHandSwingSorting(generated);
                AssertWalkSwingSorting(generated, right, Hand, 30);
            }
            finally { UnityEngine.Object.DestroyImmediate(generated); }
        }
    }

    // Every sprite frame of the hand clip holds one order. Toward and away from the camera a hand is in
    // front of the body while it is drawn in the camera-side half of its swing and behind it (-2)
    // otherwise, and both sides must occur. On a diagonal the hand on the camera side of the torso
    // (right in SE/NE, left in SW/NW) stays in front for the whole cycle and the other stays behind.
    private static void AssertWalkSwingSorting(AnimationClip sortingClip, AnimationClip handClip, string path, int frontOrder)
    {
        string direction = handClip.name.Substring(handClip.name.LastIndexOf('_') + 1);
        bool diagonal = direction.Length == 2;
        bool nearHand = path.Contains("RightHand") == direction.EndsWith("E", StringComparison.Ordinal);
        ObjectReferenceKeyframe[] frames = AnimationUtility.GetObjectReferenceCurve(handClip,
            new EditorCurveBinding { path = path, type = typeof(SpriteRenderer), propertyName = "m_Sprite" });
        Assert.That(frames, Is.Not.Null.And.Not.Empty, handClip.name);
        float[] heights = frames
            .Select(frame => DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)frame.value).y).ToArray();
        float middle = (heights.Min() + heights.Max()) * 0.5f;
        AnimationCurve sorting = Curve(sortingClip, path, "m_SortingOrder");
        Assert.That(sorting, Is.Not.Null, $"{sortingClip.name}/{path} must not fall back to WriteDefaults.");

        var seen = new System.Collections.Generic.HashSet<int>();
        for (int i = 0; i < frames.Length; i++)
        {
            int expected = diagonal
                ? (nearHand ? frontOrder : -2)
                : heights[i] < middle ? frontOrder : -2;
            float end = i + 1 < frames.Length ? frames[i + 1].time : sortingClip.length;
            // Sample inside the frame: a stepped key must hold its order for the whole sprite frame.
            Assert.That(sorting.Evaluate(frames[i].time), Is.EqualTo((float)expected), $"{sortingClip.name} frame {i} start");
            Assert.That(sorting.Evaluate(Mathf.Lerp(frames[i].time, end, 0.9f)), Is.EqualTo((float)expected),
                $"{sortingClip.name} frame {i} hold");
            seen.Add(expected);
        }
        if (!diagonal)
            Assert.That(seen, Is.EquivalentTo(new[] { frontOrder, -2 }), $"{sortingClip.name} must use both sides of the body.");
    }

    private static void AssertConstantSorting(AnimationClip clip, string path, int expected)
    {
        AnimationCurve sorting = Curve(clip, path, "m_SortingOrder");
        Assert.That(sorting, Is.Not.Null, $"{clip.name}/{path} must not fall back to WriteDefaults.");
        Assert.That(sorting.keys, Is.Not.Empty);
        Assert.That(sorting.keys.Select(key => key.value), Is.All.EqualTo((float)expected), clip.name);
        for (int sample = 0; sample <= 60; sample++)
            Assert.That(sorting.Evaluate(clip.length * sample / 60f), Is.EqualTo(expected).Within(0.0001f), clip.name);
    }

    private const string Hand = "RightHandPivot/RightHand";
    private const string Grip = Hand + "/MainHandGrip";
    private const string Root = "Assets/Animations/Weapons/Directional/ArmingSword/ArmingSword_Attack_";
    private const string RapierRoot = "Assets/Animations/Weapons/Directional/Rapier/Rapier_Attack_";
    private const string RondelRoot = "Assets/Animations/Weapons/Directional/RondelDagger/RondelDagger_Attack_";
    private const string SpellbookDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/SpellbookWeaponDefinition.asset";
    private const string MagicSwordRoot = "Assets/Animations/Weapons/Directional/MagicSword/MagicSword_Attack_";
    private const string SecondHand = "LeftHandPivot/LeftHand";
    private const string OffHandGrip = SecondHand + "/OffHandGrip";
    private const string WeaponPose = "WeaponPose";
    private const string LongSwordSource = "Assets/Animations/Weapons/LongSword_Attack.anim";
    private const string LongSwordDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/LongSwordCombatDefinition.asset";
    private const string ZweihanderDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/ZweihanderWeaponDefinition.asset";
    private const string GreatHammerDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/GreatHammerWeaponDefinition.asset";
    private const string MagicStaffDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/MagicStaffWeaponDefinition.asset";
    private const string LongBowDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/LongBowWeaponDefinition.asset";
    private const string CompoundBowDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/CompoundBowWeaponDefinition.asset";
    private const string LightCrossbowDefinitionPath = "Assets/Scriptable Objects/Loot/Definitions/LightCrossbowWeaponDefinition.asset";

    // Each weapon-driven bow in every facing: its turn from south and its facing vector.
    private static System.Collections.Generic.IEnumerable<TestCaseData> WeaponDrivenBowFacings()
    {
        var facings = new[]
        {
            ("N", 180f, 0f, 1f), ("NE", 135f, 1f, 1f), ("NW", -135f, -1f, 1f),
            ("S", 0f, 0f, -1f), ("SE", 45f, 1f, -1f), ("SW", -45f, -1f, -1f)
        };
        foreach (string bow in new[] { "LongBow", "CompoundBow" })
            foreach ((string direction, float angle, float x, float y) in facings)
                yield return new TestCaseData(bow, direction, angle, x, y);
    }

    [TestCase("LongSword")]
    [TestCase("Zweihander")]
    [TestCase("GreatHammer")]
    [TestCase("MagicStaff")]
    [TestCase("LongBow")]
    [TestCase("CompoundBow")]
    [TestCase("LightCrossbow")]
    public void TwoHandedOutputs_BakeFromSouthAndRemainStableOnRepeat(string weapon)
    {
        // Generating into a sandbox keeps the committed clips, and the events authored on them, untouched.
        string root = GeneratedAnimationTestSandbox.Create();
        try { AssertTwoHandedOutputsBakeFromSouthAndRemainStable(weapon, root); }
        finally { GeneratedAnimationTestSandbox.Delete(root); }
    }

    private static void AssertTwoHandedOutputsBakeFromSouthAndRemainStable(string weapon, string root)
    {
        AnimationClip source = TwoHandedSource(weapon);
        Assert.That(source, Is.Not.Null);
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        // The menu entries run this same GenerateAssets call, with this definition and source name.
        DirectionalAnimationGenerator.GenerateAssets(weapon, TwoHandedDefinition(weapon), TwoHandedSourceName(weapon), root);
        foreach (string direction in directions)
        {
            string path = $"{root}/{weapon}/{weapon}_Attack_{direction}.anim";
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Is.Not.Empty, direction);
            AnimationClip expected = DirectionalAnimationGenerator.CreateClip(source, direction, weapon, TwoHandedDefinition(weapon));
            AnimationClip repeated = DirectionalAnimationGenerator.CreateClip(source, direction, weapon, TwoHandedDefinition(weapon));
            try
            {
                AnimationClip actual = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                Assert.That(actual, Is.Not.Null, direction);
                Assert.That(actual.isLooping, Is.False, direction);
                Assert.That(AnimationUtility.GetCurveBindings(actual), Is.EquivalentTo(AnimationUtility.GetCurveBindings(expected)), direction);
                Assert.That(AnimationUtility.GetCurveBindings(repeated), Is.EquivalentTo(AnimationUtility.GetCurveBindings(expected)), direction);
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(expected))
                {
                    Keyframe[] keys = AnimationUtility.GetEditorCurve(expected, binding).keys;
                    Assert.That(AnimationUtility.GetEditorCurve(actual, binding).keys, Is.EqualTo(keys), $"{direction}/{binding.propertyName}");
                    Assert.That(AnimationUtility.GetEditorCurve(repeated, binding).keys, Is.EqualTo(keys), $"{direction}/{binding.propertyName}/repeat");
                }
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(expected))
                    Assert.That(AnimationUtility.GetObjectReferenceCurve(actual, binding),
                        Is.EqualTo(AnimationUtility.GetObjectReferenceCurve(expected, binding)), $"{direction}/{binding.propertyName}");
                AssertImportedBindings(path, direction);
                foreach (string axis in new[] { "x", "y", "z" })
                    Assert.That(Curve(actual, SecondHand, "m_LocalPosition." + axis), Is.Not.Null, direction);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(expected);
                UnityEngine.Object.DestroyImmediate(repeated);
            }
            DirectionalAnimationGenerator.Bake(source, direction, path, weapon, TwoHandedDefinition(weapon));
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid), direction);
        }
    }

    [TestCase("S", "Left", 0.375f, -0.25f)]
    [TestCase("S", "Right", -0.375f, -0.25f)]
    [TestCase("N", "Left", -0.375f, -0.25f)]
    [TestCase("SE", "Left", 0.3125f, -0.125f)]
    public void ResolveSpriteAnchor_MeasuresTheDrawnHandFromItsPivot(string direction, string hand, float x, float y)
    {
        string path = hand == "Left" ? SecondHand : Hand;
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            $"Assets/Animations/Player/Idle/{hand}Hand/{hand}Hand_Idle_{direction}.anim");
        var sprite = new EditorCurveBinding { path = path, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
        Vector2 anchor = DirectionalAnimationGenerator.ResolveSpriteAnchor(
            (Sprite)AnimationUtility.GetObjectReferenceCurve(idle, sprite)[0].value);
        Assert.That(anchor.x, Is.EqualTo(x).Within(0.001f));
        Assert.That(anchor.y, Is.EqualTo(y).Within(0.001f));
    }

    [TestCase("LongSword", "N", 180f)]
    [TestCase("LongSword", "NE", 135f)]
    [TestCase("LongSword", "NW", -135f)]
    [TestCase("LongSword", "S", 0f)]
    [TestCase("LongSword", "SE", 45f)]
    [TestCase("LongSword", "SW", -45f)]
    [TestCase("Zweihander", "N", 180f)]
    [TestCase("Zweihander", "NE", 135f)]
    [TestCase("Zweihander", "NW", -135f)]
    [TestCase("Zweihander", "S", 0f)]
    [TestCase("Zweihander", "SE", 45f)]
    [TestCase("Zweihander", "SW", -45f)]
    [TestCase("GreatHammer", "N", 180f)]
    [TestCase("GreatHammer", "NE", 135f)]
    [TestCase("GreatHammer", "NW", -135f)]
    [TestCase("GreatHammer", "S", 0f)]
    [TestCase("GreatHammer", "SE", 45f)]
    [TestCase("GreatHammer", "SW", -45f)]
    public void TwoHandedOutput_DirectionalizesBothHandsAndKeepsTheSecondHandOnTheGrip(string weapon, string direction, float angle)
    {
        AnimationClip source = TwoHandedSource(weapon);
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(weapon, direction));
        Assert.That(source, Is.Not.Null);
        Assert.That(clip, Is.Not.Null);

        // The authored source stays untouched: it loops and carries no second-hand sprite or sorting.
        Assert.That(AnimationUtility.GetAnimationClipSettings(source).loopTime, Is.True);
        Assert.That(Curve(source, SecondHand, "m_SortingOrder"), Is.Null);
        Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(source).Any(b => b.path == SecondHand), Is.False);

        Assert.That(clip.isLooping, Is.False);
        Assert.That(clip.length, Is.EqualTo(source.length).Within(0.00001f));
        EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
        Assert.That(bindings.All(b => b.path == Hand || b.path == Grip ||
            (b.path == SecondHand && (b.type == typeof(Transform) || b.propertyName == "m_SortingOrder"))), Is.True);
        Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip).All(b => b.path == Hand), Is.True,
            "The LeftHand layer keeps owning the second-hand sprite.");

        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source)
            .Where(b => (b.path == Hand || b.path == SecondHand) && !b.propertyName.StartsWith("m_LocalPosition.", StringComparison.Ordinal)))
        {
            Assert.That(AnimationUtility.GetEditorCurve(clip, binding).keys,
                Is.EqualTo(AnimationUtility.GetEditorCurve(source, binding).keys), $"{binding.path}/{binding.propertyName}");
        }
        Assert.That(Curve(clip, SecondHand, "m_LocalPosition.z").keys, Is.EqualTo(Curve(source, SecondHand, "m_LocalPosition.z").keys));

        float radians = angle * Mathf.Deg2Rad;
        AnimationCurve sx = Curve(source, Hand, "m_LocalPosition.x");
        AnimationCurve sy = Curve(source, Hand, "m_LocalPosition.y");
        for (int i = 0; i < sx.length; i++)
        {
            Vector2 rotated = Rotate(new Vector2(sx.keys[i].value, sy.keys[i].value), radians);
            Assert.That(Curve(clip, Hand, "m_LocalPosition.x").keys[i].value, Is.EqualTo(rotated.x).Within(0.00002f));
            Assert.That(Curve(clip, Hand, "m_LocalPosition.y").keys[i].value, Is.EqualTo(rotated.y).Within(0.00002f));
        }

        // Timing is authored: every south key time stays keyed; the frame grid only adds in-between keys.
        AnimationCurve secondX = Curve(source, SecondHand, "m_LocalPosition.x");
        float[] outputTimes = Curve(clip, SecondHand, "m_LocalPosition.x").keys.Select(key => key.time).ToArray();
        foreach (Keyframe key in secondX.keys)
            Assert.That(outputTimes.Any(time => Mathf.Abs(time - key.time) < 0.0001f), Is.True, $"{direction}@{key.time}");
        Assert.That(outputTimes.Max(), Is.EqualTo(secondX.keys.Last().time).Within(0.0001f));

        // Grip placement: seen from MainHandGrip turned by the main hand, the drawn second hand sits on the
        // weapon's secondary grip point, placed like the presenter places the held weapon for this facing.
        WeaponDefinition.PresentationConfig presentation = TwoHandedDefinition(weapon).Presentation;
        Vector2 grip = IdleGrip(direction);
        Vector2 anchor = SecondHandAnchor(direction);
        float facingDegrees = angle - 90f;
        Vector2 facingVector = new Vector2(Mathf.Cos(facingDegrees * Mathf.Deg2Rad), Mathf.Sin(facingDegrees * Mathf.Deg2Rad));
        bool mirroredFacing = facingVector.x < -0.0001f;
        Vector2 handle = Rotate(presentation.SecondaryGripPoint - presentation.GripPoint,
            PlayerWeaponPresentationMath.ResolveAngleCorrection(presentation.AngleCorrection, mirroredFacing) * Mathf.Deg2Rad);
        if (mirroredFacing) handle.y = -handle.y;
        Vector2 expected = Rotate(handle, facingDegrees * Mathf.Deg2Rad);
        Assert.That(expected.magnitude, Is.GreaterThan(0.1f));
        for (int step = 0; step <= 60; step++)
        {
            float time = secondX.keys.Last().time * step / 60f;
            Vector2 relation = GripRelation(clip, time, grip, anchor);
            // Keys land exactly; between frame-grid keys it stays within half a 16 PPU pixel.
            Assert.That(relation.x, Is.EqualTo(expected.x).Within(0.5f / 16f), $"{direction}@{time}");
            Assert.That(relation.y, Is.EqualTo(expected.y).Within(0.5f / 16f), $"{direction}@{time}");
        }
        foreach (Keyframe key in Curve(clip, SecondHand, "m_LocalPosition.x").keys)
        {
            Vector2 relation = GripRelation(clip, key.time, grip, anchor);
            Assert.That((relation - expected).magnitude, Is.LessThan(0.0002f), $"{direction}@{key.time}");
        }

        // The second hand draws over the handle and under the main hand in every facing.
        bool north = direction.StartsWith("N", StringComparison.Ordinal);
        AnimationCurve sorting = Curve(clip, SecondHand, "m_SortingOrder");
        Assert.That(sorting.Evaluate(0f), Is.EqualTo(north ? -5f : 25f));
        Assert.That(sorting.Evaluate(clip.length), Is.EqualTo(north ? -5f : 25f));
        if (north) Assert.That(Curve(clip, Hand, "m_SortingOrder").Evaluate(0f), Is.EqualTo(-2f));
    }

    [TestCase("LongSword")]
    [TestCase("Zweihander")]
    [TestCase("GreatHammer")]
    public void TwoHandedSouth_RetainsEveryAuthoredCurveExceptTheRealignedSecondHandPosition(string weapon)
    {
        AnimationClip original = TwoHandedSource(weapon);
        AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(weapon, "S"));
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(original)
            .Where(b => !(b.path == SecondHand && (b.propertyName == "m_LocalPosition.x" || b.propertyName == "m_LocalPosition.y"))))
        {
            AnimationCurve source = AnimationUtility.GetEditorCurve(original, binding);
            Assert.That(AnimationUtility.GetEditorCurve(south, binding).keys, Is.EqualTo(source.keys),
                $"{binding.path}/{binding.propertyName}");
        }
    }

    // Clip-level proof that generalizing the held-weapon mirror left every existing two-handed weapon untouched:
    // their bake (the mirrored NW/SW clips of Long Sword and Zweihander use the changed second-hand line) equals
    // the committed clip key for key, tangents included, with no tolerance.
    [TestCase("LongSword")]
    [TestCase("Zweihander")]
    [TestCase("MagicStaff")]
    [TestCase("LongBow")]
    [TestCase("CompoundBow")]
    [TestCase("LightCrossbow")]
    public void ExistingTwoHandedWeapons_BakeIdenticalToTheirCommittedClips(string weapon)
    {
        AnimationClip source = TwoHandedSource(weapon);
        Assert.That(source, Is.Not.Null);
        foreach (string direction in new[] { "N", "NE", "NW", "S", "SE", "SW" })
        {
            AnimationClip committed = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(weapon, direction));
            AnimationClip baked = DirectionalAnimationGenerator.CreateClip(source, direction, weapon, TwoHandedDefinition(weapon));
            try
            {
                Assert.That(committed, Is.Not.Null, $"{weapon}/{direction}");
                Assert.That(AnimationUtility.GetCurveBindings(baked), Is.EquivalentTo(AnimationUtility.GetCurveBindings(committed)),
                    $"{weapon}/{direction}");
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(baked))
                    AssertSameKeys(AnimationUtility.GetEditorCurve(committed, binding), AnimationUtility.GetEditorCurve(baked, binding),
                        $"{weapon}/{direction}/{binding.path}/{binding.propertyName}");
            }
            finally { UnityEngine.Object.DestroyImmediate(baked); }
        }
    }

    // Great Hammer, Zweihander and Long Sword are held across the facing (AngleCorrection 180): their sources keep
    // both hands rigid on a handle that rests transverse to the facing. Rebuilt from the committed clip, the idle
    // poses and the presenter math, both drawn hands stay on the handle (its 3 px rows) and the swing carries the
    // tip from across the facing onto it in every facing, mirrored or not.
    [TestCase("GreatHammer", "N", 180f, -0.8125f, 0.4375f)]
    [TestCase("GreatHammer", "NE", 135f, -0.8125f, 0.4375f)]
    [TestCase("GreatHammer", "NW", -135f, -0.8125f, 0.4375f)]
    [TestCase("GreatHammer", "S", 0f, -0.8125f, 0.4375f)]
    [TestCase("GreatHammer", "SE", 45f, -0.8125f, 0.4375f)]
    [TestCase("GreatHammer", "SW", -45f, -0.8125f, 0.4375f)]
    [TestCase("Zweihander", "N", 180f, -0.8125f, -0.4375f)]
    [TestCase("Zweihander", "NE", 135f, -0.8125f, -0.4375f)]
    [TestCase("Zweihander", "NW", -135f, -0.8125f, -0.4375f)]
    [TestCase("Zweihander", "S", 0f, -0.8125f, -0.4375f)]
    [TestCase("Zweihander", "SE", 45f, -0.8125f, -0.4375f)]
    [TestCase("Zweihander", "SW", -45f, -0.8125f, -0.4375f)]
    [TestCase("LongSword", "N", 180f, -0.71875f, -0.46875f)]
    [TestCase("LongSword", "NE", 135f, -0.71875f, -0.46875f)]
    [TestCase("LongSword", "NW", -135f, -0.71875f, -0.46875f)]
    [TestCase("LongSword", "S", 0f, -0.71875f, -0.46875f)]
    [TestCase("LongSword", "SE", 45f, -0.71875f, -0.46875f)]
    [TestCase("LongSword", "SW", -45f, -0.71875f, -0.46875f)]
    public void TwoHandedAcrossFacing_HandsHoldTheHandleAndTheStrikeCrossesTheFacing(
        string weapon, string direction, float angle, float handleBottomY, float handleTopY)
    {
        WeaponDefinition.PresentationConfig presentation = TwoHandedDefinition(weapon).Presentation;
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(weapon, direction));
        Assert.That(clip, Is.Not.Null);
        Assert.That(presentation.AngleCorrection, Is.EqualTo(180f));

        float facing = angle - 90f;
        bool mirrored = Mathf.Cos(facing * Mathf.Deg2Rad) < -0.0001f;
        float correction = PlayerWeaponPresentationMath.ResolveAngleCorrection(presentation.AngleCorrection, mirrored);
        Vector2 visualPosition = PlayerWeaponPresentationMath.CalculateGripAlignedWeaponPosition(
            presentation.GripPoint, Vector2.one, correction);
        Vector2 grip = IdleGrip(direction);
        Vector2 rightAnchor = IdleHandAnchor("Right", direction);
        Vector2 leftAnchor = IdleHandAnchor("Left", direction);
        Vector2 handleBottom = new Vector2(0f, handleBottomY);
        Vector2 handleTop = new Vector2(0f, handleTopY);

        // A sprite point of the held weapon in the space of the hand pivots, following the presenter: the visual is
        // grip-aligned and turned by the resolved correction, the pivot mirrors Y and turns to the facing, and
        // MainHandGrip sits on the main hand, which turns by its own rotation.
        Vector2 WeaponPoint(float time, Vector2 spritePoint)
        {
            Vector2 held = Rotate(spritePoint, correction * Mathf.Deg2Rad) + visualPosition;
            if (mirrored) held.y = -held.y;
            Vector2 inHand = grip + Rotate(held, facing * Mathf.Deg2Rad);
            return Position(clip, Hand, time) + Rotate(inHand, HandAngle(clip, Hand, time));
        }
        Vector2 DrawnHand(string path, Vector2 anchor, float time) =>
            Position(clip, path, time) + Rotate(anchor, HandAngle(clip, path, time));
        float HeadAngleFromFacing(float time)
        {
            Vector2 head = WeaponPoint(time, presentation.BladeTip) - WeaponPoint(time, presentation.GripPoint);
            return Mathf.DeltaAngle(facing, Mathf.Atan2(head.y, head.x) * Mathf.Rad2Deg);
        }

        for (int step = 0; step * 0.05f <= clip.length; step++)
        {
            float time = step * 0.05f;
            Vector2 bottom = WeaponPoint(time, handleBottom);
            Vector2 top = WeaponPoint(time, handleTop);
            Assert.That(DistanceToSegment(DrawnHand(Hand, rightAnchor, time), bottom, top), Is.LessThanOrEqualTo(1f / 16f),
                $"{direction}@{time} main hand");
            Assert.That(DistanceToSegment(DrawnHand(SecondHand, leftAnchor, time), bottom, top), Is.LessThanOrEqualTo(1f / 16f),
                $"{direction}@{time} second hand");
        }
        Assert.That(HeadAngleFromFacing(0f), Is.EqualTo(-90f).Within(1f), $"{direction} rest: the tip lies across the facing");
        float closest = float.MaxValue;
        for (int step = 0; step * 0.01f <= clip.length; step++)
        {
            closest = Mathf.Min(closest, Mathf.Abs(HeadAngleFromFacing(step * 0.01f)));
        }
        // The strike reaches the facing (never 180 degrees away, as mirroring across the facing axis would put it).
        Assert.That(closest, Is.LessThanOrEqualTo(2f), $"{direction} strike: the tip reaches the facing");
    }

    // Long Sword's handle is 4 px shorter than the spacing its source animates, so its re-derived second hand
    // drifts further from the authored path than the other two.
    [TestCase("GreatHammer", 1.1f)]
    [TestCase("Zweihander", 1.2f)]
    [TestCase("LongSword", 3.5f)]
    public void TwoHandedAcrossFacingSouth_KeepsEveryAuthoredTransformCurveAndTheSecondHandNearItsAuthoredPath(
        string weapon, float maximumPixels)
    {
        AnimationClip source = TwoHandedSource(weapon);
        AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(weapon, "S"));
        Assert.That(source, Is.Not.Null);
        Assert.That(south, Is.Not.Null);
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source)
            .Where(b => b.type == typeof(Transform) &&
                !(b.path == SecondHand && (b.propertyName == "m_LocalPosition.x" || b.propertyName == "m_LocalPosition.y"))))
        {
            AssertSameKeys(AnimationUtility.GetEditorCurve(south, binding), AnimationUtility.GetEditorCurve(source, binding),
                $"{binding.path}/{binding.propertyName}");
        }

        // Only the second hand position is re-derived, and it stays near the authored path.
        for (int step = 0; step * 0.01f <= source.length; step++)
        {
            float time = step * 0.01f;
            Vector2 offset = Position(south, SecondHand, time) - Position(source, SecondHand, time);
            Assert.That(offset.magnitude, Is.LessThanOrEqualTo(maximumPixels / 16f), $"@{time}");
        }
    }

    [Test]
    public void CreateClip_TwoHandedWeaponWithoutSecondaryGripIsRejected()
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(LongSwordSource);
        WeaponDefinition invalid = UnityEngine.Object.Instantiate(LongSwordDefinition());
        try
        {
            var serialized = new SerializedObject(invalid);
            serialized.FindProperty("_presentation._secondaryGripPoint").vector2Value =
                serialized.FindProperty("_presentation._gripPoint").vector2Value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.Throws<ArgumentException>(() => DirectionalAnimationGenerator.CreateClip(source, "S", "LongSword", invalid));
            Assert.That(invalid.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("secondary grip point"));
        }
        finally { UnityEngine.Object.DestroyImmediate(invalid); }
    }

    [Test]
    public void HeldWeaponVisual_KeepsUnitScaleAssumedByTheSecondGrip()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/NetworkPlayer.prefab");
        var presenter = prefab.GetComponentInChildren<PlayerWeaponPresenter>(true);
        var serialized = new SerializedObject(presenter);
        var visual = (Transform)serialized.FindProperty("_mainHandWeaponVisual").objectReferenceValue;
        var pivot = (Transform)serialized.FindProperty("_mainHandWeaponPivot").objectReferenceValue;
        Assert.That(visual.localScale, Is.EqualTo(Vector3.one));
        Assert.That(pivot.localScale, Is.EqualTo(Vector3.one));
    }

    [Test]
    public void CreateClip_OneHandedContractStillDropsAuthoredLeftHandCurves()
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(LongSwordSource);
        AnimationClip oneHanded = DirectionalAnimationGenerator.CreateClip(source, "SE", "LongSword");
        try
        {
            Assert.That(AnimationUtility.GetCurveBindings(oneHanded).Any(b => b.path == SecondHand), Is.False);
        }
        finally { UnityEngine.Object.DestroyImmediate(oneHanded); }
    }

    [TestCase("MagicStaff", false)]
    [TestCase("LongSword", true)]
    [TestCase("Zweihander", true)]
    [TestCase("GreatHammer", true)]
    public void TwoHandedSource_SecondHandRotationShowsWhetherItHoldsTheWeapon(string weapon, bool holds)
    {
        // A hand on the handle turns rigidly with the main hand; the staff's left hand gestures on its own.
        AnimationClip source = TwoHandedSource(weapon);
        bool rigid = Curve(source, SecondHand, "localEulerAnglesRaw.z").keys
            .SequenceEqual(Curve(source, Hand, "localEulerAnglesRaw.z").keys);
        Assert.That(rigid, Is.EqualTo(holds));
        Assert.That(TwoHandedDefinition(weapon).Presentation.SecondHand, Is.EqualTo(holds
            ? SecondHandPresentation.HoldsSecondaryGrip
            : SecondHandPresentation.FollowsAuthoredMotion));
    }

    [TestCase("N", 180f)]
    [TestCase("NE", 135f)]
    [TestCase("NW", -135f)]
    [TestCase("S", 0f)]
    [TestCase("SE", 45f)]
    [TestCase("SW", -45f)]
    public void MagicStaffOutput_TurnsBothAuthoredHandsWithTheFacingAndKeepsTheirArt(string direction, float angle)
    {
        AnimationClip source = TwoHandedSource("MagicStaff");
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput("MagicStaff", direction));
        Assert.That(source, Is.Not.Null);
        Assert.That(clip, Is.Not.Null);

        // The authored source stays untouched: it loops and keeps its second-hand motion.
        Assert.That(AnimationUtility.GetAnimationClipSettings(source).loopTime, Is.True);
        Assert.That(Curve(source, SecondHand, "localEulerAnglesRaw.z"), Is.Not.Null);

        Assert.That(clip.isLooping, Is.False);
        Assert.That(clip.length, Is.EqualTo(source.length).Within(0.00001f));
        Assert.That(AnimationUtility.GetCurveBindings(clip).All(b => b.path == Hand || b.path == Grip ||
            (b.path == SecondHand && b.type == typeof(Transform))), Is.True,
            "A second hand off the weapon keeps LeftHand-layer sorting.");
        Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip).All(b => b.path == Hand), Is.True,
            "The LeftHand layer keeps owning the second-hand sprite.");

        // Rotation art, depth and timing of both hands are authored.
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source)
            .Where(b => (b.path == Hand || b.path == SecondHand) &&
                b.propertyName != "m_LocalPosition.x" && b.propertyName != "m_LocalPosition.y"))
        {
            Assert.That(AnimationUtility.GetEditorCurve(clip, binding).keys,
                Is.EqualTo(AnimationUtility.GetEditorCurve(source, binding).keys), $"{binding.path}/{binding.propertyName}");
        }

        // Both trajectories turn with the facing at their authored key times, values and tangents alike.
        float radians = angle * Mathf.Deg2Rad;
        foreach (string path in new[] { Hand, SecondHand })
        {
            Keyframe[] sx = Curve(source, path, "m_LocalPosition.x").keys;
            Keyframe[] sy = Curve(source, path, "m_LocalPosition.y").keys;
            Keyframe[] cx = Curve(clip, path, "m_LocalPosition.x").keys;
            Keyframe[] cy = Curve(clip, path, "m_LocalPosition.y").keys;
            Assert.That(cx.Select(key => key.time), Is.EqualTo(sx.Select(key => key.time)), path);
            Assert.That(cy.Select(key => key.time), Is.EqualTo(sy.Select(key => key.time)), path);
            for (int i = 0; i < sx.Length; i++)
            {
                Vector2 value = Rotate(new Vector2(sx[i].value, sy[i].value), radians);
                Vector2 inTangent = Rotate(new Vector2(sx[i].inTangent, sy[i].inTangent), radians);
                Vector2 outTangent = Rotate(new Vector2(sx[i].outTangent, sy[i].outTangent), radians);
                Assert.That(cx[i].value, Is.EqualTo(value.x).Within(0.00002f), $"{path}@{sx[i].time}");
                Assert.That(cy[i].value, Is.EqualTo(value.y).Within(0.00002f), $"{path}@{sx[i].time}");
                Assert.That(cx[i].inTangent, Is.EqualTo(inTangent.x).Within(0.0001f), $"{path}@{sx[i].time}");
                Assert.That(cy[i].inTangent, Is.EqualTo(inTangent.y).Within(0.0001f), $"{path}@{sx[i].time}");
                Assert.That(cx[i].outTangent, Is.EqualTo(outTangent.x).Within(0.0001f), $"{path}@{sx[i].time}");
                Assert.That(cy[i].outTangent, Is.EqualTo(outTangent.y).Within(0.0001f), $"{path}@{sx[i].time}");
            }
        }

        AssertImportedBindings(TwoHandedOutput("MagicStaff", direction), direction);
        if (direction == "S")
        {
            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source))
                Assert.That(AnimationUtility.GetEditorCurve(clip, binding).keys,
                    Is.EqualTo(AnimationUtility.GetEditorCurve(source, binding).keys), $"{binding.path}/{binding.propertyName}");
        }
    }

    [Test]
    public void CreateClip_SecondHandPresentationIsSelectedByWeaponDataNotIdentity()
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(LongSwordSource);
        WeaponDefinition authored = UnityEngine.Object.Instantiate(LongSwordDefinition());
        try
        {
            var serialized = new SerializedObject(authored);
            serialized.FindProperty("_presentation._secondHand").intValue = (int)SecondHandPresentation.FollowsAuthoredMotion;
            // A hand that does not hold the weapon needs no secondary grip point.
            serialized.FindProperty("_presentation._secondaryGripPoint").vector2Value =
                serialized.FindProperty("_presentation._gripPoint").vector2Value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(authored.TryValidate(out string error), Is.True, error);

            AnimationClip clip = DirectionalAnimationGenerator.CreateClip(source, "SE", "LongSword", authored);
            try
            {
                Assert.That(Curve(clip, SecondHand, "m_SortingOrder"), Is.Null);
                Keyframe[] sx = Curve(source, SecondHand, "m_LocalPosition.x").keys;
                Keyframe[] sy = Curve(source, SecondHand, "m_LocalPosition.y").keys;
                Keyframe[] cx = Curve(clip, SecondHand, "m_LocalPosition.x").keys;
                Assert.That(cx, Has.Length.EqualTo(sx.Length));
                for (int i = 0; i < sx.Length; i++)
                    Assert.That(cx[i].value, Is.EqualTo(Rotate(new Vector2(sx[i].value, sy[i].value), 45f * Mathf.Deg2Rad).x).Within(0.00002f));
            }
            finally { UnityEngine.Object.DestroyImmediate(clip); }
        }
        finally { UnityEngine.Object.DestroyImmediate(authored); }
    }

    [Test]
    public void OneHandedWeapon_RejectsASecondHandPresentation()
    {
        WeaponDefinition oneHanded = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/MagicWandWeaponDefinition.asset"));
        try
        {
            Assert.That(oneHanded.Handedness, Is.EqualTo(WeaponHandedness.OneHanded));
            var serialized = new SerializedObject(oneHanded);
            serialized.FindProperty("_presentation._secondHand").intValue = (int)SecondHandPresentation.FollowsAuthoredMotion;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(oneHanded.TryValidate(out string error), Is.False);
            Assert.That(error, Does.Contain("second-hand presentation"));
        }
        finally { UnityEngine.Object.DestroyImmediate(oneHanded); }
    }

    [TestCaseSource(nameof(WeaponDrivenBowFacings))]
    public void BowOutput_WeaponPoseOwnsTheBowAndPlacesBothHandsOnIt(string bowName, string direction, float angle,
        float x, float y)
    {
        AnimationClip source = TwoHandedSource(bowName);
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(bowName, direction));
        Assert.That(source, Is.Not.Null);
        Assert.That(clip, Is.Not.Null);

        // The authored source stays untouched: it loops, the left hand is the bow arm and the right hand draws.
        Assert.That(AnimationUtility.GetAnimationClipSettings(source).loopTime, Is.True);
        Assert.That(Curve(source, Hand, "localEulerAnglesRaw.z"), Is.Null);
        Assert.That(Curve(source, SecondHand, "localEulerAnglesRaw.z"), Is.Not.Null);

        // The authored motion plays whole between an ease out of locomotion and an ease back into it.
        const float blend = DirectionalAnimationGenerator.WeaponDrivenBlendSeconds;
        Assert.That(clip.isLooping, Is.False);
        Assert.That(clip.length, Is.EqualTo(source.length + 2f * blend).Within(0.00001f));
        Assert.That(AnimationUtility.GetCurveBindings(clip).All(b => b.path == Hand || b.path == Grip ||
            (b.type == typeof(Transform) && (b.path == SecondHand || b.path == WeaponPose))), Is.True,
            "Only both hands and the weapon pose move; the presenter owns the bow hand's sorting.");
        Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip).All(b => b.path == Hand), Is.True,
            "The LeftHand layer keeps owning the second-hand sprite.");

        // Rotation art and depth stay authored on each hand; the bow takes the bow arm's rotation art.
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source)
            .Where(b => (b.path == Hand || b.path == SecondHand) && !b.propertyName.StartsWith("m_LocalPosition.x", StringComparison.Ordinal) &&
                !b.propertyName.StartsWith("m_LocalPosition.y", StringComparison.Ordinal)))
        {
            AnimationCurve authored = AnimationUtility.GetEditorCurve(source, binding);
            AnimationCurve baked = AnimationUtility.GetEditorCurve(clip, binding);
            Assert.That(baked.keys.Skip(1).Take(authored.length).Select(key => key.time - blend),
                Is.EqualTo(authored.keys.Select(key => key.time)).Within(0.00001f), $"{binding.path}/{binding.propertyName}");
            foreach (Keyframe key in authored.keys)
                Assert.That(baked.Evaluate(key.time + blend), Is.EqualTo(key.value).Within(0.00001f), $"{binding.path}/{binding.propertyName}@{key.time}");
        }
        foreach (Keyframe key in Curve(source, SecondHand, "localEulerAnglesRaw.z").keys)
            Assert.That(Curve(clip, WeaponPose, "localEulerAnglesRaw.z").Evaluate(key.time + blend), Is.EqualTo(key.value).Within(0.00001f));

        // Every authored key time stays keyed on both hands and the weapon pose.
        foreach (string path in new[] { Hand, SecondHand, WeaponPose })
        {
            float[] times = Curve(clip, path, "m_LocalPosition.x").keys.Select(key => key.time).ToArray();
            foreach (Keyframe key in Curve(source, SecondHand, "m_LocalPosition.x").keys)
                Assert.That(times.Any(time => Mathf.Abs(time - key.time - blend) < 0.0001f), Is.True, $"{path}@{key.time}");
        }

        // Both ends rest in the facing's locomotion pose: WeaponPose in the idle drawn left hand, the hands at
        // their transform origin, nothing rotated, so the instant Idle/Attack transitions do not snap.
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim");
        foreach (float time in new[] { 0f, clip.length })
        {
            Assert.That(Vector2.Distance(Position(clip, WeaponPose, time), Position(idle, WeaponPose, 0f)), Is.LessThan(0.00001f), $"@{time}");
            Assert.That(Position(clip, SecondHand, time).magnitude, Is.LessThan(0.00001f), $"@{time}");
            Assert.That(Position(clip, Hand, time).magnitude, Is.LessThan(0.00001f), $"@{time}");
            Assert.That(Curve(clip, WeaponPose, "localEulerAnglesRaw.z").Evaluate(time), Is.EqualTo(0f).Within(0.00001f), $"@{time}");
        }

        // The bow pose and the string-hand target are the south drawn points turned about the aim center.
        Vector2 aim = AimCenter(source);
        float radians = angle * Mathf.Deg2Rad;
        Vector2 leftAnchor = IdleHandAnchor("Left", direction);
        Vector2 rightAnchor = IdleHandAnchor("Right", direction);
        for (float time = 0f; time <= clip.length + 0.0001f; time += 0.025f)
        {
            string at = $"{direction}@{time:0.000}";
            float bowAngle = Curve(clip, WeaponPose, "localEulerAnglesRaw.z").Evaluate(time) * Mathf.Deg2Rad;
            Vector2 bow = Position(clip, WeaponPose, time);
            Vector2 left = Position(clip, SecondHand, time) + Rotate(leftAnchor, bowAngle);
            // The bow hand holds the grip in every frame, blends included.
            Assert.That(Vector2.Distance(left, bow), Is.LessThan(0.001f), $"The bow hand holds the grip {at}.");
            float authoredTime = time - blend;
            if (authoredTime < -0.0001f || authoredTime > source.length + 0.0001f) continue;
            Vector2 right = Position(clip, Hand, time) + rightAnchor;
            Vector2 expectedBow = aim + Rotate(SouthDrawn(source, SecondHand, authoredTime) - aim, radians);
            Vector2 expectedRight = aim + Rotate(SouthDrawn(source, Hand, authoredTime) - aim, radians);
            Assert.That(Vector2.Distance(bow, expectedBow), Is.LessThan(0.001f), $"The bow follows its own pose {at}.");
            Assert.That(Vector2.Distance(right, expectedRight), Is.LessThan(0.001f), $"The string hand follows its target {at}.");
        }

        AssertImportedBindings(TwoHandedOutput(bowName, direction), direction);
        if (direction != "S") return;
        // South reconstructs the authored art: every drawn hand stays where the source draws it.
        for (float time = 0f; time <= source.length + 0.0001f; time += 0.025f)
        {
            foreach (string path in new[] { Hand, SecondHand })
            {
                Assert.That(Vector2.Distance(Position(clip, path, time + blend), Position(source, path, time)), Is.LessThan(0.001f),
                    $"{path}@{time:0.000}");
            }
        }
    }

    [TestCaseSource(nameof(WeaponDrivenBowFacings))]
    public void BowOutput_ProjectsTheBowTowardTheTargetAndDrawsTheStringBehindIt(string bowName, string direction,
        float angle, float x, float y)
    {
        AnimationClip source = TwoHandedSource(bowName);
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput(bowName, direction));
        Vector2 facing = new Vector2(x, y).normalized;
        Vector2 aim = AimCenter(source);
        Vector2 rightAnchor = IdleHandAnchor("Right", direction);
        const float blend = DirectionalAnimationGenerator.WeaponDrivenBlendSeconds;
        // The full draw starts the authored hold and the release is the string-hand key after it.
        Keyframe[] drawKeys = Curve(source, Hand, "m_LocalPosition.x").keys;
        int hold = DrawHoldIndex(source);
        float draw = drawKeys[hold].time + blend;
        float release = drawKeys[hold + 2].time + blend;
        // The bow never migrates toward the feet: through the whole authored motion it stays forward of the aim
        // center and of the body origin; only the blends travel from and back to the locomotion rest. Turning about
        // the aim center keeps the distance to it, so the distance to the body origin in back facings shrinks with
        // the aim height: Compound Bow draws lower than Long Bow, so its north ready pose sits closer to the body.
        float minimumForwardDistance = bowName == "LongBow" ? 0.3f : 0.15f;
        for (float time = blend; time <= source.length + blend + 0.0001f; time += 0.01f)
        {
            Vector2 pose = Position(clip, WeaponPose, time);
            Assert.That(Vector2.Dot(pose - aim, facing), Is.GreaterThan(0.3f),
                $"The bow stays forward of the aim center @{time:0.00}.");
            Assert.That(Vector2.Dot(pose, facing), Is.GreaterThan(minimumForwardDistance),
                $"The bow stays forward of the body @{time:0.00}.");
        }
        Vector2 rest = Position(clip, WeaponPose, blend);
        foreach (float time in new[] { draw, release })
        {
            Vector2 bow = Position(clip, WeaponPose, time);
            Vector2 drawHand = Position(clip, Hand, time) + rightAnchor;
            Assert.That(Vector2.Dot(bow - aim, facing), Is.GreaterThan(0.5f), $"The bow reaches toward the target @{time}.");
            Assert.That(Vector2.Dot(bow - rest, facing), Is.GreaterThan(0.1f), $"The draw pushes the bow toward the target @{time}.");
            Assert.That(Vector2.Dot(drawHand - bow, facing), Is.LessThan(-0.5f), $"The string hand stays behind the bow @{time}.");
        }
    }

    // Light Crossbow is weapon-driven like the bows, but its south source authors no draw hold: both hands recoil
    // together at the shot. The aim center is then the string hand's height at the first key, the ready pose.
    [TestCase("N", 180f)]
    [TestCase("NE", 135f)]
    [TestCase("NW", -135f)]
    [TestCase("S", 0f)]
    [TestCase("SE", 45f)]
    [TestCase("SW", -45f)]
    public void LightCrossbowOutput_WeaponPoseOwnsTheCrossbowAndPlacesBothHandsOnIt(string direction, float angle)
    {
        AnimationClip source = TwoHandedSource("LightCrossbow");
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(TwoHandedOutput("LightCrossbow", direction));
        Assert.That(source, Is.Not.Null);
        Assert.That(clip, Is.Not.Null);
        const float blend = DirectionalAnimationGenerator.WeaponDrivenBlendSeconds;
        Assert.That(clip.isLooping, Is.False);
        Assert.That(clip.length, Is.EqualTo(source.length + 2f * blend).Within(0.00001f));

        float firstKey = Curve(source, Hand, "m_LocalPosition.x").keys[0].time;
        Vector2 aim = new Vector2(0f, SouthDrawn(source, Hand, firstKey).y);
        float radians = angle * Mathf.Deg2Rad;
        Vector2 leftAnchor = IdleHandAnchor("Left", direction);
        Vector2 rightAnchor = IdleHandAnchor("Right", direction);
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim");
        foreach (float time in new[] { 0f, clip.length })
            Assert.That(Vector2.Distance(Position(clip, WeaponPose, time), Position(idle, WeaponPose, 0f)), Is.LessThan(0.00001f), $"@{time}");

        for (float time = 0f; time <= clip.length + 0.0001f; time += 0.025f)
        {
            string at = $"{direction}@{time:0.000}";
            float poseAngle = Curve(clip, WeaponPose, "localEulerAnglesRaw.z").Evaluate(time) * Mathf.Deg2Rad;
            Vector2 pose = Position(clip, WeaponPose, time);
            Vector2 left = Position(clip, SecondHand, time) + Rotate(leftAnchor, poseAngle);
            Assert.That(Vector2.Distance(left, pose), Is.LessThan(0.001f), $"The grip hand holds the crossbow {at}.");
            float authoredTime = time - blend;
            if (authoredTime < -0.0001f || authoredTime > source.length + 0.0001f) continue;
            // The authored trigger hand carries a rotation, which turns its idle sprite anchor.
            AnimationCurve handAngle = Curve(clip, Hand, "localEulerAnglesRaw.z");
            Vector2 right = Position(clip, Hand, time) +
                Rotate(rightAnchor, handAngle != null ? handAngle.Evaluate(time) * Mathf.Deg2Rad : 0f);
            Assert.That(Vector2.Distance(pose, aim + Rotate(SouthDrawn(source, SecondHand, authoredTime) - aim, radians)),
                Is.LessThan(0.001f), $"The crossbow follows its own pose {at}.");
            Assert.That(Vector2.Distance(right, aim + Rotate(SouthDrawn(source, Hand, authoredTime) - aim, radians)),
                Is.LessThan(0.001f), $"The trigger hand follows its target {at}.");
        }
        AssertImportedBindings(TwoHandedOutput("LightCrossbow", direction), direction);
    }

    [TestCase("Idle", "N")]
    [TestCase("Idle", "NE")]
    [TestCase("Idle", "NW")]
    [TestCase("Idle", "S")]
    [TestCase("Idle", "SE")]
    [TestCase("Idle", "SW")]
    [TestCase("Walk", "N")]
    [TestCase("Walk", "NE")]
    [TestCase("Walk", "NW")]
    [TestCase("Walk", "S")]
    [TestCase("Walk", "SE")]
    [TestCase("Walk", "SW")]
    [TestCase("Sprint", "N")]
    [TestCase("Sprint", "NE")]
    [TestCase("Sprint", "NW")]
    [TestCase("Sprint", "S")]
    [TestCase("Sprint", "SE")]
    [TestCase("Sprint", "SW")]
    public void LocomotionGrips_RestInEveryDrawnLeftHandFrame(string motion, string direction)
    {
        AnimationClip body = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/{motion}/{motion}_{direction}.anim");
        AnimationClip hand = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            $"Assets/Animations/Player/{motion}/LeftHand/LeftHand_{motion}_{direction}.anim");
        Assert.That(body, Is.Not.Null);
        Assert.That(hand, Is.Not.Null);
        ObjectReferenceKeyframe[] frames = AnimationUtility.GetObjectReferenceCurve(hand,
            new EditorCurveBinding { path = SecondHand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" });

        AnimationClip regenerated = UnityEngine.Object.Instantiate(body);
        try
        {
            EditorCurveBinding[] originalBindings = AnimationUtility.GetCurveBindings(regenerated)
                .Where(binding => binding.path != WeaponPose && binding.path != OffHandGrip &&
                    !(binding.path == SecondHand && binding.propertyName == "m_SortingOrder")).ToArray();
            AnimationCurve[] originalCurves = originalBindings
                .Select(binding => AnimationUtility.GetEditorCurve(regenerated, binding)).ToArray();
            EditorCurveBinding[] spriteBindings = AnimationUtility.GetObjectReferenceCurveBindings(regenerated);
            ObjectReferenceKeyframe[][] spriteCurves = spriteBindings
                .Select(binding => AnimationUtility.GetObjectReferenceCurve(regenerated, binding)).ToArray();
            DirectionalAnimationGenerator.WriteWeaponPoseLocomotion(regenerated, hand);
            foreach (string property in new[] { "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z",
                "localEulerAnglesRaw.x", "localEulerAnglesRaw.y", "localEulerAnglesRaw.z" })
            {
                Keyframe[] keys = Curve(body, WeaponPose, property)?.keys;
                Assert.That(keys, Is.Not.Null, $"{motion}_{direction} misses its WeaponPose {property} curve.");
                Assert.That(keys, Is.EqualTo(Curve(regenerated, WeaponPose, property).keys), property);
                Assert.That(keys[keys.Length - 1].time, Is.EqualTo(body.length).Within(0.0001f), property);
                if (property.StartsWith("localEulerAnglesRaw", StringComparison.Ordinal))
                    Assert.That(keys.All(key => key.value == 0f), Is.True, $"{property} rests unrotated.");
                else
                    Assert.That(keys.All(key => float.IsPositiveInfinity(key.outTangent)), Is.True, $"{property} is stepped.");
            }
            foreach (string property in new[] { "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z" })
            {
                Keyframe[] gripKeys = Curve(body, OffHandGrip, property)?.keys;
                Assert.That(gripKeys, Is.Not.Null, $"{motion}_{direction} misses its OffHandGrip {property} curve.");
                Assert.That(gripKeys, Is.EqualTo(Curve(regenerated, OffHandGrip, property).keys), property);
                Assert.That(gripKeys, Is.EqualTo(Curve(body, WeaponPose, property).keys), property);
                Assert.That(gripKeys[gripKeys.Length - 1].time, Is.EqualTo(body.length).Within(0.0001f), property);
                Assert.That(gripKeys.All(key => float.IsPositiveInfinity(key.outTangent)), Is.True, $"{property} is stepped.");
            }
            foreach (ObjectReferenceKeyframe frame in frames)
            {
                Vector2 anchor = DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)frame.value);
                Vector2 pose = Position(body, WeaponPose, frame.time + 0.0001f);
                Assert.That(pose.x, Is.EqualTo(anchor.x).Within(0.00001f), $"{frame.time}");
                Assert.That(pose.y, Is.EqualTo(anchor.y).Within(0.00001f), $"{frame.time}");
                Vector2 grip = Position(body, OffHandGrip, frame.time + 0.0001f);
                Assert.That(grip.x, Is.EqualTo(anchor.x).Within(0.00001f), $"{frame.time}");
                Assert.That(grip.y, Is.EqualTo(anchor.y).Within(0.00001f), $"{frame.time}");
            }
            Assert.That(AnimationUtility.GetCurveBindings(regenerated)
                .Where(binding => binding.path != WeaponPose && binding.path != OffHandGrip &&
                    !(binding.path == SecondHand && binding.propertyName == "m_SortingOrder")), Is.EquivalentTo(originalBindings));
            for (int i = 0; i < originalBindings.Length; i++)
                Assert.That(AnimationUtility.GetEditorCurve(regenerated, originalBindings[i]).keys,
                    Is.EqualTo(originalCurves[i].keys), originalBindings[i].path);
            Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(regenerated), Is.EquivalentTo(spriteBindings));
            for (int i = 0; i < spriteBindings.Length; i++)
                Assert.That(AnimationUtility.GetObjectReferenceCurve(regenerated, spriteBindings[i]),
                    Is.EqualTo(spriteCurves[i]), spriteBindings[i].path);
        }
        finally { UnityEngine.Object.DestroyImmediate(regenerated); }
    }

    [Test]
    public void WalkNorthWest_HandSheetsKeepAnatomicalIdentityAndGripsFollowDrawnHands()
    {
        AnimationClip body = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Player/Walk/Walk_NW.anim");
        Assert.That(body, Is.Not.Null);

        foreach (string hand in new[] { "Left", "Right" })
        {
            string path = hand == "Left" ? SecondHand : Hand;
            string gripPath = hand == "Left" ? OffHandGrip : Grip;
            AnimationClip northWest = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/Walk/{hand}Hand/{hand}Hand_Walk_NW.anim");
            string opposite = hand == "Left" ? "Right" : "Left";
            AnimationClip northEastOpposite = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Player/Walk/{opposite}Hand/{opposite}Hand_Walk_NE.anim");
            Assert.That(northWest, Is.Not.Null);
            Assert.That(northEastOpposite, Is.Not.Null);

            ObjectReferenceKeyframe[] frames = AnimationUtility.GetObjectReferenceCurve(northWest,
                new EditorCurveBinding { path = path, type = typeof(SpriteRenderer), propertyName = "m_Sprite" });
            ObjectReferenceKeyframe[] mirrorFrames = AnimationUtility.GetObjectReferenceCurve(northEastOpposite,
                new EditorCurveBinding
                {
                    path = opposite == "Left" ? SecondHand : Hand,
                    type = typeof(SpriteRenderer), propertyName = "m_Sprite"
                });
            Assert.That(frames, Has.Length.EqualTo(8));
            Assert.That(mirrorFrames, Has.Length.EqualTo(frames.Length));

            AnimationCurve x = Curve(body, gripPath, "m_LocalPosition.x");
            AnimationCurve y = Curve(body, gripPath, "m_LocalPosition.y");
            AnimationCurve z = Curve(body, gripPath, "m_LocalPosition.z");
            Assert.That(x, Is.Not.Null);
            Assert.That(y, Is.Not.Null);
            Assert.That(z, Is.Not.Null);
            Assert.That(x.keys, Has.Length.EqualTo(frames.Length + 1));
            Assert.That(y.keys, Has.Length.EqualTo(frames.Length + 1));
            Assert.That(z.keys, Has.Length.EqualTo(frames.Length + 1));
            for (int i = 0; i < frames.Length; i++)
            {
                Vector2 anchor = DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)frames[i].value);
                Vector2 mirrored = DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)mirrorFrames[i].value);
                Assert.That(frames[i].time, Is.EqualTo(mirrorFrames[i].time).Within(0.00001f));
                Assert.That(anchor.x, Is.EqualTo(-mirrored.x).Within(0.00001f), $"{hand} frame {i} identity");
                Assert.That(anchor.y, Is.EqualTo(mirrored.y).Within(0.00001f), $"{hand} frame {i} height");
                Assert.That(x.keys[i].time, Is.EqualTo(frames[i].time).Within(0.00001f));
                Assert.That(y.keys[i].time, Is.EqualTo(frames[i].time).Within(0.00001f));
                Assert.That(x.keys[i].value, Is.EqualTo(anchor.x).Within(0.00001f));
                Assert.That(y.keys[i].value, Is.EqualTo(anchor.y).Within(0.00001f));
                Assert.That(z.keys[i].value, Is.EqualTo(0f));
            }
            Assert.That(x.keys[x.length - 1].time, Is.EqualTo(body.length).Within(0.00001f));
            Assert.That(x.keys[x.length - 1].value, Is.EqualTo(x.keys[x.length - 2].value));
            Assert.That(y.keys[y.length - 1].value, Is.EqualTo(y.keys[y.length - 2].value));
            Assert.That(x.keys.All(key => float.IsPositiveInfinity(key.outTangent)), Is.True);
            Assert.That(y.keys.All(key => float.IsPositiveInfinity(key.outTangent)), Is.True);
            Assert.That(z.keys.All(key => float.IsPositiveInfinity(key.outTangent)), Is.True);

            if (hand == "Left")
            {
                foreach (string axis in new[] { "x", "y", "z" })
                    Assert.That(Curve(body, WeaponPose, "m_LocalPosition." + axis).keys,
                        Is.EqualTo(Curve(body, OffHandGrip, "m_LocalPosition." + axis).keys));
            }
        }
    }

    [TestCase("LongSword")]
    [TestCase("Zweihander")]
    [TestCase("GreatHammer")]
    [TestCase("MagicStaff")]
    public void HandHeldOutputs_DoNotAnimateTheWeaponPose(string weapon)
    {
        Assert.That(TwoHandedDefinition(weapon).Presentation.Rig, Is.EqualTo(WeaponRig.HandHeld));
        AnimationClip clip = DirectionalAnimationGenerator.CreateClip(TwoHandedSource(weapon), "SE", weapon, TwoHandedDefinition(weapon));
        try
        {
            Assert.That(AnimationUtility.GetCurveBindings(clip).Any(b => b.path == WeaponPose), Is.False);
        }
        finally { UnityEngine.Object.DestroyImmediate(clip); }
    }

    [Test]
    public void WeaponDrivenRig_RequiresATwoHandedWeaponWhoseSecondHandFollowsItsAuthoredMotion()
    {
        WeaponDefinition oneHanded = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<WeaponDefinition>(
            "Assets/Scriptable Objects/Loot/Definitions/MagicWandWeaponDefinition.asset"));
        WeaponDefinition holdsGrip = UnityEngine.Object.Instantiate(LongSwordDefinition());
        try
        {
            foreach (WeaponDefinition weapon in new[] { oneHanded, holdsGrip })
            {
                var serialized = new SerializedObject(weapon);
                serialized.FindProperty("_presentation._rig").intValue = (int)WeaponRig.WeaponDriven;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(weapon.TryValidate(out string error), Is.False, weapon.name);
                Assert.That(error, Does.Contain("weapon-driven rig"), weapon.name);
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(oneHanded);
            UnityEngine.Object.DestroyImmediate(holdsGrip);
        }
    }

    // South drawn hand: its transform plus its south idle sprite anchor turned by the hand's rotation.
    private static Vector2 SouthDrawn(AnimationClip source, string path, float time)
    {
        AnimationCurve angle = Curve(source, path, "localEulerAnglesRaw.z");
        float radians = angle != null ? angle.Evaluate(time) * Mathf.Deg2Rad : 0f;
        return Position(source, path, time) + Rotate(IdleHandAnchor(path == Hand ? "Right" : "Left", "S"), radians);
    }

    // The aim center: on the body axis at the south string hand's height during its authored draw hold.
    private static Vector2 AimCenter(AnimationClip source) =>
        new Vector2(0f, SouthDrawn(source, Hand, Curve(source, Hand, "m_LocalPosition.x").keys[DrawHoldIndex(source)].time).y);

    // The authored draw hold: the first two consecutive string-hand keys at the same position.
    private static int DrawHoldIndex(AnimationClip source)
    {
        Keyframe[] x = Curve(source, Hand, "m_LocalPosition.x").keys;
        Keyframe[] y = Curve(source, Hand, "m_LocalPosition.y").keys;
        return Enumerable.Range(0, x.Length - 1).First(i => x[i].value == x[i + 1].value && y[i].value == y[i + 1].value);
    }

    [Test]
    public void MagicWandOutputs_BakeFromSouthAndRemainStableOnRepeat()
    {
        string root = GeneratedAnimationTestSandbox.Create();
        try { AssertMagicWandOutputsBakeFromSouthAndRemainStable(root); }
        finally { GeneratedAnimationTestSandbox.Delete(root); }
    }

    private static void AssertMagicWandOutputsBakeFromSouthAndRemainStable(string root)
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/MagicWand_Attack.anim");
        Assert.That(source, Is.Not.Null);
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        // The production menu and this check share the same Bake path. Re-running must retain asset identities.
        DirectionalAnimationGenerator.GenerateAssets("MagicWand", outputRoot: root);
        foreach (string direction in directions)
        {
            string path = $"{root}/MagicWand/MagicWand_Attack_{direction}.anim";
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Is.Not.Empty, direction);
            AnimationClip expected = DirectionalAnimationGenerator.CreateClip(source, direction, "MagicWand");
            try
            {
                AnimationClip actual = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                Assert.That(actual, Is.Not.Null, direction);
                Assert.That(actual.isLooping, Is.False, direction);
                Assert.That(AnimationUtility.GetCurveBindings(actual), Is.EquivalentTo(AnimationUtility.GetCurveBindings(expected)), direction);
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(expected))
                    Assert.That(AnimationUtility.GetEditorCurve(actual, binding).keys,
                        Is.EqualTo(AnimationUtility.GetEditorCurve(expected, binding).keys), $"{direction}/{binding.propertyName}");
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(expected))
                    Assert.That(AnimationUtility.GetObjectReferenceCurve(actual, binding),
                        Is.EqualTo(AnimationUtility.GetObjectReferenceCurve(expected, binding)), $"{direction}/{binding.propertyName}");
                AssertImportedBindings(path, direction);
            }
            finally { UnityEngine.Object.DestroyImmediate(expected); }
            DirectionalAnimationGenerator.Bake(source, direction, path, "MagicWand");
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid), direction);
        }
    }

    // Spellbook uses the two-handed HandHeld bake: its independent authored LeftHand motion
    // is retained, like Magic Staff, and the one-shot clips keep the source's 1.0 s length.
    [Test]
    public void SpellbookOutputs_BakeFromSouthKeepAuthoredLeftHandAndRemainStableOnRepeat()
    {
        string root = GeneratedAnimationTestSandbox.Create();
        try { AssertSpellbookOutputsBakeFromSouthKeepAuthoredLeftHandAndRemainStable(root); }
        finally { GeneratedAnimationTestSandbox.Delete(root); }
    }

    private static void AssertSpellbookOutputsBakeFromSouthKeepAuthoredLeftHandAndRemainStable(string root)
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/Spellbook_Attack.anim");
        Assert.That(source, Is.Not.Null);
        Assert.That(AnimationUtility.GetCurveBindings(source).Any(b => b.path.StartsWith("LeftHandPivot", StringComparison.Ordinal)),
            Is.True, "The source authors LeftHand motion.");
        WeaponDefinition weapon = AssetDatabase.LoadAssetAtPath<WeaponDefinition>(SpellbookDefinitionPath);
        Assert.That(weapon, Is.Not.Null);
        Assert.That(weapon.Handedness, Is.EqualTo(WeaponHandedness.TwoHanded));
        Assert.That(weapon.Presentation.SecondHand, Is.EqualTo(SecondHandPresentation.FollowsAuthoredMotion));
        Assert.That(weapon.Presentation.Rig, Is.EqualTo(WeaponRig.HandHeld));
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        DirectionalAnimationGenerator.GenerateAssets("Spellbook", weapon, outputRoot: root);
        foreach (string direction in directions)
        {
            string path = $"{root}/Spellbook/Spellbook_Attack_{direction}.anim";
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Is.Not.Empty, direction);
            AnimationClip expected = DirectionalAnimationGenerator.CreateClip(source, direction, "Spellbook", weapon);
            try
            {
                AnimationClip actual = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                Assert.That(actual, Is.Not.Null, direction);
                Assert.That(actual.isLooping, Is.False, direction);
                Assert.That(actual.length, Is.EqualTo(source.length).Within(0.00001f), direction);
                Assert.That(AnimationUtility.GetCurveBindings(actual).Any(b => b.path.StartsWith("LeftHandPivot", StringComparison.Ordinal)),
                    Is.True, $"{direction} keeps the authored LeftHand motion.");
                Assert.That(AnimationUtility.GetCurveBindings(actual).All(b => b.path == Hand || b.path == Grip ||
                    b.path.StartsWith("LeftHandPivot", StringComparison.Ordinal)),
                    Is.True, $"{direction} keeps both hand hierarchies.");
                Assert.That(AnimationUtility.GetCurveBindings(actual), Is.EquivalentTo(AnimationUtility.GetCurveBindings(expected)), direction);
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(expected))
                    Assert.That(AnimationUtility.GetEditorCurve(actual, binding).keys,
                        Is.EqualTo(AnimationUtility.GetEditorCurve(expected, binding).keys), $"{direction}/{binding.propertyName}");
                AssertImportedBindings(path, direction);
            }
            finally { UnityEngine.Object.DestroyImmediate(expected); }
            DirectionalAnimationGenerator.Bake(source, direction, path, "Spellbook", weapon);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid), direction);
        }
    }

    [Test]
    public void MagicSwordOutputs_BakeFromSouthAndRemainStableOnRepeat()
    {
        string root = GeneratedAnimationTestSandbox.Create();
        try { AssertMagicSwordOutputsBakeFromSouthAndRemainStable(root); }
        finally { GeneratedAnimationTestSandbox.Delete(root); }
    }

    private static void AssertMagicSwordOutputsBakeFromSouthAndRemainStable(string root)
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/MagicSword_Attack.anim");
        Assert.That(source, Is.Not.Null);
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        // A canonical slash also rewrites its definition's set and VFX: the sandbox copy takes those writes.
        WeaponDefinition weapon = GeneratedAnimationTestSandbox.CopyWeapon("MagicSword", root);
        DirectionalAnimationGenerator.GenerateAssets("MagicSword", weapon, outputRoot: root);
        foreach (string direction in directions)
        {
            string path = $"{root}/MagicSword/MagicSword_Attack_{direction}.anim";
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Is.Not.Empty, direction);
            AnimationClip expected = DirectionalAnimationGenerator.CreateClip(source, direction, "MagicSword");
            try
            {
                AnimationClip actual = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                Assert.That(actual, Is.Not.Null, direction);
                Assert.That(AnimationUtility.GetCurveBindings(actual), Is.EquivalentTo(AnimationUtility.GetCurveBindings(expected)), direction);
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(expected))
                    Assert.That(AnimationUtility.GetEditorCurve(actual, binding).keys,
                        Is.EqualTo(AnimationUtility.GetEditorCurve(expected, binding).keys), $"{direction}/{binding.propertyName}");
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(expected))
                    Assert.That(AnimationUtility.GetObjectReferenceCurve(actual, binding),
                        Is.EqualTo(AnimationUtility.GetObjectReferenceCurve(expected, binding)), $"{direction}/{binding.propertyName}");
                AssertImportedBindings(path, direction);
            }
            finally { UnityEngine.Object.DestroyImmediate(expected); }
            DirectionalAnimationGenerator.Bake(source, direction, path, "MagicSword");
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid), direction);
        }
    }

    [TestCase("N", 180f)]
    [TestCase("NE", 135f)]
    [TestCase("NW", -135f)]
    [TestCase("S", 0f)]
    [TestCase("SE", 45f)]
    [TestCase("SW", -45f)]
    public void MagicSwordOutput_KeepsRightHandArtAndDropsCurvesOutsideMainHandContract(string direction, float angle)
    {
        const string sourcePath = "Assets/Animations/Weapons/MagicSword_Attack.anim";
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(sourcePath);
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(MagicSwordRoot + direction + ".anim");
        Assert.That(source, Is.Not.Null);
        Assert.That(clip, Is.Not.Null);

        // The source stays untouched: it still loops and still carries LeftHand curves.
        Assert.That(AnimationUtility.GetAnimationClipSettings(source).loopTime, Is.True);
        Assert.That(AnimationUtility.GetCurveBindings(source).Any(b => b.path == "LeftHandPivot/LeftHand"), Is.True);

        Assert.That(clip.isLooping, Is.False);
        Assert.That(AnimationUtility.GetAnimationClipSettings(clip).loopTime, Is.False);
        Assert.That(clip.length, Is.EqualTo(source.length).Within(0.00001f));
        Assert.That(AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip))
            .All(b => b.path == Hand || b.path == Grip), Is.True);

        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(source)
            .Where(b => b.path == Hand && !b.propertyName.StartsWith("m_LocalPosition.", StringComparison.Ordinal)
                && !b.propertyName.Contains("Euler") && !b.propertyName.StartsWith("m_LocalRotation.")))
        {
            Assert.That(AnimationUtility.GetEditorCurve(clip, binding).keys,
                Is.EqualTo(AnimationUtility.GetEditorCurve(source, binding).keys), binding.propertyName);
        }

        // Both slash weapons now share canonical body geometry, not the authored south XY keys.
        AssertCanonicalSlashGeometry(clip, source, direction);

        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim");
        foreach (string axis in new[] { "x", "y", "z" })
        {
            float expected = Curve(idle, Grip, "m_LocalPosition." + axis).Evaluate(0f);
            Assert.That(Curve(clip, Grip, "m_LocalPosition." + axis).Evaluate(clip.length), Is.EqualTo(expected).Within(0.00002f));
        }
        AnimationClip handIdle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/RightHand/RightHand_Idle_{direction}.anim");
        var sprite = new EditorCurveBinding { path = Hand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
        Assert.That(AnimationUtility.GetObjectReferenceCurve(clip, sprite).Single().value,
            Is.SameAs(AnimationUtility.GetObjectReferenceCurve(handIdle, sprite)[0].value));
    }

    [TestCase("N", 180f)]
    [TestCase("NE", 135f)]
    [TestCase("NW", -135f)]
    [TestCase("S", 0f)]
    [TestCase("SE", 45f)]
    [TestCase("SW", -45f)]
    public void CreateClip_RotatesSouthTrajectoryAndAppliesDirectionalIdleState(string direction, float angle)
    {
        AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/ArmingSword_Attack.anim");
        Assert.That(south, Is.Not.Null);
        // The generic south-rotation contract remains for non-canonical weapons. Slash geometry
        // is independently exercised by AssertCanonicalSlashGeometry and the real-catalog suite.
        AnimationClip result = DirectionalAnimationGenerator.CreateClip(south, direction, "LegacyTrajectoryFixture");
        try
        {
            float radians = angle * Mathf.Deg2Rad;
            float cos = Mathf.Cos(radians);
            float sin = Mathf.Sin(radians);
            AnimationCurve sx = Curve(south, Hand, "m_LocalPosition.x");
            AnimationCurve sy = Curve(south, Hand, "m_LocalPosition.y");
            AnimationCurve rx = Curve(result, Hand, "m_LocalPosition.x");
            AnimationCurve ry = Curve(result, Hand, "m_LocalPosition.y");
            for (int i = 0; i < sx.length; i++)
            {
                Assert.That(rx.keys[i].time, Is.EqualTo(sx.keys[i].time));
                Assert.That(rx.keys[i].value, Is.EqualTo(cos * sx.keys[i].value - sin * sy.keys[i].value).Within(0.00001f));
                Assert.That(ry.keys[i].value, Is.EqualTo(sin * sx.keys[i].value + cos * sy.keys[i].value).Within(0.00001f));
                Assert.That(rx.keys[i].inTangent, Is.EqualTo(cos * sx.keys[i].inTangent - sin * sy.keys[i].inTangent).Within(0.00001f));
                Assert.That(ry.keys[i].outTangent, Is.EqualTo(sin * sx.keys[i].outTangent + cos * sy.keys[i].outTangent).Within(0.00001f));
                Assert.That(rx.keys[i].weightedMode, Is.EqualTo(sx.keys[i].weightedMode));
                Assert.That(ry.keys[i].inWeight, Is.EqualTo(sy.keys[i].inWeight));
                Assert.That(rx.keys[i].outWeight, Is.EqualTo(sx.keys[i].outWeight));
                if (i + 1 == sx.length) continue;
                for (int sample = 1; sample <= 3; sample++)
                {
                    float time = Mathf.Lerp(sx.keys[i].time, sx.keys[i + 1].time, sample / 4f);
                    Assert.That(rx.Evaluate(time), Is.EqualTo(cos * sx.Evaluate(time) - sin * sy.Evaluate(time)).Within(0.00002f));
                    Assert.That(ry.Evaluate(time), Is.EqualTo(sin * sx.Evaluate(time) + cos * sy.Evaluate(time)).Within(0.00002f));
                }
            }

            foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(south)
                .Where(b => b.path != Grip && !(b.path == Hand && b.propertyName.StartsWith("m_LocalPosition.", StringComparison.Ordinal))))
            {
                Assert.That(AnimationUtility.GetEditorCurve(result, binding).keys,
                    Is.EqualTo(AnimationUtility.GetEditorCurve(south, binding).keys), binding.propertyName);
            }
            AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim");
            foreach (string axis in new[] { "x", "y", "z" })
            {
                string property = "m_LocalPosition." + axis;
                float expected = Curve(idle, Grip, property).Evaluate(0f);
                Assert.That(Curve(result, Grip, property).Evaluate(0f), Is.EqualTo(expected).Within(0.00001f));
                Assert.That(Curve(result, Grip, property).Evaluate(result.length), Is.EqualTo(expected).Within(0.00001f));
            }
            AnimationClip handIdle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/RightHand/RightHand_Idle_{direction}.anim");
            var sprite = new EditorCurveBinding { path = Hand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
            Assert.That(AnimationUtility.GetObjectReferenceCurve(result, sprite).Single().value,
                Is.SameAs(AnimationUtility.GetObjectReferenceCurve(handIdle, sprite)[0].value));
            bool north = direction.StartsWith("N", StringComparison.Ordinal);
            AnimationCurve sorting = Curve(result, Hand, "m_SortingOrder");
            Assert.That(sorting == null, Is.EqualTo(!north));
            if (north) Assert.That(sorting.Evaluate(result.length), Is.EqualTo(-2f));
            Assert.That(Curve(south, Hand, "m_SortingOrder"), Is.Null, "Generating must not mutate south.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(result);
        }
    }

    [TestCase("N", 180f)]
    [TestCase("NE", 135f)]
    [TestCase("NW", -135f)]
    [TestCase("S", 0f)]
    [TestCase("SE", 45f)]
    [TestCase("SW", -45f)]
    public void GeneratedAsset_PersistsFloatAndSpriteBindings(string direction, float angle)
    {
        AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/ArmingSword_Attack.anim");
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Root + direction + ".anim");
        Assert.That(south, Is.Not.Null);
        Assert.That(clip, Is.Not.Null);
        Assert.That(clip.length, Is.EqualTo(south.length).Within(0.00001f));
        Assert.That(AnimationUtility.GetAnimationClipSettings(clip).loopTime,
            Is.EqualTo(AnimationUtility.GetAnimationClipSettings(south).loopTime));

        // Dense canonical geometry intentionally replaces the old six authored trajectory keys.
        AssertCanonicalSlashGeometry(clip, south, direction);

        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim");
        Assert.That(idle, Is.Not.Null);
        foreach (string axis in new[] { "x", "y", "z" })
        {
            AnimationCurve grip = Curve(clip, Grip, "m_LocalPosition." + axis);
            Assert.That(grip, Is.Not.Null);
            float expected = Curve(idle, Grip, "m_LocalPosition." + axis).Evaluate(0f);
            Assert.That(grip.Evaluate(0f), Is.EqualTo(expected).Within(0.00002f));
            Assert.That(grip.Evaluate(clip.length), Is.EqualTo(expected).Within(0.00002f));
        }
        AnimationClip handIdle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/RightHand/RightHand_Idle_{direction}.anim");
        Assert.That(handIdle, Is.Not.Null);
        var sprite = new EditorCurveBinding { path = Hand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
        Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(clip).Any(binding => SameBinding(binding, sprite)), Is.True);
        ObjectReferenceKeyframe[] sprites = AnimationUtility.GetObjectReferenceCurve(clip, sprite);
        Assert.That(sprites, Has.Length.EqualTo(1));
        Assert.That(sprites[0].time, Is.EqualTo(0f));
        Assert.That(sprites[0].value, Is.SameAs(AnimationUtility.GetObjectReferenceCurve(handIdle, sprite)[0].value));
        AnimationCurve sorting = Curve(clip, Hand, "m_SortingOrder");
        Assert.That(sorting == null, Is.EqualTo(!direction.StartsWith("N", StringComparison.Ordinal)));
        if (sorting != null)
        {
            Assert.That(sorting.Evaluate(0f), Is.EqualTo(-2f));
            Assert.That(sorting.Evaluate(clip.length), Is.EqualTo(-2f));
        }
    }

    [Test]
    public void SouthRetainsNonGeometricArtAndUsesCanonicalGeometry()
    {
        AnimationClip original = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/ArmingSword_Attack.anim");
        AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>(Root + "S.anim");
        Assert.That(AssetDatabase.GetAssetPath(original), Is.EqualTo("Assets/Animations/Weapons/ArmingSword_Attack.anim"));
        Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(original)), Is.Not.Empty);
        AssertCanonicalSlashGeometry(south, original, "S");
        // Position and planar rotation are deliberately replaced by the approved canonical arc.
        foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(original).Where(b =>
            !b.propertyName.StartsWith("m_LocalPosition.") && !b.propertyName.Contains("Euler") &&
            !b.propertyName.StartsWith("m_LocalRotation.")))
        {
            AnimationCurve source = AnimationUtility.GetEditorCurve(original, binding);
            AnimationCurve actual = AnimationUtility.GetEditorCurve(south, binding);
            Assert.That(actual.keys, Is.EqualTo(source.keys), binding.propertyName);
            for (int i = 0; i + 1 < source.length; i++)
                Assert.That(actual.Evaluate((source.keys[i].time + source.keys[i + 1].time) / 2f),
                    Is.EqualTo(source.Evaluate((source.keys[i].time + source.keys[i + 1].time) / 2f)).Within(0.00001f));
        }
    }

    [Test]
    public void CreateClip_ReconstructsCanonicalSouthAndPreservesSourceScaleEdits()
    {
        AnimationClip original = SourceWithExplicitScale();
        AnimationClip copy = UnityEngine.Object.Instantiate(original);
        var binding = new EditorCurveBinding { path = Hand, type = typeof(Transform), propertyName = "m_LocalScale.x" };
        try
        {
            AnimationCurve changed = AnimationUtility.GetEditorCurve(copy, binding);
            Keyframe[] keys = changed.keys;
            keys[0].value += 0.125f;
            changed.keys = keys;
            AnimationUtility.SetEditorCurve(copy, binding, changed);
            AnimationClip generated = DirectionalAnimationGenerator.CreateClip(copy, "S", "ArmingSword");
            try
            {
                Assert.That(Curve(generated, Hand, "m_LocalScale.x").keys[0].value,
                    Is.EqualTo(keys[0].value).Within(0.00001f));
                Assert.That(Curve(original, Hand, "m_LocalScale.x").keys[0].value,
                    Is.Not.EqualTo(keys[0].value));
            }
            finally { UnityEngine.Object.DestroyImmediate(generated); }
        }
        finally { UnityEngine.Object.DestroyImmediate(copy); UnityEngine.Object.DestroyImmediate(original); }
    }

    [Test]
    public void CreateClip_RejectsUnknownDirectionWithoutChangingSource()
    {
        AnimationClip south = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/ArmingSword_Attack.anim");
        Assert.Throws<ArgumentException>(() => DirectionalAnimationGenerator.CreateClip(south, "E", "ArmingSword"));
        Assert.That(Curve(south, Hand, "m_SortingOrder"), Is.Null);
    }

    [Test]
    public void Bake_RejectsOriginalAssetAsDestinationWithoutChangingIt()
    {
        const string sourcePath = "Assets/Animations/Weapons/ArmingSword_Attack.anim";
        AnimationClip original = AssetDatabase.LoadAssetAtPath<AnimationClip>(sourcePath);
        Assert.That(original, Is.Not.Null);
        string guid = AssetDatabase.AssetPathToGUID(sourcePath);
        float value = Curve(original, Hand, "m_LocalPosition.x").keys[0].value;

        Assert.Throws<ArgumentException>(() => DirectionalAnimationGenerator.Bake(original, "S", sourcePath, "ArmingSword"));
        Assert.That(AssetDatabase.AssetPathToGUID(sourcePath), Is.EqualTo(guid));
        Assert.That(Curve(original, Hand, "m_LocalPosition.x").keys[0].value, Is.EqualTo(value));
    }

    [TestCase("N")]
    [TestCase("NE")]
    [TestCase("NW")]
    [TestCase("S")]
    [TestCase("SE")]
    [TestCase("SW")]
    public void Bake_CreatesImportedBindingsAndPreservesGuidOnRepeat(string direction)
    {
        const string folder = "Assets/Tests/EditMode/Editor/Player/Presentation/ArmingSwordDirectionalGenerationScratch";
        string path = folder + "/ArmingSword_Attack_" + direction + ".anim";
        AnimationClip original = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/ArmingSword_Attack.anim");
        try
        {
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets/Tests/EditMode/Editor/Player/Presentation", "ArmingSwordDirectionalGenerationScratch");
            Assert.That(AssetDatabase.LoadAssetAtPath<AnimationClip>(path), Is.Null);
            DirectionalAnimationGenerator.Bake(original, direction, path, "ArmingSword");
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Is.Not.Empty);
            AssertImportedBindings(path, direction);
            DirectionalAnimationGenerator.Bake(original, direction, path, "ArmingSword");
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            AssertImportedBindings(path, direction);
        }
        finally
        {
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.DeleteAsset(folder);
        }
    }

    [Test]
    public void Bake_RecreatesDeletedSouthAndPersistsSourceScaleWithoutMutatingOriginal()
    {
        const string folder = "Assets/Tests/EditMode/Editor/Player/Presentation/ArmingSwordDirectionalGenerationScratch";
        string path = folder + "/ArmingSword_Attack_S.anim";
        AnimationClip original = SourceWithExplicitScale();
        AnimationClip copy = UnityEngine.Object.Instantiate(original);
        // Canonical geometry replaces source XY, but scale remains authored and must persist.
        var binding = new EditorCurveBinding { path = Hand, type = typeof(Transform), propertyName = "m_LocalScale.x" };
        float originalValue = AnimationUtility.GetEditorCurve(original, binding).keys[0].value;
        try
        {
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets/Tests/EditMode/Editor/Player/Presentation", "ArmingSwordDirectionalGenerationScratch");
            DirectionalAnimationGenerator.Bake(original, "S", path, "ArmingSword");
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
            Assert.That(AssetDatabase.LoadAssetAtPath<AnimationClip>(path), Is.Null);
            DirectionalAnimationGenerator.Bake(original, "S", path, "ArmingSword");
            AssertImportedBindings(path, "S");
            string runtimeSouthJson = EditorJsonUtility.ToJson(AssetDatabase.LoadAssetAtPath<AnimationClip>(Root + "S.anim"));
            AnimationCurve changed = AnimationUtility.GetEditorCurve(copy, binding);
            Keyframe[] keys = changed.keys;
            keys[0].value += 0.125f;
            changed.keys = keys;
            AnimationUtility.SetEditorCurve(copy, binding, changed);
            DirectionalAnimationGenerator.Bake(copy, "S", path, "ArmingSword");
            AnimationClip imported = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Assert.That(Curve(imported, Hand, "m_LocalScale.x").keys[0].value, Is.EqualTo(keys[0].value).Within(0.00001f));
            Assert.That(Curve(original, Hand, "m_LocalScale.x").keys[0].value, Is.EqualTo(originalValue));
            Assert.That(EditorJsonUtility.ToJson(AssetDatabase.LoadAssetAtPath<AnimationClip>(Root + "S.anim")),
                Is.EqualTo(runtimeSouthJson));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(copy);
            UnityEngine.Object.DestroyImmediate(original);
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.DeleteAsset(folder);
        }
    }

    [Test]
    public void RapierOutputs_AreReproducibleFromSingleSouthSource()
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            "Assets/Animations/Weapons/Rapier_Attack.anim");
        Assert.That(source, Is.Not.Null);
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        foreach (string direction in directions)
        {
            AnimationClip expected = AssetDatabase.LoadAssetAtPath<AnimationClip>(
                $"Assets/Animations/Weapons/Directional/Rapier/Rapier_Attack_{direction}.anim");
            AnimationClip first = DirectionalAnimationGenerator.CreateClip(source, direction, "Rapier");
            AnimationClip second = DirectionalAnimationGenerator.CreateClip(source, direction, "Rapier");
            try
            {
                Assert.That(expected, Is.Not.Null, direction);
                Assert.That(first.name, Is.EqualTo(expected.name));
                Assert.That(AnimationUtility.GetCurveBindings(first), Is.EquivalentTo(
                    AnimationUtility.GetCurveBindings(second)), direction);
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(first))
                {
                    Assert.That(AnimationUtility.GetEditorCurve(first, binding).keys,
                        Is.EqualTo(AnimationUtility.GetEditorCurve(second, binding).keys),
                        $"{direction}/{binding.propertyName}");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }
    }

    [Test]
    public void RondelDaggerOutputs_AreReproducibleFromSingleSouthSource()
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            "Assets/Animations/Weapons/RondelDagger_Attack.anim");
        Assert.That(source, Is.Not.Null);
        string[] directions = { "N", "NE", "NW", "S", "SE", "SW" };
        foreach (string direction in directions)
        {
            AnimationClip expected = AssetDatabase.LoadAssetAtPath<AnimationClip>(RondelRoot + direction + ".anim");
            AnimationClip first = DirectionalAnimationGenerator.CreateClip(source, direction, "RondelDagger");
            AnimationClip second = DirectionalAnimationGenerator.CreateClip(source, direction, "RondelDagger");
            try
            {
                Assert.That(expected, Is.Not.Null, direction);
                Assert.That(first.name, Is.EqualTo(expected.name));
                Assert.That(AnimationUtility.GetCurveBindings(first), Is.EquivalentTo(
                    AnimationUtility.GetCurveBindings(second)), direction);
                Assert.That(AnimationUtility.GetObjectReferenceCurveBindings(first), Is.EquivalentTo(
                    AnimationUtility.GetObjectReferenceCurveBindings(second)), direction);
                foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(first))
                {
                    Assert.That(AnimationUtility.GetEditorCurve(first, binding).keys,
                        Is.EqualTo(AnimationUtility.GetEditorCurve(second, binding).keys),
                        $"{direction}/{binding.propertyName}");
                    Assert.That(AnimationUtility.GetEditorCurve(first, binding).keys,
                        Is.EqualTo(AnimationUtility.GetEditorCurve(expected, binding).keys),
                        $"{direction}/{binding.propertyName}/output");
                }
                foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(first))
                {
                    Assert.That(AnimationUtility.GetObjectReferenceCurve(first, binding),
                        Is.EqualTo(AnimationUtility.GetObjectReferenceCurve(second, binding)),
                        $"{direction}/{binding.propertyName}");
                    Assert.That(AnimationUtility.GetObjectReferenceCurve(first, binding),
                        Is.EqualTo(AnimationUtility.GetObjectReferenceCurve(expected, binding)),
                        $"{direction}/{binding.propertyName}/output");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }
    }

    // Turned toward SE, the Rapier's south thrust carries its sideways windup up onto the face. Only that lift is
    // lowered: at or below the rest height, and in every other facing, the hand follows the pure rotation.
    [TestCase("N", 180f)]
    [TestCase("NE", 135f)]
    [TestCase("NW", -135f)]
    [TestCase("S", 0f)]
    [TestCase("SE", 45f)]
    [TestCase("SW", -45f)]
    public void RapierThrust_LowersOnlyTheSouthEastLiftAboveRest(string direction, float angle)
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/Animations/Weapons/Rapier_Attack.anim");
        AnimationClip result = DirectionalAnimationGenerator.CreateClip(source, direction, "Rapier");
        try
        {
            float radians = angle * Mathf.Deg2Rad;
            float cos = Mathf.Cos(radians), sin = Mathf.Sin(radians);
            AnimationCurve sx = Curve(source, Hand, "m_LocalPosition.x");
            AnimationCurve sy = Curve(source, Hand, "m_LocalPosition.y");
            AnimationCurve rx = Curve(result, Hand, "m_LocalPosition.x");
            AnimationCurve ry = Curve(result, Hand, "m_LocalPosition.y");
            float rest = sin * sx.Evaluate(0f) + cos * sy.Evaluate(0f);
            bool lowered = false;
            for (int sample = 0; sample <= 240; sample++)
            {
                float time = source.length * sample / 240f;
                float rotatedX = cos * sx.Evaluate(time) - sin * sy.Evaluate(time);
                float rotatedY = sin * sx.Evaluate(time) + cos * sy.Evaluate(time);
                string context = $"{direction} at {time}s";
                Assert.That(rx.Evaluate(time), Is.EqualTo(rotatedX).Within(0.00002f), context);
                if (direction != "SE" || rotatedY <= rest + 0.001f)
                {
                    Assert.That(ry.Evaluate(time), Is.EqualTo(rotatedY).Within(0.002f), context);
                    continue;
                }
                Assert.That(ry.Evaluate(time), Is.GreaterThanOrEqualTo(rest - 0.002f), context + ": the hand still rises");
                lowered |= ry.Evaluate(time) < rotatedY - 0.01f;
            }
            Assert.That(lowered, Is.EqualTo(direction == "SE"), "Only the SE lift is lowered.");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(result);
        }
    }

    [Test]
    public void RapierNorthGrip_IsDerivedFromNorthIdleInsteadOfLegacyOutput()
    {
        AnimationClip source = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            "Assets/Animations/Weapons/Rapier_Attack.anim");
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            "Assets/Animations/Player/Idle/Idle_N.anim");
        AnimationClip result = DirectionalAnimationGenerator.CreateClip(source, "N", "Rapier");
        try
        {
            string property = "m_LocalPosition.x";
            EditorCurveBinding binding = new EditorCurveBinding
            {
                path = Grip, type = typeof(Transform), propertyName = property
            };
            float expected = Curve(idle, Grip, property).Evaluate(0f);
            Assert.That(Curve(result, Grip, property).Evaluate(0f), Is.EqualTo(expected).Within(0.00001f));
            Assert.That(Curve(result, Grip, property).Evaluate(result.length), Is.EqualTo(expected).Within(0.00001f));
            Assert.That(AnimationUtility.GetEditorCurve(result, binding), Is.Not.Null);
        }
        finally { UnityEngine.Object.DestroyImmediate(result); }
    }

    private static AnimationClip SourceWithExplicitScale()
    {
        // The production slash source omits identity scale. This fixture explicitly authors it
        // so preservation of an edited artistic curve is tested without mutating the source asset.
        var source = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<AnimationClip>(
            "Assets/Animations/Weapons/ArmingSword_Attack.anim"));
        AnimationUtility.SetEditorCurve(source, EditorCurveBinding.FloatCurve(Hand, typeof(Transform), "m_LocalScale.x"),
            AnimationCurve.Constant(0, source.length, 1));
        return source;
    }

    private static void AssertCanonicalSlashGeometry(AnimationClip clip, AnimationClip source, string direction)
    {
        using var rig = new AttackPreviewRig();
        var visual = rig.VisualRoot;
        AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim").SampleAnimation(visual.gameObject, 0);
        foreach (string side in new[] { "RightHand", "LeftHand" })
            AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/{side}/{side}_Idle_{direction}.anim").SampleAnimation(visual.gameObject, 0);
        float radius = (((Vector2)visual.InverseTransformPoint(rig.MainHandGrip.position)).magnitude +
            ((Vector2)visual.InverseTransformPoint(rig.OffHandGrip.position)).magnitude) * .5f;
        int index = Array.IndexOf(new[] { "N", "NE", "NW", "S", "SE", "SW" }, direction);
        Vector2 f = PlayerWeaponPresentationMath.CanonicalFacing(index), r = new Vector2(f.y, -f.x);
        var window = DirectionalAnimationGenerator.ResolveSlashWindow(source);
        var authored = Curve(source, Hand, "localEulerAnglesRaw.z");
        for (int i = 0; i <= 24; i++)
        {
            float t = Mathf.Lerp(window.x, window.y, i / 24f);
            clip.SampleAnimation(visual.gameObject, t);
            Vector2 p = visual.InverseTransformPoint(rig.MainHandGrip.position);
            float progress = (authored.Evaluate(t) - authored.Evaluate(window.x)) /
                (authored.Evaluate(window.y) - authored.Evaluate(window.x));
            Assert.That(p.magnitude, Is.EqualTo(radius).Within(.0005f));
            Assert.That(Mathf.Atan2(Vector2.Dot(p,r), Vector2.Dot(p,f)) * Mathf.Rad2Deg,
                Is.EqualTo(Mathf.Lerp(135, -45, progress)).Within(.1f));
        }
        Assert.That(clip.length, Is.EqualTo(source.length).Within(.00001f));
    }

    private static void AssertImportedBindings(string path, string direction)
    {
        AnimationClip imported = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        Assert.That(imported, Is.Not.Null);
        foreach (string axis in new[] { "x", "y", "z" })
        {
            Assert.That(Curve(imported, Hand, "m_LocalPosition." + axis), Is.Not.Null);
            Assert.That(Curve(imported, Grip, "m_LocalPosition." + axis), Is.Not.Null);
        }
        var sprite = new EditorCurveBinding { path = Hand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
        Assert.That(AnimationUtility.GetObjectReferenceCurve(imported, sprite), Has.Length.EqualTo(1));
        Assert.That(Curve(imported, Hand, "m_SortingOrder") == null,
            Is.EqualTo(!direction.StartsWith("N", StringComparison.Ordinal)));
    }

    // Drawn second hand position expressed in the main hand's rotated grip frame at a clip time.
    private static Vector2 GripRelation(AnimationClip clip, float time, Vector2 grip, Vector2 anchor)
    {
        float mainAngle = Curve(clip, Hand, "localEulerAnglesRaw.z").Evaluate(time) * Mathf.Deg2Rad;
        float secondAngle = Curve(clip, SecondHand, "localEulerAnglesRaw.z").Evaluate(time) * Mathf.Deg2Rad;
        Vector2 main = new Vector2(Curve(clip, Hand, "m_LocalPosition.x").Evaluate(time), Curve(clip, Hand, "m_LocalPosition.y").Evaluate(time));
        Vector2 second = new Vector2(Curve(clip, SecondHand, "m_LocalPosition.x").Evaluate(time), Curve(clip, SecondHand, "m_LocalPosition.y").Evaluate(time));
        Vector2 drawnSecond = second + Rotate(anchor, secondAngle);
        Vector2 gripPoint = main + Rotate(grip, mainAngle);
        return Rotate(drawnSecond - gripPoint, -mainAngle);
    }

    private static void AssertSameKeys(AnimationCurve actual, AnimationCurve expected, string context)
    {
        Assert.That(actual, Is.Not.Null, context);
        Assert.That(expected, Is.Not.Null, context);
        Assert.That(actual.length, Is.EqualTo(expected.length), context);
        for (int i = 0; i < expected.length; i++)
        {
            Assert.That(actual.keys[i].time, Is.EqualTo(expected.keys[i].time), $"{context}[{i}].time");
            Assert.That(actual.keys[i].value, Is.EqualTo(expected.keys[i].value), $"{context}[{i}].value");
            Assert.That(actual.keys[i].inTangent, Is.EqualTo(expected.keys[i].inTangent), $"{context}[{i}].inTangent");
            Assert.That(actual.keys[i].outTangent, Is.EqualTo(expected.keys[i].outTangent), $"{context}[{i}].outTangent");
        }
    }

    private static float HandAngle(AnimationClip clip, string path, float time) =>
        Curve(clip, path, "localEulerAnglesRaw.z").Evaluate(time) * Mathf.Deg2Rad;

    private static float DistanceToSegment(Vector2 point, Vector2 start, Vector2 end)
    {
        Vector2 segment = end - start;
        float along = Mathf.Clamp01(Vector2.Dot(point - start, segment) / segment.sqrMagnitude);
        return (point - (start + segment * along)).magnitude;
    }

    private static WeaponDefinition LongSwordDefinition() =>
        AssetDatabase.LoadAssetAtPath<WeaponDefinition>(LongSwordDefinitionPath);

    private static WeaponDefinition TwoHandedDefinition(string weapon) =>
        AssetDatabase.LoadAssetAtPath<WeaponDefinition>(weapon == "LongSword" ? LongSwordDefinitionPath :
            weapon == "Zweihander" ? ZweihanderDefinitionPath :
            weapon == "GreatHammer" ? GreatHammerDefinitionPath :
            weapon == "MagicStaff" ? MagicStaffDefinitionPath :
            weapon == "LongBow" ? LongBowDefinitionPath :
            weapon == "LightCrossbow" ? LightCrossbowDefinitionPath : CompoundBowDefinitionPath);

    // Compound Bow's and Light Crossbow's south sources are authored under the name of their own art.
    private static string TwoHandedSourceName(string weapon) =>
        weapon == "CompoundBow" ? "RecurveBow" : weapon == "LightCrossbow" ? "Crossbow" : weapon;

    private static AnimationClip TwoHandedSource(string weapon) => AssetDatabase.LoadAssetAtPath<AnimationClip>(
        $"Assets/Animations/Weapons/{TwoHandedSourceName(weapon)}_Attack.anim");

    private static string TwoHandedOutput(string weapon, string direction) =>
        $"Assets/Animations/Weapons/Directional/{weapon}/{weapon}_Attack_{direction}.anim";

    private static Vector2 IdleGrip(string direction)
    {
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/Idle_{direction}.anim");
        return new Vector2(Curve(idle, Grip, "m_LocalPosition.x").Evaluate(0f), Curve(idle, Grip, "m_LocalPosition.y").Evaluate(0f));
    }

    private static Vector2 IdleHandAnchor(string hand, string direction)
    {
        string path = hand == "Left" ? SecondHand : Hand;
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(
            $"Assets/Animations/Player/Idle/{hand}Hand/{hand}Hand_Idle_{direction}.anim");
        var sprite = new EditorCurveBinding { path = path, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
        return DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)AnimationUtility.GetObjectReferenceCurve(idle, sprite)[0].value);
    }

    private static Vector2 Position(AnimationClip clip, string path, float time) => new Vector2(
        Curve(clip, path, "m_LocalPosition.x").Evaluate(time), Curve(clip, path, "m_LocalPosition.y").Evaluate(time));

    private static Vector2 SecondHandAnchor(string direction)
    {
        AnimationClip idle = AssetDatabase.LoadAssetAtPath<AnimationClip>($"Assets/Animations/Player/Idle/LeftHand/LeftHand_Idle_{direction}.anim");
        var sprite = new EditorCurveBinding { path = SecondHand, type = typeof(SpriteRenderer), propertyName = "m_Sprite" };
        return DirectionalAnimationGenerator.ResolveSpriteAnchor((Sprite)AnimationUtility.GetObjectReferenceCurve(idle, sprite)[0].value);
    }

    private static Vector2 Rotate(Vector2 value, float radians) => new Vector2(
        Mathf.Cos(radians) * value.x - Mathf.Sin(radians) * value.y,
        Mathf.Sin(radians) * value.x + Mathf.Cos(radians) * value.y);

    private static bool SameBinding(EditorCurveBinding actual, EditorCurveBinding expected) =>
        actual.path == expected.path && actual.type == expected.type && actual.propertyName == expected.propertyName;

    private static AnimationCurve Curve(AnimationClip clip, string path, string property) =>
        AnimationUtility.GetEditorCurve(clip,
            new EditorCurveBinding { path = path, type = property == "m_SortingOrder" ? typeof(SpriteRenderer) : typeof(Transform), propertyName = property });
}
