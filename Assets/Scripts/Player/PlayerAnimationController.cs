using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Drives the player's Animator: locomotion (walk / strafe / sprint), crouch, jump, attack, block,
/// hit reactions and death.
/// Put this on the SAME GameObject as the Animator (Animation Events can only find scripts there).
///
/// Multiplayer: only the owner runs the logic below and reads input. A NetworkAnimator (Owner authority)
/// on the same GameObject copies the animator parameters and triggers to the other players' copies.
///
/// It does NOT move the player. Your PlayerController does that and should:
///   - multiply its speed by MoveSpeedMultiplier
///   - only jump when CanJump is true, then call PlayJump()
/// </summary>
[RequireComponent(typeof(Animator))]
public class PlayerAnimationController : NetworkBehaviour
{
    [Header("Input (filled in at runtime for the owner from the player's shared input)")]
    [Tooltip("Vector2: WASD / left stick.")]
    [SerializeField] private InputActionReference moveAction;
    [Tooltip("Button: left click.")]
    [SerializeField] private InputActionReference attackAction;
    [Tooltip("Button: right click (held).")]
    [SerializeField] private InputActionReference blockAction;
    [Tooltip("Button: Left Shift (held).")]
    [SerializeField] private InputActionReference sprintAction;
    [Tooltip("Button: C or Left Ctrl.")]
    [SerializeField] private InputActionReference crouchAction;
    [Tooltip("Button: F. Plays the Inspect animation while standing still.")]
    [SerializeField] private InputActionReference inspectAction;
    [Tooltip("On = press to crouch / press again to stand. Off = hold to crouch. Crouching only starts while standing still; moving, blocking, attacking or getting hit stands you up.")]
    [SerializeField] private bool crouchIsToggle = true;

    [Header("Animation")]
    [SerializeField] private float moveDamping = 0.1f;

    [Header("Movement multipliers (your PlayerController multiplies its speed by MoveSpeedMultiplier)")]
    [SerializeField] private float sprintMoveMultiplier = 1.8f;
    [SerializeField, Range(0f, 1f)] private float attackMoveMultiplier = 0f;
    [SerializeField, Range(0f, 1f)] private float blockMoveMultiplier = 0f;
    [SerializeField, Range(0f, 1f)] private float crouchMoveMultiplier = 0f;
    [SerializeField, Range(0f, 1f)] private float staggerMoveMultiplier = 0f;

    [Header("Health (optional, found automatically in parents)")]
    [SerializeField] private PlayerHealth playerHealth;
    [Tooltip("Play a hit reaction whenever PlayerHealth reports damage.")]
    [SerializeField] private bool playHitOnDamage = true;

    [Header("Debug")]
    [Tooltip("1 = hit reaction, 2 = death, 3 = revive. Turn off when you're done testing.")]
    [SerializeField] private bool debugKeys = true;

    // ---- Animator state names (must match your Animator Controller exactly) ----
    private const string LocomotionState = "Locomotion";
    private const string AttackState = "Attack";
    private const string JumpState = "Jump";
    private const string SprintJumpState = "SprintJump";
    private const string CrouchStartState = "CrouchStart";
    private const string CrouchIdleState = "CrouchIdle";
    private const string CrouchCancelState = "CrouchCancel";
    private const string InspectState = "Inspect";
    private const string TurnLState = "TurnL";
    private const string TurnRState = "TurnR";
    private const string HitShieldState = "HitShield";
    private const string HitNoShieldState = "HitNoShield";

    // ---- Animator parameters ----
    private static readonly int MoveXHash = Animator.StringToHash("MoveX");
    private static readonly int MoveZHash = Animator.StringToHash("MoveZ");
    private static readonly int IsBlockingHash = Animator.StringToHash("IsBlocking");
    private static readonly int IsCrouchingHash = Animator.StringToHash("IsCrouching");
    private static readonly int AttackHash = Animator.StringToHash("Attack");
    private static readonly int JumpHash = Animator.StringToHash("Jump");
    private static readonly int SprintJumpHash = Animator.StringToHash("SprintJump");
    private static readonly int HitShieldHash = Animator.StringToHash("HitShield");
    private static readonly int HitNoShieldHash = Animator.StringToHash("HitNoShield");
    private static readonly int DeathFHash = Animator.StringToHash("DeathF");
    private static readonly int DeathBHash = Animator.StringToHash("DeathB");
    private static readonly int InspectHash = Animator.StringToHash("Inspect");
    private static readonly int TurnLHash = Animator.StringToHash("TurnL");
    private static readonly int TurnRHash = Animator.StringToHash("TurnR");

