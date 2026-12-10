using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// In a diagonal facing the hand nearest the camera is drawn in front of the body and the far hand behind it,
/// in every locomotion state, so neither hand (nor the item it holds) changes depth when the player starts or
/// stops moving. Facing right (NE, SE) brings the right hand nearest; facing left (NW, SW) the left hand.
/// </summary>
public sealed class DiagonalHandSortingTests
{
    private const string NetworkPlayerPath = "Assets/Prefabs/NetworkPlayer.prefab";
    private const string LeftHandPath = "LeftHandPivot/LeftHand";
    private const string RightHandPath = "RightHandPivot/RightHand";
    private const int BodySortingOrder = 2;
    private const int BodyArmorSortingOrder = BodySortingOrder + 1;

    private static IEnumerable<TestCaseData> Cases()
    {
        var diagonals = new (string name, Vector2 facing, bool leftIsNear)[]
        {
            ("NE", new Vector2(0.7071f, 0.7071f), false),
            ("SE", new Vector2(0.7071f, -0.7071f), false),
            ("NW", new Vector2(-0.7071f, 0.7071f), true),
            ("SW", new Vector2(-0.7071f, -0.7071f), true),
        };

        foreach (string state in new[] { "Idle", "Walk", "Sprint", "Knockback" })
        {
            foreach (var diagonal in diagonals)
            {
                yield return new TestCaseData(state, diagonal.facing, diagonal.leftIsNear)
                    .SetName($"DiagonalFacing_{state}_{diagonal.name}_DrawsNearHandInFrontAndFarHandBehind");
            }
        }
    }

    [TestCaseSource(nameof(Cases))]
    public void DiagonalFacing_DrawsNearHandInFrontAndFarHandBehind(string state, Vector2 facing, bool leftIsNear)
    {
        GameObject root = PrefabUtility.LoadPrefabContents(NetworkPlayerPath);
        try
        {
            Animator animator = root.GetComponentInChildren<Animator>(true);
            Assert.That(animator, Is.Not.Null);
            SpriteRenderer left = RequireRenderer(animator.transform, LeftHandPath);
            SpriteRenderer right = RequireRenderer(animator.transform, RightHandPath);
            SpriteRenderer near = leftIsNear ? left : right;
            SpriteRenderer far = leftIsNear ? right : left;

            EnterState(animator, state, facing);

            for (int sample = 0; sample < 6; sample++)
            {
                Assert.That(near.sortingOrder, Is.GreaterThan(BodyArmorSortingOrder),
                    $"{state} sample {sample}: near hand {near.name} must draw in front of the body and its armor");
                Assert.That(far.sortingOrder, Is.LessThan(BodySortingOrder),
                    $"{state} sample {sample}: far hand {far.name} must draw behind the body");
                animator.Update(state == "Knockback" ? 0.03f : 0.1f);
            }
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    private static void EnterState(Animator animator, string state, Vector2 facing)
    {
        bool moving = state == "Walk" || state == "Sprint";
        animator.Rebind();
        animator.SetFloat("MoveX", facing.x);
        animator.SetFloat("MoveY", facing.y);
        animator.SetBool("IsMoving", moving);
        animator.SetFloat("SprintBlend", state == "Sprint" ? 1f : 0f);
        animator.Update(0f);
        for (int i = 0; i < 20; i++) animator.Update(0.05f);

        if (state != "Knockback") return;
        animator.SetTrigger("OnKnockback");
        animator.SetTrigger("OnKnockbackRightHand");
        animator.SetTrigger("OnKnockbackLeftHand");
        animator.Update(0f);
        animator.Update(0.02f);
    }

    private static SpriteRenderer RequireRenderer(Transform visualRoot, string path)
    {
        Transform hand = visualRoot.Find(path);
        Assert.That(hand, Is.Not.Null, path);
        SpriteRenderer renderer = hand.GetComponent<SpriteRenderer>();
        Assert.That(renderer, Is.Not.Null, path);
        return renderer;
    }
}
