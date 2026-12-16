using UnityEngine;

/// <summary>
/// Drives a boat like a player would, using only BoatController.SetInput and the CannonController AI API,
/// so it obeys the same movement and cannon limits as a player.
///
/// Race mode:  follows waypoints to the finish while sabotaging the target (the player): it bends its
///             course to bring the target into its cannon's arc, eases off the throttle a little to
///             fight, and fires whenever it has a shot.
/// Chase mode: sails at the target and circles it at a preferred range (handy for balance tests).
/// </summary>
[RequireComponent(typeof(BoatController))]
public class AIBoatBrain : MonoBehaviour
{
    public enum Mode { Race, Chase }

    [Header("References")]
    [Tooltip("The player's boat. Sabotage / chase target.")]
    [SerializeField] private Transform target;
    [SerializeField] private CannonController[] cannons;
    [SerializeField] private Mode mode = Mode.Race;

    [Header("Race")]
    [Tooltip("Course in order. The LAST one is the finish. Place extra waypoints to steer around islands: there is no obstacle avoidance.")]
    [SerializeField] private Transform[] waypoints;
    [SerializeField] private float waypointRadius = 12f;
    [SerializeField] private float arrivalRadius = 10f;
    [Range(0f, 1f)]
    [SerializeField] private float raceThrottle = 1f;

    [Header("Sabotage (Race mode)")]
    [SerializeField] private bool sabotage = true;
    [Tooltip("Within this distance of the target the bot starts to deviate from the race line to get a shot.")]
    [SerializeField] private float harassRange = 60f;
    [Tooltip("Most the bot will turn away from the race line (degrees) to line up a shot.")]
    [SerializeField] private float maxDeviationAngle = 35f;
    [Tooltip("0 = ignores the player and just races (still shoots if it gets a shot). 1 = fully committed to sabotage.")]
    [Range(0f, 1f)]
    [SerializeField] private float aggression = 0.7f;
    [Tooltip("Throttle used while harassing. Lower = trades race speed for firepower.")]
    [Range(0f, 1f)]
    [SerializeField] private float harassThrottle = 0.85f;

    [Header("Chase (Chase mode)")]
    [Tooltip("Distance the bot tries to hold while circling the target.")]
    [SerializeField] private float preferredRange = 40f;
    [SerializeField] private float approachThrottle = 1f;
    [SerializeField] private float orbitThrottle = 0.6f;

    [Header("Steering")]
    [Tooltip("Heading error (degrees) that gives full steering lock.")]
    [SerializeField] private float fullSteerAngle = 30f;
    [Tooltip("Turn this OFF if your cannons only cover one side of the ship, and set Orbit Direction below.")]
    [SerializeField] private bool randomiseOrbitDirection = true;
    [Tooltip("Which side the cannon faces. +1 keeps the target on the ship's LEFT (port). -1 keeps it on the RIGHT (starboard). Used by both modes.")]
    [SerializeField] private float orbitDirection = 1f;

    [Header("Shooting")]
    [SerializeField] private float maxFireRange = 60f;
    [Tooltip("Cannon must be within this many degrees of the aim point before firing.")]
    [SerializeField] private float alignTolerance = 3f;
    [Tooltip("Offset from the target's pivot to aim at (e.g. up to hull centre).")]
    [SerializeField] private Vector3 targetAimOffset = new Vector3(0f, 1f, 0f);
    [SerializeField] private bool leadTarget = true;

    [Header("Skill")]
    [Tooltip("Random aim error in degrees. 0 = perfect shot.")]
    [SerializeField] private float aimErrorDegrees = 1.5f;
    [Tooltip("How often the aim error is re-rolled (seconds).")]
    [SerializeField] private float aimErrorRefresh = 1f;

    private BoatController boat;

    private int waypointIndex;
    private bool hasArrived;

    private Vector3 targetVelocity;
    private Vector3 lastTargetPos;
    private bool hasLastTargetPos;

    private float yawError;
    private float pitchError;
    private float nextErrorTime;

    public Transform Target => target;
    public bool HasArrived => hasArrived;

    public void SetTarget(Transform newTarget)
    {
        target = newTarget;
        hasLastTargetPos = false;
        targetVelocity = Vector3.zero;
    }

