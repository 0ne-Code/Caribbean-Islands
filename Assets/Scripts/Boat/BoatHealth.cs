using System;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Put on the ship root (next to BoatController). It listens to all DamageZones under the ship and
/// turns their health into effects:
///   Hull   -> at 0 the ship sinks.
///   Engine -> scales the ship's top speed.
///   Cannon -> at 0 that cannon stops working.
/// Damage to engine/cannon zones also spills over into the hull, so ignoring the hull never pays off.
/// </summary>
[RequireComponent(typeof(BoatController))]
public class BoatHealth : MonoBehaviour
{
    [Header("Hull")]
    [Tooltip("The zone whose health is the ship's HP. Found automatically if empty.")]
    [SerializeField] private DamageZone hull;
    [Tooltip("Share of damage taken by engine/cannon zones that also hits the hull.")]
    [Range(0f, 1f)]
    [SerializeField] private float hullSpillover = 0.3f;

    [Header("Engine")]
    [Tooltip("Top-speed multiplier by engine health. X = health (0..1), Y = multiplier. " +
             "Keep Y above 0 at X = 0 so a wrecked ship can still crawl to the finish.")]
    [SerializeField] private AnimationCurve engineSpeedCurve = AnimationCurve.Linear(0f, 0.25f, 1f, 1f);

    [Header("Leak (optional)")]
    [Tooltip("Below the threshold the hull keeps losing health until repaired. Leave off until repair exists.")]
    [SerializeField] private bool enableLeak = false;
    [Range(0f, 1f)]
    [SerializeField] private float leakThreshold = 0.3f;
    [SerializeField] private float leakPerSecond = 1.5f;

    [Header("Events")]
    [Tooltip("Placeholder hook for polish: explosion, game over, etc.")]
    [SerializeField] private UnityEvent onSunk;

    [SerializeField] private bool logDamage = false;

    private BoatController boat;
    private DamageZone[] zones;
    private bool isSunk;

    public DamageZone[] Zones => zones;
    public bool IsSunk => isSunk;
    public float HullNormalized => hull != null ? hull.Normalized : 1f;

    public event Action<DamageZone> ZoneDestroyed;
    public event Action<DamageZone> ZoneRepaired;
    public event Action Sunk;

    public float EngineFactor
    {
        get
        {
            float total = 0f;
            int count = 0;

            foreach (DamageZone z in zones)
            {
                if (z.Type != ZoneType.Engine) continue;
                total += z.Normalized;
                count++;
            }

            float health = count > 0 ? total / count : 1f;
            return engineSpeedCurve.Evaluate(health);
        }
    }

    private void Awake()
    {
        boat = GetComponent<BoatController>();
        zones = GetComponentsInChildren<DamageZone>(true);

        if (hull == null)
        {
            foreach (DamageZone z in zones)
            {
                if (z.Type == ZoneType.Hull)
                {
                    hull = z;
                    break;
                }
            }
        }

        if (hull == null)
            Debug.LogWarning("[ShipHealth] No Hull zone found on " + name + ". This ship can never sink.", this);
    }

    private void Start()
    {
        RefreshEngine();
    }

    private void Update()
    {
        if (!enableLeak || isSunk || hull == null) return;

        if (hull.Normalized < leakThreshold)
            hull.TakeDamage(leakPerSecond * Time.deltaTime);
    }

    // ------------------------------------------------------------ Public API

    /// <summary>Damage the hull directly (used when a ball hits the ship but not a specific zone).</summary>
    public void TakeHullDamage(float amount)
    {
        if (hull != null) hull.TakeDamage(amount);
    }

    // Called by DamageZone.
    public void NotifyDamaged(DamageZone zone, float amount, bool justDestroyed)
    {
        if (isSunk) return;

        if (logDamage)
            Debug.Log($"[{name}] {zone.name} ({zone.Type}) took {amount:F1} -> {zone.Health:F0}/{zone.MaxHealth:F0}. " +
                      $"Hull {HullNormalized * 100f:F0}%", this);

        // Hits on other parts also hurt the hull a bit.
        if (zone.Type != ZoneType.Hull && hull != null && hullSpillover > 0f)
        {
            hull.TakeDamage(amount * hullSpillover);
            if (isSunk) return;
        }

        if (justDestroyed)
            HandleZoneDestroyed(zone);

        RefreshEngine();
    }

    // Called by DamageZone.
    public void NotifyRepaired(DamageZone zone, bool justRestored)
    {
        if (isSunk) return;

        if (justRestored && zone.Type == ZoneType.Cannon && zone.Cannon != null)
            zone.Cannon.SetDisabled(false);

        if (justRestored)
            ZoneRepaired?.Invoke(zone);

        RefreshEngine();
    }

    // ------------------------------------------------------------ Effects

    private void HandleZoneDestroyed(DamageZone zone)
    {
        switch (zone.Type)
        {
            case ZoneType.Hull:
                Sink();
                return;

            case ZoneType.Cannon:
                // PLACEHOLDER: the cannon just stops working. Add the explosion/smoke here when polishing.
                if (zone.Cannon != null) zone.Cannon.SetDisabled(true);
                break;

            case ZoneType.Engine:
                // The speed penalty is applied by RefreshEngine(). Add smoke/fire here when polishing.
                break;
        }

        ZoneDestroyed?.Invoke(zone);
    }

    private void RefreshEngine()
    {
        boat.SetSpeedMultiplier(EngineFactor);
    }

    private void Sink()
    {
        if (isSunk) return;
        isSunk = true;

        // PLACEHOLDER: the ship stops and slowly sinks. Replace with the explosion when polishing.
        boat.Sink();

        foreach (CannonController c in GetComponentsInChildren<CannonController>())
            c.SetDisabled(true);

        AIBoatBrain brain = GetComponent<AIBoatBrain>();
        if (brain != null) brain.enabled = false;

        Sunk?.Invoke();
        onSunk.Invoke();
    }
}