    private Animator animator;
    private PlayerController player;
    private bool isCrouching;
    private bool isSprinting;
    private bool mustReleaseCrouch;     // hold-to-crouch: after being forced up, release the key first
    private bool turnCancelled;         // true while a turn is being blended out
    private bool hasMoveInput;          // movement keys held this frame
    private bool inspectCancelled;      // true while an inspect is being blended out
    private bool isDead;
    private Vector3 lastHitDirection;   // from attacker towards the player

    // ------------------------------------------------------------ Public state

    public bool IsAttacking => InState(AttackState);
    /// <summary>0 to 1 progress through the Attack animation, or -1 when not in it. Used to time the hit window without animation events.</summary>
    public float AttackNormalizedTime
    {
        get
        {
            AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
            return info.IsName(AttackState) ? info.normalizedTime : -1f;
        }
    }
    public bool IsBlocking => animator.GetBool(IsBlockingHash);
    public bool IsCrouching => isCrouching;
    public bool IsSprinting => isSprinting;
    public bool IsJumping => InState(JumpState) || InState(SprintJumpState);
    public bool IsStaggered => InState(HitShieldState) || InState(HitNoShieldState);
    public bool IsDead => isDead;
    public bool IsInspecting => !inspectCancelled && InState(InspectState);
    public bool IsTurning => !turnCancelled && (InState(TurnLState) || InState(TurnRState));

    /// <summary>PlayerFaceCamera: true when the body should simply follow the camera (moving, fighting, jumping).</summary>
    public bool BodyFollowsCamera => hasMoveInput || IsAttacking || IsBlocking || IsJumping;

    /// <summary>PlayerFaceCamera: true when a turn-in-place animation may start.</summary>
    //public bool CanTurn =>
    //    !isDead && !IsStaggered && !IsAttacking && !IsBlocking && !isCrouching &&
    //    !IsCrouchAnimating && !IsJumping && !isSprinting && !IsInspecting && !IsTurning && !hasMoveInput;

    public bool CanTurn => false;
    private bool CanInspect =>
        !isDead && !IsStaggered && !IsAttacking && !IsBlocking && !isCrouching &&
        !IsCrouchAnimating && !IsJumping && !isSprinting && !IsInspecting && !IsTurning;

    /// <summary>True while any of the crouch animations (down, hold, stand up) is playing.</summary>
    public bool IsCrouchAnimating =>
        InState(CrouchStartState) || InState(CrouchIdleState) || InState(CrouchCancelState);

    /// <summary>PlayerController: only start a jump when this is true, then call PlayJump().</summary>
    public bool CanJump => !isDead && !IsStaggered && !IsAttacking && !IsBlocking && !isCrouching && !IsCrouchAnimating && !IsJumping;

    /// <summary>PlayerController: multiply your walk speed by this.</summary>
    public float MoveSpeedMultiplier
    {
        get
        {
            if (isDead) return 0f;
            if (IsStaggered) return staggerMoveMultiplier;
            if (IsAttacking) return attackMoveMultiplier;
            if (isCrouching || IsCrouchAnimating) return crouchMoveMultiplier;   // also covers standing up
            if (IsBlocking) return blockMoveMultiplier;
            return isSprinting ? sprintMoveMultiplier : 1f;
        }
    }

    /// <summary>True only between the AE_HitStart and AE_HitEnd animation events of the slash.</summary>
    public bool HitWindowActive { get; private set; }
    public event Action HitWindowOpened;
    public event Action HitWindowClosed;

    // ------------------------------------------------------------ Unity / Netcode

