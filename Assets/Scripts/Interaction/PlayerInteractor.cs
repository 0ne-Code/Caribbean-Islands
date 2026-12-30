using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Put on the Player root. The owning player looks at things to highlight them and presses Interact.
/// The request goes to the server, which checks it and decides who actually gets the object.
/// </summary>
public class PlayerInteractor : NetworkBehaviour
{
    [SerializeField] private PlayerController player;
    [SerializeField] private float interactRange = 3f;
    [Tooltip("Tick the Interactable layer, plus anything that should block the view (terrain, walls). Untick the Player layer. The Outline layer is added automatically in code.")]
    [SerializeField] private LayerMask interactMask = ~0;
    [Tooltip("The server accepts requests a bit beyond the client's range, to forgive lag.")]
    [SerializeField] private float serverMaxDistance = 5f;

    private LayerMask mask;
    private IInteractable current;

    private void Awake()
    {
        // The outline moves objects onto the Outline layer while they are selected,
        // so the ray must always be able to see that layer too, or the selection flickers.
        int outlineLayer = LayerMask.NameToLayer("Outline");
        mask = outlineLayer >= 0 ? (LayerMask)(interactMask.value | (1 << outlineLayer)) : interactMask;
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;   // other players' copies never target or request anything
            return;
        }

        if (player == null) player = GetComponent<PlayerController>();

        // NOTE: change "Interact" if your Input Actions asset uses another name.
        player.InputActions.Player.Interact.performed += OnInteract;
    }

    public override void OnNetworkDespawn()
    {
        if (IsOwner && player != null)
            player.InputActions.Player.Interact.performed -= OnInteract;

        SetCurrent(null);
    }

    private void Update()
    {
        Camera cam = player.PlayerCamera;
        if (cam == null) return;

        IInteractable found = null;

        Transform t = cam.transform;
        if (Physics.Raycast(t.position, t.forward, out RaycastHit hit, interactRange,
                            mask, QueryTriggerInteraction.Collide))
        {
            found = hit.collider.GetComponentInParent<IInteractable>();

            // Don't highlight things that were already taken.
            if (found is PickableBase pickable && !pickable.IsAvailable) found = null;
        }

        SetCurrent(found);
    }

    private void SetCurrent(IInteractable next)
    {
        if (next == current) return;

        current?.ToggleSelection(false);
        current = next;
        current?.ToggleSelection(true);
    }

    private void OnInteract(InputAction.CallbackContext ctx)
    {
        if (current == null) return;

        // Ask the server. The client never decides who gets the object.
        RequestPickUpRpc(new NetworkObjectReference(current.NetworkObject));
    }

    [Rpc(SendTo.Server)]
    private void RequestPickUpRpc(NetworkObjectReference target, RpcParams rpcParams = default)
    {
        // Runs on the server.
        if (rpcParams.Receive.SenderClientId != OwnerClientId) return;
        if (!target.TryGet(out NetworkObject obj)) return;
        if (!obj.TryGetComponent(out PickableBase pickable)) return;

        // Sanity check so a modified client can't grab things from across the map.
        if (Vector3.Distance(transform.position, obj.transform.position) > serverMaxDistance) return;

        pickable.PickUp(OwnerClientId);
    }
}