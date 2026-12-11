using UnityEngine.Networking;

namespace Grimhold.Backend
{
    /// <summary>Applied on the shared send path of every Unity backend client, including host calls.</summary>
    public static class InventoryProtocol
    {
        public const string Header = "X-Grimhold-Inventory-Protocol";
        /// <summary>
        /// Minimum protocol of a v8-capable client (the Necklace slot, US-95); the backend accepts 8 wherever it accepts 7. A client
        /// below this would omit the <c>necklace</c> key from its prepared-equipment PUT, which the backend reads as an unequip. It still
        /// carries the v7 loot provenance of FIX-104 (v2-v6 documents stay admitted under it).
        /// </summary>
        public const string Version = "8";

        public static UnityWebRequest Create(string url, string method)
        {
            var request = new UnityWebRequest(url, method);
            Apply(request);
            return request;
        }

        public static UnityWebRequest Get(string url)
        {
            var request = UnityWebRequest.Get(url);
            Apply(request);
            return request;
        }

        public static UnityWebRequest Delete(string url)
        {
            var request = UnityWebRequest.Delete(url);
            Apply(request);
            return request;
        }

        public static void Apply(UnityWebRequest request) => request.SetRequestHeader(Header, Version);
    }
}
