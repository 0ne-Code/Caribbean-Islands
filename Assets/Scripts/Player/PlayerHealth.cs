using System;
using System.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Put on the Player root (the object with the Rigidbody and NetworkObject).
/// Takes damage (sword hits, cannonball blasts), dies at 0 HP, waits a moment, then respawns at a point on the boat.
///
/// Multiplayer rules:
///  - Health is a NetworkVariable. Everyone can read it, only the SERVER changes it.
///  - The server decides when damage lands, when the player dies and when they respawn.
///  - The OWNER's machine does everything that has to happen to the player object itself: death animation,
///    switching controls off, freezing the Rigidbody, and teleporting back at respawn (the owner is the
///    authority over the player's position and animator).
///  - Damaged / Died / Respawned are therefore raised on the OWNER's machine only.
///    HealthChanged is raised on every machine, for health bars.
/// </summary>
public class PlayerHealth : NetworkBehaviour
{
    [Header("Health")]
    [SerializeField] private float maxHealth = 100f;
    [Tooltip("Height above the player's feet where damage numbers appear when a hit has no exact contact point.")]
    [SerializeField] private float hitPointHeight = 1.2f;
    [Tooltip("Seconds of immunity after respawning, so a second shell can't kill the player instantly.")]
    [SerializeField] private float respawnInvulnerability = 2f;

    [Header("Respawn")]
    [Tooltip("Empty object UNDER the player's ship (so it moves with the ship) where the player reappears. " +
             "It is a scene object, so it can't be set on the prefab: call Setup() when the player spawns.")]
    [SerializeField] private Transform respawnPoint;
    [SerializeField] private float respawnDelay = 3f;
    [Tooltip("Turn off if your game manager decides when to respawn (e.g. a PvP round ends on death). " +
             "Then call ServerRespawn() yourself.")]
    [SerializeField] private bool autoRespawn = true;
    [Tooltip("Optional. If this ship has sunk, the player stays dead (game over). Scene object: set it with Setup().")]
    [SerializeField] private BoatHealth boat;

    [Tooltip("Switched off while dead and back on at respawn (PlayerController, MouseLook ...). " +
             "Do NOT put PlayerAnimationController in here, it has to keep playing the death animation.")]
    [SerializeField] private Behaviour[] disableWhileDead;

    [Header("Events (polish hooks, run on the owner's machine)")]
    [SerializeField] private UnityEvent onDied;
    [SerializeField] private UnityEvent onRespawned;

    private readonly NetworkVariable<float> health = new NetworkVariable<float>(
        100f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private readonly NetworkVariable<bool> invulnerable = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server);

    private Rigidbody rb;
    private Vector3 startPosition;      // owner only
    private Coroutine respawnRoutine;   // server only
    private Coroutine invulnerableRoutine; // server only

    public float Health => health.Value;
    public float MaxHealth => maxHealth;
    public float Normalized => maxHealth > 0f ? health.Value / maxHealth : 0f;
    public bool IsDead => health.Value <= 0f;
    public bool IsInvulnerable => invulnerable.Value;

    /// <summary>Roughly the player's chest. Used for the damage number when there is no exact contact point.</summary>
    public Vector3 DefaultHitPoint => transform.position + Vector3.up * hitPointHeight;

    /// <summary>Direction of the last hit, from attacker towards this player. Valid on the owner.</summary>
    public Vector3 LastHitDirection { get; private set; }

    /// <summary>OWNER machine only. Damage amount that was actually applied. Use for hit flashes / damage vignette.</summary>
    public event Action<float> Damaged;

    /// <summary>
    /// OWNER machine only. Raised BEFORE the player's controls are switched off. Anything the player can be
    /// "inside" (helm, cannon) should subscribe and let go of the player here.
    /// </summary>
    public event Action Died;

    /// <summary>OWNER machine only.</summary>
    public event Action Respawned;

