using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public class NetworkUI : MonoBehaviour
{
    [SerializeField] private Button hostButton;
    [SerializeField] private Button clientButton;
    [SerializeField] private GameObject connectionPanel;

    private void Awake()
    {
        if (hostButton == null) Debug.LogError("Host Button not assigned", this);
        if (clientButton == null) Debug.LogError("Client Button not assigned", this);
        if (connectionPanel == null) Debug.LogError("Connection Panel not assigned", this);
        if (hostButton == null || clientButton == null || connectionPanel == null) return;

        hostButton.onClick.AddListener(() =>
        {
            Debug.Log("Host clicked");
            NetworkManager.Singleton.StartHost();
            connectionPanel.SetActive(false);
        });

        clientButton.onClick.AddListener(() =>
        {
            NetworkManager.Singleton.StartClient();
            connectionPanel.SetActive(false);
        });
    }
}