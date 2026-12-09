using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Grimhold.Backend
{
    [Serializable]
    public struct ClaimMissionRequest
    {
        public string transactionId;
        public string missionId;
        public string claimKey;
        public int expectedRevision;
    }

    /// <summary>One delivered line of a mission claim (canonical, as the backend consumed it).</summary>
    [Serializable]
    public struct ClaimDeliveredItem
    {
        public string lootId;
        public int amount;
        public string origin;
        public string expeditionId;
    }

    [Serializable]
    public struct ClaimMissionResult
    {
        public bool alreadySecured;
        public string transactionId;
        public string missionId;
        public string claimKey;
        public long goldGranted;
        public long currency;
        public int revision;

        /// <summary>Only when items were delivered (FIX-104 I3): the canonical delivery and the post-claim lists, slot sorted.</summary>
        public ClaimDeliveredItem[] deliveredItems;
        public InventoryItemData[] stash;
        public InventoryItemData[] loadout;
    }

    /// <summary>
    /// HTTP client for authoritative mission monetary reward claims (TASK-310) and, from FIX-104 I3, the delivered units the backend
    /// consumes in the same write.
    /// </summary>
    public static class MissionClient
    {
        /// <summary>
        /// The claim body. <c>deliveredItems</c> is present only when units are delivered (absent means the plain claim) and every line
        /// carries its exact lowercase provenance, in the order given so the same claim always sends the same payload.
        /// </summary>
        public static string BuildClaimBody(
            string transactionId,
            string missionId,
            string claimKey,
            int expectedRevision,
            IReadOnlyList<MissionDeliveryLine> delivered)
        {
            var body = new JObject
            {
                ["transactionId"] = transactionId,
                ["missionId"] = missionId,
                ["claimKey"] = claimKey,
                ["expectedRevision"] = expectedRevision
            };
            if (delivered != null && delivered.Count > 0)
            {
                var lines = new JArray();
                foreach (MissionDeliveryLine line in delivered)
                {
                    ItemProvenance.ToWire(line.Origin, line.ExpeditionId, out string origin, out string expeditionId);
                    lines.Add(new JObject
                    {
                        ["lootId"] = line.LootId.Value,
                        ["amount"] = line.Amount,
                        ["origin"] = origin,
                        ["expeditionId"] = expeditionId
                    });
                }

                body["deliveredItems"] = lines;
            }

            return body.ToString(Formatting.None);
        }

        public static async Task<(bool success, ClaimMissionResult data, BackendError error)>
            ClaimMissionAsync(
                BackendConfiguration config,
                string token,
                string transactionId,
                string missionId,
                string claimKey,
                int expectedRevision,
                IReadOnlyList<MissionDeliveryLine> delivered = null)
        {
            var baseUrl = config.BaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/character/me/missions/claim";
            var json = BuildClaimBody(transactionId, missionId, claimKey, expectedRevision, delivered);

            return await AuthorizedRequest.SendAsync<ClaimMissionResult>(config, token, () =>
            {
                var webRequest = InventoryProtocol.Create(url, "POST");
                webRequest.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
                webRequest.downloadHandler = new DownloadHandlerBuffer();
                webRequest.SetRequestHeader("Content-Type", "application/json");
                return webRequest;
            }, req =>
            {
                var responseText = req.downloadHandler?.text ?? "null";
                Debug.Log($"[MissionClient] POST {url} returned HTTP {req.responseCode}. Raw body: {responseText}");
                return ProcessResponse(req);
            });
        }

        private static (bool success, ClaimMissionResult data, BackendError error) ProcessResponse(UnityWebRequest request)
        {
            if (request.result == UnityWebRequest.Result.Success)
            {
                // Newtonsoft, not JsonUtility: the post-claim lists hold items whose equipment instance must stay absent on stackables.
                var result = JsonConvert.DeserializeObject<ClaimMissionResult>(request.downloadHandler.text);
                return (true, result, default);
            }

            var err = BackendRetrySchedule.WithRetryAfter(
                ParseError(request),
                request.GetResponseHeader("Retry-After"),
                DateTimeOffset.UtcNow);
            return (false, default, err);
        }

        private static BackendError ParseError(UnityWebRequest request)
        {
            if (!string.IsNullOrEmpty(request.downloadHandler?.text))
            {
                try { return JsonUtility.FromJson<BackendError>(request.downloadHandler.text); }
                catch { /* fall through */ }
            }
            return new BackendError
            {
                error = BackendErrorUtility.ClassifyConnectionError(request.error),
                message = request.error
            };
        }
    }
}