    private void Awake()
    {
        animator = GetComponent<Animator>();
        player = GetComponentInParent<PlayerController>();
        if (playerHealth == null) playerHealth = GetComponentInParent<PlayerHealth>();

        // Subscribed in Awake / unsubscribed in OnDestroy so it keeps working even if
        // PlayerHealth switches components off while dead.
        if (playerHealth != null)
        {
            playerHealth.Damaged += OnDamaged;
            playerHealth.Died += OnDied;
            playerHealth.Respawned += Revive;
        }
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner) return;

        // Point every action at the owner's single shared input instance.
        // Remote players never read input; they only play what NetworkAnimator sends them.
        var p = player.InputActions.Player;
        moveAction = InputActionReference.Create(p.Move);
        attackAction = InputActionReference.Create(p.Attack);
        blockAction = InputActionReference.Create(p.Block);
        sprintAction = InputActionReference.Create(p.Sprint);
        crouchAction = InputActionReference.Create(p.Crouch);
        inspectAction = InputActionReference.Create(p.Inspect);
    }

    public override void OnDestroy()
    {
        if (playerHealth != null)
        {
            playerHealth.Damaged -= OnDamaged;
            playerHealth.Died -= OnDied;
            playerHealth.Respawned -= Revive;
        }

        base.OnDestroy();
    }

    private void Update()
    {
        if (!IsOwner) return;

        if (debugKeys) HandleDebugKeys();
        if (isDead) return;

        Vector2 move = moveAction != null
            ? Vector2.ClampMagnitude(moveAction.action.ReadValue<Vector2>(), 1f)
            : Vector2.zero;

        hasMoveInput = move.sqrMagnitude > 0.01f;
        HandleCrouch(move);
        HandleInspect(move);
        HandleTurn();
        HandleCombat();
        HandleSprint(move);
        UpdateLocomotion(move);
    }

    // ------------------------------------------------------------ Crouch

    private void HandleCrouch(Vector2 move)
    {
        bool moveInput = move.sqrMagnitude > 0.01f;
        bool blockHeld = blockAction != null && blockAction.action.IsPressed();
        bool attackPressed = attackAction != null && attackAction.action.WasPressedThisFrame();

        // Crouch is only for hiding: moving, blocking or attacking stands you up first.
        if (isCrouching && (moveInput || blockHeld || attackPressed))
            StandUp();

        if (crouchAction != null)
        {
            InputAction action = crouchAction.action;
            bool want = isCrouching;

            if (crouchIsToggle)
            {
                if (action.WasPressedThisFrame()) want = !isCrouching;
            }
            else
            {
                if (!action.IsPressed()) mustReleaseCrouch = false;
                want = action.IsPressed() && !mustReleaseCrouch;
            }

            // Only STARTING a crouch is restricted: you must be standing still and free to act.
            if (want && !isCrouching &&
                (IsStaggered || IsAttacking || IsBlocking || IsJumping || IsCrouchAnimating || moveInput || blockHeld))
                want = false;

            isCrouching = want;
        }

        animator.SetBool(IsCrouchingHash, isCrouching);
    }

    /// <summary>Forces the player out of a crouch (moving, blocking, attacking, getting hit).</summary>
    private void StandUp()
    {
        isCrouching = false;
        mustReleaseCrouch = true;
    }

    // ------------------------------------------------------------ Inspect

    private void HandleInspect(Vector2 move)
    {
        // Once the inspect clip has fully left, allow the next one.
        if (!InState(InspectState)) inspectCancelled = false;

        bool moveInput = move.sqrMagnitude > 0.01f;
        bool blockHeld = blockAction != null && blockAction.action.IsPressed();
        bool attackPressed = attackAction != null && attackAction.action.WasPressedThisFrame();

        // Anything else the player does interrupts the inspect.
        if (IsInspecting)
        {
            if (moveInput || blockHeld || attackPressed) CancelInspect();
            return;
        }

        bool inspectPressed = inspectAction != null && inspectAction.action.WasPressedThisFrame();
        if (inspectPressed && CanInspect && !moveInput)
            animator.SetTrigger(InspectHash);
    }

    private void CancelInspect()
    {
        inspectCancelled = true;
        animator.ResetTrigger(InspectHash);
        animator.CrossFadeInFixedTime(LocomotionState, 0.15f);
    }

    // ------------------------------------------------------------ Turn in place

    /// <summary>PlayerFaceCamera calls this when the camera has turned far away from where the body faces.</summary>
    public void PlayTurn(bool left)
    {
        if (!CanTurn) return;

        animator.ResetTrigger(TurnLHash);
        animator.ResetTrigger(TurnRHash);
        animator.SetTrigger(left ? TurnLHash : TurnRHash);
    }

    private void HandleTurn()
    {
        // Once the turn clip has fully left, allow the next one.
        if (!(InState(TurnLState) || InState(TurnRState))) turnCancelled = false;

        if (!IsTurning) return;

        bool blockHeld = blockAction != null && blockAction.action.IsPressed();
        bool attackPressed = attackAction != null && attackAction.action.WasPressedThisFrame();

        // Anything else the player does interrupts the turn animation.
        if (hasMoveInput || blockHeld || attackPressed) CancelTurn();
    }

    private void CancelTurn()
    {
        turnCancelled = true;
        animator.ResetTrigger(TurnLHash);
        animator.ResetTrigger(TurnRHash);
        animator.CrossFadeInFixedTime(LocomotionState, 0.15f);
    }

    // ------------------------------------------------------------ Attack / block

    private void HandleCombat()
    {
        bool blockHeld = blockAction != null && blockAction.action.IsPressed();
        bool attackPressed = attackAction != null && attackAction.action.WasPressedThisFrame();
        bool startedAttack = false;

        // Attack: not while crouching, jumping, staggered, already attacking, or holding block.
        bool canAct = !IsStaggered && !isCrouching && !IsJumping;
        if (attackPressed && canAct && !IsAttacking && !blockHeld)
        {
            animator.SetTrigger(AttackHash);
            startedAttack = true;
        }

        // Block: while the button is held. A hit on the shield does NOT drop the guard,
        // but an unblocked hit does.
        bool canBlock = !InState(HitNoShieldState) && !isCrouching && !IsJumping
                        && !IsAttacking && !startedAttack;
        animator.SetBool(IsBlockingHash, blockHeld && canBlock);
    }

    // ------------------------------------------------------------ Sprint / locomotion

    private void HandleSprint(Vector2 move)
    {
        bool sprintHeld = sprintAction != null && sprintAction.action.IsPressed();
        bool moving = move.sqrMagnitude > 0.01f;
        bool allowed = !IsStaggered && !IsAttacking && !IsBlocking && !isCrouching;

        isSprinting = sprintHeld && moving && allowed;   // all four directions have a sprint clip
    }

    private void UpdateLocomotion(Vector2 move)
    {
        // If the player can't move right now, don't play walking legs.
        if (MoveSpeedMultiplier <= 0.001f) move = Vector2.zero;

        // Walking fills the blend tree to 1, sprinting to 2.
        Vector2 target = move * (isSprinting ? 2f : 1f);

        animator.SetFloat(MoveXHash, target.x, moveDamping, Time.deltaTime);
        animator.SetFloat(MoveZHash, target.y, moveDamping, Time.deltaTime);
    }

    // ------------------------------------------------------------ Jump

    /// <summary>PlayerController: call this at the moment the jump actually starts.</summary>
    public void PlayJump()
    {
        if (IsInspecting) CancelInspect();
        if (IsTurning) CancelTurn();
        animator.ResetTrigger(JumpHash);
        animator.ResetTrigger(SprintJumpHash);
        animator.SetTrigger(isSprinting ? SprintJumpHash : JumpHash);
    }

    // ------------------------------------------------------------ Hit reaction

    /// <summary>
    /// True if the player is holding block AND the hit comes from the front.
    /// hitDirection points from the attacker towards the player. Use it for damage reduction too.
    /// </summary>
    public bool IsBlockingAgainst(Vector3 hitDirection)
    {
        if (!IsBlocking) return false;

        hitDirection.y = 0f;
        if (hitDirection.sqrMagnitude < 0.0001f) return true;   // direction unknown: assume it was blocked

        return Vector3.Dot(hitDirection.normalized, transform.forward) < 0f;
    }

    public void PlayHitReaction() => PlayHitReaction(Vector3.zero);

    /// <summary>Plays HitShield if the hit was blocked, otherwise HitNoShield. Cancels any swing.</summary>
    public void PlayHitReaction(Vector3 hitDirection)
    {
        if (isDead) return;
        if (hitDirection.sqrMagnitude > 0f) lastHitDirection = hitDirection;

        bool blocked = IsBlockingAgainst(hitDirection);

        // Getting hit stands a crouching player up.
        StandUp();
        animator.SetBool(IsCrouchingHash, false);

        CloseHitWindow();
        animator.ResetTrigger(AttackHash);
        animator.ResetTrigger(HitShieldHash);
        animator.ResetTrigger(HitNoShieldHash);
        animator.ResetTrigger(InspectHash);
        animator.ResetTrigger(TurnLHash);
        animator.ResetTrigger(TurnRHash);
        animator.SetTrigger(blocked ? HitShieldHash : HitNoShieldHash);
    }

    private void OnDamaged(float amount)
    {
        if (playHitOnDamage) PlayHitReaction(lastHitDirection);
    }

    // ------------------------------------------------------------ Death / revive

    private void OnDied()
    {
        // Falls backwards if the last hit came from the front, forwards if it came from behind.
        bool fallBackward = lastHitDirection.sqrMagnitude > 0f
            ? Vector3.Dot(lastHitDirection, transform.forward) < 0f
            : UnityEngine.Random.value > 0.5f;

        PlayDeath(fallBackward);
    }

    public void PlayDeath(bool fallBackward)
    {
        if (isDead) return;
        isDead = true;
        isCrouching = false;
        isSprinting = false;

        CloseHitWindow();
        ResetAllTriggers();
        animator.SetBool(IsBlockingHash, false);
        animator.SetBool(IsCrouchingHash, false);
        animator.SetTrigger(fallBackward ? DeathBHash : DeathFHash);
    }

    /// <summary>Called automatically when PlayerHealth respawns the player.</summary>
    public void Revive()
    {
        isDead = false;
        inspectCancelled = false;
        turnCancelled = false;
        lastHitDirection = Vector3.zero;

        ResetAllTriggers();
        animator.SetFloat(MoveXHash, 0f);
        animator.SetFloat(MoveZHash, 0f);
        animator.CrossFadeInFixedTime(LocomotionState, 0.1f);
    }

    private void ResetAllTriggers()
    {
        animator.ResetTrigger(AttackHash);
        animator.ResetTrigger(JumpHash);
        animator.ResetTrigger(SprintJumpHash);
        animator.ResetTrigger(HitShieldHash);
        animator.ResetTrigger(HitNoShieldHash);
        animator.ResetTrigger(DeathFHash);
        animator.ResetTrigger(DeathBHash);
        animator.ResetTrigger(InspectHash);
        animator.ResetTrigger(TurnLHash);
        animator.ResetTrigger(TurnRHash);
    }

    // ------------------------------------------------------------ Animation Events

    /// <summary>Add to the slash clip at the frame the blade starts moving toward the target.</summary>
    public void AE_HitStart()
    {
        HitWindowActive = true;
        HitWindowOpened?.Invoke();
    }

    /// <summary>Add to the slash clip at the frame the swing is finished.</summary>
    public void AE_HitEnd() => CloseHitWindow();

    private void CloseHitWindow()
    {
        if (!HitWindowActive) return;
        HitWindowActive = false;
        HitWindowClosed?.Invoke();
    }

    // ------------------------------------------------------------ Debug

    private void HandleDebugKeys()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null) return;

        if (kb.digit1Key.wasPressedThisFrame) PlayHitReaction();
        if (kb.digit2Key.wasPressedThisFrame) PlayDeath(UnityEngine.Random.value > 0.5f);
        if (kb.digit3Key.wasPressedThisFrame) Revive();
    }

    // ------------------------------------------------------------ Helpers

    // True if the Base layer is in this state, or is blending INTO it.
    private bool InState(string stateName)
    {
        if (animator.GetCurrentAnimatorStateInfo(0).IsName(stateName)) return true;
        return animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).IsName(stateName);
    }
}