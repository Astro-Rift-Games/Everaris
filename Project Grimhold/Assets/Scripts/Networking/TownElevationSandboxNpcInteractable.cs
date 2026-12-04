using System;
using Fusion;
using UnityEngine;

/// <summary>
/// TEMPORARY QA SANDBOX NPC (US-94): Town interactable that transitions the local player directly
/// from Lobby-Town into the standalone elevation sandbox scene (<c>CatacombsElevationTest</c>)
/// without altering the main Raid flow (<c>CatacombsMap</c> / <see cref="TownRaidNpcInteractable"/>).
/// Available only in the Unity Editor and Development builds (<see cref="DevelopmentRaidRouteAvailability"/>);
/// in Release builds it disables itself on lifecycle startup and rejects all interaction.
/// In Editor/Development builds, launches a solo Host session (<c>RaidCode 900094</c>) using the
/// active dev profile's loadout reservation flow.
///
/// Post-QA removal checklist:
/// 1. Delete the <c>TempElevationSandboxNpc</c> object from <c>Assets/Scenes/Lobby-Town.unity</c>.
/// 2. Delete this script, <c>ElevationSandboxBuildGuard.cs</c>, and <c>SessionConnectionCoordinator.TryEnterTemporarySandboxSceneAsync</c>.
/// 3. Remove <c>CatacombsElevationTest.unity</c> from <c>ProjectSettings/EditorBuildSettings.asset</c>.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkObject))]
public sealed class TownElevationSandboxNpcInteractable : NetworkBehaviour, IInteractable
{
    [SerializeField]
    private string _sandboxSceneName = "CatacombsElevationTest";

    private Collider2D[] _colliders;
    private EntityRegistry _registry;
    private EntityId _registeredId;
    private bool _isRegistered;
    private bool _transitionInFlight;

    public new EntityId Id => Object != null && Object.IsValid
        ? new EntityId(unchecked((int)Object.Id.Raw))
        : default;

    public string SandboxSceneName => _sandboxSceneName;

    private void Awake()
    {
        _colliders = GetComponentsInChildren<Collider2D>(true);
        if (!DevelopmentRaidRouteAvailability.IsAvailable)
        {
            DisableForUnavailableBuild();
        }
    }

    public override void Spawned()
    {
        if (!DevelopmentRaidRouteAvailability.IsAvailable)
        {
            DisableForUnavailableBuild();
            return;
        }

        _registry = Runner != null ? Runner.GetComponent<EntityRegistry>() : null;
        _registeredId = Id;
        _transitionInFlight = false;
        _isRegistered = _registry != null &&
                        _colliders != null &&
                        _colliders.Length > 0 &&
                        _registry.TryRegisterEntity(_registeredId, this, _colliders);
        if (!_isRegistered)
        {
            Debug.LogError($"{nameof(TownElevationSandboxNpcInteractable)} requires colliders and an EntityRegistry.", this);
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        _transitionInFlight = false;
        Unregister();
    }

    public bool CanInteract(in InteractionRequest request)
    {
        return DevelopmentRaidRouteAvailability.IsAvailable &&
               _isRegistered &&
               !_transitionInFlight &&
               request.InteractorId.Value != 0 &&
               request.TargetId == Id &&
               !string.IsNullOrWhiteSpace(_sandboxSceneName);
    }

    public InteractionResult Interact(in InteractionRequest request)
    {
        if (!CanInteract(request))
        {
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        SessionConnectionCoordinator coordinator = SessionConnectionCoordinator.Instance;
        if (coordinator == null)
        {
            Debug.LogError($"[{nameof(TownElevationSandboxNpcInteractable)}] SessionConnectionCoordinator.Instance is null.", this);
            return InteractionResult.Rejected(InteractionFailureReason.TargetUnavailable);
        }

        _ = EnterSandboxAsync(coordinator);
        return InteractionResult.Succeeded(isConsumed: false);
    }

    private async System.Threading.Tasks.Task EnterSandboxAsync(SessionConnectionCoordinator coordinator)
    {
        if (_transitionInFlight)
        {
            return;
        }

        _transitionInFlight = true;
        try
        {
            SessionTransitionResult result = await coordinator.TryEnterTemporarySandboxSceneAsync(_sandboxSceneName);
            if (result != SessionTransitionResult.Succeeded)
            {
                Debug.LogWarning(
                    $"[{nameof(TownElevationSandboxNpcInteractable)}] Could not enter sandbox '{_sandboxSceneName}': {result}.",
                    this);
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex, this);
        }
        finally
        {
            _transitionInFlight = false;
        }
    }

    private void OnDestroy()
    {
        Unregister();
    }

    private void Unregister()
    {
        if (_isRegistered && _registry != null)
        {
            _registry.TryUnregisterEntity(_registeredId, this);
        }

        _isRegistered = false;
        _registry = null;
    }

    private void DisableForUnavailableBuild()
    {
        _isRegistered = false;
        _transitionInFlight = false;
        if (_colliders != null)
        {
            for (int i = 0; i < _colliders.Length; i++)
            {
                if (_colliders[i] != null)
                {
                    _colliders[i].enabled = false;
                }
            }
        }

        if (gameObject != null && gameObject.activeSelf)
        {
            gameObject.SetActive(false);
        }
    }
}
