using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using Newtonsoft.Json;

namespace Grimhold.Backend
{
    /// <summary>
    /// HTTP client for the inventory persistence endpoints.
    ///
    /// All methods follow the same (bool success, T data, BackendError error) tuple
    /// convention used by AuthenticationClient and CharacterClient.
    /// </summary>
    [System.Serializable]
    public sealed class InventoryOrderRequest
    {
        public string list;
        public string[] lootIds;
        public int expectedRevision;
    }

    public static class InventoryClient
    {
        /// <summary>Requests a backend-issued training weapon and the resulting authoritative inventory.</summary>
        public static Task<(bool success, TrainingWeaponResult data, BackendError error)> RequestTrainingWeaponAsync(
            BackendConfiguration config, string token, TrainingWeaponRequest body) =>
            PostJson<TrainingWeaponRequest, TrainingWeaponResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/training-weapon", body);

        /// <summary>Installs one gem remotely; callers must confirm before invoking and apply only the returned snapshot.</summary>
        public static Task<(bool success, MoveItemResult data, BackendError error)> InstallGemAsync(
            BackendConfiguration config, string token, InstallGemRequest body)
        {
            if (!EquipmentInstance.IsValidId(body.instanceId))
                return Task.FromResult((false, default(MoveItemResult), new BackendError
                    { error = "INSTANCE_MISMATCH", message = "A backend-issued weapon instance is required." }));
            return PostJson<InstallGemRequest, MoveItemResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/gems/install", body);
        }

        /// <summary>Arcanist gem fusion (TASK-347); callers preview and confirm first and apply only the returned snapshot.</summary>
        public static Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(
            BackendConfiguration config, string token, FuseGemsRequest body)
        {
            if (!IsFusionShape(body))
                return Task.FromResult((false, default(GemOperationResult), new BackendError
                    { error = BackendErrorUtility.GemFusionInvalidInput, message = "Gem fusion needs exactly three backend-issued gems." }));
            return PostJson<FuseGemsRequest, GemOperationResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/gems/fuse", body);
        }

        /// <summary>Arcanist extraction (TASK-347): recovers every installed gem and destroys the piece.</summary>
        public static Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(
            BackendConfiguration config, string token, GemPieceOperationRequest body) =>
            PostPieceOperation(config, token, body, "extract");

        /// <summary>Blacksmith gem removal (TASK-347): destroys every installed gem and keeps the piece.</summary>
        public static Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(
            BackendConfiguration config, string token, GemPieceOperationRequest body) =>
            PostPieceOperation(config, token, body, "remove");

        /// <summary>Blacksmith elemental imbuing (TASK-348); callers preview and confirm first and apply only the returned snapshot.</summary>
        public static Task<(bool success, GemOperationResult data, BackendError error)> ImbueGemAsync(
            BackendConfiguration config, string token, ImbueGemRequest body)
        {
            if (!EquipmentInstance.IsValidId(body.instanceId))
                return Task.FromResult((false, default(GemOperationResult), new BackendError
                    { error = "INSTANCE_MISMATCH", message = "A backend-issued equipment instance is required." }));
            if (!EquipmentInstance.IsValidId(body.gem.instanceId))
                return Task.FromResult((false, default(GemOperationResult), new BackendError
                    { error = "GEM_NOT_AVAILABLE", message = "A backend-issued elemental gem is required." }));
            return PostJson<ImbueGemRequest, GemOperationResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/gems/imbue", body);
        }

        private static bool IsFusionShape(FuseGemsRequest body)
        {
            if (body.gems == null || body.gems.Length != GemFusionRules.GemsRequired) return false;
            foreach (var gem in body.gems)
                if (!EquipmentInstance.IsValidId(gem.instanceId)) return false;
            return true;
        }

        private static Task<(bool success, GemOperationResult data, BackendError error)> PostPieceOperation(
            BackendConfiguration config, string token, GemPieceOperationRequest body, string operation)
        {
            if (!EquipmentInstance.IsValidId(body.instanceId))
                return Task.FromResult((false, default(GemOperationResult), new BackendError
                    { error = "INSTANCE_MISMATCH", message = "A backend-issued equipment instance is required." }));
            return PostJson<GemPieceOperationRequest, GemOperationResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/gems/{operation}", body);
        }

