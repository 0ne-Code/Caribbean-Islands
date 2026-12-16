using UnityEngine;

/// <summary>
/// Shows the player where a cannonball would go if fired right now: a dotted path and a crosshair
/// where it lands. Only visible while the player is aiming this cannon.
///
/// Put it on the cannon (or a child of it).
/// It copies the real ball's gravity and drag from the cannonball prefab, and adds the ship's own
/// velocity, exactly like CannonController does when it fires.
///
/// The dots are camera-facing quads placed along the path by this script (one mesh, one draw call),
/// so spacing, size and scrolling work with any shader and can be changed live in play mode.
/// The dot and crosshair images are generated in code, so no textures or prefabs are needed.
/// </summary>
[DefaultExecutionOrder(100)]   // Runs after CannonController has rotated the barrel this frame.
public class TrajectoryPreview : MonoBehaviour
{
    [Header("References")]
    [Tooltip("Found automatically on this object or its parents if empty.")]
    [SerializeField] private CannonController cannon;
    [Tooltip("Camera the dots and crosshair face. Uses the main camera if empty.")]
    [SerializeField] private Camera viewCamera;

    [Header("Simulation")]
    [Tooltip("Stop predicting after this many seconds of flight.")]
    [SerializeField] private float maxFlightTime = 8f;
    [Tooltip("One path point every N physics steps. Higher = cheaper but less smooth.")]
    [SerializeField] private int pointEvery = 2;
    [SerializeField] private LayerMask hitMask = ~0;
    [Tooltip("Whether the trajectory check should detect trigger colliders (e.g. hull damage zones).")]
    [SerializeField] private QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Collide;
    [Tooltip("If nothing is hit first, land on the ocean surface (uses OceanWaves).")]
    [SerializeField] private bool useOceanSurface = true;

    [Header("Dotted path")]
    [Tooltip("Diameter of each dot in metres at the cannon end.")]
    [SerializeField] private float dotSize = 0.18f;
    [Tooltip("Distance between dot centres in metres.")]
    [SerializeField] private float dotSpacing = 0.5f;
    [Tooltip("Dot size at the landing end, as a fraction of Dot Size.")]
    [Range(0.1f, 1f)]
    [SerializeField] private float endSizeFactor = 0.6f;
    [SerializeField] private Color lineColor = new Color(1f, 0.85f, 0.2f, 0.9f);
    [Tooltip("Makes the dots flow toward the landing point. 0 = static, 1 = one dot spacing per second.")]
    [SerializeField] private float dotScrollSpeed = 0f;

    [Header("Crosshair")]
    [Tooltip("Optional. A white-on-transparent image tinted by Crosshair Color. Leave empty for the built-in crosshair.")]
    [SerializeField] private Texture2D crosshairTexture;
    [SerializeField] private Color crosshairColor = new Color(1f, 0.35f, 0.25f, 1f);
    [Tooltip("Size on screen as a fraction of the screen height, so it stays readable at any distance.")]
    [Range(0.01f, 0.2f)]
    [SerializeField] private float crosshairScreenSize = 0.045f;
    [Tooltip("Never smaller than this in the world (metres).")]
    [SerializeField] private float crosshairMinSize = 0.5f;

    [Header("On-target colours")]
    [Tooltip("Layers that count as a target, e.g. your boat layer. When the shot would land on one, " +
             "the dots and crosshair change colour.")]
    [SerializeField] private LayerMask targetLayers;
    [SerializeField] private Color targetLineColor = new Color(0.35f, 1f, 0.45f, 0.95f);
    [SerializeField] private Color targetCrosshairColor = new Color(0.35f, 1f, 0.45f, 1f);
    [Tooltip("How fast the colours fade between normal and on-target (higher = snappier).")]
    [SerializeField] private float colorBlendSpeed = 12f;
    [Tooltip("Also count any collider that belongs to a ship with a BoatHealth component, " +
             "even if its layer is not in Target Layers.")]
    [SerializeField] private bool alsoCountBoats = true;
    [Tooltip("Prints what the shot lands on (once per change) so you can see why the colour does or doesn't change. " +
             "Turn off when you're done.")]
    [SerializeField] private bool logLanding = true;

    [Header("Rendering")]
    [Tooltip("Optional. Needs a shader that supports a main texture, a tint colour and vertex colours. " +
             "Leave empty to use Unity's built-in Sprites/Default shader.")]
    [SerializeField] private Material baseMaterial;

    private const int MaxDots = 600;

