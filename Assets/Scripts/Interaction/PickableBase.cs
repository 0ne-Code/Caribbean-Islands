using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Base class for objects players can pick up (treasure, tools, resources).
/// The SERVER owns the truth about whether the object is still available.
/// Clients only read that state and react to it.
/// </summary>
public abstract class PickableBase : NetworkBehaviour, IInteractable
{
    [Tooltip("The object with the SelectionOutline component (the one whose layer changes). Optional.")]
    [SerializeField] private SelectionOutline m_outline;

    // Persistent state -> NetworkVariable. Everyone can read it, only the server can change it.
    protected NetworkVariable<bool> m_isAvailable = new NetworkVariable<bool>(
        true,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    public bool IsAvailable => m_isAvailable.Value;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        m_isAvailable.OnValueChanged += OnAvailabilityChanged;

        // Late joiners may never receive a "changed" event, so apply the current value right away.
        ApplyAvailabilityState(m_isAvailable.Value);
    }

    public override void OnNetworkDespawn()
    {
        m_isAvailable.OnValueChanged -= OnAvailabilityChanged;
        base.OnNetworkDespawn();
    }

    private void OnAvailabilityChanged(bool previous, bool current)
    {
        ApplyAvailabilityState(current);
    }

    /// <summary>Runs on EVERY machine whenever availability changes (and once on spawn). Show or hide the object here.</summary>
    protected abstract void ApplyAvailabilityState(bool isAvailable);

    /// <summary>Runs on the SERVER only, right after a successful pickup. Put game logic here.</summary>
    protected abstract void OnPickedUp(ulong pickerClientId);

    /// <summary>Server only. Called after the server has validated the player's request.</summary>
    public void PickUp(ulong pickerClientId)
    {
        if (!IsServer) return;
        if (!m_isAvailable.Value) return;   // someone else got it first

        m_isAvailable.Value = false;
        OnPickedUp(pickerClientId);
    }

    /// <summary>Local only (not networked): each player sees their own outline.</summary>
    public void ToggleSelection(bool isSelected)
    {
        if (m_outline != null) m_outline.ToggleOutline(isSelected);
    }
}