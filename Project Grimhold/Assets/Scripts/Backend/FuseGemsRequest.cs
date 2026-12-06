using System;

namespace Grimhold.Backend
{
    /// <summary>
    /// Town Arcanist gem fusion (Doc 25 section 5). The caller owns the preview and the explicit confirmation and sends the
    /// same request, with the same transaction id, on a retry; it never applies a local preview.
    /// </summary>
    [Serializable]
    public struct FuseGemsRequest
    {
        /// <summary>One consumed gem: where it sits and which exact unit it is.</summary>
        [Serializable]
        public struct Gem
        {
            public InventoryList list;
            public int slot;
            public string lootId;
            public string instanceId;
        }

        /// <summary><see cref="ShopTransactionId"/> wire format, generated once per preview.</summary>
        public string transactionId;
        public int expectedRevision;
        /// <summary>Exactly three gems of the same type and size.</summary>
        public Gem[] gems;
    }
}
