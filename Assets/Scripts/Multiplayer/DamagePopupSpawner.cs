using System.Collections;
using TMPro;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Shows floating damage numbers: they pop out at the point of contact, drift upwards and fade away.
/// Put ONE of these on an empty object in the scene.
///
/// The numbers are purely visual, so they are not network objects. The server tells every machine "damage
/// happened here" (see PlayerHealth), and each machine draws its own number locally.
/// Needs TextMeshPro Essentials imported (Window > TextMeshPro > Import TMP Essential Resources).
/// </summary>
public class DamagePopupSpawner : MonoBehaviour
{
    public static DamagePopupSpawner Instance { get; private set; }

    [Header("Look")]
    [Tooltip("Optional. Leave empty to use the TextMeshPro default font.")]
    [SerializeField] private TMP_FontAsset font;
    [Tooltip("Size of the number. It scales with distance, so it stays readable from far away. Try 0.01 to 0.04.")]
    [SerializeField] private float size = 0.02f;
    [SerializeField] private Color normalColor = new Color(1f, 0.85f, 0.2f);
    [Tooltip("Colour used when the hit was blocked.")]
    [SerializeField] private Color blockedColor = new Color(0.75f, 0.75f, 0.75f);
    [Tooltip("Draw the number in front of walls and models, so it never gets hidden.")]
    [SerializeField] private bool drawOnTop = true;

    [Header("Motion")]
    [SerializeField] private float lifetime = 1f;
    [Tooltip("How far (metres) the number drifts upwards.")]
    [SerializeField] private float riseDistance = 1f;
    [Tooltip("Random sideways offset so several hits don't stack on the exact same spot.")]
    [SerializeField] private float randomSpread = 0.25f;
    [Tooltip("The number starts small, grows to this size, then settles to normal. 1 = no pop.")]
    [SerializeField] private float popScale = 1.5f;
    [SerializeField] private float popTime = 0.1f;
    [Tooltip("When the fade-out starts, as a fraction of the lifetime.")]
    [SerializeField, Range(0f, 0.95f)] private float fadeStart = 0.5f;

    private void Awake()
    {
        Instance = this;
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>Shows a damage number at a world position, on this machine only.</summary>
    public void Show(Vector3 worldPoint, float amount, bool blocked)
    {
        Vector3 start = worldPoint + new Vector3(
            Random.Range(-randomSpread, randomSpread),
            Random.Range(0f, randomSpread),
            Random.Range(-randomSpread, randomSpread));

        GameObject go = new GameObject("DamagePopup");
        go.transform.position = start;

        TextMeshPro tmp = go.AddComponent<TextMeshPro>();
        if (font != null) tmp.font = font;

        if (drawOnTop)
        {
            Shader overlay = Shader.Find("TextMeshPro/Distance Field Overlay");
            if (overlay != null) tmp.fontMaterial.shader = overlay;
        }

        tmp.text = Mathf.RoundToInt(amount).ToString();
        tmp.fontSize = 36f;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = blocked ? blockedColor : normalColor;
        tmp.outlineWidth = 0.25f;
        tmp.outlineColor = new Color32(0, 0, 0, 255);
        tmp.raycastTarget = false;

        StartCoroutine(Animate(tmp, FindViewCamera(), start));
    }

    private IEnumerator Animate(TextMeshPro tmp, Camera cam, Vector3 start)
    {
        Transform t = tmp.transform;
        float elapsed = 0f;

        while (elapsed < lifetime && tmp != null)
        {
            float n = elapsed / lifetime;

            // Drifts up quickly at first, then slows down.
            float rise = 1f - (1f - n) * (1f - n);
            Vector3 position = start + Vector3.up * (riseDistance * rise);
            t.position = position;

            // Always faces the viewer, and keeps the same size on screen whatever the distance.
            float scale = size;
            if (cam != null)
            {
                t.rotation = cam.transform.rotation;
                scale *= Mathf.Max(0.5f, Vector3.Distance(cam.transform.position, position));
            }
            t.localScale = Vector3.one * (scale * PopFactor(elapsed));

            // Fades out over the second part of its life.
            tmp.alpha = n < fadeStart ? 1f : 1f - (n - fadeStart) / (1f - fadeStart);

            elapsed += Time.deltaTime;
            yield return null;
        }

        if (tmp != null) Destroy(tmp.gameObject);
    }

    private float PopFactor(float elapsed)
    {
        float pop = Mathf.Max(popTime, 0.01f);

        if (elapsed < pop) return Mathf.Lerp(0.5f, popScale, elapsed / pop);
        if (elapsed < pop * 2f) return Mathf.Lerp(popScale, 1f, (elapsed - pop) / pop);
        return 1f;
    }

    // The camera of the player on THIS machine (the menu camera may be switched off by now).
    private static Camera FindViewCamera()
    {
        NetworkManager nm = NetworkManager.Singleton;
        if (nm != null && nm.LocalClient != null && nm.LocalClient.PlayerObject != null)
        {
            PlayerController pc = nm.LocalClient.PlayerObject.GetComponent<PlayerController>();
            if (pc != null && pc.PlayerCamera != null) return pc.PlayerCamera;
        }

        return Camera.main;
    }
}