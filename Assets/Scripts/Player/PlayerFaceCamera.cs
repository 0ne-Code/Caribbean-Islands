using UnityEngine;

public class PlayerFaceCamera : MonoBehaviour
{
    [Tooltip("Leave empty to find it automatically.")]
    [SerializeField] private MouseLook mouseLook;
    [Tooltip("Leave empty to use the one on this object.")]
    [SerializeField] private PlayerAnimationController anim;

    [Tooltip("Use 90, -90 or 180 if the model faces the wrong way after importing from Blender.")]
    [SerializeField] private float yawOffset = 0f;

    [Header("Following the camera (moving, attacking, blocking, jumping)")]
    [SerializeField] private float followSpeed = 540f;

    [Header("Turning in place")]
    [SerializeField] private bool triggerFromMouseMovement = true;
    [SerializeField] private float turnThreshold = 70f;
    [SerializeField] private float turnSpeed = 150f;
    [SerializeField] private float settleSpeed = 120f;
    [SerializeField] private bool swapTurnDirection = false;

    private float accumulatedMouseYaw;

    private void Awake()
    {
        if (anim == null) anim = GetComponent<PlayerAnimationController>();
        if (mouseLook == null) mouseLook = transform.root.GetComponentInChildren<MouseLook>();
        if (mouseLook == null) mouseLook = FindFirstObjectByType<MouseLook>();

        if (mouseLook == null)
        {
            Debug.LogError("[PlayerFaceCamera] No MouseLook found. Assign it in the Inspector.", this);
            enabled = false;
            return;
        }

        if (mouseLook.transform.IsChildOf(transform))
        {
            Debug.LogError("[PlayerFaceCamera] The camera is a child of this object. " +
                           "Move it so it is a sibling of the model (both under the Player root).", this);
            enabled = false;
        }
    }

    private void Start()
    {
        transform.rotation = Quaternion.Euler(0f, mouseLook.CurrentYaw + yawOffset, 0f);
    }

    private void LateUpdate()
    {
        float targetYaw = mouseLook.CurrentYaw + yawOffset;
        float currentYaw = transform.eulerAngles.y;
        float delta = Mathf.DeltaAngle(currentYaw, targetYaw);

        float speed;

        if (anim == null)
        {
            speed = followSpeed;
        }
        else if (anim.IsDead)
        {
            accumulatedMouseYaw = 0f;
            speed = 0f;
        }
        else if (anim.IsTurning)
        {
            accumulatedMouseYaw = 0f;
            speed = turnSpeed;
        }
        else if (anim.BodyFollowsCamera)
        {
            accumulatedMouseYaw = 0f;
            transform.rotation = Quaternion.Euler(0f, targetYaw, 0f);   // no lag while moving or fighting
            return;
        }
        else
        {
            if (Mathf.Abs(delta) < 2f)
                accumulatedMouseYaw = 0f;
            else if (triggerFromMouseMovement)
                accumulatedMouseYaw += mouseLook.MouseYawDelta;

            float measure = triggerFromMouseMovement ? accumulatedMouseYaw : delta;

            if (Mathf.Abs(measure) > turnThreshold)
            {
                if (anim.CanTurn)
                {
                    bool left = measure < 0f;
                    if (swapTurnDirection) left = !left;
                    anim.PlayTurn(left);
                    accumulatedMouseYaw = 0f;
                    speed = 0f;
                }
                else
                {
                    speed = settleSpeed;
                }
            }
            else
            {
                speed = 0f;
            }
        }

        if (speed <= 0f) return;

        float newYaw = Mathf.MoveTowardsAngle(currentYaw, targetYaw, speed * Time.deltaTime);
        transform.rotation = Quaternion.Euler(0f, newYaw, 0f);
    }
}