    /// <summary>Restart the race course from the first waypoint.</summary>
    public void ResetRace()
    {
        waypointIndex = 0;
        hasArrived = false;
    }

    private void Awake()
    {
        boat = GetComponent<BoatController>();
        if (randomiseOrbitDirection)
            orbitDirection = Random.value < 0.5f ? -1f : 1f;
    }

    private void OnEnable()
    {
        foreach (var c in cannons)
            if (c != null) c.BeginAimingAI();
    }

    private void OnDisable()
    {
        foreach (var c in cannons)
            if (c != null) c.EndAiming();

        if (boat != null) boat.SetInput(0f, 0f);
    }

    private void FixedUpdate()
    {
        if (target != null)
            UpdateTargetVelocity(Time.fixedDeltaTime);

        if (mode == Mode.Race) DriveRace();
        else DriveChase();

        if (target != null)
            AimAndShoot();
    }

    // ------------------------------------------------------------ Tracking

    private void UpdateTargetVelocity(float dt)
    {
        if (!hasLastTargetPos)
        {
            lastTargetPos = target.position;
            hasLastTargetPos = true;
            return;
        }

        Vector3 raw = (target.position - lastTargetPos) / dt;
        raw.y = 0f; // ignore wave bobbing
        targetVelocity = Vector3.Lerp(targetVelocity, raw, 0.2f);
        lastTargetPos = target.position;
    }

    // ------------------------------------------------------------ Steering helper

    private void SteerToward(Vector3 desiredDir, float throttle)
    {
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        float angle = Vector3.SignedAngle(forward, desiredDir, Vector3.up);

        float steer = Mathf.Clamp(angle / Mathf.Max(1f, fullSteerAngle), -1f, 1f);
        boat.SetInput(throttle, steer);
    }

    // ------------------------------------------------------------ Race mode

    private void DriveRace()
    {
        if (hasArrived || waypoints == null || waypoints.Length == 0)
        {
            boat.SetInput(0f, 0f);
            return;
        }

        waypointIndex = Mathf.Clamp(waypointIndex, 0, waypoints.Length - 1);
        bool isFinish = waypointIndex == waypoints.Length - 1;

        Vector3 toWaypoint = waypoints[waypointIndex].position - transform.position;
        toWaypoint.y = 0f;

        float reachRadius = isFinish ? arrivalRadius : waypointRadius;
        if (toWaypoint.magnitude <= reachRadius)
        {
            if (isFinish)
            {
                hasArrived = true;
                boat.SetInput(0f, 0f);
            }
            else
            {
                waypointIndex++;
            }
            return;
        }

        Vector3 heading = toWaypoint.normalized;
        float throttle = raceThrottle;

        if (sabotage && target != null && HasWorkingCannon())
            ApplySabotage(ref heading, ref throttle);

        SteerToward(heading, throttle);
    }

    private bool HasWorkingCannon()
    {
        foreach (var c in cannons)
            if (c != null && !c.IsDisabled) return true;

        return false;
    }

    // Bends the race heading toward a course that presents the cannon to the target.
    private void ApplySabotage(ref Vector3 heading, ref float throttle)
    {
        Vector3 toTarget = target.position - transform.position;
        toTarget.y = 0f;

        float dist = toTarget.magnitude;
        if (dist > harassRange || dist < 0.1f) return;

        // Full effect inside half the range, fading to nothing at the edge.
        float weight = 1f - Mathf.InverseLerp(harassRange * 0.5f, harassRange, dist);
        weight *= aggression;

        // Heading that keeps the target broadside on the cannon's side.
        Vector3 broadside = Quaternion.AngleAxis(orbitDirection * 90f, Vector3.up) * toTarget.normalized;

        float deviation = Vector3.SignedAngle(heading, broadside, Vector3.up);
        deviation = Mathf.Clamp(deviation, -maxDeviationAngle, maxDeviationAngle) * weight;

        heading = Quaternion.AngleAxis(deviation, Vector3.up) * heading;
        throttle = Mathf.Lerp(raceThrottle, harassThrottle, weight);
    }

    // ------------------------------------------------------------ Chase mode

