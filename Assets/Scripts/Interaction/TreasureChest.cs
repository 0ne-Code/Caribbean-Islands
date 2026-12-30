using System;
using UnityEngine;

/// <summary>
/// The treasure. When a player takes it, it disappears for everyone and the server announces who found it.
/// </summary>
public class TreasureChest : PickableBase
{
    /// <summary>Raised on the SERVER only, with the client id of the player who found the treasure.
    /// Your game-state script listens to this to start the PvP phase.</summary>
    public static event Action<ulong> TreasureFound;

    protected override void ApplyAvailabilityState(bool isAvailable)
    {
        // Runs on every machine: hide the chest and stop it being targeted once it's taken.
        foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            r.enabled = isAvailable;

        foreach (Collider c in GetComponentsInChildren<Collider>(true))
            c.enabled = isAvailable;

        if (!isAvailable) ToggleSelection(false);
    }

    protected override void OnPickedUp(ulong pickerClientId)
    {
        // Server only.
        Debug.Log($"Treasure found by client {pickerClientId}");
        TreasureFound?.Invoke(pickerClientId);
    }
}