    /// <summary>EVERY machine. (oldHealth, newHealth)</summary>
    public event Action<float, float> HealthChanged;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
    }

    // ------------------------------------------------------------ Setup / network lifetime

    /// <summary>
    /// Call this on the player when it spawns (from your spawn / game manager code) to give it the scene
    /// objects that can't be assigned on a prefab. Either argument can be null.
    /// </summary>
    public void Setup(Transform newRespawnPoint, BoatHealth newBoat)
    {
        respawnPoint = newRespawnPoint;
        boat = newBoat;
    }

    public override void OnNetworkSpawn()
    {
        health.OnValueChanged += OnHealthValueChanged;

        if (IsOwner)
        {
            startPosition = transform.position;

            // Fallback so respawning works without extra setup: use any scene object tagged "Respawn".
            if (respawnPoint == null)
            {
                GameObject tagged = GameObject.FindWithTag("Respawn");
                if (tagged != null) respawnPoint = tagged.transform;
            }
        }

        // The server always sets the starting value, so it is reset correctly every session.
        if (IsServer) health.Value = maxHealth;
    }

    public override void OnNetworkDespawn()
    {
        health.OnValueChanged -= OnHealthValueChanged;
    }

    private void OnHealthValueChanged(float previous, float current)
    {
        HealthChanged?.Invoke(previous, current);
    }

    // ------------------------------------------------------------ Server: damage

    /// <summary>SERVER ONLY. Damage with no known direction (e.g. cannonball blasts).</summary>
    public void TakeDamage(float amount) => TakeDamage(amount, Vector3.zero);

    /// <summary>
    /// SERVER ONLY. Subtracts health and tells the owner so it can play hit / death animations.
    /// hitDirection points from the attacker towards this player (Vector3.zero if unknown).
    /// </summary>
    public void TakeDamage(float amount, Vector3 hitDirection) =>
        TakeDamage(amount, hitDirection, DefaultHitPoint, false);

    /// <summary>
    /// SERVER ONLY. Same as above, plus the world position where the damage number should appear
    /// and whether the hit was blocked (shown in another colour).
    /// </summary>
    public void TakeDamage(float amount, Vector3 hitDirection, Vector3 hitPoint, bool blocked)
    {
        if (!IsServer || IsDead || IsInvulnerable || amount <= 0f) return;

        float applied = Mathf.Min(amount, health.Value);
        float newHealth = Mathf.Max(0f, health.Value - amount);
        health.Value = newHealth;

        bool died = newHealth <= 0f;
        OwnerDamagedRpc(applied, hitDirection, died);
        ShowDamageRpc(hitPoint, amount, blocked);

        if (died && autoRespawn)
            respawnRoutine = StartCoroutine(RespawnRoutine());
    }

    private IEnumerator RespawnRoutine()
    {
        yield return new WaitForSeconds(respawnDelay);
        respawnRoutine = null;

        // If the ship has sunk the race is lost, so the player stays dead.
        if (boat != null && boat.IsSunk) yield break;

        ServerRespawn();
    }

    /// <summary>Respawn immediately, skipping the delay (e.g. for a debug key). Server only.</summary>
    public void RespawnNow() => ServerRespawn();

    /// <summary>SERVER ONLY. Restores full health and tells the owner to move the player back. Call from your game manager.</summary>
    public void ServerRespawn()
    {
        if (!IsServer) return;

        if (respawnRoutine != null)
        {
            StopCoroutine(respawnRoutine);
            respawnRoutine = null;
        }

        health.Value = maxHealth;

        if (invulnerableRoutine != null) StopCoroutine(invulnerableRoutine);
        invulnerableRoutine = StartCoroutine(InvulnerabilityRoutine());

        OwnerRespawnRpc();
    }

    private IEnumerator InvulnerabilityRoutine()
    {
        invulnerable.Value = true;
        yield return new WaitForSeconds(respawnInvulnerability);
        invulnerable.Value = false;
        invulnerableRoutine = null;
    }

    // ------------------------------------------------------------ Owner: react

    // Runs on EVERY machine: each one draws its own damage number. Purely visual.
    [Rpc(SendTo.Everyone)]
    private void ShowDamageRpc(Vector3 hitPoint, float amount, bool blocked)
    {
        if (DamagePopupSpawner.Instance != null)
            DamagePopupSpawner.Instance.Show(hitPoint, amount, blocked);
    }

    [Rpc(SendTo.Owner)]
    private void OwnerDamagedRpc(float amount, Vector3 hitDirection, bool died)
    {
        LastHitDirection = hitDirection;

        Damaged?.Invoke(amount);

        if (died) OwnerDie();
    }

    private void OwnerDie()
    {
        // Let stations (helm, cannon) release the player first, then freeze everything.
        Died?.Invoke();
        onDied.Invoke();

        SetControlsEnabled(false);

        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.isKinematic = true;
        }

        // PLACEHOLDER: add the death effect here when polishing (fade to black, splash...).
    }

    [Rpc(SendTo.Owner)]
    private void OwnerRespawnRpc()
    {
        LastHitDirection = Vector3.zero;

        if (respawnPoint == null)
            Debug.LogWarning("[PlayerHealth] No respawn point assigned. The player respawns where it first spawned. Call Setup().", this);

        Vector3 position = respawnPoint != null ? respawnPoint.position : startPosition;

        if (rb != null)
        {
            rb.isKinematic = false;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        // The owner controls the player's position, so the owner teleports.
        NetworkTransform networkTransform = GetComponent<NetworkTransform>();
        if (networkTransform != null && networkTransform.CanCommitToTransform)
            networkTransform.Teleport(position, transform.rotation, transform.localScale);
        else
            transform.position = position;

        if (rb != null) rb.position = position;

        Physics.SyncTransforms();

        SetControlsEnabled(true);

        Respawned?.Invoke();
        onRespawned.Invoke();
    }

    private void SetControlsEnabled(bool value)
    {
        foreach (Behaviour b in disableWhileDead)
            if (b != null) b.enabled = value;
    }
}