        /// <summary>One Town NPC upgrade (TASK-302/303); callers confirm first and apply only the returned snapshot.</summary>
        public static Task<(bool success, UpgradeItemResult data, BackendError error)> UpgradeItemAsync(
            BackendConfiguration config, string token, UpgradeItemRequest body)
        {
            if (!EquipmentInstance.IsValidId(body.instanceId))
                return Task.FromResult((false, default(UpgradeItemResult), new BackendError
                    { error = "INSTANCE_MISMATCH", message = "A backend-issued equipment instance is required." }));
            return PostJson<UpgradeItemRequest, UpgradeItemResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/upgrades", body);
        }

        public static Task<(bool success, MoveItemResult data, BackendError error)> OrderSlotsAsync(
            BackendConfiguration config, string token, InventorySlotOrderRequest body) =>
            PutJson<InventorySlotOrderRequest, MoveItemResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/order", body);

        /// <summary>Splits one v2/v3 stack in place; the shared POST path sends the client protocol header (4; the backend admits v2/v3/v4 documents under it).</summary>
        public static Task<(bool success, MoveItemResult data, BackendError error)> SplitSlotAsync(
            BackendConfiguration config, string token, InventorySlotSplitRequest body) =>
            PostJson<InventorySlotSplitRequest, MoveItemResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/slots/split", body);

        public static Task<(bool success, MoveItemResult data, BackendError error)> MoveSlotsAsync(
            BackendConfiguration config, string token, InventorySlotMoveRequest body) =>
            PostJson<InventorySlotMoveRequest, MoveItemResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/slots/move", body);

        public static Task<(bool success, MoveItemResult data, BackendError error)> OrderAsync(
            BackendConfiguration config, string token, InventoryOrderRequest body) =>
            PutJson<InventoryOrderRequest, MoveItemResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/order", body);

        // ------------------------------------------------------------------
        // GET inventory — called at login to hydrate the local Unity state
        // ------------------------------------------------------------------

        /// <summary>
        /// Fetches the full inventory snapshot (stash, loadout, preparedEquipment,
        /// pendingReservation) for the authenticated character.
        /// </summary>
        public static async Task<(bool success, InventoryData data, BackendError error)>
            GetInventoryAsync(BackendConfiguration config, string token)
        {
            var url = $"{config.BaseUrl}/character/me/inventory";
            return await AuthorizedRequest.SendAsync<InventoryData>(config, token, () => InventoryProtocol.Get(url),
                ProcessResponse<InventoryData>);
        }

        // ------------------------------------------------------------------
        // Move operations — triggered by player UI actions (save-on-move)
        // ------------------------------------------------------------------

        /// <summary>
        /// Moves <paramref name="amount"/> units of <paramref name="lootId"/> from the
        /// stash to the loadout. Returns the updated stash and loadout on success.
        /// </summary>
        public static async Task<(bool success, MoveItemResult data, BackendError error)>
            MoveToLoadoutAsync(BackendConfiguration config, string token, string lootId, int amount, int expectedRevision, int sourceSlot = -1)
        {
            var url  = $"{config.BaseUrl}/character/me/inventory/stash/move-to-loadout";
            var body = new MoveItemRequest { sourceSlot = sourceSlot, lootId = lootId, amount = amount, expectedRevision = expectedRevision };
            return await PostJson<MoveItemRequest, MoveItemResult>(config, token, url, body);
        }

        /// <summary>
        /// Moves <paramref name="amount"/> units of <paramref name="lootId"/> from the
        /// loadout to the stash. Returns the updated stash and loadout on success.
        /// </summary>
        public static async Task<(bool success, MoveItemResult data, BackendError error)>
            MoveToStashAsync(BackendConfiguration config, string token, string lootId, int amount, int expectedRevision, int sourceSlot = -1)
        {
            var url  = $"{config.BaseUrl}/character/me/inventory/loadout/move-to-stash";
            var body = new MoveItemRequest { sourceSlot = sourceSlot, lootId = lootId, amount = amount, expectedRevision = expectedRevision };
            return await PostJson<MoveItemRequest, MoveItemResult>(config, token, url, body);
        }

        /// <summary>Moves every stack of the source list in one request; refused stacks are reported per stack.</summary>
        public static Task<(bool success, TransferAllResult data, BackendError error)> TransferAllAsync(
            BackendConfiguration config, string token, TransferAllRequest body) =>
            PostJson<TransferAllRequest, TransferAllResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/transfer-all", body);

        // ------------------------------------------------------------------
        // Shop operations
        // ------------------------------------------------------------------

