#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using NUnit.Framework;

namespace Tests.EditMode.Presentation
{
    /// <summary>The Town rejection popup says what failed per operation and repeats the inline text as its body.</summary>
    public sealed class MerchantRejectionNoticeTests
    {
        [TestCase(MerchantGemOperation.Fusion, "No se pudo fusionar")]
        [TestCase(MerchantGemOperation.Extraction, "No se pudo extraer")]
        [TestCase(MerchantGemOperation.Removal, "No se pudieron destruir las gemas")]
        [TestCase(MerchantGemOperation.Imbuing, "No se pudo imbuir")]
        public void GemOperation_NamesTheOperationInTheTitle_AndKeepsTheBody(MerchantGemOperation operation, string title)
        {
            MerchantRejectionNotice notice = MerchantRejectionNotice.ForGemOperation(operation, "El objeto ya no está disponible");

            Assert.That(notice.Title, Is.EqualTo(title));
            Assert.That(notice.Body, Is.EqualTo("El objeto ya no está disponible"));
        }

        [TestCase(NpcUpgradeOperation.UnlockSocket, "No se pudo desbloquear la ranura")]
        [TestCase(NpcUpgradeOperation.PrimaryScaling, "No se pudo mejorar el escalado")]
        [TestCase(NpcUpgradeOperation.ArmorLevel, "No se pudo mejorar la armadura")]
        public void Upgrade_NamesTheOperationInTheTitle(NpcUpgradeOperation operation, string title) =>
            Assert.That(MerchantRejectionNotice.ForUpgrade(operation, "x").Title, Is.EqualTo(title));

        [Test]
        public void Shop_UsesOneTitleForPurchaseSaleAndBuyback() =>
            Assert.That(MerchantRejectionNotice.ForShop("Inventario lleno").Title, Is.EqualTo("No se pudo completar la transacción"));
    }
}
#endif
