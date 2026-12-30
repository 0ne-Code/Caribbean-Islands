using Unity.Netcode;
using UnityEngine;

public class PlayerSetup : NetworkBehaviour
{
    [SerializeField] private GameObject playerCamera; // the child camera object

    public override void OnNetworkSpawn()
    {
        playerCamera.SetActive(IsOwner);

        if (IsOwner)
        {
            var menuCam = GameObject.Find("MenuCamera");
            if (menuCam != null) menuCam.SetActive(false);
        }
    }
}