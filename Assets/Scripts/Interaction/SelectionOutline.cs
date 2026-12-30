using UnityEngine;

/// <summary>
/// Layer-based outline. ToggleOutline moves this object onto the Outline layer while it is selected
/// and back to its original layer when it is not.
/// Put this on the object whose layer should change (the one the outline effect renders).
/// </summary>
public class SelectionOutline : MonoBehaviour
{
    private const string HighlightLayerName = "Outline";

    private int m_defaultLayer;
    private int m_highlightLayer;

    private void Awake()
    {
        m_defaultLayer = gameObject.layer;
        m_highlightLayer = LayerMask.NameToLayer(HighlightLayerName);
    }

    public void ToggleOutline(bool isHighlighted)
    {
        gameObject.layer = isHighlighted ? m_highlightLayer : m_defaultLayer;
    }
}