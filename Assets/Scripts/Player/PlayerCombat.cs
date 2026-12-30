using System.Collections.Generic;
using UnityEngine.InputSystem;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Melee attacks. Put on the Player root.
///
/// How a hit works:
///  1. The OWNER's animation opens the hit window (AE_HitStart animation event). While it is open, the owner
///     checks a capsule along the weapon for other players.
///  2. For each new player touched, the owner sends ONE request to the server: "I hit this player".
///  3. The SERVER validates it (alive, close enough, not spamming), works out blocking, and applies damage.
///     The damage number is the server's own, never one sent by the client.
/// </summary>
public class PlayerCombat : NetworkBehaviour
{
    [Header("References (found automatically if empty)")]
    [SerializeField] private PlayerAnimationController anim;
    [SerializeField] private PlayerHealth health;

    [Header("Hit detection (owner)")]
    [Tooltip("Empty object at the hilt/base of the weapon. Create it as a child of the sword or the hand bone.")]
    [SerializeField] private Transform hitBase;
    [Tooltip("Empty object at the tip of the weapon. Leave empty to use a sphere at the base only.")]
    [SerializeField] private Transform hitTip;
    [SerializeField] private float hitRadius = 0.25f;
    [Tooltip("Layer(s) the players' colliders are on.")]
    [SerializeField] private LayerMask hitMask = ~0;

    [Header("Hit window timing")]
    [Tooltip("ON: the hit window opens and closes by how far the Attack animation has played, so the slash clip needs " +
             "no AE_HitStart / AE_HitEnd events. OFF: use the animation events in the clip instead.")]
    [SerializeField] private bool openWindowByTiming = true;
    [Tooltip("When the window opens, as a fraction of the Attack animation (0 = start, 1 = end).")]
    [SerializeField, Range(0f, 1f)] private float windowStart = 0.3f;
    [Tooltip("When the window closes, as a fraction of the Attack animation.")]
    [SerializeField, Range(0f, 1f)] private float windowEnd = 0.6f;

    [Header("Damage (server)")]
    [SerializeField] private float damage = 20f;
    [Tooltip("Damage is multiplied by this when the target blocks the hit from the front. 0 = no damage.")]
    [SerializeField, Range(0f, 1f)] private float blockedDamageMultiplier = 0.25f;
    [Tooltip("The server rejects hits from further away than this. Keep it above the weapon's real reach to forgive lag.")]
    [SerializeField] private float maxHitDistance = 4f;
    [Tooltip("Minimum time between two accepted hits from the same player. Keep it a bit under one swing's length.")]
    [SerializeField] private float minTimeBetweenHits = 0.4f;

    [Header("Debug")]
    [Tooltip("Draws the hit capsule in the Scene view. Grey = idle, red = the hit window is open and it can damage.")]
    [SerializeField] private bool drawHitShape = true;
    [Tooltip("Prints each step of a swing to the Console, so you can see where it stops. Turn off when it works.")]
    [SerializeField] private bool logDebug = true;
    [Tooltip("Press H to open the hit window by hand for half a second, without needing the animation event. " +
             "Use it to test the detection and damage on their own. Turn off when it works.")]
    [SerializeField] private bool debugKeyOpensWindow = true;

    private readonly Collider[] buffer = new Collider[16];
    private readonly HashSet<ulong> hitThisSwing = new HashSet<ulong>();
    private readonly HashSet<Collider> seenThisSwing = new HashSet<Collider>();

    private bool windowOpen;     // owner only
    private bool debugWindowRunning;
    private float lastHitTime;   // server only

    private void Awake()
    {
        if (anim == null) anim = GetComponentInChildren<PlayerAnimationController>();
        if (health == null) health = GetComponentInChildren<PlayerHealth>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner) return;

        if (anim == null)
        {
            Debug.LogError("[PlayerCombat] No PlayerAnimationController found under the player, so swings can never open a hit window.", this);
            return;
        }

