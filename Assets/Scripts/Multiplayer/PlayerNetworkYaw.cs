using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Netcode for GameObjects: shares the direction the player's MODEL faces with everyone else.
///
/// Put it on the Player ROOT (the object with the NetworkObject).
///
/// Owner (the player controlling this character): reads the model's yaw after PlayerFaceCamera has
///   rotated it, and writes it to a NetworkVariable.
/// Everyone else: switches off the local-only scripts (PlayerFaceCamera, PlayerAnimationController,
///   and anything in "Also Disable On Remote") and smoothly rotates the model to the received yaw.
///
/// The Animator itself must be synced by a NetworkAnimator that the OWNER controls
/// (a NetworkAnimator with OnIsServerAuthoritative() returning false).
/// </summary>
[DefaultExecutionOrder(100)]   // run after PlayerFaceCamera has rotated the model this frame
public class PlayerNetworkYaw : NetworkBehaviour
{
    [Header("References (found automatically if left empty)")]
    [Tooltip("The model: the object that has the Animator.")]
    [SerializeField] private Transform model;
    [SerializeField] private PlayerFaceCamera faceCamera;
    [SerializeField] private PlayerAnimationController animController;

    [Tooltip("Other things that must only run for the local player: MouseLook, the Camera, the AudioListener... " +
             "Leave empty if you already switch these off for remote players somewhere else.")]
    [SerializeField] private Behaviour[] alsoDisableOnRemote;

    [Header("Syncing")]
    [Tooltip("The owner only sends a new yaw when it changed by at least this many degrees.")]
    [SerializeField] private float sendThreshold = 1f;
    [Tooltip("How smoothly other players' models turn towards the received yaw (seconds).")]
    [SerializeField] private float smoothTime = 0.08f;

    private readonly NetworkVariable<float> networkYaw = new NetworkVariable<float>(
        0f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner);

    private float lastSentYaw;
    private bool hasSent;
    private float smoothedYaw;
    private float yawVelocity;

    private void Awake()
    {
        if (animController == null) animController = GetComponentInChildren<PlayerAnimationController>();
        if (faceCamera == null) faceCamera = GetComponentInChildren<PlayerFaceCamera>();
        if (model == null && animController != null) model = animController.transform;

        if (model == null)
            Debug.LogError("[PlayerNetworkYaw] No model found. Assign the object with the Animator.", this);
    }

    public override void OnNetworkSpawn()
    {
        if (IsOwner) return;

        // This is somebody else's player: nothing here may read OUR keyboard and mouse.
        if (faceCamera != null) faceCamera.enabled = false;
        if (animController != null) animController.enabled = false;

        foreach (Behaviour b in alsoDisableOnRemote)
            if (b != null) b.enabled = false;

        smoothedYaw = networkYaw.Value;
        ApplyYaw(smoothedYaw);
    }

    private void LateUpdate()
    {
        if (!IsSpawned || model == null) return;

        if (IsOwner) SendYaw();
        else ReceiveYaw();
    }

    private void SendYaw()
    {
        float yaw = model.eulerAngles.y;

        if (hasSent && Mathf.Abs(Mathf.DeltaAngle(lastSentYaw, yaw)) < sendThreshold) return;

        networkYaw.Value = yaw;
        lastSentYaw = yaw;
        hasSent = true;
    }

    private void ReceiveYaw()
    {
        smoothedYaw = Mathf.SmoothDampAngle(smoothedYaw, networkYaw.Value, ref yawVelocity, smoothTime);
        ApplyYaw(smoothedYaw);
    }

    private void ApplyYaw(float yaw)
    {
        model.rotation = Quaternion.Euler(0f, yaw, 0f);
    }
}