        /// <summary>Confirms all normal purchase and sale intentions in one atomic request.</summary>
        public static Task<(bool success, ShopTransactionResult data, BackendError error)>
            ShopTradeAsync(BackendConfiguration config, string token, ShopTradeRequest body) =>
            PostJson<ShopTradeRequest, ShopTransactionResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/shop/trade", body);

        /// <summary>Reads the shop state of one merchant: the weekly offers and the per-player remaining stock (TASK-350).</summary>
        public static Task<(bool success, ShopStateData data, BackendError error)> GetShopStateAsync(
            BackendConfiguration config, string token, string merchant)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/shop/state?merchant={System.Uri.EscapeDataString(merchant ?? string.Empty)}";
            return AuthorizedRequest.SendAsync<ShopStateData>(config, token, () => InventoryProtocol.Get(url),
                ProcessResponse<ShopStateData>);
        }

        public static async Task<(bool success, ShopTransactionResult data, BackendError error)>
            ShopSellAsync(BackendConfiguration config, string token, string transactionId, string lootId, int amount, int expectedRevision, int sourceSlot = -1)
        {
            var url  = $"{config.BaseUrl}/character/me/inventory/shop/sell";
            var body = new ShopSellRequest { sourceSlot = sourceSlot, transactionId = transactionId, lootId = lootId, amount = amount, expectedRevision = expectedRevision };
            return await PostJson<ShopSellRequest, ShopTransactionResult>(config, token, url, body);
        }

