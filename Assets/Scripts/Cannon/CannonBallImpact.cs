using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Put on the cannonball prefab (next to its Rigidbody and non-trigger Collider).
///
/// Ships: damages the part that was hit.
///  1. If the impact is on or very near the engine or a cannon zone, that zone takes the damage,
///     even if the ball touched the (larger) hull collider first.
///  2. Otherwise the DamageZone it collided with takes it.
///  3. If it hit a ship but no zone at all, the hull takes it.
///
/// Players: the impact is an explosion. Anyone with a PlayerHealth inside the blast radius takes damage
/// that is full close to the impact and falls off with distance.
/// </summary>
public class CannonballImpact : MonoBehaviour
{
    [Header("Ship damage")]
    [SerializeField] private float damage = 20f;
    [Tooltip("An impact within this many metres of the engine or a cannon counts as a hit on it, " +
             "even if the ball struck the hull first.")]
    [SerializeField] private float partHitRadius = 0.5f;

    [Header("Blast damage to players")]
    [Tooltip("Damage to a player at the impact point (and anywhere inside the full-damage radius).")]
    [SerializeField] private float playerDamage = 100f;
    [Tooltip("Inside this distance the player takes full damage. A direct hit is always inside it.")]
    [SerializeField] private float fullDamageRadius = 1.5f;
    [Tooltip("Beyond this distance the player takes nothing.")]
    [SerializeField] private float blastRadius = 5f;
    [Tooltip("X = 0 at the edge of the full-damage radius, 1 at the blast radius. Y = fraction of player damage.")]
    [SerializeField] private AnimationCurve falloff = AnimationCurve.Linear(0f, 1f, 1f, 0f);
    [SerializeField] private LayerMask blastMask = ~0;

    [Header("Effects")]
    [Tooltip("Optional explosion / splash spawned at the impact point.")]
    [SerializeField] private GameObject impactEffect;
    [SerializeField] private float effectLifetime = 3f;

    private bool hasHit;

    private void OnCollisionEnter(Collision collision)
    {
        if (hasHit) return;
        hasHit = true;

        ContactPoint contact = collision.GetContact(0);

        ApplyShipDamage(collision, contact.point);
        ApplyBlastDamage(contact.point);

        if (impactEffect != null)
        {
            GameObject fx = Instantiate(impactEffect, contact.point, Quaternion.LookRotation(contact.normal));
            Destroy(fx, effectLifetime);
        }

        Destroy(gameObject);
    }

    // ------------------------------------------------------------ Ships

    private void ApplyShipDamage(Collision collision, Vector3 point)
    {
        DamageZone zone = collision.collider.GetComponentInParent<DamageZone>();
        BoatHealth ship = zone != null
            ? zone.GetComponentInParent<BoatHealth>()
            : collision.collider.GetComponentInParent<BoatHealth>();

        // Prefer a small part (engine / cannon) that the impact is on or right next to.
        if (ship != null)
        {
            DamageZone part = FindPartNear(ship, point);
            if (part != null) zone = part;
        }

        if (zone != null)
            zone.TakeDamage(damage);
        else if (ship != null)
            ship.TakeHullDamage(damage);
    }

    private DamageZone FindPartNear(BoatHealth boat, Vector3 point)
    {
        DamageZone best = null;
        float bestDistance = partHitRadius;

        foreach (DamageZone z in boat.Zones)
        {
            if (z.Type == ZoneType.Hull || z.Collider == null) continue;

            // ClosestPoint returns the point itself when it is inside the collider (distance 0).
            // Works with Box, Sphere, Capsule and convex Mesh colliders.
            float distance = Vector3.Distance(z.Collider.ClosestPoint(point), point);

            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = z;
            }
        }

        return best;
    }

    // ------------------------------------------------------------ Players

    private void ApplyBlastDamage(Vector3 point)
    {
        if (blastRadius <= 0f || playerDamage <= 0f) return;

        Collider[] hits = Physics.OverlapSphere(point, blastRadius, blastMask, QueryTriggerInteraction.Ignore);

        // A player has several colliders; keep only the closest one per player.
        Dictionary<PlayerHealth, float> nearest = new Dictionary<PlayerHealth, float>();

        foreach (Collider col in hits)
        {
            PlayerHealth player = col.GetComponentInParent<PlayerHealth>();
            if (player == null) continue;

            // bounds.ClosestPoint is safe for every collider type (unlike Collider.ClosestPoint).
            float distance = Vector3.Distance(col.bounds.ClosestPoint(point), point);

            if (!nearest.TryGetValue(player, out float best) || distance < best)
                nearest[player] = distance;
        }

        foreach (KeyValuePair<PlayerHealth, float> pair in nearest)
        {
            float t = Mathf.InverseLerp(fullDamageRadius, blastRadius, pair.Value);
            float amount = playerDamage * falloff.Evaluate(t);

            pair.Key.TakeDamage(amount);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, fullDamageRadius);

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, blastRadius);
    }
}