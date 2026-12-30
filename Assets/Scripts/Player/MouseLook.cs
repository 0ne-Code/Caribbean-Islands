using Unity.Netcode;
using UnityEngine;

/// <summary>
/// First-person look. Put on the camera (a child of the player).
/// Yaw is a WORLD yaw, so it always matches the walking direction used by PlayerController.
/// </summary>
public class MouseLook : NetworkBehaviour
{
    [SerializeField] private float mouseSens = 0.1f;
    [SerializeField] private float transitionSpeed = 20f;

    private float currentYaw;
    private float targetYaw;
    private float currentPitch;
    private float targetPitch;
    private int skipFrames = 3;   // ignore the mouse jump when a window gets focus

    private PlayerController player;

    public float CurrentYaw => currentYaw;
    public float MouseYawDelta { get; private set; }

    void Awake()
    {
        player = GetComponentInParent<PlayerController>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;
            return;
        }

        // Start looking the way the player was spawned facing.
        currentYaw = targetYaw = player.transform.eulerAngles.y;
        currentPitch = targetPitch = 0f;

        player.InputActions.Player.Look.Enable();

        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void Update()
    {
        Vector2 lookInput = player.InputActions.Player.Look.ReadValue<Vector2>();

        if (skipFrames > 0) { skipFrames--; lookInput = Vector2.zero; }
        lookInput = Vector2.ClampMagnitude(lookInput, 300f);

        float mouseX = lookInput.x * mouseSens;
        float mouseY = lookInput.y * mouseSens;

        MouseYawDelta = mouseX;

        targetYaw += mouseX;
        currentYaw = Mathf.Lerp(currentYaw, targetYaw, transitionSpeed * Time.deltaTime);

        targetPitch -= mouseY;
        targetPitch = Mathf.Clamp(targetPitch, -90f, 90f);
        currentPitch = Mathf.Lerp(currentPitch, targetPitch, transitionSpeed * Time.deltaTime);
    }

    void LateUpdate()
    {
        // World rotation, not local, so the body's own rotation can't offset the view.
        transform.rotation = Quaternion.Euler(currentPitch, currentYaw, 0f);
    }

    public void AddYaw(float degrees)
    {
        targetYaw += degrees;
        currentYaw += degrees;
    }
}