        public static async Task<(bool success, ShopTransactionResult data, BackendError error)>
            ShopBuybackAsync(BackendConfiguration config, string token, string transactionId, string entryId, int amount, int expectedRevision)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/shop/buyback";
            var body = new ShopBuybackRequest { transactionId = transactionId, entryId = entryId, amount = amount, expectedRevision = expectedRevision };
            return await PostJson<ShopBuybackRequest, ShopTransactionResult>(config, token, url, body);
        }

        public static async Task<(bool success, ShopTransactionResult data, BackendError error)>
            ShopBuyAsync(BackendConfiguration config, string token, string transactionId, string lootId, int amount, int expectedRevision)
        {
            var url  = $"{config.BaseUrl}/character/me/inventory/shop/buy";
            var body = new ShopBuyRequest { transactionId = transactionId, lootId = lootId, amount = amount, expectedRevision = expectedRevision };
            return await PostJson<ShopBuyRequest, ShopTransactionResult>(config, token, url, body);
        }

        // ------------------------------------------------------------------
        // Equipment slots
        // ------------------------------------------------------------------

        /// <summary>
        /// Replaces all six equipment slot assignments atomically.
        /// Each slot must reference a lootId present in the loadout, or be empty.
        /// </summary>
        public static async Task<(bool success, UpdatePreparedEquipmentResult data, BackendError error)>
            UpdatePreparedEquipmentAsync(BackendConfiguration config, string token, UpdatePreparedEquipmentRequest slots, int expectedRevision)
        {
            slots.expectedRevision = expectedRevision;
            var url = $"{config.BaseUrl}/character/me/inventory/prepared-equipment";
            return await PutJson<UpdatePreparedEquipmentRequest, UpdatePreparedEquipmentResult>(config, token, url, slots);
        }

        // ------------------------------------------------------------------
        // Raid reservation (disconnection recovery)
        // ------------------------------------------------------------------

        /// <summary>
        /// Persists a raid reservation snapshot so Unity can recover the correct
        /// inventory state after a disconnection.
        /// </summary>
        public static async Task<(bool success, SaveReservationResult data, BackendError error)>
            SavePendingReservationAsync(BackendConfiguration config, string token, SaveReservationRequest reservation)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/reservation";
            return await PostJson<SaveReservationRequest, SaveReservationResult>(config, token, url, reservation);
        }

        /// <summary>
        /// Marks admission without consuming the reservation needed by extraction publishing.
        /// Repeating admission for the same reservation is idempotent.
        /// </summary>
        public static Task<(bool success, SaveReservationResult data, BackendError error)>
            MarkPendingReservationAdmittedAsync(BackendConfiguration config, string token, string reservationId)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/reservation/admit";
            var body = new SaveReservationRequest { reservationId = reservationId };
            return PostJson<SaveReservationRequest, SaveReservationResult>(config, token, url, body);
        }

        /// <summary>
        /// Consumes the pending reservation as a loss, without restoring reserved ownership.
        /// When supplied, expectedReservationId protects a newer reservation from late cleanup.
        /// </summary>
        public static async Task<(bool success, ClearPendingReservationResult data, BackendError error)>
            ClearPendingReservationAsync(BackendConfiguration config, string token, string expectedReservationId = null)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/reservation";
            if (expectedReservationId != null)
                url += "?expectedReservationId=" + System.Uri.EscapeDataString(expectedReservationId);
            return await AuthorizedRequest.SendAsync<ClearPendingReservationResult>(config, token, () =>
            {
                var webRequest = InventoryProtocol.Delete(url);
                // DELETE needs a download handler to read the response body.
                webRequest.downloadHandler = new DownloadHandlerBuffer();
                return webRequest;
            }, ProcessResponse<ClearPendingReservationResult>);
        }

        /// <summary>
        /// Rolls back the pending reservation on the backend, restoring reserved items and equipment to active loadout/preparedEquipment.
        /// </summary>
        public static async Task<(bool success, ClearPendingReservationResult data, BackendError error)>
            RollbackPendingReservationAsync(BackendConfiguration config, string token, string expectedReservationId = null)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/reservation?rollback=true";
            if (expectedReservationId != null)
                url += "&expectedReservationId=" + System.Uri.EscapeDataString(expectedReservationId);
            return await AuthorizedRequest.SendAsync<ClearPendingReservationResult>(config, token, () =>
            {
                var webRequest = InventoryProtocol.Delete(url);
                webRequest.downloadHandler = new DownloadHandlerBuffer();
                return webRequest;
            }, ProcessResponse<ClearPendingReservationResult>);
        }

        /// <summary>
        /// Pre-start refund (FIX-95): restores an admitted reservation's items and equipment while the
        /// raid has not effectively started. No active reservation answers 200 with refunded:false (idempotent retry).
        /// </summary>
        public static Task<(bool success, RefundReservationResult data, BackendError error)>
            RefundReservationAsync(BackendConfiguration config, string token, string reservationId) =>
            PostJson<RefundReservationRequest, RefundReservationResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/reservation/refund",
                new RefundReservationRequest { reservationId = reservationId });

        /// <summary>
        /// Start marker (FIX-95): the Host reports that the raid reached InProgress. Repeating it is a no-op.
        /// </summary>
        public static Task<(bool success, RaidStartedResult data, BackendError error)>
            ReportRaidStartedAsync(BackendConfiguration config, string token, string raidId) =>
            PostJson<RaidStartedRequest, RaidStartedResult>(config, token,
                $"{config.BaseUrl}/character/me/inventory/reservation/raid-started",
                new RaidStartedRequest { raidId = raidId });

        // ------------------------------------------------------------------
        // Extraction loot commit
        // ------------------------------------------------------------------

        /// <summary>
        /// Persists the loot items from a successful raid extraction to the backend loadout.
        /// Idempotent: replaying the same (raidId, resultSequence) returns alreadySecured = true.
        /// </summary>
        public static async Task<(bool success, CommitExtractionResult data, BackendError error)>
            CommitExtractionAsync(BackendConfiguration config, string token, CommitExtractionRequest request)
        {
            var url = $"{config.BaseUrl}/character/me/inventory/extraction";
            var response = await PostJson<CommitExtractionRequest, CommitExtractionResult>(config, token, url, request);
            if (response.success || response.error.error != "RESULT_ALREADY_CONSUMED") return response;
            var inventory = await GetInventoryAsync(config, token);
            if (!inventory.success) return (false, default, inventory.error);
            return MatchesReceipt(inventory.data.lastAppliedExtractionReceipt, request.raidId, request.resultSequence)
                ? (true, new CommitExtractionResult { alreadySecured = true, loadout = inventory.data.loadout }, default)
                : response;
        }

        /// <summary>
        /// Unified commit for extraction loot and progression to the backend.
        /// </summary>
        public static async Task<(bool success, CommitExtractionUnifiedResult data, BackendError error)>
            CommitExtractionUnifiedAsync(BackendConfiguration config, string token, CommitExtractionUnifiedRequest request)
        {
            var url = $"{config.BaseUrl}/character/me/extraction/commit";
            var response = await PostJson<CommitExtractionUnifiedRequest, CommitExtractionUnifiedResult>(config, token, url, request);
            if (response.success || response.error.error != "RESULT_ALREADY_CONSUMED") return response;

            // Already credited is success only at the commit boundary, never at publication.
            // Read metadata rather than inventing a revision or applying a default snapshot.
            var inventory = await GetInventoryAsync(config, token);
            if (!inventory.success) return (false, default, inventory.error);
            return MatchesReceipt(inventory.data.lastAppliedExtractionReceipt, request.raidId, request.resultSequence)
                ? (true, new CommitExtractionUnifiedResult
                    { alreadySecured = true, revision = inventory.data.revision, loadout = inventory.data.loadout }, default)
                : response;
        }

        /// <summary>
        /// Unified commit for defeat progression to the backend.
        /// </summary>
        public static async Task<(bool success, CommitDefeatUnifiedResult data, BackendError error)>
            CommitDefeatUnifiedAsync(BackendConfiguration config, string token, CommitDefeatUnifiedRequest request)
        {
            var url = $"{config.BaseUrl}/character/me/defeat/commit";
            // Progression metadata exposes only a sequence watermark, not a raid-bound receipt.
            // RESULT_ALREADY_CONSUMED alone cannot prove this defeat was credited. Exact idempotent
            // replays already return success from the server; preserve every other rejection.
            return await PostJson<CommitDefeatUnifiedRequest, CommitDefeatUnifiedResult>(config, token, url, request);
        }

        private static bool MatchesReceipt(ExtractionReceiptData receipt, string raidId, int sequence) =>
            !string.IsNullOrEmpty(raidId) && sequence > 0 && receipt.raidId == raidId && receipt.resultSequence == sequence;

        /// <summary>
        /// Host-only: Publishes the authoritative extraction result signed with an HMAC.
        /// </summary>
        public static async Task<(bool success, PublishExtractionResultResponse data, BackendError error)>
            PublishExtractionResultAsync(BackendConfiguration config, string token, PublishExtractionResultRequest request)
        {
            var url = $"{config.BaseUrl}/character/raid/extraction-result";
            return await PostJson<PublishExtractionResultRequest, PublishExtractionResultResponse>(config, token, url, request);
        }

        // ------------------------------------------------------------------
        // Shared helpers (mirror the pattern in CharacterClient)
        // ------------------------------------------------------------------

        private static async Task<(bool success, TResult data, BackendError error)>
            PostJson<TRequest, TResult>(BackendConfiguration config, string token, string url, TRequest body)
        {
            var json = InventoryRequestJson.Encode(body);
            return await AuthorizedRequest.SendAsync<TResult>(config, token, () =>
            {
                var webRequest = InventoryProtocol.Create(url, "POST");
                webRequest.uploadHandler   = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
                webRequest.downloadHandler = new DownloadHandlerBuffer();
                webRequest.SetRequestHeader("Content-Type", "application/json");
                return webRequest;
            }, ProcessResponse<TResult>);
        }

        private static async Task<(bool success, TResult data, BackendError error)>
            PutJson<TRequest, TResult>(BackendConfiguration config, string token, string url, TRequest body)
        {
            var json = InventoryRequestJson.Encode(body);
            return await AuthorizedRequest.SendAsync<TResult>(config, token, () =>
            {
                var webRequest = InventoryProtocol.Create(url, "PUT");
                webRequest.uploadHandler   = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
                webRequest.downloadHandler = new DownloadHandlerBuffer();
                webRequest.SetRequestHeader("Content-Type", "application/json");
                return webRequest;
            }, ProcessResponse<TResult>);
        }

        private static (bool success, T data, BackendError error) ProcessResponse<T>(UnityWebRequest request)
        {
            if (request.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    var result = JsonConvert.DeserializeObject<T>(request.downloadHandler.text);
                    return (true, result, default);
                }
                catch (JsonException)
                {
                    return (false, default, new BackendError { error = "INVALID_INVENTORY", message = "Invalid inventory response." });
                }
            }

            var err = BackendRetrySchedule.WithRetryAfter(ParseError(request),
                request.GetResponseHeader("Retry-After"), System.DateTimeOffset.UtcNow);
            return (false, default, err);
        }

        private static BackendError ParseError(UnityWebRequest request)
        {
            if (!string.IsNullOrEmpty(request.downloadHandler?.text))
            {
                try
                {
                    var parsed = JsonUtility.FromJson<BackendError>(request.downloadHandler.text);
                    if (!string.IsNullOrEmpty(parsed.error)) return parsed;
                }
                catch { /* fall through */ }
            }

            if (request.responseCode == 404)
            {
                return new BackendError { error = "NOT_FOUND", message = $"Endpoint not found (404): {request.url}" };
            }

            return new BackendError { error = BackendErrorUtility.ClassifyConnectionError(request.error), message = request.error };
        }
    }
}
