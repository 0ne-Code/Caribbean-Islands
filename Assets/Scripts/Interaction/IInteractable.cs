using Unity.Netcode;

/// <summary>
/// Anything the player can look at to highlight and then interact with.
/// The interface only covers highlighting. What interacting actually does is up to the object.
/// </summary>
public interface IInteractable
{
    void ToggleSelection(bool isSelected);

    // NetworkBehaviour already provides this property, so classes that inherit from it
    // satisfy the interface without writing it again.
    NetworkObject NetworkObject { get; }
}