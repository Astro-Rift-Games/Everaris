using System.Threading.Tasks;
using Grimhold.Backend;

/// <summary>
/// Remote-first Town gem operations of TASK-347 (Arcanist fusion and extraction, Blacksmith removal). Success returns the
/// authoritative lists and revision of the backend; local preview data is never applied.
/// </summary>
public interface IRemoteGemOperationService
{
    Task<(bool success, GemOperationResult data, BackendError error)> FuseGemsAsync(FuseGemsRequest request);

    Task<(bool success, GemOperationResult data, BackendError error)> ExtractGemsAsync(GemPieceOperationRequest request);

    Task<(bool success, GemOperationResult data, BackendError error)> RemoveGemsAsync(GemPieceOperationRequest request);
}