    private Transform marker;
    private Transform dotObject;
    private Mesh dotMesh;

    private Texture2D dotTexture;
    private Texture2D generatedCrosshair;
    private Material dotMaterial;
    private Material crosshairMaterial;

    private Vector3[] positions;
    private readonly RaycastHit[] hitBuffer = new RaycastHit[64];

    private readonly Vector3[] dotVertices = new Vector3[MaxDots * 4];
    private readonly Color[] dotColors = new Color[MaxDots * 4];

    private bool visible;
    private float targetBlend;      // 0 = normal colours, 1 = on-target colours

    private Collider hitCollider;           // What the last simulated shot landed on (null = water or nothing)
    private Collider lastLoggedCollider;
    private bool lastLoggedLanded;
    private bool hasLogged;

    // ------------------------------------------------------------ Setup

    private void Awake()
    {
        if (cannon == null) cannon = GetComponentInParent<CannonController>();

        // Older versions of this script drew a LineRenderer. If one is still on this object, switch it off.
        LineRenderer oldLine = GetComponent<LineRenderer>();
        if (oldLine != null) oldLine.enabled = false;

        SetUpDots();
        SetUpCrosshair();

        int steps = Mathf.CeilToInt(maxFlightTime / Time.fixedDeltaTime);
        positions = new Vector3[steps / Mathf.Max(1, pointEvery) + 4];
    }

    private void OnDisable()
    {
        visible = false;
        if (dotObject != null) dotObject.gameObject.SetActive(false);
        if (marker != null) marker.gameObject.SetActive(false);
    }

    private void OnDestroy()
    {
        if (dotObject != null) Destroy(dotObject.gameObject);
        if (marker != null) Destroy(marker.gameObject);
        if (dotMesh != null) Destroy(dotMesh);
        if (dotMaterial != null) Destroy(dotMaterial);
        if (crosshairMaterial != null) Destroy(crosshairMaterial);
        if (dotTexture != null) Destroy(dotTexture);
        if (generatedCrosshair != null) Destroy(generatedCrosshair);
    }

    private void SetUpDots()
    {
        dotTexture = CreateDotTexture();
        dotMaterial = CreateMaterial(dotTexture, Color.white);   // Colour comes from the vertices.

        GameObject go = new GameObject("TrajectoryDots");
        dotObject = go.transform;   // Not parented: vertices are written in world space.

        MeshFilter filter = go.AddComponent<MeshFilter>();
        MeshRenderer meshRenderer = go.AddComponent<MeshRenderer>();
        meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        meshRenderer.receiveShadows = false;
        if (dotMaterial != null) meshRenderer.sharedMaterial = dotMaterial;

        // UVs and triangles never change, only the vertex positions and colours do.
        Vector2[] uvs = new Vector2[MaxDots * 4];
        int[] triangles = new int[MaxDots * 6];

        for (int i = 0; i < MaxDots; i++)
        {
            int v = i * 4;
            uvs[v] = new Vector2(0f, 0f);
            uvs[v + 1] = new Vector2(0f, 1f);
            uvs[v + 2] = new Vector2(1f, 1f);
            uvs[v + 3] = new Vector2(1f, 0f);

            int t = i * 6;
            triangles[t] = v;
            triangles[t + 1] = v + 1;
            triangles[t + 2] = v + 2;
            triangles[t + 3] = v;
            triangles[t + 4] = v + 2;
            triangles[t + 5] = v + 3;
        }

        dotMesh = new Mesh { name = "TrajectoryDots" };
        dotMesh.MarkDynamic();
        dotMesh.vertices = dotVertices;
        dotMesh.colors = dotColors;
        dotMesh.uv = uvs;
        dotMesh.triangles = triangles;
        filter.sharedMesh = dotMesh;

        go.SetActive(false);
    }

    private void SetUpCrosshair()
    {
        Texture2D texture = crosshairTexture;
        if (texture == null)
        {
            generatedCrosshair = CreateCrosshairTexture();
            texture = generatedCrosshair;
        }

        crosshairMaterial = CreateMaterial(texture, crosshairColor);

        GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "LandingCrosshair";

        Collider c = quad.GetComponent<Collider>();
        if (c != null) Destroy(c);

        Renderer r = quad.GetComponent<Renderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        if (crosshairMaterial != null) r.sharedMaterial = crosshairMaterial;

        marker = quad.transform;
        quad.SetActive(false);
    }