    private void DriveChase()
    {
        if (target == null)
        {
            boat.SetInput(0f, 0f);
            return;
        }

        Vector3 toTarget = target.position - transform.position;
        toTarget.y = 0f;

        float dist = toTarget.magnitude;
        if (dist < 0.1f)
        {
            boat.SetInput(0f, 0f);
            return;
        }

        // -1 = far too close, 0 = at preferred range, +1 = far too far.
        float rangeError = Mathf.Clamp((dist - preferredRange) / preferredRange, -1f, 1f);

        // Heading relative to the target: 0 deg = straight at it, 90 = broadside (orbit), 180 = away.
        float offset = orbitDirection * (90f - 90f * rangeError);
        Vector3 desired = Quaternion.AngleAxis(offset, Vector3.up) * toTarget.normalized;

        float throttle = rangeError > 0.25f ? approachThrottle : orbitThrottle;
        SteerToward(desired, throttle);
    }

    // ------------------------------------------------------------ Shooting

    private void AimAndShoot()
    {
        if (Time.time >= nextErrorTime)
        {
            yawError = Random.Range(-aimErrorDegrees, aimErrorDegrees);
            pitchError = Random.Range(-aimErrorDegrees, aimErrorDegrees);
            nextErrorTime = Time.time + aimErrorRefresh;
        }

        float dist = Vector3.Distance(transform.position, target.position);

        foreach (var cannon in cannons)
        {
            if (cannon == null) continue;

            cannon.AimAt(ComputeAimPoint(cannon));

            if (dist <= maxFireRange && cannon.CanFire && cannon.IsAligned(alignTolerance))
                cannon.TryFire();
        }
    }

    private Vector3 ComputeAimPoint(CannonController cannon)
    {
        Vector3 origin = cannon.MuzzlePosition;
        float speed = cannon.ShootSpeed;
        float g = -Physics.gravity.y;

        Vector3 aimTarget = target.position + targetAimOffset;
        Vector3 predicted = aimTarget;
        Vector3 dir = transform.forward;

        // The ball inherits this ship's velocity, so what matters is the target's motion RELATIVE to the ship.
        Vector3 ownVelocity = boat.GetPointVelocity(origin);
        ownVelocity.y = 0f;
        Vector3 relativeVelocity = targetVelocity - ownVelocity;

        int iterations = leadTarget ? 4 : 1;
        for (int i = 0; i < iterations; i++)
        {
            SolveLaunch(origin, predicted, speed, g, out dir, out float flightTime);
            if (leadTarget)
                predicted = aimTarget + relativeVelocity * flightTime;
        }

        // Add human-like inaccuracy in the shot's own frame.
        Quaternion look = Quaternion.LookRotation(dir);
        dir = look * Quaternion.Euler(pitchError, yawError, 0f) * Vector3.forward;

        return origin + dir * 200f;
    }

    /// <summary>Low-arc ballistic solution (no drag). Falls back to 45 degrees when out of range.</summary>
    private static bool SolveLaunch(Vector3 origin, Vector3 point, float speed, float g,
                                    out Vector3 dir, out float flightTime)
    {
        Vector3 to = point - origin;
        Vector3 flat = new Vector3(to.x, 0f, to.z);
        float d = flat.magnitude;
        float h = to.y;

        Vector3 flatDir = d > 0.001f ? flat / d : Vector3.forward;

        float v2 = speed * speed;
        float disc = v2 * v2 - g * (g * d * d + 2f * h * v2);
        bool reachable = disc >= 0f;

        float angle = reachable
            ? Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (g * Mathf.Max(d, 0.001f)))
            : 45f * Mathf.Deg2Rad;

        dir = flatDir * Mathf.Cos(angle) + Vector3.up * Mathf.Sin(angle);
        flightTime = d / Mathf.Max(speed * Mathf.Cos(angle), 0.01f);
        return reachable;
    }

    // ------------------------------------------------------------ Gizmos

    private void OnDrawGizmosSelected()
    {
        if (waypoints != null && waypoints.Length > 0)
        {
            Gizmos.color = Color.cyan;
            for (int i = 0; i < waypoints.Length; i++)
            {
                if (waypoints[i] == null) continue;
                Gizmos.DrawWireSphere(waypoints[i].position, i == waypoints.Length - 1 ? arrivalRadius : waypointRadius);

                if (i + 1 < waypoints.Length && waypoints[i + 1] != null)
                    Gizmos.DrawLine(waypoints[i].position, waypoints[i + 1].position);
            }
        }

        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, harassRange);

        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, maxFireRange);
    }
}