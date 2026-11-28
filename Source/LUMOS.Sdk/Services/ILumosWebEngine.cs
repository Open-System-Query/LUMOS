using LUMOS.Core;

namespace LUMOS.Sdk;

public sealed record ChromiumTabInfo(String Id, String Title, String Url, String WebSocketUrl);

public sealed record BrowserJsDialog(String Type, String Message, String DefaultPrompt);

public sealed record BrowserSelectionInfo(
    String SelectedText,
    String LinkUrl,
    String LinkText,
    Boolean IsEditable,
    Int32 AnchorPhysX,
    Int32 RectTopPhys,
    Int32 RectBottomPhys);

/// <summary>
/// Device-agnostic browser rendering engine contract for LUMOS OS.
/// Implemented by <see cref="LumosWpeEngine"/> (WPE WebKit 2.48 + Freedreno GPU / SHM)
/// and <see cref="LumosChromiumEngine"/> (ARMv7 Chromium 150 + Xvfb fallback).
/// </summary>
public interface ILumosWebEngine : IDisposable
{
    Boolean IsReady { get; }
    Boolean IsStarting { get; }
    Boolean IsLoading { get; }
    Int32 LoadProgressPct { get; }
    Boolean CanGoBack { get; }
    Boolean CanGoForward { get; }
    Boolean EditableFocused { get; }
    Boolean Dirty { get; set; }
    UInt32 FrameSequence { get; }
    Int32 FindMatchCount { get; }
    Int32 FindActiveIndex { get; }

    String CurrentUrl { get; }
    String CurrentTitle { get; }
    String StatusMessage { get; }
    String ErrorMessage { get; }
    String ActiveTargetId { get; }
    String EngineLabel { get; }
    List<ChromiumTabInfo> Tabs { get; }

    BrowserJsDialog? PendingDialog { get; }
    BrowserSelectionInfo? ActiveSelection { get; }
    Boolean DesktopMode { get; }
    Boolean DarkWebMode { get; }

    Action<String, String>? OnPageVisited { get; set; }
    Action<String>? OnDownloadCompleted { get; set; }

    void Start(String initialUrl, Int32 vpW, Int32 vpH, Single dpr);
    RgbaImage? GetLatestFrame();
    RgbaImage? CaptureTabThumbnail(Int32 dstW, Int32 dstH);
    Boolean ConsumeDirty();

    void Navigate(String url);
    void Reload();
    void StopLoading();
    void GoBack();
    void GoForward();
    void ResizeViewport(Int32 physW, Int32 physH, Single dpr);

    void SetDesktopMode(Boolean desktop);
    void SetDarkWebMode(Boolean enabled);
    void ResolveJsDialog(Boolean accept, String? promptText = null);
    void ClearBrowsingData();

    void FindInPage(String query);
    void FindStep(Int32 delta);
    void ClearFindInPage();

    void TriggerLongPressSelection(Int32 physX, Int32 physY);
    void ExpandSelection();
    void SelectAllText();
    void ClearSelection();

    void SendTap(Int32 physX, Int32 physY);
    void SendScroll(Int32 physX, Int32 physY, Int32 wheelDeltaX, Int32 wheelDeltaY);
    void SendInsertText(String text);
    void SendSpecialKey(String key, String code, Int32 vk, String? commitText = null);
    void BlurActiveElement();

    void CreateNewTab(String url);
    void SwitchTab(String targetId);
    void CloseTab(String targetId);
    void CloseAllTabsExceptNew(String homeUrl);

    Task<String> DumpDiagnosticsAsync();
    void StopDaemon();
}
