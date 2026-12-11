#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>
    /// Gem UI communication P2 (S5): the incompatibility text names the pieces the matrix allows, and a piece without sockets is told
    /// apart from a piece whose sockets are all occupied, each with its pointer to where sockets come from.
    /// </summary>
    public sealed class GemSocketGuidanceTests
    {
        private static readonly GemSocketPieceKind[] Kinds = Enum.GetValues(typeof(GemSocketPieceKind)).Cast<GemSocketPieceKind>().ToArray();
        private static readonly GemEffectCategory[] Categories = Enum.GetValues(typeof(GemEffectCategory)).Cast<GemEffectCategory>().ToArray();

        [Test]
        public void CatalogDescription_OfASocketableGem_NamesThePiecesItFits_WithTheEngarzarVerb()
        {
            Assert.That(GemSocketGuidance.CatalogDescription(GemType.Swiftness), Is.EqualTo("Se engarza de forma permanente en armas, escudos, guantes y collares."));
            foreach (GemType type in System.Enum.GetValues(typeof(GemType)))
            {
                if (!GemSocketCompatibilityRules.TryGetEffectCategory(type, out GemEffectCategory category)) continue;
                string pieces = GemSocketGuidance.Incompatible(category);
                string fits = pieces.Substring(pieces.IndexOf(" en ", System.StringComparison.Ordinal) + 4);
                Assert.That(GemSocketGuidance.CatalogDescription(type), Is.EqualTo("Se engarza de forma permanente en " + fits), type.ToString());
            }
        }

        [Test]
        public void CatalogDescription_OfAnElementalGem_SaysWhatItImbues_WithoutRepeatingTheTooltipNote()
        {
            string text = GemSocketGuidance.CatalogDescription(GemType.Fire);
            Assert.That(text, Is.EqualTo("Imbuye armas físicas o mágicas, escudos, armaduras y collares con su elemento."));
            Assert.That(text, Does.Not.Contain("engarza").And.Not.Contain("engasta"));
        }

        [Test]
        public void Incompatible_NamesExactlyThePiecesTheMatrixAllows_ForEveryCategory()
        {
            foreach (GemEffectCategory category in Categories)
            {
                string text = GemSocketGuidance.Incompatible(category);
                foreach (GemSocketPieceKind kind in Kinds)
                {
                    bool allowed = GemSocketCompatibilityRules.IsCompatible(kind, category);
                    Assert.That(text.Contains(GemSocketGuidance.PiecePlural(kind)), Is.EqualTo(allowed), $"{category} / {kind}: {text}");
                }
            }
        }

        [Test]
        public void Incompatible_ReadsAsTheAuditProposedIt()
        {
            Assert.That(GemSocketGuidance.Incompatible(GemEffectCategory.Offensive),
                Is.EqualTo("Una gema Ofensiva solo se engarza en armas, escudos, guantes y collares."));
            Assert.That(GemSocketGuidance.Incompatible(GemEffectCategory.Defensive),
                Is.EqualTo("Una gema Defensiva solo se engarza en escudos, armaduras, guantes, cascos, botas y collares."));
            Assert.That(GemSocketGuidance.Incompatible(GemEffectCategory.Utility),
                Is.EqualTo("Una gema de Utilidad solo se engarza en armas, escudos, armaduras, guantes, cascos, botas y collares."));
        }

        [Test]
        public void NoUnlockedSockets_PointsToTheBlacksmith_ForPhysicalAndMagicWeapons_AndToTheAltarForTheRest()
        {
            // One weapon text for physical and magic weapons alike: the Blacksmith unlocks both (TASK-385).
            Assert.That(GemSocketGuidance.NoUnlockedSockets(GemSocketPieceKind.Weapon),
                Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. El Herrero desbloquea las dos primeras; el Altar de la Dungeon, las demás."));
            Assert.That(GemSocketGuidance.NoUnlockedSockets(GemSocketPieceKind.Gloves),
                Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. El Herrero desbloquea la primera; el Altar de la Dungeon, las demás."));
        }

        [Test]
        public void NoUnlockedSockets_OfAPieceNoNpcUnlocks_PointsOnlyToTheAltar() =>
            Assert.That(GemSocketGuidance.NoUnlockedSockets(GemSocketPieceKind.Helmet),
                Is.EqualTo("Esta pieza no tiene ranuras desbloqueadas. Se desbloquean en el Altar de la Dungeon."));

        [Test]
        public void NoUnlockedSockets_FollowsTheNpcUnlockRule_ForEveryPiece()
        {
            foreach (GemSocketPieceKind kind in Kinds)
            {
                string text = GemSocketGuidance.NoUnlockedSockets(kind);
                bool npc = GemSocketRules.NpcUnlockableSocketCount(kind) > 0;
                Assert.That(text.Contains("El Herrero"), Is.EqualTo(npc), $"{kind}: {text}");
                Assert.That(text, Does.Not.Contain("Arcanista"), $"{kind}: no piece is unlocked at the Arcanist");
                Assert.That(text, Does.Contain("Altar de la Dungeon"));
            }
        }

        [Test]
        public void AllSocketsOccupied_SaysHowToFreeOne_AndOnlyOffersUnlockingWhenThereIsRoom()
        {
            Assert.That(GemSocketGuidance.AllSocketsOccupied(GemSocketPieceKind.Weapon, unlockedSockets: 2),
                Is.EqualTo("Todas las ranuras desbloqueadas de esta pieza están ocupadas. Libera una quitando una gema o desbloquea otra."));
            Assert.That(GemSocketGuidance.AllSocketsOccupied(GemSocketPieceKind.Helmet, unlockedSockets: GemSocketRules.MaxSockets(GemSocketPieceKind.Helmet)),
                Is.EqualTo("Todas las ranuras de esta pieza están ocupadas. Libera una quitando una gema."));
        }

        [Test]
        public void TheTwoSocketTexts_AreDifferent() =>
            Assert.That(GemSocketGuidance.NoUnlockedSockets(GemSocketPieceKind.Weapon),
                Is.Not.EqualTo(GemSocketGuidance.AllSocketsOccupied(GemSocketPieceKind.Weapon, 2)));
    }
}
#endif
