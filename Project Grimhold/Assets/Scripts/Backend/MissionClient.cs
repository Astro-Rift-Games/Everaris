using System;
using System.Threading.Tasks;
using Newtonsoft.Json;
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
        public InventoryItemData[] grantedGems;
        public InventoryItemData[] loadout;
    }

    [Serializable]
    public sealed class WeeklyMissionEntryData
    {
        public string missionId;
        public string state;
        public int currentAmount;
        public int requiredAmount;
        public string completedAt;
        public string claimedAt;
    }

    [Serializable]
    public sealed class ExpiredWeeklyMissionData
    {
        public string weekId;
        public string missionId;
        public string previousState;
        public int currentAmount;
        public int requiredAmount;
        public string expiredAt;
    }

    [Serializable]
    public sealed class WeeklyMissionsStateData
    {
        public string weekId;
        public string cycleStartUtc;
        public string expiresAtUtc;
        public string serverNowUtc;
        public long remainingSeconds;
        public WeeklyMissionEntryData[] missions;
        public ExpiredWeeklyMissionData[] expiredFromPreviousCycle;
        public ExpiredWeeklyMissionData[] expiredHistory;
        public bool ignoredExpired;
        public bool deduplicated;
        public string[] changedMissionIds;
    }

    [Serializable]
    public struct WeeklyProgressRequest
    {
        public string eventId;
        public string family;
        public string targetId;
        public int amount;
        public string occurredAtUtc;
    }

    /// <summary>
    /// HTTP client for authoritative mission weekly state/progress and reward claims (TASK-310 + US-99).
    /// </summary>
    public static class MissionClient
    {
        public static async Task<(bool success, WeeklyMissionsStateData data, BackendError error)>
            GetWeeklyMissionsAsync(BackendConfiguration config, string token)
        {
            var baseUrl = config.BaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/character/me/missions/weekly";
            return await AuthorizedRequest.SendAsync<WeeklyMissionsStateData>(config, token,
                () => InventoryProtocol.Get(url),
                ProcessResponse<WeeklyMissionsStateData>);
        }

        public static async Task<(bool success, WeeklyMissionsStateData data, BackendError error)>
            RecordWeeklyProgressAsync(
                BackendConfiguration config,
                string token,
                string eventId,
                string family,
                string targetId,
                int amount,
                string occurredAtUtc = null)
        {
            var baseUrl = config.BaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/character/me/missions/weekly/progress";
            var request = new WeeklyProgressRequest
            {
                eventId = eventId,
                family = family,
                targetId = targetId ?? string.Empty,
                amount = Math.Max(1, amount),
                occurredAtUtc = occurredAtUtc
            };
            var json = JsonConvert.SerializeObject(request);

            return await AuthorizedRequest.SendAsync<WeeklyMissionsStateData>(config, token, () =>
            {
                var webRequest = InventoryProtocol.Create(url, "POST");
                webRequest.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
                webRequest.downloadHandler = new DownloadHandlerBuffer();
                webRequest.SetRequestHeader("Content-Type", "application/json");
                return webRequest;
            }, ProcessResponse<WeeklyMissionsStateData>);
        }

        public static async Task<(bool success, ClaimMissionResult data, BackendError error)>
            ClaimMissionAsync(
                BackendConfiguration config,
                string token,
                string transactionId,
                string missionId,
                string claimKey,
                int expectedRevision)
        {
            var baseUrl = config.BaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/character/me/missions/claim";
            var request = new ClaimMissionRequest
            {
                transactionId = transactionId,
                missionId = missionId,
                claimKey = claimKey,
                expectedRevision = expectedRevision
            };
            var json = JsonConvert.SerializeObject(request);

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
                return ProcessResponse<ClaimMissionResult>(req);
            });
        }

        private static (bool success, T data, BackendError error) ProcessResponse<T>(UnityWebRequest request)
        {
            if (request.result == UnityWebRequest.Result.Success)
            {
                var result = JsonConvert.DeserializeObject<T>(request.downloadHandler.text);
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
                try { return JsonConvert.DeserializeObject<BackendError>(request.downloadHandler.text); }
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