        anim.HitWindowOpened += OnHitWindowOpened;
        anim.HitWindowClosed += OnHitWindowClosed;
        Log("Ready (owner). Waiting for the AE_HitStart animation event.");
    }

    public override void OnNetworkDespawn()
    {
        if (!IsOwner || anim == null) return;

        anim.HitWindowOpened -= OnHitWindowOpened;
        anim.HitWindowClosed -= OnHitWindowClosed;
    }

    private void OnHitWindowOpened()
    {
        hitThisSwing.Clear();   // every swing can hit each player once
        seenThisSwing.Clear();
        windowOpen = true;

        if (hitBase == null)
            Debug.LogWarning("[PlayerCombat] Hit Base is not assigned, so nothing can be hit.", this);
        else
            Log("Hit window OPEN.");
    }

    private void OnHitWindowClosed()
    {
        windowOpen = false;
        Log($"Hit window closed. Colliders touched: {seenThisSwing.Count}, hits reported: {hitThisSwing.Count}.");
    }

    // ------------------------------------------------------------ Owner: detect

    private void Update()
    {
        if (IsOwner && debugKeyOpensWindow && anim != null &&
            Keyboard.current != null && Keyboard.current.hKey.wasPressedThisFrame)
        {
            Log("Debug key H: opening the hit window by hand for 0.5 s.");
            debugWindowRunning = true;
            anim.AE_HitStart();
            Invoke(nameof(EndDebugWindow), 0.5f);
        }

        // Open and close the window by how far the Attack animation has played.
        if (IsOwner && openWindowByTiming && anim != null && !debugWindowRunning)
        {
            float t = anim.AttackNormalizedTime;   // -1 when not attacking
            bool inWindow = t >= windowStart && t <= windowEnd;

            if (inWindow && !windowOpen) anim.AE_HitStart();
            else if (!inWindow && windowOpen) anim.AE_HitEnd();
        }

        if (!IsOwner || !windowOpen) return;
        if (health != null && health.IsDead) { windowOpen = false; return; }
        if (hitBase == null) return;

        Vector3 a = hitBase.position;
        Vector3 b = hitTip != null ? hitTip.position : a;

        int count = Physics.OverlapCapsuleNonAlloc(a, b, hitRadius, buffer, hitMask, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            Collider col = buffer[i];
            PlayerHealth target = col.GetComponentInParent<PlayerHealth>();

            string skip = null;
            if (target == null) skip = "no PlayerHealth on it or its parents";
            else if (target == health) skip = "that's me";
            else if (target.IsDead) skip = "already dead";

            if (skip != null)
            {
                if (seenThisSwing.Add(col)) Log($"Touched '{col.name}': ignored ({skip}).");
                continue;
            }

            NetworkObject targetObject = target.NetworkObject;
            if (!hitThisSwing.Add(targetObject.NetworkObjectId)) continue;   // already reported this swing

            seenThisSwing.Add(col);
            Log($"Touched '{col.name}': reporting a hit on '{target.name}' to the server.");

            // Where the weapon touched the target. Only used to place the damage number.
            Vector3 contact = col.ClosestPoint(b);
            ReportHitRpc(new NetworkObjectReference(targetObject), contact);
        }
    }

    // ------------------------------------------------------------ Server: validate + apply

    [Rpc(SendTo.Server)]
    private void ReportHitRpc(NetworkObjectReference targetRef, Vector3 contactPoint, RpcParams rpcParams = default)
    {
        // Runs on the server.
        if (rpcParams.Receive.SenderClientId != OwnerClientId) { Log("Server rejected: sender is not the owner."); return; }
        if (health == null || health.IsDead) { Log("Server rejected: attacker is dead or has no PlayerHealth."); return; }
        if (Time.time - lastHitTime < minTimeBetweenHits) { Log("Server rejected: hits too close together."); return; }

        if (!targetRef.TryGet(out NetworkObject targetObject)) { Log("Server rejected: target object not found."); return; }

        PlayerHealth targetHealth = targetObject.GetComponentInChildren<PlayerHealth>();
        if (targetHealth == null || targetHealth == health || targetHealth.IsDead) { Log("Server rejected: invalid or dead target."); return; }

        Vector3 toTarget = targetObject.transform.position - transform.position;
        if (toTarget.magnitude > maxHitDistance)
        {
            Log($"Server rejected: target is {toTarget.magnitude:F1} m away, the limit is {maxHitDistance} m.");
            return;
        }

        lastHitTime = Time.time;

        // Direction from attacker towards the target, flat on the ground.
        Vector3 hitDirection = toTarget;
        hitDirection.y = 0f;
        hitDirection = hitDirection.sqrMagnitude > 0.0001f ? hitDirection.normalized : transform.forward;

        float finalDamage = damage;

        // The server's copy of the target's animator is kept up to date by OwnerNetworkAnimator.
        PlayerAnimationController targetAnim = targetObject.GetComponentInChildren<PlayerAnimationController>();
        bool blocked = targetAnim != null && targetAnim.IsBlockingAgainst(hitDirection);
        if (blocked) finalDamage *= blockedDamageMultiplier;

        Log($"Server applied {finalDamage} damage to '{targetObject.name}'{(blocked ? " (blocked)" : "")}.");
        // The contact point only places the damage number, so a nonsense value is simply replaced.
        Vector3 hitPoint = contactPoint;
        if (!((hitPoint - targetObject.transform.position).sqrMagnitude <= 9f))
            hitPoint = targetHealth.DefaultHitPoint;

        targetHealth.TakeDamage(finalDamage, hitDirection, hitPoint, blocked);
    }

    // ------------------------------------------------------------ Debug (Scene view only)

    private void Log(string message)
    {
        if (logDebug) Debug.Log("[PlayerCombat] " + message, this);
    }

    private void EndDebugWindow()
    {
        debugWindowRunning = false;
        if (anim != null) anim.AE_HitEnd();
    }

    private void OnDrawGizmos()
    {
        if (!drawHitShape || hitBase == null) return;

        bool active = Application.isPlaying && windowOpen;
        Gizmos.color = active ? Color.red : new Color(1f, 1f, 1f, 0.35f);

        Vector3 a = hitBase.position;
        Gizmos.DrawWireSphere(a, hitRadius);

        if (hitTip == null) return;

        Vector3 b = hitTip.position;
        Gizmos.DrawWireSphere(b, hitRadius);
        Gizmos.DrawLine(a, b);

        // Four lines joining the two end spheres, so it reads as a capsule.
        Vector3 axis = b - a;
        if (axis.sqrMagnitude < 0.0001f) return;

        Vector3 up = Vector3.Cross(axis, Vector3.right);
        if (up.sqrMagnitude < 0.0001f) up = Vector3.Cross(axis, Vector3.up);
        up.Normalize();
        Vector3 side = Vector3.Cross(axis.normalized, up);

        Vector3[] offsets = { up * hitRadius, -up * hitRadius, side * hitRadius, -side * hitRadius };
        foreach (Vector3 o in offsets)
            Gizmos.DrawLine(a + o, b + o);
    }
}