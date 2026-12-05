using UnityEngine;

namespace Grimhold.Backend
{
    public static class BackendErrorUtility
    {
        public const string NetworkError = "NETWORK_ERROR";
        public const string Timeout = "TIMEOUT";
        public const string RequestCancelled = "REQUEST_CANCELLED";
        public const string TooManyRequests = "TOO_MANY_REQUESTS";
        public const string Unauthorized = "UNAUTHORIZED";
        // The access JWT is expired but the session may still be renewable (FIX-34).
        public const string TokenExpired = "TOKEN_EXPIRED";
        // The refresh token is unknown, expired, revoked or was reused.
        public const string RefreshInvalid = "REFRESH_INVALID";

        // Gem fusion, extraction and removal rejections (TASK-347); each proves nothing was applied.
        public const string GemFusionInvalidInput = "GEM_FUSION_INVALID_INPUT";
        public const string GemFusionMismatch = "GEM_FUSION_MISMATCH";
        public const string GemFusionMaxSize = "GEM_FUSION_MAX_SIZE";
        public const string NoGemsInstalled = "NO_GEMS_INSTALLED";
        public const string GemRemoveWrongMerchant = "GEM_REMOVE_WRONG_MERCHANT";

        // Blacksmith elemental imbuing rejections (TASK-348); each proves nothing was applied.
        public const string GemNotElemental = "GEM_NOT_ELEMENTAL";
        public const string ImbuePieceNotEligible = "IMBUE_PIECE_NOT_ELIGIBLE";

        public static string ClassifyConnectionError(string requestError)
        {
            if (string.IsNullOrEmpty(requestError))
                return NetworkError;

            var lower = requestError.ToLowerInvariant();
            if (lower.Contains("timeout")) return Timeout;
            if (lower.Contains("abort") || lower.Contains("cancel")) return RequestCancelled;
            
            return NetworkError;
        }

        public static bool IsTransportFailure(string errorCode)
        {
            return errorCode == NetworkError || errorCode == Timeout || errorCode == RequestCancelled;
        }
    }
}