    private Material CreateMaterial(Texture texture, Color tint)
    {
        Material m;

        if (baseMaterial != null)
        {
            m = new Material(baseMaterial);
        }
        else
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                Debug.LogWarning("[TrajectoryPreview] Sprites/Default shader not found. Assign a Base Material.", this);
                return null;
            }
            m = new Material(shader);
        }

        m.mainTexture = texture;
        m.color = tint;
        return m;
    }

    // A soft white circle on a transparent background.
    private static Texture2D CreateDotTexture()
    {
        const int size = 64;

        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        float radius = size * 0.5f - 1.5f;
        Vector2 center = new Vector2(size * 0.5f, size * 0.5f);
        Color[] pixels = new Color[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), center);
                float alpha = Mathf.Clamp01((radius - d) / 1.5f + 0.5f);
                pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
            }
        }

        tex.SetPixels(pixels);
        tex.Apply(false);
        return tex;
    }

    // Thin ring, four ticks pointing at the centre with a gap, and a small centre dot.
    private static Texture2D CreateCrosshairTexture()
    {
        const int size = 128;
        const float aa = 0.025f;           // Edge softness in normalised units.

        const float ringRadius = 0.62f;
        const float ringHalfThickness = 0.03f;
        const float tickInner = 0.22f;
        const float tickOuter = 0.95f;
        const float tickHalfThickness = 0.035f;
        const float dotRadius = 0.06f;

        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.wrapMode = TextureWrapMode.Clamp;
        tex.filterMode = FilterMode.Bilinear;

        Color[] pixels = new Color[size * size];

        for (int py = 0; py < size; py++)
        {
            for (int px = 0; px < size; px++)
            {
                // Normalised coordinates: centre = (0, 0), edges = +/-1.
                float x = ((px + 0.5f) / size) * 2f - 1f;
                float y = ((py + 0.5f) / size) * 2f - 1f;
                float ax = Mathf.Abs(x);
                float ay = Mathf.Abs(y);
                float r = Mathf.Sqrt(x * x + y * y);

                float ring = Coverage(ringHalfThickness - Mathf.Abs(r - ringRadius), aa);
                float dot = Coverage(dotRadius - r, aa);

                float horizontalTick = Coverage(tickHalfThickness - ay, aa)
                                     - Coverage(ax - tickInner, aa)
                                     - Coverage(tickOuter - ax, aa);
                float verticalTick = Coverage(tickHalfThickness - ax, aa)
                                   - Coverage(ay - tickInner, aa)
                                   - Coverage(tickOuter - ay, aa);

                float alpha = Mathf.Max(Mathf.Max(ring, dot), Mathf.Max(horizontalTick, verticalTick));
                pixels[py * size + px] = new Color(1f, 1f, 1f, alpha);
            }
        }

        tex.SetPixels(pixels);
        tex.Apply(false);
        return tex;
    }

    // 1 when well inside a shape, 0 when outside, with a soft edge. 'distanceInside' is positive inside.
    private static float Coverage(float distanceInside, float softness)
    {
        return Mathf.Clamp01(distanceInside / softness + 0.5f);
    }

    // ------------------------------------------------------------ Update

    private void LateUpdate()
    {
        bool show = cannon != null && cannon.IsPlayerAiming;

        if (show != visible)
        {
            visible = show;
            dotObject.gameObject.SetActive(show);
            targetBlend = 0f;
            if (!show) marker.gameObject.SetActive(false);
        }

        if (!visible) return;

        Camera cam = viewCamera != null ? viewCamera : Camera.main;
        if (cam == null) return;

        bool landed = Simulate(out Vector3 landing, out Vector3 normal, out int count, out bool onTarget);

        targetBlend = Mathf.MoveTowards(targetBlend, onTarget ? 1f : 0f, colorBlendSpeed * Time.deltaTime);

        LogLanding(landed, onTarget);

        BuildDots(cam, count);

        if (crosshairMaterial != null)
            crosshairMaterial.color = Color.Lerp(crosshairColor, targetCrosshairColor, targetBlend);

        if (landed)
            PlaceCrosshair(cam, landing + normal * 0.1f);

        if (marker.gameObject.activeSelf != landed)
            marker.gameObject.SetActive(landed);
    }

    // Predicts the flight. Fills 'positions' with a polyline and returns true if the ball lands on something.
    private bool Simulate(out Vector3 landing, out Vector3 normal, out int count, out bool onTarget)
    {
        // Copy the real ball's physics so the preview matches what actually happens.
        Rigidbody ballBody = cannon.BallPrefabBody;
        float drag = ballBody != null ? ballBody.linearDamping : 0f;
        Vector3 gravity = (ballBody == null || ballBody.useGravity) ? Physics.gravity : Vector3.zero;

        float dt = Time.fixedDeltaTime;
        int steps = Mathf.CeilToInt(maxFlightTime / dt);
        int every = Mathf.Max(1, pointEvery);

        OceanWaves ocean = useOceanSurface ? OceanWaves.Instance : null;

        Vector3 pos = cannon.LaunchPosition;
        Vector3 vel = cannon.LaunchVelocity;

        count = 0;
        positions[count++] = pos;

        bool landed = false;
        onTarget = false;
        hitCollider = null;
        landing = pos;
        normal = Vector3.up;

        for (int i = 0; i < steps; i++)
        {
            // Same order PhysX uses: apply gravity, apply drag, then move.
            vel += gravity * dt;
            vel *= Mathf.Max(0f, 1f - drag * dt);
            Vector3 next = pos + vel * dt;

            if (TryHit(pos, next, out RaycastHit hit))
            {
                landing = hit.point;
                normal = hit.normal;
                onTarget = IsOnTarget(hit.collider);
                hitCollider = hit.collider;
                landed = true;
                break;
            }

            if (ocean != null)
            {
                float h0 = pos.y - ocean.GetHeight(pos.x, pos.z);
                float h1 = next.y - ocean.GetHeight(next.x, next.z);

                if (h1 <= 0f)
                {
                    // Find where the path crosses the water surface within this step.
                    float t = Mathf.Approximately(h0 - h1, 0f) ? 1f : Mathf.Clamp01(h0 / (h0 - h1));
                    landing = Vector3.Lerp(pos, next, t);
                    normal = Vector3.up;
                    landed = true;
                    break;
                }
            }

            pos = next;

            if (i % every == 0 && count < positions.Length - 1)
                positions[count++] = pos;
        }

        positions[count++] = landed ? landing : pos;
        return landed;
    }

    // Places dots at equal distances along the predicted path as camera-facing quads.
    private void BuildDots(Camera cam, int count)
    {
        float spacing = Mathf.Max(0.05f, dotSpacing);

        float total = 0f;
        for (int i = 0; i < count - 1; i++)
            total += Vector3.Distance(positions[i], positions[i + 1]);

        Vector3 camRight = cam.transform.right;
        Vector3 camUp = cam.transform.up;

        Color current = Color.Lerp(lineColor, targetLineColor, targetBlend);
        Color start = current;
        Color end = current;
        end.a *= 0.25f;

        // Shifting the first dot forward each frame makes the dots flow toward the landing point.
        float phase = dotScrollSpeed != 0f ? Mathf.Repeat(Time.time * dotScrollSpeed * spacing, spacing) : 0f;

        int dots = 0;
        Vector3 lastPoint = positions[0];

        if (total > 0.001f)
        {
            int segment = 0;
            float segmentStart = 0f;
            float segmentLength = Vector3.Distance(positions[0], positions[1]);

            for (float s = phase; s <= total && dots < MaxDots; s += spacing)
            {
                // Advance to the path segment that contains distance s.
                while (segment < count - 2 && s > segmentStart + segmentLength)
                {
                    segmentStart += segmentLength;
                    segment++;
                    segmentLength = Vector3.Distance(positions[segment], positions[segment + 1]);
                }

                float t = segmentLength > 0.0001f ? (s - segmentStart) / segmentLength : 0f;
                Vector3 p = Vector3.Lerp(positions[segment], positions[segment + 1], Mathf.Clamp01(t));

                float along = s / total;
                float half = dotSize * Mathf.Lerp(1f, endSizeFactor, along) * 0.5f;
                Color c = Color.Lerp(start, end, along);

                Vector3 r = camRight * half;
                Vector3 u = camUp * half;

                int v = dots * 4;
                dotVertices[v] = p - r - u;
                dotVertices[v + 1] = p - r + u;
                dotVertices[v + 2] = p + r + u;
                dotVertices[v + 3] = p + r - u;

                dotColors[v] = c;
                dotColors[v + 1] = c;
                dotColors[v + 2] = c;
                dotColors[v + 3] = c;

                lastPoint = p;
                dots++;
            }
        }

        // Unused dots collapse to a single point so they draw nothing.
        for (int i = dots * 4; i < dotVertices.Length; i++)
            dotVertices[i] = lastPoint;

        dotMesh.vertices = dotVertices;
        dotMesh.colors = dotColors;
        dotMesh.RecalculateBounds();
    }

    // The crosshair always faces the camera and keeps the same size on screen, whatever the distance.
    private void PlaceCrosshair(Camera cam, Vector3 position)
    {
        marker.position = position;

        Transform camTransform = cam.transform;
        Vector3 toMarker = position - camTransform.position;
        if (toMarker.sqrMagnitude < 0.0001f) return;

        // A Unity quad shows its face toward -Z, so point +Z away from the camera.
        marker.rotation = Quaternion.LookRotation(toMarker, camTransform.up);

        float size;
        if (cam.orthographic)
        {
            size = cam.orthographicSize * 2f * crosshairScreenSize;
        }
        else
        {
            float distance = Vector3.Dot(toMarker, camTransform.forward);
            size = 2f * Mathf.Max(distance, 0.1f) * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * crosshairScreenSize;
        }

        marker.localScale = Vector3.one * Mathf.Max(size, crosshairMinSize);
    }

    // True if the collider, or the rigidbody it belongs to, is on one of the target layers.
    private bool IsOnTarget(Collider c)
    {
        if (c == null) return false;

        if ((targetLayers.value & (1 << c.gameObject.layer)) != 0) return true;

        // A layer set on the ship's root also counts, because child colliders keep their own layers.
        Rigidbody body = c.attachedRigidbody;
        if (body != null && (targetLayers.value & (1 << body.gameObject.layer)) != 0) return true;

        if (!alsoCountBoats) return false;

        // Check ancestors first, then the attached rigidbody's hierarchy in case BoatHealth sits on a sibling child.
        if (c.GetComponentInParent<BoatHealth>() != null) return true;
        if (body != null && body.GetComponentInChildren<BoatHealth>() != null) return true;

        return false;
    }

    // Prints what the shot lands on, once each time it changes.
    private void LogLanding(bool landed, bool onTarget)
    {
        if (!logLanding) return;

        Collider c = landed ? hitCollider : null;
        if (hasLogged && c == lastLoggedCollider && landed == lastLoggedLanded) return;

        hasLogged = true;
        lastLoggedCollider = c;
        lastLoggedLanded = landed;

        if (!landed)
        {
            Debug.Log("[TrajectoryPreview] The path never lands (timed out), so there is no crosshair.", this);
            return;
        }

        if (c == null)
        {
            Debug.Log("[TrajectoryPreview] Lands on the ocean surface. Not a target.", this);
            return;
        }

        Rigidbody body = c.attachedRigidbody;
        string bodyInfo = body != null
            ? $"rigidbody '{body.name}' on layer '{LayerMask.LayerToName(body.gameObject.layer)}'"
            : "no rigidbody";

        Debug.Log($"[TrajectoryPreview] Lands on '{c.name}' (layer '{LayerMask.LayerToName(c.gameObject.layer)}', {bodyInfo}). " +
                  $"Target Layers mask = {targetLayers.value}. On target: {onTarget}", c);
    }

    // Nearest hit along the segment, matching the cannonball's radius and skipping colliders the real ball ignores.
    private bool TryHit(Vector3 from, Vector3 to, out RaycastHit best)
    {
        best = default;

        Vector3 delta = to - from;
        float distance = delta.magnitude;
        if (distance < 0.0001f) return false;

        Vector3 dir = delta / distance;

        float radius = 0f;
        if (cannon.BallPrefabBody != null && cannon.BallPrefabBody.TryGetComponent(out SphereCollider sphere))
        {
            Vector3 scale = cannon.BallPrefabBody.transform.lossyScale;
            radius = sphere.radius * Mathf.Max(scale.x, scale.y, scale.z);
        }

        int hits = radius > 0.001f
            ? Physics.SphereCastNonAlloc(from, radius, dir, hitBuffer, distance, hitMask, triggerInteraction)
            : Physics.RaycastNonAlloc(from, dir, hitBuffer, distance, hitMask, triggerInteraction);

        bool found = false;
        float bestDistance = float.MaxValue;

        for (int i = 0; i < hits; i++)
        {
            RaycastHit h = hitBuffer[i];
            if (h.collider == null || cannon.ShouldIgnore(h.collider)) continue;

            if (h.distance < bestDistance)
            {
                bestDistance = h.distance;
                best = h;
                found = true;
            }
        }

        // SphereCast returns distance 0 and point (0,0,0) when starting inside an overlapping collider.
        if (found && best.distance <= 0f && best.point == Vector3.zero)
            best.point = from;

        return found;
    }
}