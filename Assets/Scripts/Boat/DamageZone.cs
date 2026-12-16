using System;
using UnityEngine;

public enum ZoneType
{
    Hull,       // The boat's overall HP. At 0 the boat sinks.
    Engine,     // Reduces top speed as it takes damage.
    Cannon      // At 0 the linked cannon stops working.
}

/// <summary>
/// Put on a child object of the ship that has a (non-trigger) Collider.
/// A cannonball hitting that collider damages this zone; ShipHealth turns the result into gameplay effects.
/// </summary>
[RequireComponent(typeof(Collider))]
public class DamageZone : MonoBehaviour
{
    [SerializeField] private ZoneType type = ZoneType.Hull;
    [SerializeField] private float maxHealth = 100f;

    [Tooltip("Cannon zones only: the cannon switched off when this zone is destroyed. " +
             "Found automatically if this zone is a child of the cannon.")]
    [SerializeField] private CannonController cannon;

    private float health;
    private BoatHealth boat;

    private Collider zoneCollider;
    public Collider Collider => zoneCollider;
    public ZoneType Type => type;
    public float Health => health;
    public float MaxHealth => maxHealth;
    public float Normalized => maxHealth > 0f ? health / maxHealth : 0f;
    public bool IsDestroyed => health <= 0f;
    public CannonController Cannon => cannon;

    /// <summary>(zone, damage amount)</summary>
    public event Action<DamageZone, float> Damaged;

    private void Awake()
    {
        zoneCollider = GetComponent<Collider>();

        health = maxHealth;
        boat = GetComponentInParent<BoatHealth>();

        if (type == ZoneType.Cannon && cannon == null)
            cannon = GetComponentInParent<CannonController>();
    }

    public void TakeDamage(float amount)
    {
        if (amount <= 0f) return;

        bool wasDestroyed = IsDestroyed;
        health = Mathf.Max(0f, health - amount);

        Damaged?.Invoke(this, amount);

        if (boat != null)
            boat.NotifyDamaged(this, amount, justDestroyed: !wasDestroyed && IsDestroyed);
    }

    public void Repair(float amount)
    {
        if (amount <= 0f || health >= maxHealth) return;

        bool wasDestroyed = IsDestroyed;
        health = Mathf.Min(maxHealth, health + amount);

        if (boat != null)
            boat.NotifyRepaired(this, justRestored: wasDestroyed && !IsDestroyed);
    }
}