using UnityEngine;
using UnityEngine.UI;

public sealed class DisplayModeButtons : MonoBehaviour
{
    [SerializeField] private Button fullscreenButton;
    [SerializeField] private Button windowedButton;

    private void OnEnable()
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        fullscreenButton.onClick.AddListener(EnterFullscreen);
        windowedButton.onClick.AddListener(EnterWindowed);
        Refresh();
#else
        gameObject.SetActive(false);
#endif
    }

    private void OnDisable()
    {
        fullscreenButton.onClick.RemoveListener(EnterFullscreen);
        windowedButton.onClick.RemoveListener(EnterWindowed);
    }

    private void Update()
    {
        // Unity applies display changes at frame end, including Alt+Enter.
        if (fullscreenButton.interactable == Screen.fullScreen)
            Refresh();
    }

    private void Refresh()
    {
        bool fullscreen = Screen.fullScreen;
        fullscreenButton.interactable = !fullscreen;
        windowedButton.interactable = fullscreen;
    }

    private static void EnterFullscreen()
    {
        var desktop = Screen.mainWindowDisplayInfo;
        Screen.SetResolution(desktop.width, desktop.height, FullScreenMode.FullScreenWindow);
    }

    private void EnterWindowed()
    {
        StartCoroutine(ApplyWindowSize());
    }

    private static System.Collections.IEnumerator ApplyWindowSize()
    {
        var area = Screen.mainWindowDisplayInfo.workArea;
        int units = Mathf.Min(80, Mathf.FloorToInt(Mathf.Min(area.width / 16f, area.height / 9f) * 0.9f));
        if (units <= 0) units = 80;
        int width = units * 16;
        int height = units * 9;
        Screen.SetResolution(width, height, FullScreenMode.Windowed);

        // Windows can keep the desktop dimensions during the mode transition.
        yield return null;
        for (int frame = 0; frame < 10 && Screen.fullScreen; frame++)
            yield return null;
        yield return null;
        if (Screen.fullScreenMode == FullScreenMode.Windowed &&
            (Screen.width != width || Screen.height != height))
            Screen.SetResolution(width, height, FullScreenMode.Windowed);
    }
}
