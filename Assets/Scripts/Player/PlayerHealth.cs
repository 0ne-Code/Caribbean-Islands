using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Put on the Player root (the object with the Rigidbody).
/// Takes damage (from cannonball blasts), dies at 0 HP, waits a moment, then respawns at a point on the boat.
/// </summary>
public class PlayerHealth : MonoBehaviour
{
    [Header("Health")]
    [SerializeField] private float maxHealth = 100f;
    [Tooltip("Seconds of immunity after respawning, so a second shell can't kill the player instantly.")]
    [SerializeField] private float respawnInvulnerability = 2f;

    [Header("Respawn")]
    [Tooltip("Empty object UNDER the player's ship (so it moves with the ship) where the player reappears.")]
    [SerializeField] private Transform respawnPoint;
    [SerializeField] private float respawnDelay = 3f;
    [Tooltip("Optional. If this ship has sunk, the player stays dead (game over).")]
    [SerializeField] private BoatHealth ship;

    [Tooltip("Switched off while dead and back on at respawn (PlayerController, MouseLook ...).")]
    [SerializeField] private Behaviour[] disableWhileDead;

    [Header("Events (polish hooks)")]
    [SerializeField] private UnityEvent onDied;
    [SerializeField] private UnityEvent onRespawned;

    private Rigidbody rb;
    private float health;
    private bool isDead;
    private float invulnerableUntil;
    private Vector3 startPosition;

    public float Health => health;
    public float MaxHealth => maxHealth;
    public float Normalized => maxHealth > 0f ? health / maxHealth : 0f;
    public bool IsDead => isDead;
    public bool IsInvulnerable => Time.time < invulnerableUntil;

    /// <summary>Damage amount that was actually applied. Use for hit flashes / damage vignette.</summary>
    public event Action<float> Damaged;

    /// <summary>
    /// Raised BEFORE the player's controls are switched off. Anything the player can be "inside"
    /// (helm, cannon) should subscribe and let go of the player here.
    /// </summary>
    public event Action Died;
    public event Action Respawned;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        health = maxHealth;
        startPosition = transform.position;

        if (respawnPoint == null)
            Debug.LogWarning("[PlayerHealth] No respawn point assigned. The player will respawn where the game started.", this);
    }

    // ------------------------------------------------------------ Public API

    public void TakeDamage(float amount)
    {
        if (isDead || IsInvulnerable || amount <= 0f) return;

        health = Mathf.Max(0f, health - amount);
        Damaged?.Invoke(amount);

        if (health <= 0f)
            Die();
    }

    /// <summary>Respawn immediately, skipping the delay (e.g. for a debug key).</summary>
    public void RespawnNow()
    {
        StopAllCoroutines();
        Respawn();
    }

    // ------------------------------------------------------------ Death / respawn

    private void Die()
    {
        isDead = true;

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

        // PLACEHOLDER: add the death effect here when polishing (ragdoll, fade to black, splash...).
        StartCoroutine(RespawnRoutine());
    }

    private IEnumerator RespawnRoutine()
    {
        yield return new WaitForSeconds(respawnDelay);

        // If the ship has sunk the race is lost, so the player stays dead.
        if (ship != null && ship.IsSunk) yield break;

        Respawn();
    }

    private void Respawn()
    {
        Vector3 position = respawnPoint != null ? respawnPoint.position : startPosition;

        transform.position = position;

        if (rb != null)
        {
            rb.isKinematic = false;
            rb.position = position;
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }

        Physics.SyncTransforms();

        health = maxHealth;
        isDead = false;
        invulnerableUntil = Time.time + respawnInvulnerability;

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